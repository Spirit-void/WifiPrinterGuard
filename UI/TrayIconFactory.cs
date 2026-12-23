using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using WifiPrinterGuard.Models;

namespace WifiPrinterGuard.UI;

public static class TrayIconFactory
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public static Icon CreateStatusIcon(PrinterHealthState state)
    {
        var color = state switch
        {
            PrinterHealthState.Ready => Color.FromArgb(34, 197, 94),          // Green
            PrinterHealthState.Printing => Color.FromArgb(59, 130, 246),      // Blue
            PrinterHealthState.Warning => Color.FromArgb(245, 158, 11),       // Amber
            PrinterHealthState.OfflineOrError => Color.FromArgb(239, 68, 68), // Red
            _ => Color.FromArgb(148, 163, 184)                                // Slate
        };

        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        // Printer body
        using var bodyBrush = new SolidBrush(Color.FromArgb(30, 41, 59));
        using var paperBrush = new SolidBrush(Color.White);
        using var borderPen = new Pen(Color.FromArgb(226, 232, 240), 1.5f);

        // Top paper tray
        g.FillRectangle(paperBrush, 9, 3, 14, 7);
        g.DrawRectangle(borderPen, 9, 3, 14, 7);

        // Main printer box
        g.FillRectangle(bodyBrush, 4, 10, 24, 13);
        g.DrawRectangle(borderPen, 4, 10, 24, 13);

        // Output paper
        g.FillRectangle(paperBrush, 9, 20, 14, 8);
        g.DrawRectangle(borderPen, 9, 20, 14, 8);

        // Status LED badge (bottom-right)
        using var badgeBrush = new SolidBrush(color);
        using var badgePen = new Pen(Color.White, 2f);
        g.FillEllipse(badgeBrush, 18, 18, 12, 12);
        g.DrawEllipse(badgePen, 18, 18, 12, 12);

        var hIcon = bmp.GetHicon();
        try
        {
            using var tempIcon = Icon.FromHandle(hIcon);
            return (Icon)tempIcon.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }
}
