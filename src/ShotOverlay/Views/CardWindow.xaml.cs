using System;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ShotOverlay.Models;
using ShotOverlay.Services;

namespace ShotOverlay.Views;

/// <summary>Стеклянная карточка поверх игры: снимок, заголовок, подзаголовок и подпись. Поддерживает 9 уровней размера.</summary>
public partial class CardWindow : Window
{
    private readonly AppController _controller;
    private readonly int _cascadeIndex;
    private readonly DispatcherTimer _badgeTimer = new();
    private bool _initialLayoutScheduled;
    private bool _positioned;
    private bool _reflowScheduled;
    private int _badgeVersion;

    public ScreenshotItem Item { get; }
    public bool IsPinnedWindow { get; }
    public event Action<CardWindow>? CloseRequested;

    public CardWindow(AppController controller, ScreenshotItem item, ImageSource image, bool pinnedWindow, int cascadeIndex)
    {
        _controller = controller;
        Item = item;
        IsPinnedWindow = pinnedWindow;
        _cascadeIndex = cascadeIndex;
        InitializeComponent();

        _badgeTimer.Interval = TimeSpan.FromMilliseconds(1100);
        _badgeTimer.Tick += BadgeTimer_Tick;

        CardImage.Source = image;
        CardBorder.BorderBrush = new SolidColorBrush(pinnedWindow
            ? Color.FromArgb(165, 111, 243, 221)
            : Color.FromArgb(115, 255, 255, 255));
        CardBorder.BorderThickness = new Thickness(pinnedWindow ? 1.4 : 1.0);
        CardCloseGlyph.Text = pinnedWindow ? "\uE77A" : "\uE8BB";
        CardCloseButton.ToolTip = pinnedWindow ? "Открепить карточку" : "Скрыть карточку";
        CardCloseButton.Background = new SolidColorBrush(Color.FromArgb(150, 8, 13, 22));
        CardCloseButton.Foreground = Brushes.White;

        ApplySizeVisuals(CardSize.Normalize(item.CardSizeLevel));
        UpdateContent();
        item.PropertyChanged += Item_PropertyChanged;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        IntPtr hwnd = WindowPlacement.HandleOf(this);
        if (hwnd != IntPtr.Zero)
        {
            NativeMethods.ConfigureOverlayWindow(hwnd, nonActivating: true);
            NativeMethods.ExcludeFromCapture(hwnd);
        }
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        if (_initialLayoutScheduled) return;
        _initialLayoutScheduled = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            FitToWorkArea();
            PlaceWindow();
            _positioned = true;
        }), DispatcherPriority.Loaded);
    }

    /// <summary>Меняет размер карточки (1 — минимальный, 9 — максимальный) и при необходимости показывает бейдж.</summary>
    public void SetSizeLevel(int level, bool showBadge)
    {
        int target = CardSize.Normalize(level);
        bool changed = Item.CardSizeLevel != target;
        Item.CardSizeLevel = target;
        ApplySizeVisuals(target);
        if (showBadge) ShowSizeBadge();
        if (!changed || !_positioned) return;

        UpdateLayout();
        ScheduleReflow();
    }

    private void ApplySizeVisuals(int level)
    {
        double scale = CardSize.ScaleFor(level);
        CardBorder.LayoutTransform = Math.Abs(scale - 1.0) < 0.001
            ? Transform.Identity
            : new ScaleTransform(scale, scale);
        SizeBadgeText.Text = $"Размер {level} / 9";
    }

    private void ScheduleReflow()
    {
        if (_reflowScheduled) return;
        _reflowScheduled = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _reflowScheduled = false;
            if (!IsLoaded) return;
            FitToWorkArea();
            PlaceWindow();
        }), DispatcherPriority.Loaded);
    }

    private DisplayMonitor ResolveTargetMonitor(int width, int height)
    {
        var all = DisplayMonitors.All();
        if (_positioned)
        {
            NativeMethods.RECT current = WindowPlacement.PhysicalRect(this);
            if (current.Width > 0 && current.Height > 0)
            {
                var currentRect = new System.Drawing.Rectangle(current.Left, current.Top, current.Width, current.Height);
                DisplayMonitor? byCenter = all.FirstOrDefault(m =>
                    m.Bounds.Contains(currentRect.Left + currentRect.Width / 2, currentRect.Top + currentRect.Height / 2));
                if (byCenter != null) return byCenter;
                DisplayMonitor? byIntersect = all.FirstOrDefault(m => m.Bounds.IntersectsWith(currentRect));
                if (byIntersect != null) return byIntersect;
            }
        }

        if (Item.CardLeft is double l && Item.CardTop is double t)
        {
            var saved = new System.Drawing.Rectangle((int)Math.Round(l), (int)Math.Round(t), Math.Max(1, width), Math.Max(1, height));
            DisplayMonitor? bySaved = all.FirstOrDefault(m => m.Bounds.IntersectsWith(saved));
            if (bySaved != null) return bySaved;
        }
        return DisplayMonitors.ForCursor();
    }

    private void FitToWorkArea()
    {
        // Сбрасываем примерку, чтобы измерить карточку в её текущем размере.
        Root.LayoutTransform = Transform.Identity;
        UpdateLayout();

        NativeMethods.RECT rect = WindowPlacement.PhysicalRect(this);
        if (rect.Width <= 0 || rect.Height <= 0) return;
        DisplayMonitor monitor = ResolveTargetMonitor(rect.Width, rect.Height);
        double availableW = Math.Max(200, monitor.WorkArea.Width - 24.0);
        double availableH = Math.Max(200, monitor.WorkArea.Height - 24.0);
        double scale = Math.Min(1.0, Math.Min(availableW / rect.Width, availableH / rect.Height));
        if (scale < 0.995)
        {
            Root.LayoutTransform = new ScaleTransform(scale, scale);
            UpdateLayout();
        }
    }

    private void PlaceWindow()
    {
        NativeMethods.RECT rect = WindowPlacement.PhysicalRect(this);
        int w = rect.Width, h = rect.Height;
        if (w <= 0 || h <= 0) return;

        DisplayMonitor monitor = ResolveTargetMonitor(w, h);
        int x, y;
        bool hasSaved = false;
        if (Item.CardLeft is double l && Item.CardTop is double t)
        {
            var saved = new System.Drawing.Rectangle((int)Math.Round(l), (int)Math.Round(t), w, h);
            hasSaved = DisplayMonitors.All().Any(m => m.Bounds.IntersectsWith(saved));
        }

        if (hasSaved)
        {
            x = (int)Math.Round(Item.CardLeft!.Value);
            y = (int)Math.Round(Item.CardTop!.Value);
            x = Math.Clamp(x, monitor.WorkArea.Left, Math.Max(monitor.WorkArea.Left, monitor.WorkArea.Right - w));
            y = Math.Clamp(y, monitor.WorkArea.Top, Math.Max(monitor.WorkArea.Top, monitor.WorkArea.Bottom - h));
        }
        else
        {
            int offset = Math.Min(Math.Max(_cascadeIndex, 0), 6) * 26;
            x = monitor.WorkArea.Right - w - 18 - offset;
            y = monitor.WorkArea.Top + 18 + offset;
            x = Math.Max(monitor.WorkArea.Left, x);
            y = Math.Max(monitor.WorkArea.Top, y);
        }
        WindowPlacement.PlaceAt(this, x, y, topmost: true);
    }

    private void ShowSizeBadge()
    {
        _badgeVersion++;
        _badgeTimer.Stop();
        SizeBadge.BeginAnimation(OpacityProperty, null);
        SizeBadge.Opacity = 1;
        SizeBadge.Visibility = Visibility.Visible;
        _badgeTimer.Start();
    }

    private void BadgeTimer_Tick(object? sender, EventArgs e)
    {
        _badgeTimer.Stop();
        int version = _badgeVersion;
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(260));
        fade.Completed += (_, _) =>
        {
            if (version != _badgeVersion) return;
            SizeBadge.BeginAnimation(OpacityProperty, null);
            SizeBadge.Opacity = 0;
            SizeBadge.Visibility = Visibility.Collapsed;
        };
        SizeBadge.BeginAnimation(OpacityProperty, fade);
    }

    public void UpdateContent()
    {
        bool hasTitle = !string.IsNullOrWhiteSpace(Item.Title);
        bool hasSubtitle = !string.IsNullOrWhiteSpace(Item.Subtitle);
        bool hasCaption = !string.IsNullOrWhiteSpace(Item.Caption);

        TitleText.Text = Item.Title.Trim();
        SubtitleText.Text = Item.Subtitle.Trim();
        CaptionText.Text = Item.Caption.Trim();

        TitleText.Visibility = hasTitle ? Visibility.Visible : Visibility.Collapsed;
        SubtitleText.Visibility = hasSubtitle ? Visibility.Visible : Visibility.Collapsed;
        CaptionText.Visibility = hasCaption ? Visibility.Visible : Visibility.Collapsed;
        SeparatorLine.Visibility = hasCaption && (hasTitle || hasSubtitle) ? Visibility.Visible : Visibility.Collapsed;

        bool hasAny = hasTitle || hasSubtitle || hasCaption;
        TextPanel.Visibility = hasAny ? Visibility.Visible : Visibility.Collapsed;
        TextPanel.Margin = hasAny ? new Thickness(6, 14, 6, 3) : new Thickness(0);
    }

    private void Item_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ScreenshotItem.Title) or nameof(ScreenshotItem.Subtitle) or nameof(ScreenshotItem.Caption))
        {
            if (Dispatcher.CheckAccess()) UpdateContent();
            else Dispatcher.BeginInvoke(new Action(UpdateContent));
        }
    }

    private void Card_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        try { DragMove(); }
        catch { return; }

        NativeMethods.RECT rect = WindowPlacement.PhysicalRect(this);
        if (rect.Width <= 0 || rect.Height <= 0) return;
        DisplayMonitor monitor = DisplayMonitors.ForCursor();
        int w = rect.Width, h = rect.Height;
        int x = Math.Clamp(rect.Left, monitor.WorkArea.Left, Math.Max(monitor.WorkArea.Left, monitor.WorkArea.Right - w));
        int y = Math.Clamp(rect.Top, monitor.WorkArea.Top, Math.Max(monitor.WorkArea.Top, monitor.WorkArea.Bottom - h));
        WindowPlacement.PlaceAt(this, x, y, topmost: true);
        _positioned = true;
        Item.CardLeft = x;
        Item.CardTop = y;
        _controller.SaveCardPosition(Item);
        e.Handled = true;
    }

    private void CardCloseButton_Click(object sender, RoutedEventArgs e)
    {
        CloseRequested?.Invoke(this);
    }

    protected override void OnClosed(EventArgs e)
    {
        _badgeTimer.Stop();
        Item.PropertyChanged -= Item_PropertyChanged;
        CloseRequested = null;
        base.OnClosed(e);
    }
}
