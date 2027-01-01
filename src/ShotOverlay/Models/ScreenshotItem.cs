using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using System.Windows.Media;

namespace ShotOverlay.Models;

public sealed class ScreenshotItem : INotifyPropertyChanged
{
    private string _title = string.Empty;
    private string _subtitle = string.Empty;
    private string _caption = string.Empty;
    private string? _hotkey;
    private bool _isPinned;
    private ImageSource? _thumbnail;

    public Guid Id { get; set; } = Guid.NewGuid();
    public string ImageFile { get; set; } = string.Empty;
    public int ImageWidth { get; set; }
    public int ImageHeight { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
    public double? CardLeft { get; set; }
    public double? CardTop { get; set; }
    /// <summary>Уровень размера карточки: 1 — минимальный, 9 — максимальный, 6 — исходный.</summary>
    public int CardSizeLevel { get; set; } = CardSize.DefaultLevel;

    public string Title
    {
        get => _title;
        set { if (Set(ref _title, value ?? string.Empty)) RaiseDerived(); }
    }

    public string Subtitle
    {
        get => _subtitle;
        set { if (Set(ref _subtitle, value ?? string.Empty)) RaiseDerived(); }
    }

    public string Caption
    {
        get => _caption;
        set { if (Set(ref _caption, value ?? string.Empty)) RaiseDerived(); }
    }

    public string? Hotkey
    {
        get => _hotkey;
        set
        {
            if (Set(ref _hotkey, string.IsNullOrWhiteSpace(value) ? null : value))
            {
                OnPropertyChanged(nameof(HasHotkey));
                OnPropertyChanged(nameof(HotkeyDisplay));
            }
        }
    }

    public bool IsPinned
    {
        get => _isPinned;
        set { if (Set(ref _isPinned, value)) OnPropertyChanged(nameof(PinLabel)); }
    }

    [JsonIgnore] public ImageSource? Thumbnail { get => _thumbnail; set => Set(ref _thumbnail, value); }
    [JsonIgnore] public bool HasHotkey => !string.IsNullOrWhiteSpace(Hotkey);
    [JsonIgnore] public string HotkeyDisplay => HotkeyGesture.Display(Hotkey);
    [JsonIgnore] public string TitleOrPlaceholder => string.IsNullOrWhiteSpace(Title) ? "Без заголовка" : Title;
    [JsonIgnore] public string SubtitleOrPlaceholder => string.IsNullOrWhiteSpace(Subtitle) ? "Добавьте подзаголовок…" : Subtitle;
    [JsonIgnore] public string CaptionOrPlaceholder => string.IsNullOrWhiteSpace(Caption) ? "Добавьте подпись…" : Caption;
    [JsonIgnore] public string DateDisplay => CreatedAt.ToString("dd.MM.yyyy · HH:mm");
    [JsonIgnore] public string SizeDisplay => ImageWidth > 0 && ImageHeight > 0 ? $"{ImageWidth} × {ImageHeight}" : "Изображение";
    [JsonIgnore] public string PinLabel => IsPinned ? "Закреплено" : "Не закреплено";
    [JsonIgnore] public bool HasAnyText => !string.IsNullOrWhiteSpace(Title) || !string.IsNullOrWhiteSpace(Subtitle) || !string.IsNullOrWhiteSpace(Caption);

    public event PropertyChangedEventHandler? PropertyChanged;

    public void RefreshTextBindings() => RaiseDerived();

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void RaiseDerived()
    {
        OnPropertyChanged(nameof(TitleOrPlaceholder));
        OnPropertyChanged(nameof(SubtitleOrPlaceholder));
        OnPropertyChanged(nameof(CaptionOrPlaceholder));
        OnPropertyChanged(nameof(HasAnyText));
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
