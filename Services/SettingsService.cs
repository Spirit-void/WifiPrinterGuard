using System.Text.Json;
using Microsoft.Win32;
using WifiPrinterGuard.Models;

namespace WifiPrinterGuard.Services;

public class SettingsService
{
    private const string StartupRunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppRunName = "WifiPrinterGuard";
    private const long MaxLogBytes = 1024 * 1024; // 1 MB

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _appDataDir;
    private readonly string _settingsPath;
    private readonly object _logLock = new();

    public string LogFilePath { get; }

    public SettingsService()
    {
        _appDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "WifiPrinterGuard");
        Directory.CreateDirectory(_appDataDir);
        _settingsPath = Path.Combine(_appDataDir, "settings.json");
        LogFilePath = Path.Combine(_appDataDir, "app.log");
    }

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                var json = File.ReadAllText(_settingsPath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded != null)
                {
                    if (string.IsNullOrWhiteSpace(loaded.ScanOutputFolder))
                    {
                        loaded.ScanOutputFolder = new AppSettings().ScanOutputFolder;
                    }

                    // Ensure case-insensitive dictionary after JSON deserialization
                    var profiles = new Dictionary<string, PrinterProfile>(StringComparer.OrdinalIgnoreCase);
                    if (loaded.PrinterProfiles != null)
                    {
                        foreach (var kv in loaded.PrinterProfiles)
                        {
                            if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value != null)
                                profiles[kv.Key] = kv.Value;
                        }
                    }
                    loaded.PrinterProfiles = profiles;

                    // Migrate legacy global ManualPrinterIp into per-printer profile once
                    if (!string.IsNullOrWhiteSpace(loaded.ManualPrinterIp)
                        && !string.IsNullOrWhiteSpace(loaded.SelectedPrinterName))
                    {
                        var prof = loaded.GetOrCreateProfile(loaded.SelectedPrinterName);
                        if (string.IsNullOrWhiteSpace(prof.ManualIp))
                        {
                            prof.ManualIp = loaded.ManualPrinterIp.Trim();
                        }
                        loaded.ManualPrinterIp = string.Empty;
                    }

                    return loaded;
                }
            }
        }
        catch
        {
            // Fallback to defaults if config file is corrupted
        }

        return new AppSettings();
    }

    public void Save(AppSettings settings, bool updateStartupRegistry = true)
    {
        try
        {
            // Keep legacy global field empty so it never overrides unrelated printers
            settings.ManualPrinterIp = string.Empty;
            var json = JsonSerializer.Serialize(settings, JsonOptions);
            File.WriteAllText(_settingsPath, json);

            if (updateStartupRegistry)
            {
                ApplyStartupSetting(settings.StartWithWindows, settings.UseTaskSchedulerAdminStartup);
            }
        }
        catch
        {
            // Ignore transient disk write errors
        }
    }

    public void AppendFileLog(string line)
    {
        try
        {
            lock (_logLock)
            {
                if (File.Exists(LogFilePath))
                {
                    var info = new FileInfo(LogFilePath);
                    if (info.Length > MaxLogBytes)
                    {
                        var backupPath = Path.Combine(_appDataDir, "app.old.log");
                        File.Move(LogFilePath, backupPath, overwrite: true);
                    }
                }

                File.AppendAllText(LogFilePath, line);
            }
        }
        catch
        {
            // Never crash UI on log write error
        }
    }

    private static void ApplyStartupSetting(bool enable, bool useTaskSchedulerAdmin)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(StartupRunKey, writable: true);
            if (key == null) return;

            // If Task Scheduler permanent admin startup is active, keep HKCU Run clean
            // so Windows does not launch a second non-admin copy.
            if (!enable || useTaskSchedulerAdmin || AdminPrivilegeService.IsAutoStartTaskInstalled())
            {
                key.DeleteValue(AppRunName, throwOnMissingValue: false);
                return;
            }

            var exePath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exePath))
            {
                key.SetValue(AppRunName, $"\"{exePath}\" --minimized");
            }
        }
        catch
        {
            // Ignore registry errors if restricted by group policy
        }
    }
}
