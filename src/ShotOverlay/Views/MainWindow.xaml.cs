using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ShotOverlay.Models;
using ShotOverlay.Services;

namespace ShotOverlay.Views;

public partial class MainWindow : Window
{
    private readonly AppController _controller;
    private readonly DisplayMonitor _initialMonitor;
    private AppSettings _pendingSettings = new();
    private bool _settingsDirty;
    private bool _syncingNav;
    private bool _placed;
    private string _currentPage = "library";

    public MainWindow(AppController controller)
    {
        _controller = controller;
        if (AppController.DebugMainTopmost) Topmost = true;
        InitializeComponent();

        _initialMonitor = DisplayMonitors.ForCursor();
        double scale = WindowPlacement.FitScale(_initialMonitor, 1180, 760, 30);
        Width = 1180 * scale;
        Height = 760 * scale;
        MinWidth = Math.Min(900, Width);
        MinHeight = Math.Min(600, Height);
        Left = -20000;
        Top = -20000;

        Loaded += MainWindow_Loaded;
        StateChanged += MainWindow_StateChanged;

        ShowPage("library");
        RefreshAll();
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (!_placed)
        {
            _placed = true;
            WindowPlacement.CenterOnMonitor(this, _initialMonitor, topmost: false);
        }
        RefreshAll();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        IntPtr hwnd = WindowPlacement.HandleOf(this);
        if (hwnd == IntPtr.Zero) return;
        NativeMethods.TryEnableRoundedCorners(hwnd);
    }

    private void MainWindow_StateChanged(object? sender, EventArgs e)
    {
        if (MaximizeButton == null) return;
        bool maximized = WindowState == WindowState.Maximized;
        MaximizeButton.Content = maximized ? "\uE923" : "\uE922";
        MaximizeButton.ToolTip = maximized ? "Восстановить" : "Развернуть";
        RootBorder.BorderThickness = maximized ? new Thickness(0) : new Thickness(1);
        if (ResizeGrip != null) ResizeGrip.Visibility = maximized ? Visibility.Collapsed : Visibility.Visible;
    }

    public void RefreshAll()
    {
        if (!_settingsDirty) ReloadSettingsUi();
        RefreshHotkeyLabels();
        RefreshLibrary();
        DataPathText.Text = _controller.Store.RootDir;
    }

    /// <summary>Вызывается контроллером после успешного сохранения настроек.</summary>
    public void RefreshAfterSettings()
    {
        _settingsDirty = false;
        ReloadSettingsUi();
        RefreshHotkeyLabels();
        RefreshLibrary();
        SetSettingsStatus("Настройки сохранены и применены.", false);
    }

    public void RefreshLibrary()
    {
        ItemsControl? list = LibraryList;
        if (list == null) return;
        list.ItemsSource ??= _controller.Data.Items;
        list.Items.Refresh();
        int count = _controller.Data.Items.Count;
        EmptyState.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        LibraryScroll.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        CountBadge.Text = $"{count} {ScreenshotWord(count)}";
    }

    public void RefreshHotkeyLabels()
    {
        AppSettings s = _controller.Data.Settings;
        string capture = s.CaptureDisplay;
        string editor = s.EditorDisplay;
        string hub = s.HubDisplay;
        string gallery = s.GalleryDisplay;

        SidebarCaptureHint.Text = $"{capture} — вызвать захват";
        EmptyDescriptionText.Text =
            $"Нажмите «Новый скриншот» или клавишу {capture}, выделите область в игре — снимок появится здесь. " +
            $"Затем нажмите {editor}, добавьте заголовок, подзаголовок и подпись.";
        HelpStep1Text.Text = $"Нажмите {capture} (или кнопку «Новый скриншот»), затем потяните мышь по нужной области. Отпустите кнопку мыши и нажмите Enter или «Сохранить».";
        HelpStep2Text.Text = $"Нажмите {editor}, чтобы открыть последний снимок. Редактор также открывается кнопкой «Редактировать» в библиотеке.";
        HelpCaptureKeyChip.Text = capture;
        HelpEditorKeyChip.Text = editor;
        HelpHubKeyChip.Text = hub;
        HelpGalleryKeyChip.Text = gallery;
        SidebarHubBadge.Text = hub;
        HelpStep5Text.Text = $"Нажмите {hub} — по центру экрана откроется компактный центр оверлея, а остальное пространство останется под игру. Справа ведите заметки: напишите текст в поле с круглым значком и нажмите Enter. К заметке через скрепку можно прикрепить скриншоты — они показываются маленькими миниатюрами. Меню всех скриншотов открывается по {gallery}.";

        string? warning = _controller.HotkeyWarning;
        if (string.IsNullOrEmpty(warning))
        {
            SidebarStatusDot.Fill = (Brush)FindResource("AccentBrush");
            SidebarStatusTitle.Text = "Оверлей активен";
            SidebarStatusHint.Text = $"{editor} — открыть редактор";
        }
        else
        {
            SidebarStatusDot.Fill = (Brush)FindResource("WarmBrush");
            SidebarStatusTitle.Text = "Требуется внимание";
            SidebarStatusHint.Text = warning;
        }
    }

