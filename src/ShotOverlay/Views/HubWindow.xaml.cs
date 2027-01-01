using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ShotOverlay.Models;
using ShotOverlay.Services;

namespace ShotOverlay.Views;

/// <summary>Компактный центр оверлея (Tab + A): быстрые действия, последние снимки и заметки справа внизу.</summary>
public partial class HubWindow : Window
{
    private readonly AppController _controller;
    private readonly DisplayMonitor _monitor;
    private Guid? _editingNoteId;

    public HubWindow(AppController controller)
    {
        _controller = controller;
        InitializeComponent();

        _monitor = DisplayMonitors.ForCursor();
        double scale = WindowPlacement.FitScale(_monitor, 1080, 680, 14);
        Width = 1080 * scale;
        Height = 680 * scale;
        Left = -20000;
        Top = -20000;

        NotesList.ItemsSource = _controller.Data.Notes;
        Loaded += HubWindow_Loaded;
        RefreshFromController();
        UpdateNoteInputUi();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        IntPtr hwnd = WindowPlacement.HandleOf(this);
        if (hwnd != IntPtr.Zero)
        {
            NativeMethods.ExcludeFromCapture(hwnd);
            NativeMethods.TryEnableRoundedCorners(hwnd);
            WindowGlass.Enable(this, 0x80, 8, 13, 24);
        }
    }

    private void HubWindow_Loaded(object sender, RoutedEventArgs e)
    {
        WindowPlacement.CenterOnMonitor(this, _monitor, topmost: true);
        Dispatcher.BeginInvoke(new Action(() =>
        {
            FocusRoot.Focus();
            Keyboard.Focus(FocusRoot);
        }), DispatcherPriority.Input);
    }

