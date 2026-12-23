namespace WifiPrinterGuard.Models;

public enum PrinterHealthState
{
    Unknown,
    Ready,
    Printing,
    Warning,
    OfflineOrError
}

public enum PrinterPortKind
{
    Unknown,
    StandardTcpIp,
    Wsd,
    VendorNetwork,
    UsbOrLocal,
    Virtual
}

public class PrinterProfile
{
    public string? ManualIp { get; set; }
    public string? MacAddress { get; set; }
    public string? LastKnownIp { get; set; }
    public string? PreferredWifiSsid { get; set; }
}

public class PrinterInfo
{
    public string Name { get; set; } = string.Empty;
    public string DriverName { get; set; } = string.Empty;
    public string PortName { get; set; } = string.Empty;
    public PrinterPortKind PortKind { get; set; } = PrinterPortKind.Unknown;
    public bool IsWsdPort => PortKind == PrinterPortKind.Wsd;
    public bool IsStandardTcpIpPort => PortKind == PrinterPortKind.StandardTcpIp;
    public bool IsVendorNetworkPort => PortKind == PrinterPortKind.VendorNetwork;
    public bool IsVirtualPrinter => PortKind == PrinterPortKind.Virtual;
    public bool IsNetworkPrinter => PortKind is PrinterPortKind.StandardTcpIp or PrinterPortKind.Wsd or PrinterPortKind.VendorNetwork;

    public string? IpAddress { get; set; }
    public string? RawHostAddress { get; set; }
    public string? MacAddress { get; set; }
    public int PortNumber { get; set; }
    public bool WorkOffline { get; set; }
    public int PrinterStatus { get; set; }
    public uint PrinterState { get; set; }
    public int DetectedErrorState { get; set; }
    public string StatusText { get; set; } = "Unknown";
    public int JobCount { get; set; }
    public bool IsDefault { get; set; }
    public bool SnmpEnabled { get; set; }

    public bool IsPaused => (PrinterState & 0x01) != 0 || PrinterStatus == 1;

    // Network Watchdog fields
    public bool? PingOk { get; set; }
    public long PingMs { get; set; }
    public double PacketLossPercent { get; set; }
    public double AvgPingMs { get; set; }
    public List<int> OpenPorts { get; set; } = [];

    public PrinterHealthState HealthState
    {
        get
        {
            if (WorkOffline || (PrinterState & 0x80) != 0 || DetectedErrorState is 3 or 4 or 5 or 6 or 7 or 8 or 9 or 10 or 11)
                return PrinterHealthState.OfflineOrError;
            if (PrinterStatus == 7) // Offline
                return PrinterHealthState.OfflineOrError;
            if (PingOk == false && !string.IsNullOrWhiteSpace(IpAddress))
                return PrinterHealthState.OfflineOrError;
            if (JobCount > 0 || PrinterStatus == 4) // Printing
                return PrinterHealthState.Printing;
            if (IsPaused || IsWsdPort || SnmpEnabled || PacketLossPercent >= 20)
                return PrinterHealthState.Warning;
            return PrinterHealthState.Ready;
        }
    }
}

public class WifiStatusInfo
{
    public bool IsConnected { get; set; }
    public string Ssid { get; set; } = string.Empty;
    public int SignalPercent { get; set; }
    public string RadioType { get; set; } = string.Empty;
    public int Channel { get; set; }
    public string LinkSpeed { get; set; } = string.Empty;
    public string AdapterName { get; set; } = string.Empty;
    public string LocalIp { get; set; } = string.Empty;
}

public class PrintJobInfo
{
    public uint JobId { get; set; }
    public string PrinterName { get; set; } = string.Empty;
    public string Document { get; set; } = string.Empty;
    public string Owner { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public uint PagesPrinted { get; set; }
    public uint TotalPages { get; set; }
    public uint SizeBytes { get; set; }
    public DateTime? TimeSubmitted { get; set; }

    public string SizeFormatted => SizeBytes switch
    {
        < 1024 => $"{SizeBytes} B",
        < 1024 * 1024 => $"{SizeBytes / 1024.0:F1} KB",
        _ => $"{SizeBytes / (1024.0 * 1024.0):F2} MB"
    };
}

public class ScannerCapabilitiesInfo
{
    public string Version { get; set; } = "2.0";
    public string ScanNamespace { get; set; } = "http://schemas.hp.com/imaging/escl/2011/05/03";
    public string MakeAndModel { get; set; } = string.Empty;
    public bool SupportsPlaten { get; set; } = true;
    public bool SupportsAdf { get; set; }
    public bool SupportsDuplex { get; set; }
    public bool SupportsAdfPaperDetect { get; set; }
    public string AdfXJustification { get; set; } = "Left";
    public string AdfYJustification { get; set; } = "Top";
    public int PlatenMinWidth { get; set; } = 96;
    public int PlatenMaxWidth { get; set; } = 2550;
    public int PlatenMinHeight { get; set; } = 96;
    public int PlatenMaxHeight { get; set; } = 3508;
    public int AdfMinWidth { get; set; } = 96;
    public int AdfMaxWidth { get; set; } = 2550;
    public int AdfMinHeight { get; set; } = 96;
    public int AdfMaxHeight { get; set; } = 3508;
    public List<int> PlatenResolutions { get; set; } = [100, 200, 300, 600];
    public List<int> AdfResolutions { get; set; } = [100, 200, 300, 600];
    public List<string> ColorModes { get; set; } = ["RGB24", "Grayscale8", "BlackAndWhite1"];
    public List<string> DocumentFormats { get; set; } = ["image/jpeg", "application/pdf"];

