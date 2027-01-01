using System;
using System.Windows;
using System.Windows.Interop;

namespace ShotOverlay.Services;

public static class WindowPlacement
{
    public static IntPtr HandleOf(Window window) => new WindowInteropHelper(window).Handle;

    public static NativeMethods.RECT PhysicalRect(Window window)
    {
        IntPtr hwnd = HandleOf(window);
        if (hwnd != IntPtr.Zero && NativeMethods.GetWindowRect(hwnd, out NativeMethods.RECT rect))
            return rect;
        return default;
    }

    /// <summary>Подбирает размер окна (в DIP), чтобы макет поместился в рабочую область выбранного монитора.</summary>
    public static double FitScale(DisplayMonitor monitor, double designWidth, double designHeight, double marginPx = 16)
    {
        var (dx, dy) = DisplayMonitors.GetDpi(monitor.Handle);
        double availableDipW = (monitor.WorkArea.Width - marginPx * 2) * 96.0 / dx;
        double availableDipH = (monitor.WorkArea.Height - marginPx * 2) * 96.0 / dy;
        double scale = Math.Min(1.0, Math.Min(availableDipW / designWidth, availableDipH / designHeight));
        return Math.Max(0.3, scale);
    }

    public static void CenterOnMonitor(Window window, DisplayMonitor monitor, bool topmost)
    {
        IntPtr hwnd = HandleOf(window);
        if (hwnd == IntPtr.Zero || !NativeMethods.GetWindowRect(hwnd, out NativeMethods.RECT rect)) return;
        int width = rect.Width, height = rect.Height;
        if (width <= 0 || height <= 0) return;
        int x = monitor.WorkArea.Left + (monitor.WorkArea.Width - width) / 2;
        int y = monitor.WorkArea.Top + (monitor.WorkArea.Height - height) / 2;
        uint flags = NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSIZE;
        IntPtr after = NativeMethods.HWND_TOPMOST;
        if (!topmost) { after = IntPtr.Zero; flags |= NativeMethods.SWP_NOZORDER; }
        NativeMethods.SetWindowPos(hwnd, after, x, y, 0, 0, flags);
    }

    public static void PlaceAt(Window window, int x, int y, bool topmost)
    {
        IntPtr hwnd = HandleOf(window);
        if (hwnd == IntPtr.Zero) return;
        uint flags = NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE;
        IntPtr after = topmost ? NativeMethods.HWND_TOPMOST : IntPtr.Zero;
        if (!topmost) flags |= NativeMethods.SWP_NOZORDER;
        NativeMethods.SetWindowPos(hwnd, after, x, y, 0, 0, flags);
    }

    public static void BringToFront(Window window)
    {
        IntPtr hwnd = HandleOf(window);
        if (hwnd == IntPtr.Zero) return;
        NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
    }

    public static void ShowNoActivate(Window window)
    {
        IntPtr hwnd = HandleOf(window);
        if (hwnd == IntPtr.Zero) return;
        NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
    }
}
