using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Text;
using System.Xml.Linq;
using WifiPrinterGuard.Models;

namespace WifiPrinterGuard.Services;

public class ScannerService
{
    private const string WiaFormatBmp = "{B96B3CAB-0728-11D3-9D7B-0000F81EF32E}";
    private const string WiaFormatJpeg = "{B96B3CAE-0728-11D3-9D7B-0000F81EF32E}";

    private static readonly HttpClient EsclHttp = CreateEsclHttpClient();

    private static HttpClient CreateEsclHttpClient()
    {
        // Embedded printer web servers (Epson/HP/Canon/Brother) typically send "Connection: close"
        // and prefer plain HTTP/1.1 without TLS session resumption or pooled keep-alive reuse.
        var handler = new SocketsHttpHandler
        {
            SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (_, _, _, _) => true,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                AllowTlsResume = false
            },
            PooledConnectionLifetime = TimeSpan.Zero,
            ConnectTimeout = TimeSpan.FromSeconds(5)
        };
        return new HttpClient(handler)
        {
            Timeout = TimeSpan.FromMinutes(3),
            DefaultRequestVersion = HttpVersion.Version11,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact
        };
    }

    public async Task<List<ScannerDeviceInfo>> DiscoverScannersAsync(
        IEnumerable<string?> candidateHostsOrIps,
        NetworkWatchdog watchdog,
        CancellationToken ct = default)
    {
        var list = new List<ScannerDeviceInfo>();
        var uniqueIps = new List<string>();
        var seenIps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddCandidateIp(string? ip)
        {
            var extracted = NetworkWatchdog.ExtractIpFromText(ip);
            if (!string.IsNullOrWhiteSpace(extracted) && seenIps.Add(extracted))
            {
                uniqueIps.Add(extracted);
            }
        }

        // 1. Resolve provided printer hosts/IPs + run mDNS AirScan/Mopria discovery in parallel
        var mdnsTask = watchdog.DiscoverMdnsScannerIpsAsync(1200, ct);
        var wiaTask = RunOnStaThreadAsync(DiscoverWiaScanners);

        foreach (var host in candidateHostsOrIps)
        {
            if (string.IsNullOrWhiteSpace(host)) continue;
            var resolved = await watchdog.ResolveToIpAsync(host.Trim());
            AddCandidateIp(resolved ?? host.Trim());
        }

        var mdnsIps = await mdnsTask;
        foreach (var ip in mdnsIps)
        {
            AddCandidateIp(ip);
        }

        // 2. Probe eSCL endpoints across all candidate IPs in parallel (preserving candidate priority order)
        if (uniqueIps.Count > 0)
        {
            var probeTasks = uniqueIps.Select(ip => ProbeEsclScannerAsync(ip, ct)).ToList();
            var probed = await Task.WhenAll(probeTasks);
            foreach (var dev in probed)
            {
                if (dev != null)
                {
                    list.Add(dev);
                }
            }
        }

        // 3. Append Windows WIA scanners
        var wiaList = await wiaTask;
        list.AddRange(wiaList);

        return list;
    }

    private static async Task<ScannerDeviceInfo?> ProbeEsclScannerAsync(string ip, CancellationToken ct)
    {
        // Sequential-smart probing:
        // Embedded printer HTTP/TLS servers often drop concurrent multi-port probes from the same host.
        // Try HTTPS 443 first (standard Mopria/Epson/HP/Brother), then HTTP 80, then 8080/8443 only if needed.
        (string baseUrl, int port, double timeoutSec)[] candidates =
        [
            ($"https://{ip}/eSCL", 443, 6.0),
            ($"http://{ip}/eSCL", 80, 4.0),
            ($"http://{ip}:8080/eSCL", 8080, 2.5),
            ($"https://{ip}:8443/eSCL", 8443, 2.5)
        ];

        foreach (var (baseUrl, _, timeoutSec) in candidates)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));
                    using var resp = await EsclHttp.GetAsync($"{baseUrl}/ScannerCapabilities", cts.Token);
                    if (!resp.IsSuccessStatusCode)
                        break; // 404/403/etc. -> move straight to next candidate URL

                    var xml = await resp.Content.ReadAsStringAsync(cts.Token);
                    if (string.IsNullOrWhiteSpace(xml) || !xml.Contains("ScannerCapabilities", StringComparison.OrdinalIgnoreCase))
                        break;

                    var caps = ParseScannerCapabilities(xml);
                    var modelName = !string.IsNullOrWhiteSpace(caps.MakeAndModel)
                        ? $"{caps.MakeAndModel} ({ip})"
                        : $"Scanner ({ip})";

                    return new ScannerDeviceInfo
                    {
                        Id = $"escl:{baseUrl}",
                        Name = modelName,
                        IsEscl = true,
                        EsclBaseUrl = baseUrl,
                        IpAddress = ip,
                        Capabilities = caps
                    };
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return null;
                }
                catch
                {
                    // Retry once on transient WiFi wake-up drop for primary ports (443/80)
                    if (attempt == 0 && timeoutSec >= 4.0)
                    {
                        await Task.Delay(250, ct);
                        continue;
                    }
                    break;
                }
            }
        }

        return null;
    }

    private static ScannerCapabilitiesInfo ParseScannerCapabilities(string xml)
    {
        var caps = new ScannerCapabilitiesInfo();
        try
        {
            var doc = XDocument.Parse(xml);
            var root = doc.Root;
            if (root == null) return caps;

            // Capture exact eSCL scan namespace advertised by this device (usually http://schemas.hp.com/imaging/escl/2011/05/03)
            var scanNs = root.GetNamespaceOfPrefix("scan")?.NamespaceName ?? root.Name.NamespaceName;
            if (!string.IsNullOrWhiteSpace(scanNs))
                caps.ScanNamespace = scanNs;

            var version = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Version")?.Value?.Trim();
            if (!string.IsNullOrWhiteSpace(version))
                caps.Version = version;

            var makeModel = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "MakeAndModel")?.Value?.Trim();
            if (!string.IsNullOrWhiteSpace(makeModel))
                caps.MakeAndModel = makeModel;

            // Parse Platen capabilities
            var platen = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "PlatenInputCaps");
            if (platen != null)
            {
                caps.SupportsPlaten = true;
                caps.PlatenMinWidth = ParseIntChild(platen, "MinWidth", 96);
                caps.PlatenMaxWidth = ParseIntChild(platen, "MaxWidth", 2550);
                caps.PlatenMinHeight = ParseIntChild(platen, "MinHeight", 96);
                caps.PlatenMaxHeight = ParseIntChild(platen, "MaxHeight", 3508);

                var res = ParseResolutions(platen);
                if (res.Count > 0) caps.PlatenResolutions = res;

                var colors = platen.Descendants().Where(e => e.Name.LocalName == "ColorMode")
                    .Select(e => e.Value.Trim()).Where(v => !string.IsNullOrEmpty(v)).Distinct().ToList();
                if (colors.Count > 0) caps.ColorModes = colors;

                var formats = platen.Descendants().Where(e => e.Name.LocalName is "DocumentFormat" or "DocumentFormatExt")
                    .Select(e => e.Value.Trim()).Where(v => !string.IsNullOrEmpty(v)).Distinct().ToList();
                if (formats.Count > 0) caps.DocumentFormats = formats;
            }

            // Parse ADF capabilities
            var adf = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Adf");
            if (adf != null)
            {
                var adfSimplex = adf.Descendants().FirstOrDefault(e => e.Name.LocalName == "AdfSimplexInputCaps") ?? adf;
                caps.SupportsAdf = true;
                caps.AdfMinWidth = ParseIntChild(adfSimplex, "MinWidth", caps.PlatenMinWidth);
                caps.AdfMaxWidth = ParseIntChild(adfSimplex, "MaxWidth", caps.PlatenMaxWidth);
                caps.AdfMinHeight = ParseIntChild(adfSimplex, "MinHeight", caps.PlatenMinHeight);
                caps.AdfMaxHeight = ParseIntChild(adfSimplex, "MaxHeight", caps.PlatenMaxHeight);

                var adfRes = ParseResolutions(adfSimplex);
                if (adfRes.Count > 0) caps.AdfResolutions = adfRes;

                caps.SupportsDuplex =
                    adf.Descendants().Any(e => e.Name.LocalName == "AdfDuplexInputCaps")
                    || adf.Descendants().Any(e => e.Name.LocalName == "AdfOption"
                        && e.Value.Equals("Duplex", StringComparison.OrdinalIgnoreCase));

                caps.SupportsAdfPaperDetect = adf.Descendants().Any(e => e.Name.LocalName == "AdfOption"
                    && e.Value.Equals("DetectPaperLoaded", StringComparison.OrdinalIgnoreCase));

                var xPos = adf.Descendants().FirstOrDefault(e => e.Name.LocalName == "XImagePosition")?.Value?.Trim();
                if (!string.IsNullOrWhiteSpace(xPos)) caps.AdfXJustification = xPos;

                var yPos = adf.Descendants().FirstOrDefault(e => e.Name.LocalName == "YImagePosition")?.Value?.Trim();
                if (!string.IsNullOrWhiteSpace(yPos)) caps.AdfYJustification = yPos;
            }
        }
        catch
        {
            // Keep safe defaults
        }

        return caps;
    }

    private static int ParseIntChild(XElement parent, string localName, int fallback)
    {
        var txt = parent.Descendants().FirstOrDefault(e => e.Name.LocalName == localName)?.Value;
        return int.TryParse(txt, NumberStyles.Integer, CultureInfo.InvariantCulture, out var val) && val > 0
            ? val
            : fallback;
    }

    private static List<int> ParseResolutions(XElement parent)
    {
        var set = new SortedSet<int>();
        foreach (var el in parent.Descendants().Where(e => e.Name.LocalName == "XResolution"))
        {
            if (int.TryParse(el.Value.Trim(), out var dpi) && dpi >= 50 && dpi <= 4800)
            {
                set.Add(dpi);
            }
        }

        // Also handle ResolutionRange if scanner uses continuous ranges instead of discrete values
        if (set.Count == 0)
        {
            var range = parent.Descendants().FirstOrDefault(e => e.Name.LocalName == "XResolutionRange");
            if (range != null)
            {
                int min = ParseIntChild(range, "Min", 100);
                int max = ParseIntChild(range, "Max", 600);
                foreach (var std in new[] { 100, 150, 200, 300, 600, 1200 })
                {
                    if (std >= min && std <= max) set.Add(std);
                }
            }
        }

        return set.ToList();
    }

    private static List<ScannerDeviceInfo> DiscoverWiaScanners()
    {
        var result = new List<ScannerDeviceInfo>();
        object? managerObj = null;
        try
        {
            var dmType = Type.GetTypeFromProgID("WIA.DeviceManager");
            if (dmType == null) return result;

            managerObj = Activator.CreateInstance(dmType);
            if (managerObj == null) return result;
            dynamic manager = managerObj;

            foreach (dynamic info in manager.DeviceInfos)
            {
                try
                {
                    // WiaDeviceType.ScannerDeviceType == 1
                    if ((int)info.Type != 1) continue;

                    string id = (string)info.DeviceID;
                    string name = id;
                    try
                    {
                        name = (string)info.Properties["Name"].Value;
                    }
                    catch
                    {
                        // Keep ID as fallback
                    }

                    result.Add(new ScannerDeviceInfo
                    {
                        Id = id,
                        Name = name,
                        IsEscl = false
                    });
                }
                catch
                {
                    // Skip broken device entry
                }
                finally
                {
                    SafeReleaseCom(info);
                }
            }
        }
        catch
        {
            // WIA unavailable
        }
        finally
        {
            SafeReleaseCom(managerObj);
        }

        return result;
    }

    public async Task<(string state, string adfState)> GetEsclStatusAsync(string baseUrl, CancellationToken ct = default)
    {
        try
        {
            using var statusCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            statusCts.CancelAfter(TimeSpan.FromSeconds(4));
            using var resp = await EsclHttp.GetAsync($"{baseUrl}/ScannerStatus", statusCts.Token);
            if (!resp.IsSuccessStatusCode) return (string.Empty, string.Empty);

            var xml = await resp.Content.ReadAsStringAsync(statusCts.Token);
            var doc = XDocument.Parse(xml);
            var state = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "State")?.Value?.Trim() ?? string.Empty;
            var adfState = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "AdfState")?.Value?.Trim() ?? string.Empty;
            return (state, adfState);
        }
        catch
        {
            return (string.Empty, string.Empty);
        }
    }

    public async Task<(List<byte[]> rawPages, int effectiveDpi, ScanSource usedSource)> AcquireRawPagesAsync(
        ScanOptions options,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        if (options.Device == null)
            throw new InvalidOperationException(L10n.T("Pilih perangkat scanner terlebih dahulu.", "Please select a scanner device first."));

        if (options.Device.IsEscl)
        {
            return await ScanViaEsclAsync(options, progress, ct);
        }

        progress?.Report(L10n.T("Menghubungi scanner via Windows WIA...", "Connecting to scanner via Windows WIA..."));
        var wiaSource = options.Source == ScanSource.Feeder ? ScanSource.Feeder : ScanSource.Flatbed;
        var page = await RunOnStaThreadAsync(() => ScanViaWia(options));
        return ([page], options.ResolutionDpi, wiaSource);
    }

    public async Task<ScanResult> SaveScannedPagesAsync(
        List<byte[]> rawPages,
        ScanOptions options,
        int effectiveDpi,
        ScanSource usedSource,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        if (rawPages.Count == 0)
            throw new InvalidOperationException(L10n.T("Scanner tidak menghasilkan gambar halaman.", "Scanner returned no pages."));

        Directory.CreateDirectory(options.OutputFolder);

        progress?.Report(L10n.T(
            $"Memproses & menyimpan {rawPages.Count} halaman hasil scan...",
            $"Processing & saving {rawPages.Count} scanned page(s)..."));

        bool applyMonochromePostProcess = options.ColorMode == ScanColorMode.BlackAndWhite;
        var timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        var outputFiles = new List<string>();

        switch (options.OutputFormat)
        {
            case ScanOutputFormat.Pdf:
            {
                var jpegPages = rawPages
                    .Select(p => applyMonochromePostProcess ? ConvertToCrispBwJpeg(p) : EnsureJpegBytes(p))
                    .ToList();

                if (options.FileGrouping == ScanFileGrouping.SeparateFilesPerPage && jpegPages.Count > 1)
                {
                    for (int i = 0; i < jpegPages.Count; i++)
                    {
                        var path = Path.Combine(options.OutputFolder, $"Scan_{timestamp}_p{i + 1:D2}.pdf");
                        WriteJpegsAsPdf([jpegPages[i]], path, effectiveDpi);
                        outputFiles.Add(path);
                    }
                }
                else
                {
                    var pdfPath = Path.Combine(options.OutputFolder, $"Scan_{timestamp}.pdf");
                    WriteJpegsAsPdf(jpegPages, pdfPath, effectiveDpi);
                    outputFiles.Add(pdfPath);
                }
                break;
            }

            case ScanOutputFormat.Jpg:
            {
                for (int i = 0; i < rawPages.Count; i++)
                {
                    var suffix = rawPages.Count > 1 ? $"_p{i + 1:D2}" : string.Empty;
                    var path = Path.Combine(options.OutputFolder, $"Scan_{timestamp}{suffix}.jpg");
                    var bytes = applyMonochromePostProcess ? ConvertToCrispBwJpeg(rawPages[i]) : EnsureJpegBytes(rawPages[i]);
                    await File.WriteAllBytesAsync(path, bytes, ct);
                    outputFiles.Add(path);
                }
                break;
            }

            case ScanOutputFormat.Png:
            {
                for (int i = 0; i < rawPages.Count; i++)
                {
                    var suffix = rawPages.Count > 1 ? $"_p{i + 1:D2}" : string.Empty;
                    var path = Path.Combine(options.OutputFolder, $"Scan_{timestamp}{suffix}.png");
                    var sourceBytes = applyMonochromePostProcess ? ConvertToCrispBwJpeg(rawPages[i]) : rawPages[i];
                    using var ms = new MemoryStream(sourceBytes);
                    using var img = Image.FromStream(ms);
                    img.Save(path, ImageFormat.Png);
                    outputFiles.Add(path);
                }
                break;
            }
        }

        return new ScanResult
        {
            OutputFiles = outputFiles,
            PageCount = rawPages.Count,
            EffectiveDpi = effectiveDpi,
            UsedSource = usedSource
        };
    }

    public async Task<ScanResult> ScanAsync(
        ScanOptions options,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        var (rawPages, effectiveDpi, usedSource) = await AcquireRawPagesAsync(options, progress, ct);
        return await SaveScannedPagesAsync(rawPages, options, effectiveDpi, usedSource, progress, ct);
    }

    private async Task<(List<byte[]> pages, int effectiveDpi, ScanSource usedSource)> ScanViaEsclAsync(
        ScanOptions options,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        var baseUrl = options.Device!.EsclBaseUrl
            ?? throw new InvalidOperationException("URL eSCL scanner tidak valid.");

        var caps = options.Device.Capabilities ?? new ScannerCapabilitiesInfo();

        // 1. Pre-check scanner status & resolve Auto source (ADF if paper loaded in top tray, else Flatbed glass!)
        progress?.Report(L10n.T("Memeriksa kesiapan scanner & kertas di Tray Atas (ADF)...", "Checking scanner readiness & top ADF tray..."));
        var (state, adfState) = await GetEsclStatusAsync(baseUrl, ct);

        if (state.Equals("Processing", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(L10n.T(
                "Scanner sedang sibuk memproses tugas lain. Tunggu beberapa detik lalu coba lagi.",
                "Scanner is currently busy with another job. Please wait a few seconds and try again."));
        }

        ScanSource resolvedSource = options.Source;
        if (resolvedSource == ScanSource.Auto)
        {
            bool paperInAdf = caps.SupportsAdf
                && !string.IsNullOrWhiteSpace(adfState)
                && adfState.Contains("Loaded", StringComparison.OrdinalIgnoreCase);

            resolvedSource = paperInAdf ? ScanSource.Feeder : ScanSource.Flatbed;
            progress?.Report(paperInAdf
                ? L10n.T("Kertas terdeteksi di Tray Atas (ADF) — akan menarik kertas otomatis...", "Paper detected in top ADF tray — feeding automatically...")
                : L10n.T("Tray Atas (ADF) kosong — memindai dari Kaca (Flatbed)...", "Top ADF tray is empty — scanning from Flatbed glass..."));
        }

        if (resolvedSource == ScanSource.Feeder)
        {
            if (!caps.SupportsAdf)
            {
                throw new InvalidOperationException(L10n.T(
                    "Scanner ini tidak memiliki Tray Atas (ADF). Gunakan sumber Kaca / Flatbed.",
                    "This scanner does not have an ADF feeder. Please use Flatbed."));
            }
            if (adfState.Contains("Empty", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(L10n.T(
                    "Tray Atas (ADF) kosong! Masukkan kertas ke tray atas atau pilih 'Otomatis' / 'Kaca (Flatbed)'.",
                    "Top ADF tray is empty! Load paper into the ADF or choose 'Auto' / 'Flatbed'."));
            }
            if (adfState.Contains("Jam", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(L10n.T(
                    "Kertas macet (Paper Jam) terdeteksi pada Tray Atas (ADF).",
                    "Paper jam detected in scanner ADF."));
            }
            if (adfState.Contains("Open", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(L10n.T(
                    "Tutup Tray Atas (ADF) terbuka. Tutup kembali sebelum scan.",
                    "Scanner ADF cover is open. Please close it before scanning."));
            }
        }

        // 2. Match resolution to scanner's actual supported discrete resolutions for resolved source
        int effectiveDpi = caps.PickNearestResolution(resolvedSource, options.ResolutionDpi);
        if (effectiveDpi != options.ResolutionDpi)
        {
            progress?.Report(L10n.T(
                $"Resolusi disesuaikan dari {options.ResolutionDpi} DPI ke {effectiveDpi} DPI (sesuai dukungan scanner)...",
                $"Resolution adjusted from {options.ResolutionDpi} DPI to {effectiveDpi} DPI (scanner capability)..."));
        }

        // 3. Pick compatible ColorMode for image/jpeg
        var desiredColor = options.ColorMode switch
        {
            ScanColorMode.Grayscale => "Grayscale8",
            ScanColorMode.BlackAndWhite => caps.ColorModes.Contains("Grayscale8") ? "Grayscale8" : "RGB24",
            _ => "RGB24"
        };
        if (!caps.ColorModes.Contains(desiredColor) && caps.ColorModes.Count > 0)
        {
            desiredColor = caps.ColorModes.Contains("RGB24") ? "RGB24" : caps.ColorModes[0];
        }

        var inputSource = resolvedSource == ScanSource.Feeder ? "Feeder" : "Platen";
        bool useDuplex = resolvedSource == ScanSource.Feeder && options.Duplex && caps.SupportsDuplex;

        var (xOff, yOff, regionW, regionH) = ComputeScanRegion300Dpi(options.PaperSize, resolvedSource, caps);

        // 4. Create eSCL ScanJob with scanner's exact xmlns:scan (fallback to minimal XML if rejected)
        progress?.Report(resolvedSource == ScanSource.Feeder
            ? L10n.T("Mengirim perintah scan Tray Atas (ADF) ke printer...", "Sending ADF scan job to printer...")
            : L10n.T("Mengirim perintah scan Kaca (Flatbed) ke printer...", "Sending Flatbed scan job to printer..."));

        var fullXml = BuildEsclScanSettingsXml(
            caps.ScanNamespace,
            caps.Version,
            inputSource,
            desiredColor,
            effectiveDpi,
            xOff,
            yOff,
            regionW,
            regionH,
            useDuplex,
            includeOptionalTags: true);

        HttpResponseMessage? createResp = null;
        try
        {
            using var content1 = new StringContent(fullXml, Encoding.UTF8, "text/xml");
            createResp = await EsclHttp.PostAsync($"{baseUrl}/ScanJobs", content1, ct);

            // Some scanner models reject optional tags; retry once with minimal XML
            if (createResp.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict)
            {
                createResp.Dispose();
                var minimalXml = BuildEsclScanSettingsXml(
                    caps.ScanNamespace,
                    "2.0",
                    inputSource,
                    desiredColor,
                    effectiveDpi,
                    xOff,
                    yOff,
                    regionW,
                    regionH,
                    useDuplex,
                    includeOptionalTags: false);
                using var content2 = new StringContent(minimalXml, Encoding.UTF8, "text/xml");
                createResp = await EsclHttp.PostAsync($"{baseUrl}/ScanJobs", content2, ct);
            }

            if (createResp.StatusCode != HttpStatusCode.Created && !createResp.IsSuccessStatusCode)
            {
                var err = await createResp.Content.ReadAsStringAsync(ct);
                throw new InvalidOperationException(L10n.T(
                    $"Scanner menolak permintaan scan (HTTP {(int)createResp.StatusCode}). {(string.IsNullOrWhiteSpace(err) ? "Periksa kertas / pengaturan scan." : err.Trim())}",
                    $"Scanner rejected scan request (HTTP {(int)createResp.StatusCode}). {(string.IsNullOrWhiteSpace(err) ? "Check paper / scan settings." : err.Trim())}"));
            }

            var jobLocation = createResp.Headers.Location?.ToString();
            if (string.IsNullOrWhiteSpace(jobLocation))
                throw new InvalidOperationException(L10n.T("Scanner tidak mengembalikan URL job scan.", "Scanner did not return a scan job URL."));

            if (!jobLocation.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                var uri = new Uri(baseUrl);
                if (!jobLocation.StartsWith('/')) jobLocation = "/" + jobLocation;
                jobLocation = $"{uri.Scheme}://{uri.Authority}{jobLocation}";
            }

            // 5. Fetch page(s) with guaranteed DELETE cleanup on error/cancel
            var pages = new List<byte[]>();
            bool completedNaturally = false;

            try
            {
                var nextDocUrl = $"{jobLocation.TrimEnd('/')}/NextDocument";
                bool isFeeder = resolvedSource == ScanSource.Feeder;
                int maxPages = isFeeder ? 200 : 1;

                for (int pageNum = 1; pageNum <= maxPages; pageNum++)
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Report(isFeeder
                        ? L10n.T($"Menarik & memindai halaman {pageNum} lewat Tray Atas (ADF)...", $"Feeding & scanning page {pageNum} via ADF...")
                        : L10n.T($"Sedang memindai Kaca (Flatbed, {effectiveDpi} DPI)...", $"Scanning Flatbed ({effectiveDpi} DPI)..."));

                    byte[]? pageBytes = await FetchNextEsclDocumentAsync(nextDocUrl, pageNum, isFeeder, ct);
                    if (pageBytes == null)
                    {
                        completedNaturally = pages.Count > 0;
                        break;
                    }

                    pages.Add(pageBytes);

                    if (!isFeeder)
                    {
                        completedNaturally = true;
                        break;
                    }
                }

                return (pages, effectiveDpi, resolvedSource);
            }
            finally
            {
                // Clean up incomplete/cancelled scan jobs so the scanner never hangs in 503 Busy
                if (!completedNaturally)
                {
                    await TryDeleteEsclJobAsync(jobLocation);
                }
            }
        }
        finally
        {
            createResp?.Dispose();
        }
    }

    private static async Task<byte[]?> FetchNextEsclDocumentAsync(
        string nextDocUrl,
        int pageNum,
        bool isFeeder,
        CancellationToken ct)
    {
        int notFoundRetries = 0;
        var deadline = DateTime.UtcNow.AddSeconds(120);

        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();

            using var docResp = await EsclHttp.GetAsync(nextDocUrl, HttpCompletionOption.ResponseContentRead, ct);
            if (docResp.StatusCode == HttpStatusCode.NoContent)
            {
                return null;
            }

            if (docResp.IsSuccessStatusCode)
            {
                var data = await docResp.Content.ReadAsByteArrayAsync(ct);
                if (data.Length > 0)
                    return data;
            }

            if (docResp.StatusCode == HttpStatusCode.ServiceUnavailable)
            {
                await Task.Delay(1000, ct);
                continue;
            }

            if (docResp.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            {
                // For ADF page 2+, 404/410 indicates all sheets in the feeder have been scanned
                if (isFeeder && pageNum > 1)
                    return null;

                // On page 1, some slow scanners briefly return 404 before feeding starts
                if (notFoundRetries++ < 3)
                {
                    await Task.Delay(1000, ct);
                    continue;
                }

                return null;
            }

            throw new InvalidOperationException(L10n.T(
                $"Gagal mengunduh halaman {pageNum} hasil scan (HTTP {(int)docResp.StatusCode}).",
                $"Failed to download scanned page {pageNum} (HTTP {(int)docResp.StatusCode})."));
        }

        throw new TimeoutException(L10n.T(
            "Timeout menunggu hasil scan dari printer (melebihi 120 detik).",
            "Timed out waiting for scan data from printer (exceeded 120 seconds)."));
    }

    private static async Task TryDeleteEsclJobAsync(string jobLocation)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            using var resp = await EsclHttp.DeleteAsync(jobLocation, cts.Token);
        }
        catch
        {
            // Best-effort cleanup
        }
    }

    private static (int xOffset, int yOffset, int width, int height) ComputeScanRegion300Dpi(
        ScanPaperSize paperSize,
        ScanSource source,
        ScannerCapabilitiesInfo caps)
    {
        var (minW, maxW, minH, maxH) = caps.GetBounds(source);

        var (w, h) = paperSize switch
        {
            ScanPaperSize.A4 => (2480, 3508),       // 210 x 297 mm
            ScanPaperSize.F4Folio => (2539, 3898),  // 215 x 330 mm
            ScanPaperSize.A3 => (3508, 4961),       // 297 x 420 mm
            ScanPaperSize.Letter => (2550, 3300),   // 8.5 x 11 in
            ScanPaperSize.Legal => (2550, 4200),    // 8.5 x 14 in
            _ => (maxW, maxH)
        };

        int finalW = Math.Clamp(w, minW, maxW);
        int finalH = Math.Clamp(h, minH, maxH);
        int xOffset = 0;
        int yOffset = 0;

        // Respect ADF paper guide justification! E.g. A3 multifunction printers often have Center-justified ADF guides,
        // so A4 sheets sit at XOffset = (MaxWidth - Width) / 2 instead of 0!
        if (source == ScanSource.Feeder && finalW < maxW)
        {
            if (caps.AdfXJustification.Equals("Center", StringComparison.OrdinalIgnoreCase))
            {
                xOffset = Math.Max(0, (maxW - finalW) / 2);
            }
            else if (caps.AdfXJustification.Equals("Right", StringComparison.OrdinalIgnoreCase))
            {
                xOffset = Math.Max(0, maxW - finalW);
            }
        }

        return (xOffset, yOffset, finalW, finalH);
    }

    private static string BuildEsclScanSettingsXml(
        string scanNamespace,
        string version,
        string inputSource,
        string colorMode,
        int dpi,
        int xOffset300,
        int yOffset300,
        int width300,
        int height300,
        bool duplex,
        bool includeOptionalTags)
    {
        var sb = new StringBuilder();
        sb.AppendLine(@"<?xml version=""1.0"" encoding=""UTF-8""?>");
        sb.AppendLine($@"<scan:ScanSettings xmlns:scan=""{scanNamespace}"" xmlns:pwg=""http://www.pwg.org/schemas/2010/12/sm"">");
        sb.AppendLine($"  <pwg:Version>{version}</pwg:Version>");
        if (includeOptionalTags)
        {
            sb.AppendLine("  <scan:Intent>Document</scan:Intent>");
            sb.AppendLine("  <pwg:ScanRegions>");
            sb.AppendLine("    <pwg:ScanRegion>");
            sb.AppendLine("      <pwg:ContentRegionUnits>escl:ThreeHundredthsOfInches</pwg:ContentRegionUnits>");
            sb.AppendLine($"      <pwg:Height>{height300}</pwg:Height>");
            sb.AppendLine($"      <pwg:Width>{width300}</pwg:Width>");
            sb.AppendLine($"      <pwg:XOffset>{xOffset300}</pwg:XOffset>");
            sb.AppendLine($"      <pwg:YOffset>{yOffset300}</pwg:YOffset>");
            sb.AppendLine("    </pwg:ScanRegion>");
            sb.AppendLine("  </pwg:ScanRegions>");
        }
        sb.AppendLine($"  <pwg:InputSource>{inputSource}</pwg:InputSource>");
        if (inputSource == "Feeder")
        {
            sb.AppendLine($"  <scan:Duplex>{(duplex ? "true" : "false")}</scan:Duplex>");
        }
        sb.AppendLine($"  <scan:ColorMode>{colorMode}</scan:ColorMode>");
        sb.AppendLine("  <pwg:DocumentFormat>image/jpeg</pwg:DocumentFormat>");
        sb.AppendLine($"  <scan:XResolution>{dpi}</scan:XResolution>");
        sb.AppendLine($"  <scan:YResolution>{dpi}</scan:YResolution>");
        sb.AppendLine("</scan:ScanSettings>");
        return sb.ToString();
    }

    private static byte[] ScanViaWia(ScanOptions options)
    {
        object? managerObj = null;
        object? targetInfoObj = null;
        object? deviceObj = null;
        object? itemObj = null;
        object? imageFileObj = null;

        try
        {
            var dmType = Type.GetTypeFromProgID("WIA.DeviceManager")
                ?? throw new InvalidOperationException("Windows Image Acquisition (WIA) tidak tersedia.");

            managerObj = Activator.CreateInstance(dmType)
                ?? throw new InvalidOperationException("Gagal membuat instance WIA.DeviceManager.");
            dynamic manager = managerObj;

            foreach (dynamic info in manager.DeviceInfos)
            {
                if (string.Equals((string)info.DeviceID, options.Device!.Id, StringComparison.OrdinalIgnoreCase))
                {
                    targetInfoObj = info;
                    break;
                }
                SafeReleaseCom(info);
            }

            if (targetInfoObj == null)
                throw new InvalidOperationException(L10n.T(
                    "Scanner WIA tidak ditemukan. Coba klik Refresh Scanner.",
                    "WIA scanner not found. Please click Refresh Scanner."));

            dynamic targetInfo = targetInfoObj;
            deviceObj = targetInfo.Connect();
            dynamic device = deviceObj;

            // Configure feeder/flatbed on device (3088 = Document Handling Select: 1=Feeder, 2=Flatbed)
            TrySetWiaProperty(device.Properties, "3088", options.Source == ScanSource.Feeder ? 1 : 2);

            // Pick matching WIA 2.0 child item if scanner separates Flatbed & Feeder items
            int itemCount = (int)device.Items.Count;
            itemObj = device.Items[1];
            if (itemCount > 1)
            {
                string wantKeyword = options.Source == ScanSource.Feeder ? "feed" : "flat";
                for (int idx = 1; idx <= itemCount; idx++)
                {
                    dynamic candidate = device.Items[idx];
                    try
                    {
                        string itemName = (string)candidate.Properties["Item Name"].Value;
                        if (itemName.Contains(wantKeyword, StringComparison.OrdinalIgnoreCase))
                        {
                            SafeReleaseCom(itemObj);
                            itemObj = candidate;
                            break;
                        }
                    }
                    catch
                    {
                        // Keep default item
                    }
                    if (!ReferenceEquals(candidate, itemObj))
                        SafeReleaseCom(candidate);
                }
            }

            dynamic item = itemObj;

            // 6146 = Current Intent (1=Color, 2=Grayscale, 4=Text/B&W)
            int intent = options.ColorMode switch
            {
                ScanColorMode.Grayscale => 2,
                ScanColorMode.BlackAndWhite => 4,
                _ => 1
            };
            TrySetWiaProperty(item.Properties, "6146", intent);

            // 6147 = Horizontal Resolution, 6148 = Vertical Resolution
            TrySetWiaProperty(item.Properties, "6147", options.ResolutionDpi);
            TrySetWiaProperty(item.Properties, "6148", options.ResolutionDpi);

            // Prefer JPEG, fall back to BMP if WIA driver rejects JPEG transfer
            try
            {
                imageFileObj = item.Transfer(WiaFormatJpeg);
            }
            catch
            {
                imageFileObj = item.Transfer(WiaFormatBmp);
            }

            dynamic imageFile = imageFileObj;
            var tempFile = Path.Combine(Path.GetTempPath(), $"wpg_scan_{Guid.NewGuid():N}.tmp");
            try
            {
                imageFile.SaveFile(tempFile);
                return File.ReadAllBytes(tempFile);
            }
            finally
            {
                if (File.Exists(tempFile))
                {
                    try { File.Delete(tempFile); } catch { /* ignore */ }
                }
            }
        }
        finally
        {
            SafeReleaseCom(imageFileObj);
            SafeReleaseCom(itemObj);
            SafeReleaseCom(deviceObj);
            SafeReleaseCom(targetInfoObj);
            SafeReleaseCom(managerObj);
        }
    }

    private static void SafeReleaseCom(object? obj)
    {
        if (obj != null && Marshal.IsComObject(obj))
        {
            try { Marshal.ReleaseComObject(obj); } catch { /* ignore */ }
        }
    }

    private static void TrySetWiaProperty(dynamic properties, string propId, object value)
    {
        try
        {
            foreach (dynamic prop in properties)
            {
                try
                {
                    if (prop.PropertyID.ToString() == propId)
                    {
                        prop.Value = value;
                        return;
                    }
                }
                finally
                {
                    SafeReleaseCom(prop);
                }
            }
        }
        catch
        {
            // Some scanner drivers lock certain properties; ignore gracefully
        }
    }

    private static Task<T> RunOnStaThreadAsync<T>(Func<T> func)
    {
        var tcs = new TaskCompletionSource<T>();
        var thread = new Thread(() =>
        {
            try
            {
                tcs.SetResult(func());
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        return tcs.Task;
    }

    private static byte[] EnsureJpegBytes(byte[] rawBytes)
    {
        // JPEG magic bytes: FF D8 FF
        if (rawBytes.Length >= 3 && rawBytes[0] == 0xFF && rawBytes[1] == 0xD8 && rawBytes[2] == 0xFF)
            return rawBytes;

        using var inMs = new MemoryStream(rawBytes);
        using var img = Image.FromStream(inMs);
        using var outMs = new MemoryStream();
        img.Save(outMs, ImageFormat.Jpeg);
        return outMs.ToArray();
    }

    /// <summary>
    /// Converts a scanned image into a clean high-contrast monochrome (Black & White) JPEG
    /// compatible with all PDF viewers and image tools.
    /// </summary>
    private static byte[] ConvertToCrispBwJpeg(byte[] rawBytes)
    {
        using var inMs = new MemoryStream(rawBytes);
        using var src = new Bitmap(inMs);
        using var dst = new Bitmap(src.Width, src.Height, PixelFormat.Format24bppRgb);

        var rect = new Rectangle(0, 0, src.Width, src.Height);
        using (var g = Graphics.FromImage(dst))
        {
            g.DrawImage(src, rect);
        }

        var data = dst.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format24bppRgb);
        try
        {
            int stride = data.Stride;
            int totalBytes = Math.Abs(stride) * dst.Height;
            var buffer = new byte[totalBytes];
            Marshal.Copy(data.Scan0, buffer, 0, totalBytes);

            const int threshold = 180;
            for (int y = 0; y < dst.Height; y++)
            {
                int rowStart = y * stride;
                for (int x = 0; x < dst.Width; x++)
                {
                    int idx = rowStart + x * 3;
                    int luma = (buffer[idx + 2] * 77 + buffer[idx + 1] * 150 + buffer[idx] * 29) >> 8;
                    byte v = luma >= threshold ? (byte)255 : (byte)0;
                    buffer[idx] = v;
                    buffer[idx + 1] = v;
                    buffer[idx + 2] = v;
                }
            }

            Marshal.Copy(buffer, 0, data.Scan0, totalBytes);
        }
        finally
        {
            dst.UnlockBits(data);
        }

        using var outMs = new MemoryStream();
        var jpgCodec = ImageCodecInfo.GetImageEncoders().FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);
        if (jpgCodec != null)
        {
            using var encParams = new EncoderParameters(1);
            encParams.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 88L);
            dst.Save(outMs, jpgCodec, encParams);
        }
        else
        {
            dst.Save(outMs, ImageFormat.Jpeg);
        }
        return outMs.ToArray();
    }

    private static (int width, int height, int components) InspectJpegHeader(byte[] jpegBytes)
    {
        // Parse JPEG SOF0/SOF1/SOF2 marker to detect exact color component count (1=Grayscale, 3=RGB, 4=CMYK)
        int i = 2;
        while (i + 9 < jpegBytes.Length)
        {
            if (jpegBytes[i] != 0xFF)
            {
                i++;
                continue;
            }

            while (i < jpegBytes.Length && jpegBytes[i] == 0xFF) i++;
            if (i >= jpegBytes.Length) break;

            byte marker = jpegBytes[i++];
            if (marker is 0xD8 or 0xD9 or 0x01 || (marker >= 0xD0 && marker <= 0xD7))
                continue;

            if (i + 2 > jpegBytes.Length) break;
            int segLen = (jpegBytes[i] << 8) | jpegBytes[i + 1];
            if (segLen < 2 || i + segLen > jpegBytes.Length) break;

            if (marker is 0xC0 or 0xC1 or 0xC2 or 0xC3) // SOF markers
            {
                int height = (jpegBytes[i + 3] << 8) | jpegBytes[i + 4];
                int width = (jpegBytes[i + 5] << 8) | jpegBytes[i + 6];
                int components = jpegBytes[i + 7];
                return (width, height, components);
            }

            i += segLen;
        }

        using var ms = new MemoryStream(jpegBytes);
        using var img = Image.FromStream(ms);
        return (img.Width, img.Height, 3);
    }

    /// <summary>
    /// Writes 1 or more JPEG pages into a valid multi-page PDF 1.4 file with accurate
    /// ColorSpace (/DeviceGray vs /DeviceRGB vs /DeviceCMYK) so grayscale scans never corrupt!
    /// </summary>
    private static void WriteJpegsAsPdf(List<byte[]> jpegPages, string outputPath, int dpi)
    {
        double effectiveDpi = dpi > 0 ? dpi : 300;

        using var fs = new FileStream(outputPath, FileMode.Create, FileAccess.Write);
        var offsets = new Dictionary<int, long>();

        void WriteAscii(string text)
        {
            var bytes = Encoding.ASCII.GetBytes(text);
            fs.Write(bytes, 0, bytes.Length);
        }

        WriteAscii("%PDF-1.4\n");
        fs.Write([0x25, 0xE2, 0xE3, 0xCF, 0xD3, 0x0A]);

        // Object numbering:
        // 1 = Catalog
        // 2 = Pages
        // For page i (0..N-1):
        //   pageObjId    = 3 + i * 3
        //   imageObjId   = 4 + i * 3
        //   contentObjId = 5 + i * 3
        int pageCount = jpegPages.Count;
        var kidsRefs = new List<string>(pageCount);
        for (int i = 0; i < pageCount; i++)
        {
            kidsRefs.Add($"{3 + i * 3} 0 R");
        }

        // 1: Catalog
        offsets[1] = fs.Position;
        WriteAscii("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");

        // 2: Pages
        offsets[2] = fs.Position;
        WriteAscii($"2 0 obj\n<< /Type /Pages /Kids [{string.Join(" ", kidsRefs)}] /Count {pageCount} >>\nendobj\n");

        for (int i = 0; i < pageCount; i++)
        {
            var jpegBytes = jpegPages[i];
            var (pixelWidth, pixelHeight, components) = InspectJpegHeader(jpegBytes);

            double ptWidth = pixelWidth * 72.0 / effectiveDpi;
            double ptHeight = pixelHeight * 72.0 / effectiveDpi;
            var wStr = ptWidth.ToString("0.##", CultureInfo.InvariantCulture);
            var hStr = ptHeight.ToString("0.##", CultureInfo.InvariantCulture);

            var colorSpace = components switch
            {
                1 => "/DeviceGray",
                4 => "/DeviceCMYK",
                _ => "/DeviceRGB"
            };

            int pageObjId = 3 + i * 3;
            int imageObjId = 4 + i * 3;
            int contentObjId = 5 + i * 3;

            // Page object
            offsets[pageObjId] = fs.Position;
            WriteAscii($"{pageObjId} 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {wStr} {hStr}] /Resources << /XObject << /Im0 {imageObjId} 0 R >> >> /Contents {contentObjId} 0 R >>\nendobj\n");

            // Image XObject (raw JPEG via DCTDecode with true ColorSpace)
            offsets[imageObjId] = fs.Position;
            WriteAscii($"{imageObjId} 0 obj\n<< /Type /XObject /Subtype /Image /Width {pixelWidth} /Height {pixelHeight} /ColorSpace {colorSpace} /BitsPerComponent 8 /Filter /DCTDecode /Length {jpegBytes.Length} >>\nstream\n");
            fs.Write(jpegBytes, 0, jpegBytes.Length);
            WriteAscii("\nendstream\nendobj\n");

            // Content stream
            var contentStream = $"q\n{wStr} 0 0 {hStr} 0 0 cm\n/Im0 Do\nQ\n";
            offsets[contentObjId] = fs.Position;
            WriteAscii($"{contentObjId} 0 obj\n<< /Length {contentStream.Length} >>\nstream\n{contentStream}endstream\nendobj\n");
        }

        int totalObjects = 2 + pageCount * 3;
        var xrefPos = fs.Position;
        WriteAscii($"xref\n0 {totalObjects + 1}\n");
        WriteAscii("0000000000 65535 f \n");
        for (int objId = 1; objId <= totalObjects; objId++)
        {
            WriteAscii($"{offsets[objId]:D10} 00000 n \n");
        }

        WriteAscii($"trailer\n<< /Size {totalObjects + 1} /Root 1 0 R >>\nstartxref\n{xrefPos}\n%%EOF\n");
    }
}
