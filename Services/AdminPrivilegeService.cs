using System.Diagnostics;
using System.Security.Principal;
using System.Text;

namespace WifiPrinterGuard.Services;

public static class AdminPrivilegeService
{
    public const string LauncherTaskName = "WifiPrinterGuard_AdminLauncher";
    public const string AutoStartTaskName = "WifiPrinterGuard_AutoStart";

    public static bool IsRunningAsAdmin()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static bool IsPermanentAdminTaskInstalled()
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = $"/Query /TN \"{LauncherTaskName}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var proc = Process.Start(psi);
            if (proc == null) return false;
            proc.WaitForExit(3000);
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsAutoStartTaskInstalled()
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = $"/Query /TN \"{AutoStartTaskName}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var proc = Process.Start(psi);
            if (proc == null) return false;
            proc.WaitForExit(3000);
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    public static async Task<(bool success, string message)> RunPowerShellAsync(
        string script,
        string successMsg,
        string failMsg,
        bool requireAdmin = true)
    {
        try
        {
            var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            bool alreadyAdmin = IsRunningAsAdmin();

            if (!requireAdmin || alreadyAdmin)
            {
                // Execute directly without UAC prompt and capture real output/errors
                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                using var proc = Process.Start(psi);
                if (proc == null) return (false, failMsg);

                var stderrTask = proc.StandardError.ReadToEndAsync();
                var stdoutTask = proc.StandardOutput.ReadToEndAsync();
                await proc.WaitForExitAsync();

                var stderr = (await stderrTask).Trim();
                _ = await stdoutTask;

                if (proc.ExitCode == 0)
                    return (true, successMsg);

                var detail = string.IsNullOrWhiteSpace(stderr)
                    ? $"Exit code {proc.ExitCode}"
                    : stderr.Split('\n')[0].Trim();
                return (false, $"{failMsg} ({detail})");
            }
            else
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}",
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                };

                using var proc = Process.Start(psi);
                if (proc == null) return (false, failMsg);

                await proc.WaitForExitAsync();
                return proc.ExitCode == 0
                    ? (true, successMsg)
                    : (false, $"{failMsg} (Exit code {proc.ExitCode})");
            }
        }
        catch (Exception ex)
        {
            return (false, $"{failMsg} ({ex.Message})");
        }
    }

    public static async Task<(bool success, string message)> InstallPermanentAdminAsync(
        bool enableAutoStart,
        bool createShortcuts = true)
    {
        var exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath))
        {
            return (false, L10n.T("Lokasi file aplikasi tidak ditemukan.", "Application executable path not found."));
        }

        var safeExe = exePath.Replace("'", "''");
        var safeWorkDir = (Path.GetDirectoryName(exePath) ?? "").Replace("'", "''");
        var currentUser = WindowsIdentity.GetCurrent().Name.Replace("'", "''");
        var desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory).Replace("'", "''");
        var startMenuDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
            "Programs").Replace("'", "''");

        var autoStartBlock = enableAutoStart
            ? $@"
$autoAction = New-ScheduledTaskAction -Execute $exePath -Argument '--minimized' -WorkingDirectory $workDir
$autoTrigger = New-ScheduledTaskTrigger -AtLogOn -User $currentUser
$autoTrigger.Delay = 'PT5S'
Register-ScheduledTask -TaskName '{AutoStartTaskName}' -Action $autoAction -Trigger $autoTrigger -Principal $principal -Settings $settings -Force | Out-Null
"
            : $@"
Unregister-ScheduledTask -TaskName '{AutoStartTaskName}' -Confirm:$false -ErrorAction SilentlyContinue
";

        var shortcutBlock = createShortcuts
            ? $@"
if (Test-Path ""{desktopDir}\WiFi Printer Guard.lnk"") {{ Remove-Item ""{desktopDir}\WiFi Printer Guard.lnk"" -Force -ErrorAction SilentlyContinue }}
$wsh = New-Object -ComObject WScript.Shell
foreach ($lnkPath in @(""{desktopDir}\WiFi Printer Guard (Admin).lnk"", ""{startMenuDir}\WiFi Printer Guard.lnk"")) {{
    try {{
        $lnk = $wsh.CreateShortcut($lnkPath)
        $lnk.TargetPath = ""$env:WINDIR\System32\schtasks.exe""
        $lnk.Arguments = '/run /tn ""{LauncherTaskName}""'
        $lnk.WorkingDirectory = $workDir
        $lnk.IconLocation = ""$exePath,0""
        $lnk.WindowStyle = 7
        $lnk.Description = 'WiFi Printer & Scanner Guard (Permanent Admin - No UAC)'
        $lnk.Save()
    }} catch {{}}
}}
"
            : string.Empty;

        var script = $@"
$ErrorActionPreference = 'Stop'
$exePath = '{safeExe}'
$workDir = '{safeWorkDir}'
$currentUser = '{currentUser}'

$principal = New-ScheduledTaskPrincipal -UserId $currentUser -LogonType Interactive -RunLevel Highest
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Seconds 0) -MultipleInstances Parallel -StartWhenAvailable

