using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using ShotOverlay.Models;
using ShotOverlay.Views;

namespace ShotOverlay.Services;

/// <summary>Управляет временной карточкой (по горячей клавише) и закреплёнными карточками (по одной на снимок).</summary>
public sealed class CardManager : IDisposable
{
    private readonly AppController _controller;
    private readonly Dictionary<Guid, CardWindow> _pinned = new();
    private CardWindow? _preview;
    private bool _disposed;

    public CardManager(AppController controller)
    {
        _controller = controller;
    }

    public int PinnedCount => _pinned.Count;
    public bool HasPreview => _preview != null;
    public bool HasPinnedWindow(Guid itemId) => _pinned.ContainsKey(itemId);
    public CardWindow? GetPinnedWindow(Guid itemId) => _pinned.TryGetValue(itemId, out CardWindow? window) ? window : null;

    public void SyncAllFromData()
    {
        if (_disposed) return;
        var wanted = _controller.Data.Items.Where(i => i.IsPinned).Select(i => i.Id).ToHashSet();
        foreach (Guid id in _pinned.Keys.ToList())
            if (!wanted.Contains(id)) ClosePinned(id);

        foreach (ScreenshotItem item in _controller.Data.Items)
            if (item.IsPinned) EnsurePinned(item);
    }

    public void SyncPinned(ScreenshotItem item)
    {
        if (_disposed) return;
        if (item.IsPinned) EnsurePinned(item);
        else ClosePinned(item.Id);
    }

    public void EnsurePinned(ScreenshotItem item)
    {
        if (_disposed || !item.IsPinned) return;
        if (_pinned.TryGetValue(item.Id, out CardWindow? existing))
        {
            if (existing.IsLoaded)
            {
                existing.UpdateContent();
                WindowPlacement.BringToFront(existing);
                return;
            }
            ClosePinned(item.Id);
        }

        ImageSource? image = LoadImage(item);
        if (image == null)
        {
            _controller.Store.Log($"Не удалось открыть изображение для закреплённой карточки {item.Id}.");
            return;
        }

        var window = new CardWindow(_controller, item, image, pinnedWindow: true, cascadeIndex: _pinned.Count);
        window.CloseRequested += OnCloseRequested;
        window.Closed += OnPinnedClosed;
        _pinned[item.Id] = window;
        window.Show();
        WindowPlacement.ShowNoActivate(window);
    }

    public void ToggleByHotkey(ScreenshotItem item)
    {
        if (item.IsPinned)
        {
            EnsurePinned(item);
            if (_pinned.TryGetValue(item.Id, out CardWindow? pinnedWindow))
                WindowPlacement.BringToFront(pinnedWindow);
            return;
        }

        if (_preview != null && _preview.Item.Id == item.Id)
            ClosePreview();
        else
            ShowPreview(item);
    }

    public void ShowPreview(ScreenshotItem item)
    {
        if (_disposed) return;
        if (item.IsPinned)
        {
            EnsurePinned(item);
            if (_pinned.TryGetValue(item.Id, out CardWindow? pinnedWindow))
                WindowPlacement.BringToFront(pinnedWindow);
            return;
        }

        if (_preview != null && _preview.Item.Id == item.Id)
        {
            WindowPlacement.BringToFront(_preview);
            return;
        }

        ClosePreview();
        ImageSource? image = LoadImage(item);
        if (image == null)
        {
            _controller.Store.Log($"Не удалось открыть изображение для предпросмотра {item.Id}.");
            return;
        }

        var window = new CardWindow(_controller, item, image, pinnedWindow: false, cascadeIndex: 0);
        window.CloseRequested += OnCloseRequested;
        window.Closed += OnPreviewClosed;
        _preview = window;
        window.Show();
        WindowPlacement.ShowNoActivate(window);
    }

    public void ClosePreview(Guid? onlyIfItem = null)
    {
        if (_preview == null) return;
        if (onlyIfItem is Guid id && _preview.Item.Id != id) return;
        CardWindow window = _preview;
        _preview = null;
        window.CloseRequested -= OnCloseRequested;
        window.Closed -= OnPreviewClosed;
        window.Close();
    }

    public void ClosePinned(Guid itemId)
    {
        if (!_pinned.TryGetValue(itemId, out CardWindow? window)) return;
        _pinned.Remove(itemId);
        window.CloseRequested -= OnCloseRequested;
        window.Closed -= OnPinnedClosed;
        window.Close();
    }

    public void CloseForItem(Guid itemId)
    {
        ClosePreview(itemId);
        ClosePinned(itemId);
    }

    public void RefreshItem(ScreenshotItem item)
    {
        if (_pinned.TryGetValue(item.Id, out CardWindow? pinnedWindow))
            pinnedWindow.UpdateContent();
        if (_preview != null && _preview.Item.Id == item.Id)
            _preview.UpdateContent();
    }

    /// <summary>Меняет размер закреплённой карточки снимка. Возвращает false, если снимок не закреплён.</summary>
    public bool ResizePinnedCard(ScreenshotItem item, int level)
    {
        if (_disposed || !_pinned.TryGetValue(item.Id, out CardWindow? window)) return false;
        window.SetSizeLevel(level, showBadge: true);
        return true;
    }

    private ImageSource? LoadImage(ScreenshotItem item) => ImageLoader.Load(_controller.Store.GetImagePath(item));

    private void OnCloseRequested(CardWindow window)
    {
        if (window.IsPinnedWindow)
        {
            _controller.TogglePinned(window.Item, null);
        }
        else if (ReferenceEquals(_preview, window))
        {
            ClosePreview(window.Item.Id);
        }
    }

    private void OnPinnedClosed(object? sender, EventArgs e)
    {
        if (sender is not CardWindow window) return;
        window.Closed -= OnPinnedClosed;
        window.CloseRequested -= OnCloseRequested;
        if (_pinned.TryGetValue(window.Item.Id, out CardWindow? stored) && ReferenceEquals(stored, window))
            _pinned.Remove(window.Item.Id);
    }

    private void OnPreviewClosed(object? sender, EventArgs e)
    {
        if (sender is not CardWindow window) return;
        window.Closed -= OnPreviewClosed;
        window.CloseRequested -= OnCloseRequested;
        if (ReferenceEquals(_preview, window)) _preview = null;
    }

    public void CloseAll()
    {
        ClosePreview();
        foreach (Guid id in _pinned.Keys.ToList())
            ClosePinned(id);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CloseAll();
    }
}
