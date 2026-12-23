using System.Drawing;
using WifiPrinterGuard.Models;
using WifiPrinterGuard.Services;

namespace WifiPrinterGuard.UI;

public class TrayApplicationContext : ApplicationContext
{
    private readonly NotifyIcon _trayIcon;
    private readonly ToolStripMenuItem _statusMenuItem;
    private readonly MainForm _mainForm;
    private readonly EventWaitHandle? _showWindowEvent;
    private readonly CancellationTokenSource _cts = new();
    private readonly Dictionary<PrinterHealthState, Icon> _iconCache = new();
    private PrinterHealthState _lastIconState = (PrinterHealthState)(-1);

    public TrayApplicationContext(bool startMinimized)
    {
        var settingsService = new SettingsService();
        var settings = settingsService.Load();
        var printerService = new PrinterService();
        var watchdog = new NetworkWatchdog();
        var scannerService = new ScannerService();

        var adminTag = AdminPrivilegeService.IsRunningAsAdmin() ? " [Admin]" : string.Empty;
        _statusMenuItem = new ToolStripMenuItem(L10n.T($"Memeriksa printer...{adminTag}", $"Checking printers...{adminTag}"))
        {
            Enabled = false
        };

        var menu = new ContextMenuStrip();
        menu.Items.Add(_statusMenuItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(L10n.T("Buka Dashboard", "Open Dashboard"), null, (_, _) => _mainForm!.ShowTab(0));
        menu.Items.Add(L10n.T("Scan Dokumen (WiFi / WIA)", "Scan Document (WiFi / WIA)"), null, (_, _) => _mainForm!.ShowTab(1));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(L10n.T("Fix Offline / Reconnect", "Fix Offline / Reconnect"), null, async (_, _) => await _mainForm!.FixOfflineNowAsync());
        menu.Items.Add(L10n.T("Cari IP Printer (MAC/LAN)", "Find Printer IP (MAC/LAN)"), null, async (_, _) => await _mainForm!.FindPrinterByMacNowAsync());
        menu.Items.Add(L10n.T("Bersihkan Antrean Print", "Clear Print Queue"), null, async (_, _) => await _mainForm!.ClearAllJobsAsync());
        menu.Items.Add(L10n.T("Restart Print Spooler", "Restart Print Spooler"), null, async (_, _) => await _mainForm!.RestartSpoolerWithUiAsync());
        menu.Items.Add(L10n.T("Bersihkan Paksa Spooler (Stuck)", "Force Clear Spooler (Stuck)"), null, async (_, _) => await _mainForm!.ForceClearSpoolerWithUiAsync());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(L10n.T("Keluar", "Exit"), null, (_, _) => ExitApplication());

        _trayIcon = new NotifyIcon
        {
            Icon = GetCachedIcon(PrinterHealthState.Unknown),
            Text = $"WiFi Printer & Scanner Guard{adminTag}",
            ContextMenuStrip = menu,
            Visible = true
        };

        _mainForm = new MainForm(
            printerService,
            watchdog,
            scannerService,
            settingsService,
            settings,
            UpdateTrayStatus,
            ShowBalloon,
            ExitApplication);

        // Force Win32 handle creation immediately so WndProc and Invoke() work even when started --minimized
        _ = _mainForm.Handle;

        _trayIcon.DoubleClick += (_, _) => _mainForm.ShowTab(0);

        try
        {
            _showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ShowWindowEventName);
            Task.Run(() => ListenForShowWindowSignal(_cts.Token));
        }
        catch
        {
            // Fallback handled via RegisterWindowMessage in MainForm.WndProc
        }

        if (!startMinimized)
        {
            _mainForm.Show();
        }
        else
        {
            // Trigger initial background check immediately when started minimized
            _ = _mainForm.RefreshMonitorAsync();
        }
    }

    private Icon GetCachedIcon(PrinterHealthState state)
    {
        if (!_iconCache.TryGetValue(state, out var icon))
        {
            icon = TrayIconFactory.CreateStatusIcon(state);
            _iconCache[state] = icon;
        }
        return icon;
    }

    private void UpdateTrayStatus(PrinterInfo? printer)
    {
        if (_mainForm.IsDisposed || _mainForm.Disposing) return;
        if (_mainForm.InvokeRequired)
        {
            try { _mainForm.Invoke(() => UpdateTrayStatus(printer)); } catch { /* ignore during exit */ }
            return;
        }

        var state = printer?.HealthState ?? PrinterHealthState.Unknown;
        if (state != _lastIconState)
        {
            _lastIconState = state;
            _trayIcon.Icon = GetCachedIcon(state);
        }

        var adminTag = AdminPrivilegeService.IsRunningAsAdmin() ? " [Admin]" : string.Empty;
        if (printer == null)
        {
            _statusMenuItem.Text = L10n.T($"Tidak ada printer terdeteksi{adminTag}", $"No printer detected{adminTag}");
            _trayIcon.Text = L10n.T("WiFi Printer Guard - Tidak ada printer", "WiFi Printer Guard - No printer");
            return;
        }

        _statusMenuItem.Text = $"{printer.Name} ({printer.StatusText}){adminTag}";
        var queueLabel = L10n.T("Antrean", "Queue");
        var tooltip = $"{printer.Name}: {printer.StatusText} | {queueLabel}: {printer.JobCount}";
        _trayIcon.Text = tooltip.Length > 63 ? tooltip[..63] : tooltip;
    }

    private void ShowBalloon(string title, string text, ToolTipIcon icon)
    {
        _trayIcon.ShowBalloonTip(3500, title, text, icon);
    }

    private void ListenForShowWindowSignal(CancellationToken token)
    {
        if (_showWindowEvent == null) return;
        var handles = new WaitHandle[] { _showWindowEvent, token.WaitHandle };
        while (!token.IsCancellationRequested)
        {
            int signaled = WaitHandle.WaitAny(handles);
            if (signaled == 0 && !_mainForm.IsDisposed && !_mainForm.Disposing)
            {
                try { _mainForm.Invoke(() => _mainForm.ShowTab(0)); } catch { /* ignore */ }
            }
            else
            {
                break;
            }
        }
    }

    public void ExitApplication()
    {
        if (_mainForm.IsDisposed) return;

        _cts.Cancel();
        _showWindowEvent?.Dispose();
        _cts.Dispose();
        _mainForm.AllowExit = true;
        _trayIcon.Visible = false;
        _trayIcon.Dispose();

        foreach (var icon in _iconCache.Values)
        {
            icon.Dispose();
        }
        _iconCache.Clear();

        _mainForm.Close();
        ExitThread();
    }
}
