using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ShotOverlay.Models;

namespace ShotOverlay.Views;

/// <summary>Модальный диалог записи сочетания клавиш. Сочетание применяется сразу после нажатия.</summary>
public partial class HotkeyDialog : Window
{
    private readonly HotkeyGesture? _current;
    private readonly bool _allowClear;
    private readonly bool _allowStandalonePrintScreen;

    public HotkeyGesture? Result { get; private set; }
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

        if (key == Key.Escape && modifiers == ModifierKeys.None)
        {
            DialogResult = false;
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

    private void Dialog_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (!IsVisible) return;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (!HotkeyGesture.IsModifierKey(key)) return;
        ModifierKeys modifiers = Keyboard.Modifiers;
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
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