$launchAction = New-ScheduledTaskAction -Execute $exePath -WorkingDirectory $workDir
Register-ScheduledTask -TaskName '{LauncherTaskName}' -Action $launchAction -Principal $principal -Settings $settings -Force | Out-Null

{autoStartBlock}

# Remove legacy non-admin HKCU Run entry to avoid duplicate instances
Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'WifiPrinterGuard' -ErrorAction SilentlyContinue

{shortcutBlock}
";

        return await RunPowerShellAsync(
            script,
            L10n.T(
                "Izin Administrator permanen berhasil dipasang! Mulai sekarang startup & shortcut 'WiFi Printer Guard (Admin)' di Desktop berjalan sebagai Admin TANPA popup UAC.",
                "Permanent Administrator permission installed! Startup & the Desktop 'WiFi Printer Guard (Admin)' shortcut now run elevated WITHOUT UAC prompts."),
            L10n.T(
                "Gagal memasang izin Administrator permanen (dibatalkan atau akses ditolak).",
                "Failed to install permanent Administrator permission (cancelled or access denied)."),
            requireAdmin: true);
    }

    public static async Task<(bool success, string message)> UninstallPermanentAdminAsync()
    {
        var desktopLink = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            "WiFi Printer Guard (Admin).lnk").Replace("'", "''");

        var script = $@"
Unregister-ScheduledTask -TaskName '{LauncherTaskName}' -Confirm:$false -ErrorAction SilentlyContinue
Unregister-ScheduledTask -TaskName '{AutoStartTaskName}' -Confirm:$false -ErrorAction SilentlyContinue
if (Test-Path '{desktopLink}') {{ Remove-Item '{desktopLink}' -Force -ErrorAction SilentlyContinue }}
";

        return await RunPowerShellAsync(
            script,
            L10n.T("Task izin Administrator permanen telah dihapus.", "Permanent Administrator scheduled tasks removed."),
            L10n.T("Gagal menghapus task Administrator permanen.", "Failed to remove permanent Administrator tasks."),
            requireAdmin: true);
    }

    public static bool LaunchViaAdminTask(bool delayedForRestart = false)
    {
        try
        {
            var psi = delayedForRestart
                ? new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/c ping -n 2 127.0.0.1 >nul && schtasks.exe /run /tn \"{LauncherTaskName}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                }
                : new ProcessStartInfo
                {
                    FileName = "schtasks.exe",
                    Arguments = $"/run /tn \"{LauncherTaskName}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };

            using var proc = Process.Start(psi);
            if (proc == null) return false;
            if (!delayedForRestart)
            {
                proc.WaitForExit(3000);
                return proc.ExitCode == 0;
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static async Task<(bool success, string message)> OptimizeWifiPowerSavingAsync()
    {
        // Universal Windows Wireless Adapter Power Saving Mode -> Maximum Performance (0)
        // Subgroup GUID: 19cbb8fa-5279-450e-9fac-8a3d5fedd0c1 (Wireless Adapter Settings)
        // Setting GUID:  12bbebe6-58d6-4636-95bb-3217ef867c1a (Power Saving Mode)
        const string script = @"
$ErrorActionPreference = 'Stop'
powercfg /setacvalueindex SCHEME_CURRENT 19cbb8fa-5279-450e-9fac-8a3d5fedd0c1 12bbebe6-58d6-4636-95bb-3217ef867c1a 0
powercfg /setdcvalueindex SCHEME_CURRENT 19cbb8fa-5279-450e-9fac-8a3d5fedd0c1 12bbebe6-58d6-4636-95bb-3217ef867c1a 0
powercfg /setactive SCHEME_CURRENT

# Also try disabling adapter-level Power Saving property if supported by driver (e.g. MediaTek/Intel/Realtek)
$wifi = Get-NetAdapter -Physical -ErrorAction SilentlyContinue | Where-Object { $_.Status -eq 'Up' -and ($_.Name -like '*Wi-Fi*' -or $_.InterfaceDescription -match 'Wireless|Wi-Fi|802\.11') } | Select-Object -First 1
if ($wifi) {
    $prop = Get-NetAdapterAdvancedProperty -Name $wifi.Name -ErrorAction SilentlyContinue | Where-Object { $_.DisplayName -match 'Power Saving|MIMO Power Save' } | Select-Object -First 1
    if ($prop) {
        $offVal = $prop.ValidDisplayValues | Where-Object { $_ -match 'Disable|Off|No SMPS|Maximum' } | Select-Object -First 1
        if ($offVal) {
            Set-NetAdapterAdvancedProperty -Name $wifi.Name -DisplayName $prop.DisplayName -DisplayValue $offVal -ErrorAction SilentlyContinue
        }
    }
}
";

        return await RunPowerShellAsync(
            script,
            L10n.T(
                "WiFi Power Saving berhasil dimatikan (Maximum Performance) untuk mengurangi micro-disconnect saat print & scan.",
                "WiFi Power Saving disabled (Maximum Performance) to reduce micro-disconnects during print & scan."),
            L10n.T(
                "Gagal mengubah pengaturan WiFi Power Saving (butuh izin Administrator).",
                "Failed to update WiFi Power Saving settings (Administrator permission required)."),
            requireAdmin: true);
    }
}
