using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using WifiPrinterGuard.Models;

namespace WifiPrinterGuard.Services;

public partial class NetworkWatchdog
{
    private static readonly int[] DiagnosticPorts = [80, 443, 631, 9100, 515];
    private const int PingHistoryLimit = 20;

    private readonly ConcurrentDictionary<string, Queue<(bool ok, long rtt)>> _pingHistory = new(StringComparer.OrdinalIgnoreCase);

    [GeneratedRegex(@"\b(?:(?:25[0-5]|2[0-4]\d|[01]?\d\d?)\.){3}(?:25[0-5]|2[0-4]\d|[01]?\d\d?)\b")]
    private static partial Regex Ipv4Regex();

    [GeneratedRegex(@"[0-9A-Fa-f]{2}")]
    private static partial Regex HexPairRegex();

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern int SendARP(uint destIp, uint srcIp, [Out] byte[] macAddr, ref uint physicalAddrLen);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern int GetIpNetTable(IntPtr pIpNetTable, ref int pdwSize, bool bOrder);

    public static string? ExtractIpFromText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var match = Ipv4Regex().Match(text);
        return match.Success ? match.Value : null;
    }

    public static string? NormalizeMac(string? rawMac)
    {
        if (string.IsNullOrWhiteSpace(rawMac)) return null;
        var hexOnly = new string(rawMac.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
        if (hexOnly.Length != 12) return null;
        if (hexOnly == "000000000000" || hexOnly == "FFFFFFFFFFFF") return null;

        return string.Join("-", HexPairRegex().Matches(hexOnly).Select(m => m.Value));
    }

    public async Task<string?> ResolveToIpAsync(string? hostOrIpOrUrl)
    {
        if (string.IsNullOrWhiteSpace(hostOrIpOrUrl))
            return null;

        var extractedIp = ExtractIpFromText(hostOrIpOrUrl);
        if (extractedIp != null)
            return extractedIp;

        var host = hostOrIpOrUrl.Trim();
        if (Uri.TryCreate(host, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
        {
            host = uri.Host;
        }

        // Strip trailing port/colon parts like "EPXXXXXX:PRINTER SERIES"
        var colonIdx = host.IndexOf(':');
        if (colonIdx > 0)
        {
            host = host[..colonIdx];
        }

        if (string.IsNullOrWhiteSpace(host))
            return null;

        var ip = await TryDnsLookupIpv4Async(host);
        if (ip != null) return ip;

        // Many modern WiFi printers advertise via mDNS (<hostname>.local)
        if (!host.Contains('.'))
        {
            ip = await TryDnsLookupIpv4Async($"{host}.local");
            if (ip != null) return ip;
        }

        return null;
    }

    private static async Task<string?> TryDnsLookupIpv4Async(string host)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1000));
            var addresses = await Dns.GetHostAddressesAsync(host, cts.Token);
            var ipv4 = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            return ipv4?.ToString();
        }
        catch
        {
            return null;
        }
    }

    public async Task<(bool ok, long rttMs)> PingAsync(string hostOrIp, int timeoutMs = 1200, int retries = 1)
    {
        var ip = await ResolveToIpAsync(hostOrIp);
        if (string.IsNullOrWhiteSpace(ip))
            return (false, -1);

        for (int attempt = 0; attempt <= retries; attempt++)
        {
            try
            {
                using var ping = new Ping();
                var reply = await ping.SendPingAsync(ip, timeoutMs);
                if (reply.Status == IPStatus.Success)
                    return (true, reply.RoundtripTime);
            }
            catch
            {
                // Try retry if remaining
            }

            if (attempt < retries)
            {
                await Task.Delay(150);
            }
        }

        return (false, -1);
    }

    public (double packetLossPercent, double avgRttMs, int sampleCount) RecordPingSample(string key, bool ok, long rttMs)
    {
        var queue = _pingHistory.GetOrAdd(key, _ => new Queue<(bool, long)>());
        lock (queue)
        {
            queue.Enqueue((ok, rttMs));
            while (queue.Count > PingHistoryLimit)
            {
                queue.Dequeue();
            }

            int total = queue.Count;
            int lost = queue.Count(x => !x.ok);
            var okRtts = queue.Where(x => x.ok && x.rtt >= 0).Select(x => x.rtt).ToList();
            double lossPct = total > 0 ? lost * 100.0 / total : 0;
            double avgRtt = okRtts.Count > 0 ? okRtts.Average() : 0;
            return (lossPct, avgRtt, total);
        }
    }

    public void ResetPingHistory(string key)
    {
        _pingHistory.TryRemove(key, out _);
    }

    /// <summary>
    /// Diagnostic port probe ONLY for manual/on-demand diagnostics.
    /// NEVER call this in a fast background loop because TCP-connecting to 9100/515 can interrupt active print jobs!
    /// </summary>
    public async Task<List<int>> ProbeServicePortsDiagnosticAsync(string hostOrIp, int timeoutMs = 900)
    {
        var ip = await ResolveToIpAsync(hostOrIp);
        if (string.IsNullOrWhiteSpace(ip))
            return [];

        var tasks = DiagnosticPorts.Select(async port =>
        {
            var isOpen = await IsTcpPortOpenAsync(ip, port, timeoutMs);
            return (port, isOpen);
        });

        var results = await Task.WhenAll(tasks);
        return results.Where(r => r.isOpen).Select(r => r.port).ToList();
    }

    public async Task<bool> IsTcpPortOpenAsync(string host, int port, int timeoutMs = 900)
    {
        try
        {
            using var client = new TcpClient();
            using var cts = new CancellationTokenSource(timeoutMs);
            await client.ConnectAsync(host, port, cts.Token);
            return client.Connected;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Reads the OS ARP cache directly via iphlpapi.dll (instant, locale-independent).
    /// Returns IPv4 -> normalized MAC (XX-XX-XX-XX-XX-XX).
    /// </summary>
    public Dictionary<string, string> GetArpTable()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int bytesNeeded = 0;

        int err = GetIpNetTable(IntPtr.Zero, ref bytesNeeded, false);
        if (bytesNeeded <= 0) return result;

        IntPtr buffer = Marshal.AllocHGlobal(bytesNeeded);
        try
        {
            err = GetIpNetTable(buffer, ref bytesNeeded, false);
            if (err != 0) return result;

            int count = Marshal.ReadInt32(buffer);
            IntPtr rowPtr = IntPtr.Add(buffer, 4);
            const int rowSize = 24; // sizeof(MIB_IPNETROW)

            for (int i = 0; i < count; i++)
            {
                int physLen = Marshal.ReadInt32(rowPtr, 4);
                uint rawIp = unchecked((uint)Marshal.ReadInt32(rowPtr, 16));
                int entryType = Marshal.ReadInt32(rowPtr, 20); // 3=Dynamic, 4=Static, 2=Invalid

                if (physLen == 6 && entryType is 3 or 4)
                {
                    var macBytes = new byte[6];
                    Marshal.Copy(IntPtr.Add(rowPtr, 8), macBytes, 0, 6);
                    var mac = NormalizeMac(BitConverter.ToString(macBytes));
                    var ip = new IPAddress(rawIp).ToString();

                    if (mac != null && !ip.StartsWith("224.") && !ip.StartsWith("239.") && !ip.EndsWith(".255"))
                    {
                        result[ip] = mac;
                    }
                }

                rowPtr = IntPtr.Add(rowPtr, rowSize);
            }
        }
        catch
        {
            // Ignore transient native read errors
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }

        return result;
    }

    /// <summary>
    /// Resolves the hardware MAC address of a LAN IPv4 address using ARP cache + SendARP fallback.
    /// </summary>
    public string? GetMacForIp(string? ipAddress)
    {
        if (string.IsNullOrWhiteSpace(ipAddress) || !IPAddress.TryParse(ipAddress.Trim(), out var ip))
            return null;

        if (ip.AddressFamily != AddressFamily.InterNetwork)
            return null;

        var table = GetArpTable();
        if (table.TryGetValue(ip.ToString(), out var cachedMac))
            return cachedMac;

        try
        {
            uint destIp = BitConverter.ToUInt32(ip.GetAddressBytes(), 0);
            var macAddr = new byte[6];
            uint len = (uint)macAddr.Length;
            if (SendARP(destIp, 0, macAddr, ref len) == 0 && len == 6)
            {
                return NormalizeMac(BitConverter.ToString(macAddr));
            }
        }
        catch
        {
            // Ignore SendARP failures (e.g., different subnet)
        }

        return null;
    }

    /// <summary>
    /// Automatically tracks down a printer's current IPv4 address on the local LAN by its MAC address
    /// (works across ANY brand when the router changes the printer's DHCP IP).
    /// </summary>
    public async Task<string?> FindIpByMacAsync(string? macAddress, bool allowSubnetSweep = true, CancellationToken ct = default)
    {
        var targetMac = NormalizeMac(macAddress);
        if (targetMac == null) return null;

        // 1. Fast check: existing ARP table
        var arpTable = GetArpTable();
        foreach (var kv in arpTable)
        {
            if (string.Equals(kv.Value, targetMac, StringComparison.OrdinalIgnoreCase))
            {
                var (ok, _) = await PingAsync(kv.Key, 700);
                if (ok) return kv.Key;
            }
        }

        if (!allowSubnetSweep) return null;

        // 2. Active LAN sweep on connected Wi-Fi / Ethernet /24 subnets using fast SendARP
        var localPrefixes = GetActiveLocalIpv4Prefixes();
        foreach (var prefix in localPrefixes)
        {
            ct.ThrowIfCancellationRequested();
            string? foundIp = null;
            using var sem = new SemaphoreSlim(64);
            var tasks = new List<Task>(254);

            for (int host = 1; host <= 254; host++)
            {
                var candidateIp = $"{prefix}.{host}";
                tasks.Add(Task.Run(async () =>
                {
                    await sem.WaitAsync(ct);
                    try
                    {
                        if (foundIp != null || ct.IsCancellationRequested) return;
                        if (!IPAddress.TryParse(candidateIp, out var ipObj)) return;

                        uint destIp = BitConverter.ToUInt32(ipObj.GetAddressBytes(), 0);
                        var macBytes = new byte[6];
                        uint len = 6;
                        if (SendARP(destIp, 0, macBytes, ref len) == 0 && len == 6)
                        {
                            var foundMac = NormalizeMac(BitConverter.ToString(macBytes));
                            if (string.Equals(foundMac, targetMac, StringComparison.OrdinalIgnoreCase))
                            {
                                Interlocked.CompareExchange(ref foundIp, candidateIp, null);
                            }
                        }
                    }
                    catch
                    {
                        // Ignore single-host probe errors
                    }
                    finally
                    {
                        sem.Release();
                    }
                }, ct));
            }

            try
            {
                await Task.WhenAll(tasks);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Ignore sweep errors
            }

            if (foundIp != null)
                return foundIp;
        }

        return null;
    }

    public static List<string> GetActiveLocalIpv4Prefixes()
    {
        var prefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

                var desc = nic.Description.ToLowerInvariant();
                if (desc.Contains("virtual") || desc.Contains("hyper-v") || desc.Contains("vmware")
                    || desc.Contains("vbox") || desc.Contains("vpn") || desc.Contains("tailscale")
                    || desc.Contains("zerotier") || desc.Contains("wsl"))
                    continue;

                var ipProps = nic.GetIPProperties();
                if (ipProps.GatewayAddresses.Count == 0) continue;

                foreach (var uni in ipProps.UnicastAddresses)
                {
                    if (uni.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    var bytes = uni.Address.GetAddressBytes();
                    if (bytes[0] == 169 && bytes[1] == 254) continue; // APIPA
                    prefixes.Add($"{bytes[0]}.{bytes[1]}.{bytes[2]}");
                }
            }
        }
        catch
        {
            // Ignore adapter enumeration issues
        }

        return prefixes.ToList();
    }

    /// <summary>
    /// Lightweight mDNS (Bonjour) discovery for AirScan/Mopria scanners (_uscans._tcp & _uscan._tcp)
    /// on the local network. Discovers ANY WiFi scanner brand even without installed printer drivers.
    /// </summary>
    public async Task<List<string>> DiscoverMdnsScannerIpsAsync(int listenMs = 1400, CancellationToken ct = default)
    {
        var discoveredIps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using var udp = new UdpClient();
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, 0));

            var multicastEp = new IPEndPoint(IPAddress.Parse("224.0.0.251"), 5353);

            // Send PTR queries for _uscans._tcp.local (HTTPS eSCL) and _uscan._tcp.local (HTTP eSCL)
            var query1 = BuildMdnsPtrQuery("_uscans._tcp.local");
            var query2 = BuildMdnsPtrQuery("_uscan._tcp.local");
            await udp.SendAsync(query1, query1.Length, multicastEp);
            await udp.SendAsync(query2, query2.Length, multicastEp);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(listenMs);

            while (!timeoutCts.IsCancellationRequested)
            {
                try
                {
                    var result = await udp.ReceiveAsync(timeoutCts.Token);
                    if (result.RemoteEndPoint.Address.AddressFamily == AddressFamily.InterNetwork)
                    {
                        var senderIp = result.RemoteEndPoint.Address.ToString();
                        if (!senderIp.StartsWith("127."))
                        {
                            discoveredIps.Add(senderIp);
                        }
                    }

                    // Also extract any IPv4 A records embedded in DNS response packets
                    foreach (var ip in ExtractIpv4FromMdnsResponse(result.Buffer))
                    {
                        discoveredIps.Add(ip);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    break;
                }
            }
        }
        catch
        {
            // Firewall or network may block multicast; fail gracefully
        }

        return discoveredIps.ToList();
    }

    private static byte[] BuildMdnsPtrQuery(string serviceName)
    {
        using var ms = new MemoryStream();
        // DNS Header: ID=0, Flags=0, QDCOUNT=1, ANCOUNT=0, NSCOUNT=0, ARCOUNT=0
        ms.Write([0x00, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]);
        foreach (var label in serviceName.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var bytes = Encoding.ASCII.GetBytes(label);
            ms.WriteByte((byte)bytes.Length);
            ms.Write(bytes, 0, bytes.Length);
        }
        ms.WriteByte(0x00); // root label
        // QTYPE = PTR (0x000C), QCLASS = IN with QU (unicast response requested: 0x8001)
        ms.Write([0x00, 0x0C, 0x80, 0x01]);
        return ms.ToArray();
    }

    private static List<string> ExtractIpv4FromMdnsResponse(byte[] buf)
    {
        var ips = new List<string>();
        if (buf.Length < 12) return ips;

        try
        {
            int qdCount = (buf[4] << 8) | buf[5];
            int totalRr = ((buf[6] << 8) | buf[7]) + ((buf[8] << 8) | buf[9]) + ((buf[10] << 8) | buf[11]);
            int offset = 12;

            // Skip Questions
            for (int i = 0; i < qdCount && offset < buf.Length; i++)
            {
                offset = SkipDnsName(buf, offset);
                offset += 4; // QTYPE + QCLASS
            }

            // Parse Resource Records for A records (TYPE == 1, RDLENGTH == 4)
            for (int i = 0; i < totalRr && offset < buf.Length; i++)
            {
                offset = SkipDnsName(buf, offset);
                if (offset + 10 > buf.Length) break;

                int rrType = (buf[offset] << 8) | buf[offset + 1];
                int rdLen = (buf[offset + 8] << 8) | buf[offset + 9];
                offset += 10;

                if (offset + rdLen > buf.Length) break;

                if (rrType == 1 && rdLen == 4)
                {
                    var ip = $"{buf[offset]}.{buf[offset + 1]}.{buf[offset + 2]}.{buf[offset + 3]}";
                    if (!ip.StartsWith("127.") && !ip.StartsWith("169.254.") && !ip.StartsWith("0."))
                    {
                        ips.Add(ip);
                    }
                }

                offset += rdLen;
            }
        }
        catch
        {
            // Ignore malformed mDNS packets
        }

        return ips;
    }

    private static int SkipDnsName(byte[] buf, int offset)
    {
        int guard = 0;
        while (offset < buf.Length && guard++ < 128)
        {
            byte len = buf[offset];
            if (len == 0) return offset + 1;
            if ((len & 0xC0) == 0xC0) return offset + 2; // pointer
            offset += 1 + len;
        }
        return buf.Length;
    }

    public WifiStatusInfo GetWifiStatus()
    {
        var info = new WifiStatusInfo();
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "netsh.exe",
                Arguments = "wlan show interfaces",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            using var proc = Process.Start(psi);
            if (proc != null)
            {
                var output = proc.StandardOutput.ReadToEnd();
                proc.WaitForExit(2500);

                foreach (var rawLine in output.Split('\n'))
                {
                    var line = rawLine.Trim();
                    var colon = line.IndexOf(':');
                    if (colon <= 0) continue;

                    var key = line[..colon].Trim();
                    var val = line[(colon + 1)..].Trim();

                    if (key.Equals("State", StringComparison.OrdinalIgnoreCase))
                        info.IsConnected = val.Equals("connected", StringComparison.OrdinalIgnoreCase);
                    else if (key.Equals("SSID", StringComparison.OrdinalIgnoreCase))
                        info.Ssid = val;
                    else if (key.Equals("Signal", StringComparison.OrdinalIgnoreCase))
                    {
                        var num = new string(val.Where(char.IsDigit).ToArray());
                        if (int.TryParse(num, out var pct)) info.SignalPercent = pct;
                    }
                    else if (key.Equals("Channel", StringComparison.OrdinalIgnoreCase))
                    {
                        var num = new string(val.Where(char.IsDigit).ToArray());
                        if (int.TryParse(num, out var ch)) info.Channel = ch;
                    }
                    else if (key.Equals("Radio type", StringComparison.OrdinalIgnoreCase))
                        info.RadioType = val;
                    else if (key.StartsWith("Receive rate", StringComparison.OrdinalIgnoreCase))
                        info.LinkSpeed = $"{val} Mbps";
                    else if (key.Equals("Description", StringComparison.OrdinalIgnoreCase))
                        info.AdapterName = val;
                }
            }

            // Get local Wi-Fi IPv4
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType != NetworkInterfaceType.Wireless80211) continue;

                foreach (var uni in nic.GetIPProperties().UnicastAddresses)
                {
                    if (uni.Address.AddressFamily == AddressFamily.InterNetwork)
                    {
                        info.LocalIp = uni.Address.ToString();
                        break;
                    }
                }
                if (!string.IsNullOrEmpty(info.LocalIp)) break;
            }
        }
        catch
        {
            // System may not have a Wi-Fi adapter (e.g., Ethernet desktop)
        }

        return info;
    }
}
