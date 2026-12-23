using System.Runtime.InteropServices;
using WifiPrinterGuard.Services;
using WifiPrinterGuard.UI;

namespace WifiPrinterGuard;

internal static class Program
{
    public const string ShowWindowEventName = "WifiPrinterGuard_ShowWindow_Event";
    public const string ShowWindowMessageName = "WifiPrinterGuard_ShowWindow_Msg";

    private static readonly IntPtr HwndBroadcast = new(0xFFFF);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern uint RegisterWindowMessage(string lpString);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [STAThread]
    private static void Main(string[] args)
    {
        Mutex? mutex = null;
        bool isNewInstance;

        try
        {
            mutex = new Mutex(true, "WifiPrinterGuard_SingleInstance_Mutex", out isNewInstance);
        }
        catch (UnauthorizedAccessException)
        {
            // Already running elevated under Administrator in the same session
            isNewInstance = false;
        }

        if (!isNewInstance)
        {
            SignalExistingInstanceToShow();
            mutex?.Dispose();
            return;
        }

        try
        {
            ApplicationConfiguration.Initialize();
            bool startMinimized = args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
            Application.Run(new TrayApplicationContext(startMinimized));
        }
        finally
        {
            try { mutex?.ReleaseMutex(); } catch { /* ignore */ }
            mutex?.Dispose();
        }
    }

    private static void SignalExistingInstanceToShow()
    {
        bool signaled = false;

        // 1. Try named event (works when both instances share privilege level)
        try
        {
            using var showEvent = EventWaitHandle.OpenExisting(ShowWindowEventName);
            showEvent.Set();
            signaled = true;
        }
        catch
        {
            // May fail with UnauthorizedAccessException if existing instance is elevated Admin
        }

        // 2. Also broadcast custom window message (allowed through UIPI by MainForm)
        try
        {
            uint msg = RegisterWindowMessage(ShowWindowMessageName);
            if (msg != 0)
            {
                PostMessage(HwndBroadcast, msg, IntPtr.Zero, IntPtr.Zero);
                signaled = true;
            }
        }
        catch
        {
            // Ignore
        }

        if (!signaled)
        {
            MessageBox.Show(
                L10n.T(
                    "WiFi Printer & Scanner Guard sudah berjalan di System Tray (cek ikon panah ^ di pojok kanan bawah).",
                    "WiFi Printer & Scanner Guard is already running in the System Tray (check the ^ arrow in the bottom-right corner)."),
                "WiFi Printer Guard",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
    }
}