    /// <summary>Перечитывает данные из контроллера: миниатюры, счётчики, заметки.</summary>
    public void RefreshFromController()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(RefreshFromController));
            return;
        }

        AppData data = _controller.Data;
        var byId = data.Items.ToDictionary(i => i.Id);
        foreach (NoteItem note in data.Notes)
            note.AttachmentItems = note.AttachmentIds.Where(byId.ContainsKey).Select(id => byId[id]).ToList();

        if (_editingNoteId is Guid editId && data.Notes.All(n => n.Id != editId))
        {
            _editingNoteId = null;
            NoteInput.Text = string.Empty;
            UpdateNoteInputUi();
        }

        NotesList.ItemsSource = data.Notes;
        NotesList.Items.Refresh();
        bool hasNotes = data.Notes.Count > 0;
        NotesScroll.Visibility = hasNotes ? Visibility.Visible : Visibility.Collapsed;
        NotesEmpty.Visibility = hasNotes ? Visibility.Collapsed : Visibility.Visible;
        NotesCount.Text = data.Notes.Count.ToString();

        List<ScreenshotItem> recent = data.Items.OrderByDescending(i => i.CreatedAt).Take(6).ToList();
        RecentList.ItemsSource = recent;
        RecentScroll.Visibility = recent.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RecentEmpty.Visibility = recent.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        RecentScroll.ScrollToTop();

        int shots = data.Items.Count;
        int pinned = data.Items.Count(i => i.IsPinned);
        int notes = data.Notes.Count;
        QuickEditorButton.IsEnabled = shots > 0;
        HeaderCounts.Text = $"{shots} {ShotWord(shots)} · {notes} {NoteWord(notes)}";
        StatShots.Text = shots.ToString();
        StatPinned.Text = pinned.ToString();
        StatNotes.Text = notes.ToString();
        ActionsHint.Text = $"{data.Settings.CaptureDisplay}  ·  {data.Settings.EditorDisplay}";
        RecentEmptyHint.Text = $"Нажмите {data.Settings.CaptureDisplay} или «Новый скриншот», выделите область — снимок появится здесь.";
    }

    private static string ShotWord(int count)
    {
        int m10 = count % 10, m100 = count % 100;
        if (m10 == 1 && m100 != 11) return "снимок";
        if (m10 >= 2 && m10 <= 4 && (m100 < 12 || m100 > 14)) return "снимка";
        return "снимков";
    }

    private static string NoteWord(int count)
    {
        int m10 = count % 10, m100 = count % 100;
        if (m10 == 1 && m100 != 11) return "заметка";
        if (m10 >= 2 && m10 <= 4 && (m100 < 12 || m100 > 14)) return "заметки";
        return "заметок";
    }

    // ---------------------------------------------------------------------
    // Навигация
    // ---------------------------------------------------------------------

    private void Close_Click(object sender, RoutedEventArgs e) => _controller.CloseHub();

    private void QuickCapture_Click(object sender, RoutedEventArgs e)
    {
        _controller.CloseHub(restoreFocus: false);
        _controller.BeginCapture();
    }

    private void QuickEditor_Click(object sender, RoutedEventArgs e)
    {
        if (_controller.Data.Items.Count == 0) return;
        _controller.OpenEditorForLatest();
    }

    private void QuickLibrary_Click(object sender, RoutedEventArgs e)
    {
        _controller.CloseHub(restoreFocus: false);
        _controller.ShowMainWindow();
    }

    private void RecentTile_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is ScreenshotItem item)
            _controller.OpenEditor(item);
    }

    // ---------------------------------------------------------------------
    // Заметки
    // ---------------------------------------------------------------------

    private void NoteInput_TextChanged(object sender, TextChangedEventArgs e) => UpdateNoteInputUi();

    private void NoteInput_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        NoteInputShell.BorderBrush = (Brush)FindResource("AccentBrush");
        NoteInputShell.BorderThickness = new Thickness(1.4);
    }

    private void NoteInput_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        NoteInputShell.BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 255, 255, 255));
        NoteInputShell.BorderThickness = new Thickness(1);
    }

    private void UpdateNoteInputUi()
    {
        if (NoteInputPlaceholder == null) return;
        NoteInputPlaceholder.Visibility = string.IsNullOrEmpty(NoteInput.Text) ? Visibility.Visible : Visibility.Collapsed;
        bool editing = _editingNoteId != null;
        NoteRingGlyph.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        NoteSubmitGlyph.Text = editing ? "\uE73E" : "\uE710";
        NoteSubmitButton.ToolTip = editing ? "Сохранить заметку (Enter)" : "Добавить заметку (Enter)";
    }

    private void SubmitNote_Click(object sender, RoutedEventArgs e) => SubmitNote();

    private void SubmitNote()
    {
        string text = NoteInput.Text.Trim();
        if (text.Length == 0) return;

        if (_editingNoteId is Guid editId)
        {
            NoteItem? note = _controller.Data.Notes.FirstOrDefault(n => n.Id == editId);
            if (note == null)
            {
                ExitEditMode();
                return;
            }
            if (!_controller.UpdateNoteText(note, text, this)) return;
            _editingNoteId = null;
        }
        else
        {
            if (!_controller.AddNote(text, out _, this)) return;
        }

        NoteInput.Text = string.Empty;
        UpdateNoteInputUi();
        RefreshFromController();
        NotesScroll.ScrollToTop();
        NoteInput.Focus();
    }

    private void EditNote_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not NoteItem note) return;
        _editingNoteId = note.Id;
        NoteInput.Text = note.Text;
        UpdateNoteInputUi();
        NoteInput.Focus();
        NoteInput.CaretIndex = NoteInput.Text.Length;
        NoteInput.SelectAll();
    }

    private void DeleteNote_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not NoteItem note) return;
        if (!_controller.RequestDeleteNote(this, note)) return;
        if (_editingNoteId == note.Id) ExitEditMode();
        RefreshFromController();
    }

    private void AttachNote_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not NoteItem note) return;
        _controller.PickNoteScreenshots(this, note);
        RefreshFromController();
    }

    private void RemoveAttachment_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not ScreenshotItem item) return;
        NoteItem? note = FindNoteContext(sender as DependencyObject);
        if (note == null) return;
        _controller.RemoveNoteAttachment(this, note, item);
        RefreshFromController();
    }

    private static NoteItem? FindNoteContext(DependencyObject? current)
    {
        while (current != null)
        {
            if (current is FrameworkElement element && element.DataContext is NoteItem note)
                return note;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private void ExitEditMode()
    {
        _editingNoteId = null;
        NoteInput.Text = string.Empty;
        UpdateNoteInputUi();
        FocusRoot.Focus();
        Keyboard.Focus(FocusRoot);
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (NoteInput.IsKeyboardFocused && (_editingNoteId != null || NoteInput.Text.Length > 0))
                ExitEditMode();
            else
                _controller.CloseHub();
            return;
        }

        if (e.Key == Key.Enter && NoteInput.IsKeyboardFocused && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            e.Handled = true;
            SubmitNote();
        }
    }

    /// <summary>При закрытии центра не теряем набранный или отредактированный текст заметки.</summary>
    private void CommitPendingDraft()
    {
        string text = NoteInput.Text.Trim();
        if (text.Length == 0) return;

        if (_editingNoteId is Guid editId)
        {
            NoteItem? note = _controller.Data.Notes.FirstOrDefault(n => n.Id == editId);
            if (note != null && !string.Equals(note.Text, text, StringComparison.Ordinal))
                _controller.UpdateNoteText(note, text, null);
        }
        else
        {
            _controller.AddNote(text, out _, null);
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        CommitPendingDraft();
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _controller.HandleHubClosed(this);
        base.OnClosed(e);
    }
}
