using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;

namespace ShotOverlay.Models;

/// <summary>Сочетание клавиш. Хранится в каноническом виде, например Ctrl+Alt+W или PrintScreen.</summary>
public readonly record struct HotkeyGesture(ModifierKeys Modifiers, Key Key)
{
    private static readonly Dictionary<string, Key> KeyByName = BuildKeyMap();

    public bool IsValid => IsBindableKey(Key) &&
        (Modifiers != ModifierKeys.None || IsFunctionKey(Key) || IsPrintScreen(Key));

    public uint VirtualKey => (uint)KeyInterop.VirtualKeyFromKey(Key);

    public static bool IsModifierKey(Key key) => key is
        Key.LeftAlt or Key.RightAlt or Key.LeftCtrl or Key.RightCtrl or
        Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or
        Key.System;

    public static bool IsFunctionKey(Key key)
    {
        int v = (int)key;
        return v >= (int)Key.F1 && v <= (int)Key.F24;
    }

    public static bool IsPrintScreen(Key key) => key is Key.Snapshot or Key.PrintScreen;

    public static bool IsBindableKey(Key key) => key != Key.None &&
        !IsModifierKey(key) && key is not (Key.DeadCharProcessed or Key.ImeProcessed);

    public static bool IsAllowedInDialog(HotkeyGesture gesture, bool allowStandalonePrintScreen)
    {
        if (!IsBindableKey(gesture.Key)) return false;
        if (gesture.Modifiers != ModifierKeys.None) return true;
        return IsFunctionKey(gesture.Key) || (allowStandalonePrintScreen && IsPrintScreen(gesture.Key));
    }

    public string ToCanonicalString()
    {
        var parts = new List<string>(5);
        if (Modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (Modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(KeyName(Key));
        return string.Join('+', parts);
    }

    public string ToDisplayString()
    {
        var parts = new List<string>(5);
        if (Modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (Modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(KeyName(Key));
        return string.Join(" + ", parts);
    }

    public static HotkeyGesture FromKeyEvent(Key key, ModifierKeys modifiers)
    {
        Key effective = key == Key.System ? Key.None : key;
        return new HotkeyGesture(modifiers, effective);
    }

    public static bool TryParse(string? text, out HotkeyGesture gesture)
    {
        gesture = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var tokens = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0) return false;

        ModifierKeys mods = ModifierKeys.None;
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
                default:
                    if (key != Key.None || !KeyByName.TryGetValue(token, out Key parsed)) return false;
                    key = parsed;
                    break;
            }
        }

        var parsedGesture = new HotkeyGesture(mods, key);
        if (!parsedGesture.IsValid) return false;
        gesture = parsedGesture;
        return true;
    }

    public static string Display(string? canonical, string fallback = "Не назначена")
        => TryParse(canonical, out var g) ? g.ToDisplayString() : fallback;

    public static string KeyToDisplayName(Key key) => KeyName(key);

    public static bool TryParseKeyName(string? token, out Key key)
    {
        key = Key.None;
        if (string.IsNullOrWhiteSpace(token)) return false;
        return KeyByName.TryGetValue(token.Trim(), out key);
    }

    private static string KeyName(Key key) => key switch
    {
        Key.D0 => "0",
        Key.D1 => "1",
        Key.D2 => "2",
        Key.D3 => "3",
        Key.D4 => "4",
        Key.D5 => "5",
        Key.D6 => "6",
        Key.D7 => "7",
        Key.D8 => "8",
        Key.D9 => "9",
        Key.Back => "Backspace",
        Key.Return => "Enter",
        Key.Escape => "Esc",
        Key.Space => "Space",
        Key.Capital => "CapsLock",
        Key.Next => "PageDown",
        Key.Prior => "PageUp",
        Key.Snapshot or Key.PrintScreen => "PrintScreen",
        Key.OemPlus => "Plus",
        Key.OemMinus => "Minus",
        Key.OemComma => "Comma",
        Key.OemPeriod => "Period",
        Key.OemQuestion => "Slash",
        Key.OemSemicolon => "Semicolon",
        Key.OemQuotes => "Quotes",
        Key.OemOpenBrackets => "LeftBracket",
        Key.OemCloseBrackets => "RightBracket",
        Key.OemPipe => "Backslash",
        Key.OemTilde => "Tilde",
        _ => key.ToString(),
    };

    private static Dictionary<string, Key> BuildKeyMap()
    {
        var map = new Dictionary<string, Key>(System.StringComparer.OrdinalIgnoreCase);
        foreach (Key key in System.Enum.GetValues<Key>())
        {
            if (!IsBindableKey(key)) continue;
            map[KeyName(key)] = key;
            map[key.ToString()] = key;
        }
        map["PrintScreen"] = Key.Snapshot;
        map["PrntScrn"] = Key.Snapshot;
        map["PrtSc"] = Key.Snapshot;
        map["Enter"] = Key.Return;
        map["Esc"] = Key.Escape;
        return map;
    }
}
