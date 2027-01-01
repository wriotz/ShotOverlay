using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using ShotOverlay.Models;

namespace ShotOverlay.Services;

public sealed record HotkeyBinding(int Id, HotkeyGesture Gesture, string Label);

/// <summary>Глобальные горячие клавиши через RegisterHotKey и скрытое окно-приёмник сообщений.</summary>
public sealed class HotkeyManager : NativeWindow, IDisposable
{
    private List<HotkeyBinding> _active = new();
    private bool _suspended;
    private bool _disposed;

    public event Action<int>? Pressed;

    public HotkeyManager()
    {
        CreateHandle(new CreateParams { Caption = "ShotOverlay.Hotkeys" });
    }

    public IReadOnlyList<HotkeyBinding> Active => _active;
    public bool IsSuspended => _suspended;

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == NativeMethods.WM_HOTKEY)
        {
            try { Pressed?.Invoke(m.WParam.ToInt32()); }
            catch { /* обработчик не должен ронять цикл сообщений */ }
            return;
        }
        base.WndProc(ref m);
    }

    /// <summary>Временно снимает регистрацию всех клавиш (например, пока открыт диалог записи сочетания).</summary>
    public void Suspend()
    {
        if (_disposed || _suspended) return;
        UnregisterList(_active);
        _suspended = true;
    }

    /// <summary>Атомарно заменяет набор клавиш. При ошибке возвращает прежний набор и всегда выходит из режима паузы.</summary>
    public bool TryApply(IReadOnlyList<HotkeyBinding> desired, out string error)
    {
        if (_disposed) { error = "Менеджер горячих клавиш уже закрыт."; return false; }

        List<HotkeyBinding> old = _active;
        if (!_suspended) UnregisterList(old);
        _suspended = false;

        var duplicate = desired.GroupBy(b => b.Gesture).FirstOrDefault(g => g.Count() > 1);
        if (duplicate != null)
        {
            error = $"Сочетание {duplicate.Key.ToDisplayString()} уже используется другим действием.";
            Restore(old);
            return false;
        }

        var newlyRegistered = new List<HotkeyBinding>();
        foreach (HotkeyBinding binding in desired)
        {
            if (RegisterOne(binding))
            {
                newlyRegistered.Add(binding);
                continue;
            }

            UnregisterList(newlyRegistered);
            error = $"Не удалось занять сочетание {binding.Gesture.ToDisplayString()}. Возможно, его уже использует другая программа.";
            Restore(old);
            return false;
        }

        _active = desired.ToList();
        error = string.Empty;
        return true;
    }

    private void Restore(List<HotkeyBinding> old)
    {
        List<HotkeyBinding> registered = new();
        foreach (HotkeyBinding binding in old)
        {
            if (RegisterOne(binding)) registered.Add(binding);
        }
        _active = registered;
        _suspended = false;
    }

    private bool RegisterOne(HotkeyBinding binding)
    {
        if (!binding.Gesture.IsValid) return false;
        uint modifiers = (uint)binding.Gesture.Modifiers | NativeMethods.MOD_NOREPEAT;
        return NativeMethods.RegisterHotKey(Handle, binding.Id, modifiers, binding.Gesture.VirtualKey);
    }

    private void UnregisterList(IEnumerable<HotkeyBinding> bindings)
    {
        foreach (HotkeyBinding binding in bindings)
            NativeMethods.UnregisterHotKey(Handle, binding.Id);
    }

    /// <summary>Только для диагностики и тестов: имитирует WM_HOTKEY для зарегистрированного действия.</summary>
    public IntPtr HandleForTests => Handle;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (!_suspended) UnregisterList(_active);
        _active.Clear();
        if (Handle != IntPtr.Zero) DestroyHandle();
    }
}
