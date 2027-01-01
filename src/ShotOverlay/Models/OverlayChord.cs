using System;
using System.Collections.Generic;
using System.Windows.Input;

namespace ShotOverlay.Models;

/// <summary>Сочетание для центра оверлея и меню скриншотов: модификаторы и/или удерживаемый Tab + клавиша.</summary>
public readonly record struct OverlayChord(ModifierKeys Modifiers, bool Tab, Key Key)
{
    public bool IsValid => Key != Key.Tab && HotkeyGesture.IsBindableKey(Key) &&
        (Modifiers != ModifierKeys.None || Tab || HotkeyGesture.IsFunctionKey(Key));

    public string ToCanonicalString()
    {
        var parts = Parts();
        parts.Add(HotkeyGesture.KeyToDisplayName(Key));
        return string.Join('+', parts);
    }

    public string ToDisplayString()
    {
        var parts = Parts();
        parts.Add(HotkeyGesture.KeyToDisplayName(Key));
        return string.Join(" + ", parts);
    }

    private List<string> Parts()
    {
        var parts = new List<string>(5);
        if (Modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (Modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        if (Tab) parts.Add("Tab");
        return parts;
    }

    public static bool TryParse(string? text, out OverlayChord chord)
    {
        chord = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var tokens = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0) return false;

        ModifierKeys mods = ModifierKeys.None;
        bool tab = false;
        Key key = Key.None;
        foreach (string raw in tokens)
        {
            string token = raw.ToLowerInvariant();
            switch (token)
            {
                case "ctrl": case "control": mods |= ModifierKeys.Control; break;
                case "alt": mods |= ModifierKeys.Alt; break;
                case "shift": mods |= ModifierKeys.Shift; break;
                case "win": case "windows": mods |= ModifierKeys.Windows; break;
                case "tab": tab = true; break;
                default:
                    if (key != Key.None || !HotkeyGesture.TryParseKeyName(token, out key)) return false;
                    break;
            }
        }

        var parsed = new OverlayChord(mods, tab, key);
        if (!parsed.IsValid) return false;
        chord = parsed;
        return true;
    }

    public static string Display(string? canonical, string fallback = "Не назначена")
        => TryParse(canonical, out OverlayChord chord) ? chord.ToDisplayString() : fallback;

    /// <summary>Совпадает с обычной глобальной клавишей: удерживаемый Tab не мешает ей сработать.</summary>
    public bool ConflictsWith(HotkeyGesture gesture) => gesture.Modifiers == Modifiers && gesture.Key == Key;
}