    private static string ScreenshotWord(int count)
    {
        int m10 = count % 10, m100 = count % 100;
        if (m10 == 1 && m100 != 11) return "снимок";
        if (m10 >= 2 && m10 <= 4 && (m100 < 12 || m100 > 14)) return "снимка";
        return "снимков";
    }

    private void ReloadSettingsUi()
    {
        if (StartWithWindowsToggle == null) return;
        _pendingSettings = _controller.Data.Settings.Clone();
        StartWithWindowsToggle.IsChecked = _pendingSettings.StartWithWindows;
        ShowNotificationsToggle.IsChecked = _pendingSettings.ShowNotifications;
        OpenEditorToggle.IsChecked = _pendingSettings.OpenEditorAfterCapture;
        UpdatePendingHotkeyButtons();
        SaveSettingsButton.IsEnabled = false;
        SetSettingsStatus("Изменения применяются после нажатия «Сохранить настройки».", false);
        DataPathText.Text = _controller.Store.RootDir;
    }

    private void UpdatePendingHotkeyButtons()
    {
        SetHotkeyButton(SettingsCaptureHotkeyButton, _pendingSettings.CaptureDisplay);
        SetHotkeyButton(SettingsEditorHotkeyButton, _pendingSettings.EditorDisplay);
        SetHotkeyButton(SettingsHubHotkeyButton, _pendingSettings.HubDisplay);
        SetHotkeyButton(SettingsGalleryHotkeyButton, _pendingSettings.GalleryDisplay);
    }

