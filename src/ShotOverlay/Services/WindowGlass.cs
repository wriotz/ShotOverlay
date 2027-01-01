using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace ShotOverlay.Services;

/// <summary>Живое размытие фона окна: Acrylic с собственным оттенком, а на новых Windows 11 — системный backdrop.</summary>
public static class WindowGlass
{
    private const int WCA_ACCENT_POLICY = 19;
    private const int ACCENT_ENABLE_ACRYLICBLURBEHIND = 4;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    private const int DWMSBT_TRANSIENTWINDOW = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct ACCENT_POLICY
    {
        public int AccentState;
        public int AccentFlags;
        public uint GradientColor;
        public int AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWCOMPOSITIONATTRIBDATA
    {
        public int Attribute;
        public IntPtr Data;
        public int SizeOfData;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS { public int Left, Right, Top, Bottom; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowCompositionAttribute(IntPtr hwnd, ref WINDOWCOMPOSITIONATTRIBDATA data);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    /// <summary>
    /// Включает размытие того, что находится за окном. tintAlpha задаёт плотность тёмного тона:
    /// меньшее значение — более прозрачное стекло.
    /// </summary>
    /// <returns>true, если удалось включить хотя бы один механизм размытия.</returns>
    public static bool Enable(Window window, byte tintAlpha, byte red, byte green, byte blue)
    {
        IntPtr hwnd = WindowPlacement.HandleOf(window);
        if (hwnd == IntPtr.Zero) return false;

        HwndSource? source = HwndSource.FromHwnd(hwnd);
        if (source?.CompositionTarget != null)
        {
            // Без прозрачного фона WPF задник окна останется чёрным.
            source.CompositionTarget.BackgroundColor = Colors.Transparent;
        }

        if (TryAccentAcrylic(hwnd, tintAlpha, red, green, blue)) return true;

        // Запасной путь: системный Acrylic-backdrop Windows 11 22H2+.
        try
        {
            int backdrop = DWMSBT_TRANSIENTWINDOW;
            int hr = DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
            var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            DwmExtendFrameIntoClientArea(hwnd, ref margins);
            return hr == 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryAccentAcrylic(IntPtr hwnd, byte alpha, byte red, byte green, byte blue)
    {
        IntPtr ptr = IntPtr.Zero;
        try
        {
            uint gradient = ((uint)alpha << 24) | ((uint)blue << 16) | ((uint)green << 8) | red;
            var accent = new ACCENT_POLICY
            {
                AccentState = ACCENT_ENABLE_ACRYLICBLURBEHIND,
                AccentFlags = 2,
                GradientColor = gradient,
            };
            int size = Marshal.SizeOf<ACCENT_POLICY>();
            ptr = Marshal.AllocHGlobal(size);
            Marshal.StructureToPtr(accent, ptr, false);
            var data = new WINDOWCOMPOSITIONATTRIBDATA { Attribute = WCA_ACCENT_POLICY, Data = ptr, SizeOfData = size };
            return SetWindowCompositionAttribute(hwnd, ref data);
        }
        catch
        {
            return false;
        }
        finally
        {
            if (ptr != IntPtr.Zero) Marshal.FreeHGlobal(ptr);
        }
    }
}
