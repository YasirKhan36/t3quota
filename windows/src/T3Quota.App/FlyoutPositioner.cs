using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace T3Quota.App;

internal static class FlyoutPositioner
{
    private const double ScreenMarginDips = 12.0;
    private const double TaskbarGapDips = 8.0;

    public static void PositionNearAnchor(Window window, NativeMethods.POINT? anchorPoint)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        var targetPoint = anchorPoint ?? GetPrimaryBottomRightAnchor();
        var hMonitor = NativeMethods.MonitorFromPoint(targetPoint, NativeMethods.MONITOR_DEFAULTTONEAREST);
        if (hMonitor == IntPtr.Zero) return;

        var monitorInfo = new NativeMethods.MONITORINFO
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.MONITORINFO>()
        };
        if (!NativeMethods.GetMonitorInfo(hMonitor, ref monitorInfo))
            return;

        uint dpiX = 96;
        uint dpiY = 96;
        try
        {
            if (NativeMethods.GetDpiForMonitor(hMonitor, NativeMethods.MDT_EFFECTIVE_DPI, out var x, out var y) == 0)
            {
                dpiX = x;
                dpiY = y;
            }
        }
        catch
        {
            // Fallback to 96 DPI.
        }

        var scaleX = dpiX / 96.0;
        var scaleY = dpiY / 96.0;

        var widthDips = window.ActualWidth > 0 ? window.ActualWidth : window.Width;
        var heightDips = window.ActualHeight > 0 ? window.ActualHeight : 360.0;

        var widthPx = (int)Math.Round(widthDips * scaleX);
        var heightPx = (int)Math.Round(heightDips * scaleY);
        var marginX = (int)Math.Round(ScreenMarginDips * scaleX);
        var marginY = (int)Math.Round(ScreenMarginDips * scaleY);
        var gapX = (int)Math.Round(TaskbarGapDips * scaleX);
        var gapY = (int)Math.Round(TaskbarGapDips * scaleY);

        var work = monitorInfo.rcWork;
        var mon = monitorInfo.rcMonitor;

        int xPx;
        int yPx;

        if (work.Bottom < mon.Bottom)
        {
            // Taskbar at bottom (standard Windows 11)
            xPx = anchorPoint.HasValue
                ? anchorPoint.Value.X - widthPx / 2
                : work.Right - widthPx - marginX;
            yPx = work.Bottom - heightPx - gapY;
        }
        else if (work.Top > mon.Top)
        {
            // Taskbar at top
            xPx = anchorPoint.HasValue
                ? anchorPoint.Value.X - widthPx / 2
                : work.Right - widthPx - marginX;
            yPx = work.Top + gapY;
        }
        else if (work.Left > mon.Left)
        {
            // Taskbar on left
            xPx = work.Left + gapX;
            yPx = anchorPoint.HasValue
                ? anchorPoint.Value.Y - heightPx / 2
                : work.Bottom - heightPx - marginY;
        }
        else if (work.Right < mon.Right)
        {
            // Taskbar on right
            xPx = work.Right - widthPx - gapX;
            yPx = anchorPoint.HasValue
                ? anchorPoint.Value.Y - heightPx / 2
                : work.Bottom - heightPx - marginY;
        }
        else
        {
            // Auto-hide taskbar or fullscreen: anchor inside bottom-right of working area
            xPx = anchorPoint.HasValue
                ? anchorPoint.Value.X - widthPx / 2
                : work.Right - widthPx - marginX;
            yPx = work.Bottom - heightPx - marginY;
        }

        var minX = work.Left + marginX;
        var maxX = Math.Max(minX, work.Right - widthPx - marginX);
        var minY = work.Top + marginY;
        var maxY = Math.Max(minY, work.Bottom - heightPx - marginY);

        xPx = Math.Clamp(xPx, minX, maxX);
        yPx = Math.Clamp(yPx, minY, maxY);

        NativeMethods.SetWindowPos(
            hwnd,
            NativeMethods.HWND_TOPMOST,
            xPx,
            yPx,
            0,
            0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
    }

    public static NativeMethods.POINT GetCursorAnchor()
    {
        var pos = Forms.Control.MousePosition;
        return new NativeMethods.POINT { X = pos.X, Y = pos.Y };
    }

    private static NativeMethods.POINT GetPrimaryBottomRightAnchor()
    {
        var area = Forms.Screen.PrimaryScreen?.WorkingArea ?? new System.Drawing.Rectangle(0, 0, 1920, 1040);
        return new NativeMethods.POINT { X = area.Right - 16, Y = area.Bottom - 16 };
    }
}
