using System.Management;
using System.ServiceProcess;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using WifiPrinterGuard.Models;

namespace WifiPrinterGuard.Services;

public partial class PrinterService
{
    [GeneratedRegex(@"^(?:BRW|BRN)([0-9A-Fa-f]{12})$", RegexOptions.IgnoreCase)]
    private static partial Regex BrotherMacPortRegex();

    public List<PrinterInfo> GetPrinters(AppSettings? settings = null)
    {
        var tcpPorts = GetTcpIpPortMap();
        var epsonPorts = GetEpsonNetPortMap();
        var jobCounts = GetJobCountMap();
        var printers = new List<PrinterInfo>();

        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Name, DriverName, PortName, WorkOffline, PrinterStatus, PrinterState, DetectedErrorState, Default FROM Win32_Printer");

            foreach (ManagementObject obj in searcher.Get())
            {
                var name = obj["Name"]?.ToString() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(name)) continue;

                var portName = obj["PortName"]?.ToString() ?? string.Empty;
                var workOffline = Convert.ToBoolean(obj["WorkOffline"] ?? false);
                var printerStatus = Convert.ToInt32(obj["PrinterStatus"] ?? 0);
                var printerState = Convert.ToUInt32(obj["PrinterState"] ?? 0);
                var errorState = Convert.ToInt32(obj["DetectedErrorState"] ?? 0);
                var isDefault = Convert.ToBoolean(obj["Default"] ?? false);
                var driverName = obj["DriverName"]?.ToString() ?? string.Empty;

                var portKind = ClassifyPort(portName, tcpPorts, epsonPorts);
                string? ip = null;
                string? rawHost = null;
                string? mac = null;
                int portNumber = 0;
                bool snmpEnabled = false;

                if (tcpPorts.TryGetValue(portName, out var tcpInfo))
                {
                    rawHost = tcpInfo.HostAddress;
                    ip = NetworkWatchdog.ExtractIpFromText(tcpInfo.HostAddress) ?? tcpInfo.HostAddress;
                    snmpEnabled = tcpInfo.SnmpEnabled;
                    portNumber = tcpInfo.PortNumber;

                    var brMatch = BrotherMacPortRegex().Match(tcpInfo.HostAddress);
                    if (brMatch.Success)
                        mac = NetworkWatchdog.NormalizeMac(brMatch.Groups[1].Value);
                }
                else if (epsonPorts.TryGetValue(portName, out var epsonInfo))
                {
                    rawHost = epsonInfo.PrinterAddress;
                    ip = NetworkWatchdog.ExtractIpFromText(epsonInfo.IpAddress) ?? epsonInfo.PrinterAddress;
                    mac = NetworkWatchdog.NormalizeMac(epsonInfo.MacAddress);
                    portNumber = epsonInfo.PortNumber;
                }
                else if (portKind == PrinterPortKind.Wsd)
                {
                    ip = TryResolveWsdIp(portName);
                }
                else if (portKind == PrinterPortKind.VendorNetwork)
                {
                    var brMatch = BrotherMacPortRegex().Match(portName);
                    if (brMatch.Success)
                    {
                        mac = NetworkWatchdog.NormalizeMac(brMatch.Groups[1].Value);
                        rawHost = portName;
                    }
                    else if (portName.Contains(':'))
                    {
                        rawHost = portName.Split(':')[0].Trim();
                        ip = NetworkWatchdog.ExtractIpFromText(portName) ?? rawHost;
                    }
                    else
                    {
                        rawHost = portName;
                        ip = NetworkWatchdog.ExtractIpFromText(portName) ?? portName;
                    }
                }

                // Apply PER-PRINTER saved profile (never leaks across unrelated printers!)
                var profile = settings?.FindProfile(name);
                if (profile != null)
                {
                    if (!string.IsNullOrWhiteSpace(profile.ManualIp))
                    {
                        ip = profile.ManualIp.Trim();
                    }
                    else if (string.IsNullOrWhiteSpace(NetworkWatchdog.ExtractIpFromText(ip))
                             && !string.IsNullOrWhiteSpace(profile.LastKnownIp))
                    {
                        ip = profile.LastKnownIp.Trim();
                    }

                    if (string.IsNullOrWhiteSpace(mac) && !string.IsNullOrWhiteSpace(profile.MacAddress))
                    {
                        mac = NetworkWatchdog.NormalizeMac(profile.MacAddress);
                    }
                }

                jobCounts.TryGetValue(name, out var count);

                printers.Add(new PrinterInfo
                {
                    Name = name,
                    DriverName = driverName,
                    PortName = portName,
                    PortKind = portKind,
                    IpAddress = ip,
                    RawHostAddress = rawHost,
                    MacAddress = mac,
                    PortNumber = portNumber,
                    WorkOffline = workOffline,
                    PrinterStatus = printerStatus,
                    PrinterState = printerState,
                    DetectedErrorState = errorState,
                    StatusText = FormatPrinterStatus(workOffline, printerStatus, printerState, errorState),
                    JobCount = count,
                    IsDefault = isDefault,
                    SnmpEnabled = snmpEnabled
                });
            }
        }
        catch
        {
            // Return whatever was collected
        }

        return printers
            .OrderByDescending(p => p.IsDefault)
            .ThenByDescending(p => p.IsNetworkPrinter)
            .ThenBy(p => p.IsVirtualPrinter)
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public string? GetRegistryDetectedIp(string portName)
    {
        var epsonPorts = GetEpsonNetPortMap();
        if (epsonPorts.TryGetValue(portName, out var ep))
        {
            var ip = NetworkWatchdog.ExtractIpFromText(ep.IpAddress);
            if (ip != null) return ip;
        }

        var tcpPorts = GetTcpIpPortMap();
        if (tcpPorts.TryGetValue(portName, out var tcp))
        {
            var ip = NetworkWatchdog.ExtractIpFromText(tcp.HostAddress);
            if (ip != null) return ip;
        }

        if (portName.StartsWith("WSD", StringComparison.OrdinalIgnoreCase))
        {
            return TryResolveWsdIp(portName);
        }

        return null;
    }

    private static PrinterPortKind ClassifyPort(
        string portName,
        Dictionary<string, TcpPortRecord> tcpPorts,
        Dictionary<string, EpsonPortRecord> epsonPorts)
    {
        if (string.IsNullOrWhiteSpace(portName))
            return PrinterPortKind.Unknown;

        if (portName.StartsWith("PORTPROMPT", StringComparison.OrdinalIgnoreCase)
            || portName.StartsWith("nul", StringComparison.OrdinalIgnoreCase)
            || portName.StartsWith("SHRFAX", StringComparison.OrdinalIgnoreCase)
            || portName.StartsWith("FILE:", StringComparison.OrdinalIgnoreCase)
            || portName.StartsWith("XPSPort", StringComparison.OrdinalIgnoreCase)
            || portName.Contains("PDF", StringComparison.OrdinalIgnoreCase))
        {
            return PrinterPortKind.Virtual;
        }

        if (portName.StartsWith("USB", StringComparison.OrdinalIgnoreCase)
            || portName.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)
            || portName.StartsWith("COM", StringComparison.OrdinalIgnoreCase))
        {
            return PrinterPortKind.UsbOrLocal;
        }

        if (portName.StartsWith("WSD", StringComparison.OrdinalIgnoreCase))
            return PrinterPortKind.Wsd;

        if (tcpPorts.ContainsKey(portName))
            return PrinterPortKind.StandardTcpIp;

        if (epsonPorts.ContainsKey(portName)
            || BrotherMacPortRegex().IsMatch(portName)
            || portName.StartsWith("CNBJNP", StringComparison.OrdinalIgnoreCase)
            || portName.StartsWith("NPI", StringComparison.OrdinalIgnoreCase)
            || portName.StartsWith("EP", StringComparison.OrdinalIgnoreCase)
            || portName.Contains(':'))
        {
            return PrinterPortKind.VendorNetwork;
        }

        return NetworkWatchdog.ExtractIpFromText(portName) != null
            ? PrinterPortKind.StandardTcpIp
            : PrinterPortKind.Unknown;
    }

    public List<PrintJobInfo> GetPrintJobs(string printerName)
    {
        var jobs = new List<PrintJobInfo>();
        if (string.IsNullOrWhiteSpace(printerName)) return jobs;

        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Name, JobId, Document, Owner, JobStatus, Status, PagesPrinted, TotalPages, Size, TimeSubmitted FROM Win32_PrintJob");

            foreach (ManagementObject obj in searcher.Get())
            {
                var fullName = obj["Name"]?.ToString() ?? string.Empty;
                var commaIdx = fullName.LastIndexOf(',');
                var jobPrinter = commaIdx > 0 ? fullName[..commaIdx].Trim() : fullName;

                if (!string.Equals(jobPrinter, printerName, StringComparison.OrdinalIgnoreCase))
                    continue;

                DateTime? submitted = null;
                var rawTime = obj["TimeSubmitted"]?.ToString();
                if (!string.IsNullOrWhiteSpace(rawTime))
                {
                    try { submitted = ManagementDateTimeConverter.ToDateTime(rawTime); }
                    catch { /* ignore */ }
                }

                var jobStatus = obj["JobStatus"]?.ToString();
                if (string.IsNullOrWhiteSpace(jobStatus))
                    jobStatus = obj["Status"]?.ToString() ?? "Queued";

                jobs.Add(new PrintJobInfo
                {
                    JobId = Convert.ToUInt32(obj["JobId"] ?? 0),
                    PrinterName = jobPrinter,
                    Document = obj["Document"]?.ToString() ?? "(Tanpa Nama)",
                    Owner = obj["Owner"]?.ToString() ?? string.Empty,
                    Status = jobStatus,
                    PagesPrinted = Convert.ToUInt32(obj["PagesPrinted"] ?? 0),
                    TotalPages = Convert.ToUInt32(obj["TotalPages"] ?? 0),
                    SizeBytes = Convert.ToUInt32(obj["Size"] ?? 0),
                    TimeSubmitted = submitted
                });
            }
        }
        catch
        {
            // Ignore transient WMI errors while spooler restarts
        }

        return jobs.OrderBy(j => j.JobId).ToList();
    }

    public (bool success, string message) ClearWorkOffline(string printerName)
    {
        try
        {
            var escaped = EscapeWql(printerName);
            using var searcher = new ManagementObjectSearcher(
                $"SELECT * FROM Win32_Printer WHERE Name = '{escaped}'");

            foreach (ManagementObject obj in searcher.Get())
            {
                bool changed = false;
                if (Convert.ToBoolean(obj["WorkOffline"] ?? false))
                {
                    obj["WorkOffline"] = false;
                    obj.Put();
                    changed = true;
                }

                var status = Convert.ToInt32(obj["PrinterStatus"] ?? 0);
                var state = Convert.ToUInt32(obj["PrinterState"] ?? 0);
                if (status == 1 || (state & 0x01) != 0) // Paused
                {
                    obj.InvokeMethod("Resume", null);
                    changed = true;
                }

                return (true, changed
                    ? L10n.T("WorkOffline dinonaktifkan / printer di-resume.", "WorkOffline cleared / printer resumed.")
                    : L10n.T("Status printer Windows sudah Online & Ready.", "Windows printer status is already Online & Ready."));
            }

            return (false, L10n.T("Printer tidak ditemukan di WMI.", "Printer not found in WMI."));
        }
        catch (Exception ex)
        {
            return (false, L10n.T(
                $"Gagal mengubah status printer ({ex.Message}). Aktifkan Izin Admin Permanen jika akses ditolak.",
                $"Failed to modify printer state ({ex.Message}). Enable Permanent Admin if access is denied."));
        }
    }

    public bool CancelJob(string printerName, uint jobId)
    {
        try
        {
            var escaped = EscapeWql($"{printerName}, {jobId}");
            using var searcher = new ManagementObjectSearcher(
                $"SELECT * FROM Win32_PrintJob WHERE Name = '{escaped}'");

            foreach (ManagementObject obj in searcher.Get())
            {
                obj.Delete();
                return true;
            }
        }
        catch
        {
            // Ignore
        }

        return false;
    }

    public int CancelAllJobs(string printerName)
    {
        int cancelled = 0;
        try
        {
            var escaped = EscapeWql(printerName);
            using var searcher = new ManagementObjectSearcher(
                $"SELECT * FROM Win32_Printer WHERE Name = '{escaped}'");

            foreach (ManagementObject obj in searcher.Get())
            {
                var result = Convert.ToUInt32(obj.InvokeMethod("CancelAllJobs", null) ?? 1);
                if (result == 0) return -1;
            }
        }
        catch
        {
            // Fallback: delete individual jobs
        }

        foreach (var job in GetPrintJobs(printerName))
        {
            if (CancelJob(printerName, job.JobId))
                cancelled++;
        }

        return cancelled;
    }

    public bool SendTestPage(string printerName)
    {
        try
        {
            var escaped = EscapeWql(printerName);
            using var searcher = new ManagementObjectSearcher(
                $"SELECT * FROM Win32_Printer WHERE Name = '{escaped}'");

            foreach (ManagementObject obj in searcher.Get())
            {
                var result = Convert.ToUInt32(obj.InvokeMethod("PrintTestPage", null) ?? 1);
                return result == 0;
            }
        }
        catch
        {
            // Ignore
        }

        return false;
    }

    public async Task<(bool success, string message)> RestartSpoolerAsync()
    {
        try
        {
            using var sc = new ServiceController("Spooler");
            if (sc.Status is ServiceControllerStatus.Running or ServiceControllerStatus.StartPending)
            {
                sc.Stop();
                await Task.Run(() => sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(12)));
            }

            sc.Start();
            await Task.Run(() => sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(12)));
            return (true, L10n.T("Print Spooler berhasil di-restart.", "Print Spooler restarted successfully."));
        }
        catch
        {
            return await AdminPrivilegeService.RunPowerShellAsync(
                "Restart-Service -Name Spooler -Force",
                L10n.T("Print Spooler berhasil di-restart (Admin).", "Print Spooler restarted successfully (Admin)."),
                L10n.T("Gagal restart Print Spooler (akses ditolak / dibatalkan).", "Failed to restart Print Spooler (access denied / cancelled)."));
        }
    }

    /// <summary>
    /// Stops Print Spooler, removes stuck/corrupt .SPL & .SHD spool files, and restarts Print Spooler.
    /// Useful when print jobs are frozen in 'Deleting' or 'Spooling' state.
    /// </summary>
    public async Task<(bool success, string message)> ForceClearSpoolerAsync()
    {
        const string script = @"
$ErrorActionPreference = 'Stop'
Stop-Service -Name Spooler -Force
Start-Sleep -Milliseconds 600
$spoolDir = Join-Path $env:WINDIR 'System32\spool\PRINTERS'
if (Test-Path $spoolDir) {
    Get-ChildItem -Path $spoolDir -File -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue
}
Start-Service -Name Spooler
";

        return await AdminPrivilegeService.RunPowerShellAsync(
            script,
            L10n.T(
                "Spooler berhasil dibersihkan paksa (semua file antrean korup dihapus) dan dijalankan ulang.",
                "Spooler force-cleared (corrupt spool files deleted) and restarted."),
            L10n.T(
                "Gagal membersihkan paksa Spooler (butuh izin Administrator).",
                "Failed to force-clear Spooler (Administrator permission required)."));
    }

    public async Task<(bool success, string message)> OptimizePortToTcpIpAsync(
        string printerName,
        string ipAddress,
        int portNumber = 9100)
    {
        var safePrinter = printerName.Replace("'", "''");
        var safeIp = ipAddress.Replace("'", "''");
        var portName = $"IP_{safeIp}";
        bool useLpr = portNumber == 515;

        var addPortCommand = useLpr
            ? "Add-PrinterPort -Name $portName -LprHostAddress $ip -LprQueueName 'PASSTHRU'"
            : $"Add-PrinterPort -Name $portName -PrinterHostAddress $ip -PortNumber {portNumber}";

        var script = $@"
$ErrorActionPreference = 'Stop'
$portName = '{portName}'
$ip = '{safeIp}'
$printerName = '{safePrinter}'

if (-not (Get-PrinterPort -Name $portName -ErrorAction SilentlyContinue)) {{
    {addPortCommand}
}}

# Disable SNMP Status Enabled so printer sleep mode never causes false Offline
$wmiPort = Get-CimInstance -ClassName Win32_TCPIPPrinterPort -Filter ""Name='$portName'"" -ErrorAction SilentlyContinue
if ($wmiPort) {{
    Set-CimInstance -InputObject $wmiPort -Property @{{ SNMPEnabled = $false }} | Out-Null
}}

Set-Printer -Name $printerName -PortName $portName

$wmiPrinter = Get-CimInstance -ClassName Win32_Printer -Filter ""Name='$($printerName.Replace(""'"", ""''""))'"" -ErrorAction SilentlyContinue
if ($wmiPrinter) {{
    if ($wmiPrinter.WorkOffline) {{
        Set-CimInstance -InputObject $wmiPrinter -Property @{{ WorkOffline = $false }} | Out-Null
    }}
    try {{ Invoke-CimMethod -InputObject $wmiPrinter -MethodName Resume | Out-Null }} catch {{}}
}}
";

        return await AdminPrivilegeService.RunPowerShellAsync(
            script,
            L10n.T(
                $"Printer '{printerName}' dipindah ke Standard TCP/IP Port ({portName}, Port {portNumber}) dan SNMP Status dimatikan.",
                $"Printer '{printerName}' switched to Standard TCP/IP Port ({portName}, Port {portNumber}) and SNMP Status disabled."),
            L10n.T(
                "Gagal mengoptimalkan port printer (butuh izin Administrator).",
                "Failed to optimize printer port (Administrator permission required)."));
    }

    private sealed record TcpPortRecord(string HostAddress, bool SnmpEnabled, int PortNumber);
    private sealed record EpsonPortRecord(string IpAddress, string MacAddress, string PrinterAddress, int PortNumber);

    private static Dictionary<string, TcpPortRecord> GetTcpIpPortMap()
    {
        var map = new Dictionary<string, TcpPortRecord>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Name, HostAddress, SNMPEnabled, PortNumber FROM Win32_TCPIPPrinterPort");

            foreach (ManagementObject obj in searcher.Get())
            {
                var name = obj["Name"]?.ToString();
                var host = obj["HostAddress"]?.ToString();
                var snmp = Convert.ToBoolean(obj["SNMPEnabled"] ?? false);
                var portNum = Convert.ToInt32(obj["PortNumber"] ?? 9100);
                if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(host))
                {
                    map[name] = new TcpPortRecord(host, snmp, portNum);
                }
            }
        }
        catch
        {
            // Ignore
        }
        return map;
    }

    private static Dictionary<string, EpsonPortRecord> GetEpsonNetPortMap()
    {
        var map = new Dictionary<string, EpsonPortRecord>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\Print\Monitors\EpsonNet Print Port\Ports");
            if (key == null) return map;

            foreach (var subName in key.GetSubKeyNames())
            {
                using var portKey = key.OpenSubKey(subName);
                if (portKey == null) continue;

                var ip = portKey.GetValue("IpAddress")?.ToString() ?? string.Empty;
                var mac = portKey.GetValue("MacAddress")?.ToString() ?? string.Empty;
                var addr = portKey.GetValue("PrinterAddress")?.ToString() ?? string.Empty;
                var portNum = 0;
                try { portNum = Convert.ToInt32(portKey.GetValue("PortNumber") ?? 515); } catch { }

                map[subName] = new EpsonPortRecord(ip, mac, addr, portNum);
            }
        }
        catch
        {
            // Ignore registry permission errors
        }
        return map;
    }

    private static Dictionary<string, int> GetJobCountMap()
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name FROM Win32_PrintJob");
            foreach (ManagementObject obj in searcher.Get())
            {
                var fullName = obj["Name"]?.ToString() ?? string.Empty;
                var commaIdx = fullName.LastIndexOf(',');
                var printer = commaIdx > 0 ? fullName[..commaIdx].Trim() : fullName;
                if (!string.IsNullOrWhiteSpace(printer))
                {
                    counts[printer] = counts.TryGetValue(printer, out var c) ? c + 1 : 1;
                }
            }
        }
        catch
        {
            // Ignore
        }
        return counts;
    }

    private static string? TryResolveWsdIp(string portName)
    {
        if (!portName.StartsWith("WSD", StringComparison.OrdinalIgnoreCase))
            return null;

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\Print\Monitors\WSD Port\Ports");
            if (key != null)
            {
                using var portKey = key.OpenSubKey(portName);
                if (portKey != null)
                {
                    foreach (var valName in portKey.GetValueNames())
                    {
                        var val = portKey.GetValue(valName)?.ToString();
                        var ip = NetworkWatchdog.ExtractIpFromText(val);
                        if (ip != null) return ip;
                    }
                }
            }
        }
        catch
        {
            // Ignore registry permission errors
        }

        return null;
    }

    private static string FormatPrinterStatus(bool workOffline, int printerStatus, uint printerState, int errorState)
    {
        if (workOffline || (printerState & 0x80) != 0)
            return L10n.T("Offline (WorkOffline aktif)", "Offline (WorkOffline enabled)");

        if ((printerState & 0x01) != 0)
            return L10n.T("Paused (Dijeda)", "Paused");

        if (errorState is > 2)
        {
            return errorState switch
            {
                3 => "Error: Low Paper",
                4 => L10n.T("Error: Kertas Habis (No Paper)", "Error: No Paper"),
                5 => "Error: Low Toner/Ink",
                6 => "Error: No Toner/Ink",
                7 => L10n.T("Error: Tutup Terbuka (Door Open)", "Error: Door Open"),
                8 => L10n.T("Error: Kertas Macet (Paper Jam)", "Error: Paper Jam"),
                9 => "Error: Offline",
                10 => "Error: Service Requested",
                11 => "Error: Output Bin Full",
                _ => $"Error ({errorState})"
            };
        }

        return printerStatus switch
        {
            1 => "Paused / Other",
            2 => "Unknown",
            3 => L10n.T("Ready (Siap)", "Ready"),
            4 => L10n.T("Printing (Sedang Mencetak)", "Printing"),
            5 => "Warmup",
            6 => "Stopped Printing",
            7 => "Offline",
            _ => $"Status {printerStatus}"
        };
    }

    private static string EscapeWql(string value) =>
        value.Replace("\\", "\\\\").Replace("'", "\\'");
}
