using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ShotOverlay.Models;
using ShotOverlay.Services;

namespace ShotOverlay.Views;

public partial class EditorWindow : Window
{
    private readonly AppController _controller;
    private readonly DisplayMonitor _monitor;
    private readonly DispatcherTimer _saveTimer;
    private bool _loading = true;
    private bool _dirty;

    public ScreenshotItem Item { get; }

    public EditorWindow(AppController controller, ScreenshotItem item, ImageSource image)
    {
        _controller = controller;
        Item = item;
        InitializeComponent();

        ScreenshotImage.Source = image;
        EditorSubtitle.Text = $"Снимок от {item.CreatedAt:dd.MM.yyyy в HH:mm} · {item.ImageWidth} × {item.ImageHeight} px";
        ImageInfoText.Text = $"{item.ImageWidth} × {item.ImageHeight} px · {item.CreatedAt:dd.MM.yyyy · HH:mm}";

        TitleBox.Text = item.Title;
        SubtitleBox.Text = item.Subtitle;
        CaptionBox.Text = item.Caption;
        _loading = false;

        UpdatePlaceholders();
        RefreshFromModel();

        _monitor = DisplayMonitors.ForCursor();
        double scale = WindowPlacement.FitScale(_monitor, 1180, 760, 10);
        Width = 1180 * scale;
        Height = 760 * scale;
        Left = -20000;
        Top = -20000;

        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(420) };
        _saveTimer.Tick += SaveTimer_Tick;

        item.PropertyChanged += Item_PropertyChanged;
        Loaded += EditorWindow_Loaded;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        IntPtr hwnd = WindowPlacement.HandleOf(this);
        if (hwnd != IntPtr.Zero)
        {
            NativeMethods.ExcludeFromCapture(hwnd);
            NativeMethods.TryEnableRoundedCorners(hwnd);
            WindowGlass.Enable(this, 0x94, 8, 13, 23);
        }
    }

    private void EditorWindow_Loaded(object sender, RoutedEventArgs e)
    {
        WindowPlacement.CenterOnMonitor(this, _monitor, topmost: true);
        Dispatcher.BeginInvoke(new Action(() =>
        {
            TitleBox.Focus();
            if (string.IsNullOrEmpty(TitleBox.Text)) TitleBox.SelectAll();
            else TitleBox.CaretIndex = TitleBox.Text.Length;
        }), DispatcherPriority.Input);
    }

    private void Text_Changed(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        Item.Title = TitleBox.Text;
        Item.Subtitle = SubtitleBox.Text;
        Item.Caption = CaptionBox.Text;
        UpdatePlaceholders();
        _controller.OnEditorTextEdited(Item);
        MarkDirty();
    }

    private void MarkDirty()
    {
        _dirty = true;
        _saveTimer.Stop();
        _saveTimer.Start();
        FooterStatusDot.Fill = (Brush)FindResource("WarmBrush");
        FooterStatusText.Text = "Сохранение…";
    }

    private void SaveTimer_Tick(object? sender, EventArgs e)
    {
        _saveTimer.Stop();
        SaveNow();
    }

    private bool SaveNow()
    {
        _saveTimer.Stop();
        if (!_dirty) return true;
        bool ok = _controller.SaveEditorChanges(Item);
        if (ok)
        {
            _dirty = false;
            FooterStatusDot.Fill = (Brush)FindResource("AccentBrush");
            FooterStatusText.Text = $"Сохранено в {DateTime.Now:HH:mm:ss}";
        }
        else
        {
            FooterStatusDot.Fill = (Brush)FindResource("DangerBrush");
            FooterStatusText.Text = "Не удалось сохранить — проверьте доступ к папке данных";
        }
        return ok;
    }

    private void UpdatePlaceholders()
    {
        TitlePlaceholder.Visibility = string.IsNullOrEmpty(TitleBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        SubtitlePlaceholder.Visibility = string.IsNullOrEmpty(SubtitleBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        CaptionPlaceholder.Visibility = string.IsNullOrEmpty(CaptionBox.Text) ? Visibility.Visible : Visibility.Collapsed;
    }

    public void RefreshFromModel()
    {
        _loading = true;
        if (TitleBox.Text != Item.Title) TitleBox.Text = Item.Title;
        if (SubtitleBox.Text != Item.Subtitle) SubtitleBox.Text = Item.Subtitle;
        if (CaptionBox.Text != Item.Caption) CaptionBox.Text = Item.Caption;
        _loading = false;
        UpdatePlaceholders();
        UpdatePinUi();
        UpdateHotkeyUi();
    }

    private void UpdateHotkeyUi()
    {
        if (Item.HasHotkey)
        {
            AssignedHotkeyText.Text = Item.HotkeyDisplay;
            AssignedHotkeyText.Foreground = (Brush)FindResource("AccentBrush");
            AssignHotkeyLabel.Text = "Изменить";
        }
        else
        {
            AssignedHotkeyText.Text = "Не назначена";
            AssignedHotkeyText.Foreground = (Brush)FindResource("TextSecondaryBrush");
            AssignHotkeyLabel.Text = "Назначить";
        }
    }

    private void UpdatePinUi()
    {
        bool pinned = Item.IsPinned;
        PinButton.Content = BuildIconText(pinned ? "\uE77A" : "\uE718", pinned ? "Открепить" : "Закрепить", 14);
        PinButton.Background = (Brush)FindResource(pinned ? "AccentSoftBrush" : "Panel2Brush");
        PinButton.BorderBrush = (Brush)FindResource(pinned ? "AccentBrush" : "BorderBrush");
        PinButton.Foreground = (Brush)FindResource(pinned ? "AccentBrush" : "TextPrimaryBrush");
    }

    private static StackPanel BuildIconText(string glyph, string text, double iconSize)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(new TextBlock
        {
            Text = glyph,
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = iconSize,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        });
        panel.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        return panel;
    }

    private void Item_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ScreenshotItem.IsPinned) or nameof(ScreenshotItem.Hotkey) or nameof(ScreenshotItem.HotkeyDisplay))
            Dispatcher.BeginInvoke(new Action(RefreshFromModel));
    }

    private void Pin_Click(object sender, RoutedEventArgs e)
    {
        SaveNow();
        _controller.TogglePinned(Item, this);
    }

    private void AssignHotkey_Click(object sender, RoutedEventArgs e)
    {
        SaveNow();
        _controller.AssignHotkey(this, Item);
    }

    private void Preview_Click(object sender, RoutedEventArgs e)
    {
        SaveNow();
        _controller.ShowPreview(Item);
    }

    private void Done_Click(object sender, RoutedEventArgs e) => Close();

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
        else if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            e.Handled = true;
            Close();
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _saveTimer.Stop();
        SaveNow();
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _saveTimer.Stop();
        Item.PropertyChanged -= Item_PropertyChanged;
        _controller.HandleEditorClosed(this, Item);
        base.OnClosed(e);
    }
}