    private static void SetHotkeyButton(Button button, string text)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(new TextBlock
        {
            Text = "\uE765",
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 9, 0),
        });
        panel.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        button.Content = panel;
    }

    private void SetSettingsStatus(string text, bool dirty)
    {
        SettingsStatusText.Text = text;
        SettingsStatusText.Foreground = (Brush)FindResource(dirty ? "WarmBrush" : "TextSecondaryBrush");
    }

    private void MarkSettingsDirty()
    {
        _settingsDirty = true;
        SaveSettingsButton.IsEnabled = true;
        SetSettingsStatus("Есть несохранённые изменения. Нажмите «Сохранить настройки».", true);
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }
        if (WindowState == WindowState.Normal)
        {
            try { DragMove(); } catch { /* перетаскивание могло быть прервано */ }
        }
    }

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => Hide();

    private void Maximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

    private void ResizeGrip_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (WindowState != WindowState.Normal) return;
        Width = Math.Max(MinWidth, Width + e.HorizontalChange);
        Height = Math.Max(MinHeight, Height + e.VerticalChange);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Hide();

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!_controller.IsExiting)
        {
            e.Cancel = true;
            Hide();
        }
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (_syncingNav) return;
        if (sender == NavLibrary) ShowPage("library");
        else if (sender == NavSettings) ShowPage("settings");
        else if (sender == NavHelp) ShowPage("help");
    }

    private void ShowPage(string page)
    {
        if (LibraryPage == null) return;
        _currentPage = page;
        LibraryPage.Visibility = page == "library" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = page == "settings" ? Visibility.Visible : Visibility.Collapsed;
        HelpPage.Visibility = page == "help" ? Visibility.Visible : Visibility.Collapsed;

        _syncingNav = true;
        NavLibrary.IsChecked = page == "library";
        NavSettings.IsChecked = page == "settings";
        NavHelp.IsChecked = page == "help";
        _syncingNav = false;
    }

    private void OpenSettings_Click(object sender, RoutedEventArgs e)
    {
        ShowPage("settings");
    }

    private void Capture_Click(object sender, RoutedEventArgs e)
    {
        _controller.BeginCapture();
    }

    private void OpenHub_Click(object sender, RoutedEventArgs e)
    {
        _controller.ShowHub();
    }

    private void EditItem_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is ScreenshotItem item)
            _controller.OpenEditor(item);
    }

    private void PreviewItem_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is ScreenshotItem item)
            _controller.ShowPreview(item);
    }

    private void DeleteItem_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is ScreenshotItem item)
            _controller.RequestDeleteItem(this, item);
    }

    private void SettingsCaptureHotkey_Click(object sender, RoutedEventArgs e)
    {
        HotkeyGesture.TryParse(_pendingSettings.CaptureHotkey, out HotkeyGesture current);
        HotkeyGesture? chosen = _controller.ShowHotkeyDialog(this, current, allowClear: false, allowStandalonePrintScreen: true, out _);
        if (chosen is HotkeyGesture gesture)
        {
            _pendingSettings.CaptureHotkey = gesture.ToCanonicalString();
            UpdatePendingHotkeyButtons();
            MarkSettingsDirty();
        }
    }

    private void SettingsEditorHotkey_Click(object sender, RoutedEventArgs e)
    {
        HotkeyGesture.TryParse(_pendingSettings.EditorHotkey, out HotkeyGesture current);
        HotkeyGesture? chosen = _controller.ShowHotkeyDialog(this, current, allowClear: false, allowStandalonePrintScreen: false, out _);
        if (chosen is HotkeyGesture gesture)
        {
            _pendingSettings.EditorHotkey = gesture.ToCanonicalString();
            UpdatePendingHotkeyButtons();
            MarkSettingsDirty();
        }
    }

    private void SettingsHubHotkey_Click(object sender, RoutedEventArgs e)
    {
        OverlayChord.TryParse(_pendingSettings.HubHotkey, out OverlayChord current);
        OverlayChord? chosen = _controller.ShowOverlayChordDialog(this, current, out _);
        if (chosen is OverlayChord chord)
        {
            _pendingSettings.HubHotkey = chord.ToCanonicalString();
            UpdatePendingHotkeyButtons();
            MarkSettingsDirty();
        }
    }

    private void SettingsGalleryHotkey_Click(object sender, RoutedEventArgs e)
    {
        OverlayChord.TryParse(_pendingSettings.GalleryHotkey, out OverlayChord current);
        OverlayChord? chosen = _controller.ShowOverlayChordDialog(this, current, out _);
        if (chosen is OverlayChord chord)
        {
            _pendingSettings.GalleryHotkey = chord.ToCanonicalString();
            UpdatePendingHotkeyButtons();
            MarkSettingsDirty();
        }
    }

    private void SettingsToggle_Click(object sender, RoutedEventArgs e)
    {
        if (StartWithWindowsToggle == null) return;
        MarkSettingsDirty();
    }

    private void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        if (StartWithWindowsToggle == null) return;
        _pendingSettings.StartWithWindows = StartWithWindowsToggle.IsChecked == true;
        _pendingSettings.ShowNotifications = ShowNotificationsToggle.IsChecked == true;
        _pendingSettings.OpenEditorAfterCapture = OpenEditorToggle.IsChecked == true;

        if (!_controller.TrySaveSettings(_pendingSettings, out string error))
        {
            _controller.Alert(this, "Настройки не сохранены", error);
            return;
        }
        _settingsDirty = false;
        RefreshAfterSettings();
    }

    private void ResetSettings_Click(object sender, RoutedEventArgs e)
    {
        bool confirmed = _controller.Confirm(this, "Сбросить настройки?",
            "Горячие клавиши, автозапуск и поведение оверлея вернутся к значениям по умолчанию. Личные клавиши и подписи снимков останутся без изменений. Изменения вступят в силу после нажатия «Сохранить настройки».",
            "Сбросить", danger: false);
        if (!confirmed) return;

        _pendingSettings = new AppSettings();
        StartWithWindowsToggle.IsChecked = _pendingSettings.StartWithWindows;
        ShowNotificationsToggle.IsChecked = _pendingSettings.ShowNotifications;
        OpenEditorToggle.IsChecked = _pendingSettings.OpenEditorAfterCapture;
        UpdatePendingHotkeyButtons();
        MarkSettingsDirty();
    }

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = _controller.Store.RootDir, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _controller.Alert(this, "Не удалось открыть папку", ex.Message);
        }
    }
}
