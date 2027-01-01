using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;

namespace ShotOverlay.Services;

public sealed record DisplayMonitor(IntPtr Handle, Rectangle Bounds, Rectangle WorkArea, bool IsPrimary);

/// <summary>Физические координаты мониторов и их рабочие области (без привязки к DPI конкретного окна).</summary>
public static class DisplayMonitors
{
    public static IReadOnlyList<DisplayMonitor> All()
    {
        var result = new List<DisplayMonitor>();
        try
        {
            NativeMethods.MonitorEnumProc callback = (IntPtr hMonitor, IntPtr hdc, ref NativeMethods.RECT rect, IntPtr data) =>
            {
                var info = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
                if (NativeMethods.GetMonitorInfo(hMonitor, ref info))
                {
                    Rectangle bounds = Rectangle.FromLTRB(info.rcMonitor.Left, info.rcMonitor.Top, info.rcMonitor.Right, info.rcMonitor.Bottom);
                    Rectangle work = Rectangle.FromLTRB(info.rcWork.Left, info.rcWork.Top, info.rcWork.Right, info.rcWork.Bottom);
                    result.Add(new DisplayMonitor(hMonitor, bounds, work, (info.dwFlags & 1) != 0));
                }
                return true;
            };
            NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
        }
        catch
        {
            // Ниже — запасной вариант через WinForms.
        }

        if (result.Count == 0)
        {
            foreach (System.Windows.Forms.Screen screen in System.Windows.Forms.Screen.AllScreens)
                result.Add(new DisplayMonitor(IntPtr.Zero, screen.Bounds, screen.WorkingArea, screen.Primary));
        }
        return result;
    }

    public static DisplayMonitor Primary()
    {
        var all = All();
        return all.FirstOrDefault(m => m.IsPrimary) ?? all.FirstOrDefault()
            ?? new DisplayMonitor(IntPtr.Zero, new Rectangle(0, 0, 1920, 1080), new Rectangle(0, 0, 1920, 1040), true);
    }

    public static DisplayMonitor ForPoint(Point physicalPoint)
    {
        var all = All();
        return all.FirstOrDefault(m => m.Bounds.Contains(physicalPoint))
            ?? all.FirstOrDefault(m => m.IsPrimary) ?? all.FirstOrDefault()
            ?? new DisplayMonitor(IntPtr.Zero, new Rectangle(0, 0, 1920, 1080), new Rectangle(0, 0, 1920, 1040), true);
    }

    public static DisplayMonitor ForCursor()
    {
        if (NativeMethods.GetCursorPos(out NativeMethods.POINT p))
            return ForPoint(new Point(p.X, p.Y));
        return Primary();
    }

    public static Rectangle VirtualBounds(IEnumerable<DisplayMonitor> monitors)
    {
        var list = monitors.ToList();
        if (list.Count == 0) return new Rectangle(0, 0, 1920, 1080);
        int left = list.Min(m => m.Bounds.Left);
        int top = list.Min(m => m.Bounds.Top);
        int right = list.Max(m => m.Bounds.Right);
        int bottom = list.Max(m => m.Bounds.Bottom);
        return Rectangle.FromLTRB(left, top, right, bottom);
    }

    public static (double X, double Y) GetDpi(IntPtr monitorHandle)
    {
        if (monitorHandle != IntPtr.Zero)
        {
            try
            {
                if (NativeMethods.GetDpiForMonitor(monitorHandle, 0, out uint dx, out uint dy) == 0 && dx > 0 && dy > 0)
                    return (dx, dy);
            }
            catch
            {
                // shcore.dll отсутствует только в очень старых Windows.
            }
        }
        return (96, 96);
    }

    public static RectangleF ToDips(DisplayMonitor monitor)
    {
        var (dx, dy) = GetDpi(monitor.Handle);
        return new RectangleF(
            (float)(monitor.WorkArea.Left * 96.0 / dx),
            (float)(monitor.WorkArea.Top * 96.0 / dy),
            (float)(monitor.WorkArea.Width * 96.0 / dx),
            (float)(monitor.WorkArea.Height * 96.0 / dy));
    }

    public static bool IsVisibleOnAnyMonitor(Rectangle rect)
        => All().Any(m => m.Bounds.IntersectsWith(rect));
}
