using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace ShotOverlay.Models;

/// <summary>Заметка оверлея. Не зависит от снимков, но может иметь прикреплённые скриншоты (маленькие миниатюры).</summary>
public sealed class NoteItem : INotifyPropertyChanged
{
    public const int MaxTextLength = 800;

    private string _text = string.Empty;
    private List<ScreenshotItem> _attachmentItems = new();

    public Guid Id { get; set; } = Guid.NewGuid();

    public string Text
    {
        get => _text;
        set { if (Set(ref _text, value ?? string.Empty)) OnPropertyChanged(nameof(HasText)); }
    }

    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
    public List<Guid> AttachmentIds { get; set; } = new();

    [JsonIgnore]
    public List<ScreenshotItem> AttachmentItems
    {
        get => _attachmentItems;
        set
        {
            _attachmentItems = value ?? new List<ScreenshotItem>();
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasAttachments));
            OnPropertyChanged(nameof(AttachmentCount));
        }
    }

    [JsonIgnore] public bool HasAttachments => _attachmentItems.Count > 0;
    [JsonIgnore] public int AttachmentCount => _attachmentItems.Count;
    [JsonIgnore] public bool HasText => !string.IsNullOrWhiteSpace(_text);
    [JsonIgnore] public string DateDisplay => CreatedAt.ToString("dd.MM.yyyy · HH:mm");

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
