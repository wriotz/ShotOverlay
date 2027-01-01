using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ShotOverlay.Services;

namespace ShotOverlay.Views;

public enum ToastKind { Success, Info, Warning }

/// <summary>Небольшое click-through уведомление в правом нижнем углу активного монитора.</summary>
public partial class ToastWindow : Window
{
    private readonly DispatcherTimer _timer = new();
    private int _version;

    public ToastWindow()
    {
        InitializeComponent();
        _timer.Tick += Timer_Tick;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        IntPtr hwnd = WindowPlacement.HandleOf(this);
        if (hwnd != IntPtr.Zero)
        {
            NativeMethods.ConfigureOverlayWindow(hwnd, nonActivating: true);
            NativeMethods.AddExtendedStyle(hwnd, 0x20L); // WS_EX_TRANSPARENT: клики проходят сквозь уведомление
            NativeMethods.ExcludeFromCapture(hwnd);
        }
    }

    public void ShowMessage(string title, string message, ToastKind kind = ToastKind.Success, int durationMs = 3600)
    {
        _version++;
        int version = _version;
        _timer.Stop();
        BeginAnimation(OpacityProperty, null);

        TitleText.Text = title;
        MessageText.Text = message;
        switch (kind)
        {
            case ToastKind.Success:
                IconGlyph.Text = "\uE73E";
                IconGlyph.Foreground = (Brush)FindResource("AccentBrush");
                IconBadge.Background = (Brush)FindResource("AccentSoftBrush");
                break;
            case ToastKind.Info:
                IconGlyph.Text = "\uE946";
                IconGlyph.Foreground = (Brush)FindResource("BlueBrush");
                IconBadge.Background = (Brush)FindResource("BlueSoftBrush");
                break;
            default:
                IconGlyph.Text = "\uE7BA";
                IconGlyph.Foreground = (Brush)FindResource("WarmBrush");
                IconBadge.Background = new SolidColorBrush(Color.FromArgb(34, 255, 200, 87));
                break;
        }

        if (!IsVisible)
        {
            Opacity = 0;
            Show();
        }
        UpdateLayout();
        WindowPlacement.ShowNoActivate(this);
        PositionOnCursorMonitor();

        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
        });

        _timer.Interval = TimeSpan.FromMilliseconds(Math.Max(700, durationMs));
        _timer.Start();
    }

    private void PositionOnCursorMonitor()
    {
        NativeMethods.RECT rect = WindowPlacement.PhysicalRect(this);
        if (rect.Width <= 0 || rect.Height <= 0) return;
        DisplayMonitor monitor = DisplayMonitors.ForCursor();
        int x = monitor.WorkArea.Right - rect.Width - 10;
        int y = monitor.WorkArea.Bottom - rect.Height - 10;
        x = Math.Max(monitor.WorkArea.Left, x);
        y = Math.Max(monitor.WorkArea.Top, y);
        WindowPlacement.PlaceAt(this, x, y, topmost: true);
    }

    private void Timer_Tick(object? sender, EventArgs e)
    {
        _timer.Stop();
        int version = _version;
        var fade = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(200))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn },
        };
        fade.Completed += (_, _) =>
        {
            if (version != _version) return;
            BeginAnimation(OpacityProperty, null);
            Opacity = 0;
            Hide();
        };
        BeginAnimation(OpacityProperty, fade);
    }

    public void HideImmediately()
    {
        _version++;
        _timer.Stop();
        BeginAnimation(OpacityProperty, null);
        Opacity = 0;
        if (IsVisible) Hide();
    }
}
