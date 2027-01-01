using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using ShotOverlay.Models;

namespace ShotOverlay.Views;

public sealed class PickerEntry : INotifyPropertyChanged
{
    private bool _isSelected;

    public ScreenshotItem Item { get; }
    public string Title => Item.TitleOrPlaceholder;
    public string Meta => $"{Item.DateDisplay} · {Item.SizeDisplay}";
    public System.Windows.Media.ImageSource? Thumbnail => Item.Thumbnail;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    public PickerEntry(ScreenshotItem item) { Item = item; }
    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>Небольшой диалог выбора скриншотов для прикрепления к заметке.</summary>
public partial class ScreenshotPickerDialog : Window
{
    public ObservableCollection<PickerEntry> Entries { get; } = new();
    public List<Guid> SelectedIds { get; private set; } = new();

    public ScreenshotPickerDialog(IReadOnlyList<ScreenshotItem> items, IEnumerable<Guid> selectedIds)
    {
        InitializeComponent();
        var selected = new HashSet<Guid>(selectedIds);
        foreach (ScreenshotItem item in items)
            Entries.Add(new PickerEntry(item) { IsSelected = selected.Contains(item.Id) });

        PickerList.ItemsSource = Entries;
        bool any = Entries.Count > 0;
        PickerScroll.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        AttachButton.IsEnabled = any;
        if (!any) SelectionInfo.Text = "Скриншотов пока нет";
    }

    private void Attach_Click(object sender, RoutedEventArgs e)
    {
        SelectedIds = Entries.Where(entry => entry.IsSelected).Select(entry => entry.Item.Id).ToList();
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void Close_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