    public List<int> GetSupportedResolutions(ScanSource source)
    {
        var list = source == ScanSource.Feeder && AdfResolutions.Count > 0
            ? AdfResolutions
            : PlatenResolutions;
        return list.Count > 0 ? list : [150, 200, 300, 600];
    }

    public int PickNearestResolution(ScanSource source, int desiredDpi)
    {
        var supported = GetSupportedResolutions(source);
        return supported.OrderBy(r => Math.Abs(r - desiredDpi)).First();
    }

    public (int minW, int maxW, int minH, int maxH) GetBounds(ScanSource source) =>
        source == ScanSource.Feeder && SupportsAdf
            ? (AdfMinWidth, AdfMaxWidth, AdfMinHeight, AdfMaxHeight)
            : (PlatenMinWidth, PlatenMaxWidth, PlatenMinHeight, PlatenMaxHeight);
}

public class ScannerDeviceInfo
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool IsEscl { get; set; }
    public string? EsclBaseUrl { get; set; }
    public string? IpAddress { get; set; }
    public ScannerCapabilitiesInfo? Capabilities { get; set; }

    public override string ToString() => IsEscl ? $"[WiFi eSCL] {Name}" : $"[Windows WIA] {Name}";
}

public enum ScanColorMode
{
    Color,
    Grayscale,
    BlackAndWhite
}

public enum ScanSource
{
    Auto,
    Flatbed,
    Feeder
}

public enum ScanFileGrouping
{
    SingleFile,
    SeparateFilesPerPage
}

public enum ScanPaperSize
{
    A4,
    F4Folio,
    A3,
    Letter,
    Legal,
    FullArea
}

public enum ScanOutputFormat
{
    Pdf,
    Jpg,
    Png
}

public class ScanOptions
{
    public ScannerDeviceInfo? Device { get; set; }
    public int ResolutionDpi { get; set; } = 300;
    public ScanColorMode ColorMode { get; set; } = ScanColorMode.Color;
    public ScanSource Source { get; set; } = ScanSource.Auto;
    public bool Duplex { get; set; }
    public ScanPaperSize PaperSize { get; set; } = ScanPaperSize.A4;
    public ScanOutputFormat OutputFormat { get; set; } = ScanOutputFormat.Pdf;
    public ScanFileGrouping FileGrouping { get; set; } = ScanFileGrouping.SingleFile;
    public string OutputFolder { get; set; } = string.Empty;
}

public class ScanResult
{
    public List<string> OutputFiles { get; set; } = [];
    public int PageCount { get; set; }
    public int EffectiveDpi { get; set; }
    public ScanSource UsedSource { get; set; } = ScanSource.Flatbed;
    public string PrimaryFile => OutputFiles.FirstOrDefault() ?? string.Empty;
}

public class AppSettings
{
    public string SelectedPrinterName { get; set; } = string.Empty;

    // Legacy global field kept for migration from v1 settings.json
    public string ManualPrinterIp { get; set; } = string.Empty;

    // Per-printer settings so users can freely add/switch multiple printers over time
    public Dictionary<string, PrinterProfile> PrinterProfiles { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public int CheckIntervalSeconds { get; set; } = 5;
    public bool AutoHealEnabled { get; set; } = true;
    public bool AutoTrackIpByMac { get; set; } = true;
    public bool AutoSyncPortIpOnChange { get; set; } = true;
    public bool AutoRestartSpoolerOnStuck { get; set; } = true;
    public int StuckJobTimeoutSeconds { get; set; } = 90;
    public bool StartWithWindows { get; set; } = false;
    public bool UseTaskSchedulerAdminStartup { get; set; } = false;
    public bool ShowTrayNotifications { get; set; } = true;
    public string ScanOutputFolder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        "WifiPrinterGuard Scans");

    public PrinterProfile GetOrCreateProfile(string printerName)
    {
        if (!PrinterProfiles.TryGetValue(printerName, out var profile))
        {
            profile = new PrinterProfile();
            PrinterProfiles[printerName] = profile;
        }
        return profile;
    }

    public PrinterProfile? FindProfile(string? printerName)
    {
        if (string.IsNullOrWhiteSpace(printerName)) return null;
        return PrinterProfiles.TryGetValue(printerName, out var profile) ? profile : null;
    }
}
