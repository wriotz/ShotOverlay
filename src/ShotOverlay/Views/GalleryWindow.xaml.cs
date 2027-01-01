using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using ShotOverlay.Models;
using ShotOverlay.Services;

namespace ShotOverlay.Views;

/// <summary>Меню всех скриншотов: открывается только горячей клавишей, без кнопок в интерфейсе.</summary>
public partial class GalleryWindow : Window
{
    private readonly AppController _controller;
    private readonly DisplayMonitor _monitor;

    public GalleryWindow(AppController controller)
    {
        _controller = controller;
        InitializeComponent();

        _monitor = DisplayMonitors.ForCursor();
        double scale = WindowPlacement.FitScale(_monitor, 860, 620, 18);
        Width = 860 * scale;
        Height = 620 * scale;
        Left = -20000;
        Top = -20000;

        Loaded += GalleryWindow_Loaded;
        ApplyFilter();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        IntPtr hwnd = WindowPlacement.HandleOf(this);
        if (hwnd != IntPtr.Zero)
        {
            NativeMethods.ExcludeFromCapture(hwnd);
            NativeMethods.TryEnableRoundedCorners(hwnd);
        }
    }

    private void GalleryWindow_Loaded(object sender, RoutedEventArgs e)
    {
        WindowPlacement.CenterOnMonitor(this, _monitor, topmost: true);
        Dispatcher.BeginInvoke(new Action(() =>
        {
            SearchInput.Focus();
            Keyboard.Focus(SearchInput);
        }), System.Windows.Threading.DispatcherPriority.Input);
    }

    public void RefreshFromController()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(RefreshFromController));
            return;
        }
        ApplyFilter();
    }

    private void SearchInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (SearchPlaceholder == null) return;
        SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchInput.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (ShotsList != null) ApplyFilter();
    }

    private void ApplyFilter()
    {
        if (ShotsList == null || SearchInput == null) return;
        string query = SearchInput.Text.Trim();
        IReadOnlyList<ScreenshotItem> all = _controller.Data.Items;
        List<ScreenshotItem> filtered = query.Length == 0
            ? all.OrderByDescending(i => i.CreatedAt).ToList()
            : all.Where(i => Matches(i, query)).OrderByDescending(i => i.CreatedAt).ToList();

        ShotsList.ItemsSource = filtered;
        bool hasAny = all.Count > 0;
        EmptyShots.Visibility = hasAny ? Visibility.Collapsed : Visibility.Visible;
        EmptySearch.Visibility = hasAny && filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShotsList.Visibility = filtered.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShotsList.SelectedIndex = filtered.Count > 0 ? 0 : -1;
    }

    private static bool Matches(ScreenshotItem item, string query)
    {
        return Contains(item.Title, query) || Contains(item.Subtitle, query) || Contains(item.Caption, query) ||
            Contains(item.DateDisplay, query) || Contains(item.HotkeyDisplay, query);
    }

    private static bool Contains(string? text, string query)
        => !string.IsNullOrEmpty(text) && text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;

    private void ShotsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ShotsList.SelectedItem != null) ShotsList.ScrollIntoView(ShotsList.SelectedItem);
    }

    private void Item_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBoxItem { DataContext: ScreenshotItem item }) return;
        e.Handled = true;
        ShotsList.SelectedItem = item;
        OpenItem(item);
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            _controller.CloseGallery();
            return;
        }
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            OpenSelected();
            return;
        }
        if (e.Key == Key.Down)
        {
            e.Handled = true;
            MoveSelection(1);
            return;
        }
        if (e.Key == Key.Up)
        {
            e.Handled = true;
            MoveSelection(-1);
        }
    }

    private void MoveSelection(int delta)
    {
        int count = ShotsList.Items.Count;
        if (count == 0) return;
        int next = ShotsList.SelectedIndex + delta;
        if (next < 0) next = 0;
        if (next >= count) next = count - 1;
        ShotsList.SelectedIndex = next;
    }

    private void OpenSelected()
    {
        ScreenshotItem? item = ShotsList.SelectedItem as ScreenshotItem
            ?? ShotsList.Items.Cast<ScreenshotItem>().FirstOrDefault();
        if (item != null) OpenItem(item);
    }

    private void OpenItem(ScreenshotItem item)
    {
        _controller.OpenEditor(item);
    }

    protected override void OnClosed(EventArgs e)
    {
        _controller.HandleGalleryClosed(this);
        base.OnClosed(e);
    }
}
