using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ShotOverlay.Models;

namespace ShotOverlay.Views;

/// <summary>Модальный диалог записи сочетания клавиш. Для центра оверлея и меню скриншотов поддерживает префикс Tab.</summary>
public partial class HotkeyDialog : Window
{
    private readonly HotkeyGesture? _current;
    private readonly OverlayChord? _currentOverlay;
    private readonly bool _overlayMode;
    private readonly bool _allowClear;
    private readonly bool _allowStandalonePrintScreen;

    public HotkeyGesture? Result { get; private set; }
    public OverlayChord? OverlayResult { get; private set; }
    public bool Cleared { get; private set; }

    public HotkeyDialog(HotkeyGesture? current, bool allowClear, bool allowStandalonePrintScreen)
    {
        _current = current;
        _allowClear = allowClear;
        _allowStandalonePrintScreen = allowStandalonePrintScreen;
        InitializeComponent();

        ClearButton.Visibility = allowClear && current.HasValue ? Visibility.Visible : Visibility.Collapsed;
        if (current is HotkeyGesture currentGesture)
        {
            ChordText.Text = currentGesture.ToDisplayString();
            CurrentText.Text = $"Сейчас назначено: {currentGesture.ToDisplayString()}. Нажмите новое сочетание, чтобы заменить его.";
        }
        else
        {
            ChordText.Text = "Нажмите сочетание клавиш…";
            CurrentText.Text = "Клавиша ещё не назначена. Нажмите подходящее сочетание — оно применится сразу.";
        }
    }

    /// <summary>Режим для клавиш центра оверлея и меню всех скриншотов: можно Tab + клавиша или обычное сочетание.</summary>
    public HotkeyDialog(OverlayChord? current, bool allowClear)
    {
        _currentOverlay = current;
        _overlayMode = true;
        _allowClear = allowClear;
        InitializeComponent();

        ClearButton.Visibility = allowClear && current.HasValue ? Visibility.Visible : Visibility.Collapsed;
        RecordHint.Text = "Можно Tab + клавиша, модификатор (Ctrl, Alt, Shift, Win) + клавиша или F1–F24.";
        if (current is OverlayChord chord)
        {
            ChordText.Text = chord.ToDisplayString();
            CurrentText.Text = $"Сейчас назначено: {chord.ToDisplayString()}. Нажмите новое сочетание, чтобы заменить его.";
        }
        else
        {
            ChordText.Text = "Нажмите сочетание клавиш…";
            CurrentText.Text = "Клавиша ещё не назначена. Удерживайте Tab и нажмите клавишу либо используйте обычное сочетание.";
        }
    }

    private void Dialog_Loaded(object sender, RoutedEventArgs e)
    {
        Activate();
        DialogCard.Focus();
        Keyboard.Focus(DialogCard);
    }

    private void Dialog_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        ModifierKeys modifiers = Keyboard.Modifiers;
        bool tabHeld = key == Key.Tab || Keyboard.IsKeyDown(Key.Tab);

        if (key == Key.Escape && modifiers == ModifierKeys.None && !tabHeld)
        {
            DialogResult = false;
            return;
        }

        if (_overlayMode)
        {
            HandleOverlayKey(key, modifiers, tabHeld);
            return;
        }

        if (key == Key.None || HotkeyGesture.IsModifierKey(key))
        {
            string mods = ModifierText(modifiers);
            ChordText.Text = string.IsNullOrEmpty(mods) ? "Нажмите сочетание клавиш…" : mods + " + …";
            SetError(null);
            return;
        }

        var gesture = new HotkeyGesture(modifiers, key);
        ChordText.Text = gesture.ToDisplayString();
        if (!HotkeyGesture.IsAllowedInDialog(gesture, _allowStandalonePrintScreen))
        {
            SetError(modifiers == ModifierKeys.None
                ? "Добавьте модификатор: Ctrl, Alt, Shift или Win — либо выберите F1–F24."
                : "Это сочетание нельзя назначить. Выберите другое.");
            return;
        }

        Result = gesture;
        Cleared = false;
        DialogResult = true;
    }

    private void HandleOverlayKey(Key key, ModifierKeys modifiers, bool tabHeld)
    {
        if (key == Key.None || HotkeyGesture.IsModifierKey(key) || key == Key.Tab)
        {
            ChordText.Text = OverlayPreview(modifiers, tabHeld);
            SetError(null);
            return;
        }

        var chord = new OverlayChord(modifiers, tabHeld, key);
        ChordText.Text = chord.ToDisplayString();
        if (!chord.IsValid)
        {
            SetError("Используйте Tab + клавишу, модификатор (Ctrl, Alt, Shift, Win) + клавишу или F1–F24.");
            return;
        }

        OverlayResult = chord;
        Cleared = false;
        DialogResult = true;
    }

    private static string OverlayPreview(ModifierKeys modifiers, bool tabHeld)
    {
        var parts = new List<string>(5);
        if (modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        if (tabHeld) parts.Add("Tab");
        return parts.Count == 0 ? "Нажмите сочетание клавиш…" : string.Join(" + ", parts) + " + …";
    }

    private void Dialog_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (!IsVisible) return;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (!HotkeyGesture.IsModifierKey(key) && key != Key.Tab) return;
        ModifierKeys modifiers = Keyboard.Modifiers;
        if (_overlayMode)
        {
            ChordText.Text = OverlayPreview(modifiers, Keyboard.IsKeyDown(Key.Tab));
            return;
        }
        string mods = ModifierText(modifiers);
        ChordText.Text = string.IsNullOrEmpty(mods) ? "Нажмите сочетание клавиш…" : mods + " + …";
    }

    private void SetError(string? message)
    {
        if (string.IsNullOrEmpty(message))
        {
            DialogMessage.Visibility = Visibility.Collapsed;
            RecordBox.BorderBrush = new SolidColorBrush(Color.FromArgb(102, 94, 234, 212));
        }
        else
        {
            DialogMessage.Text = message;
            DialogMessage.Visibility = Visibility.Visible;
            RecordBox.BorderBrush = (Brush)FindResource("WarmBrush");
        }
    }

    private static string ModifierText(ModifierKeys modifiers)
    {
        var parts = new List<string>(4);
        if (modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        return string.Join(" + ", parts);
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        Cleared = true;
        Result = null;
        OverlayResult = null;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
