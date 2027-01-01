using System.Text.Json.Serialization;

namespace ShotOverlay.Models;

public sealed class AppSettings
{
    public const string DefaultCaptureHotkey = "Alt+S";
    public const string FallbackCaptureHotkey = "Ctrl+Alt+S";
    public const string DefaultEditorHotkey = "Alt+W";
    public const string DefaultHubHotkey = "Tab+A";
    public const string DefaultGalleryHotkey = "Tab+S";

    public string CaptureHotkey { get; set; } = DefaultCaptureHotkey;
    public string EditorHotkey { get; set; } = DefaultEditorHotkey;
    public string HubHotkey { get; set; } = DefaultHubHotkey;
    public string GalleryHotkey { get; set; } = DefaultGalleryHotkey;
    public bool StartWithWindows { get; set; }
    public bool ShowNotifications { get; set; } = true;
    public bool OpenEditorAfterCapture { get; set; }

    [JsonIgnore] public string CaptureDisplay => HotkeyGesture.Display(CaptureHotkey);
    [JsonIgnore] public string EditorDisplay => HotkeyGesture.Display(EditorHotkey);
    [JsonIgnore] public string HubDisplay => OverlayChord.Display(HubHotkey);
    [JsonIgnore] public string GalleryDisplay => OverlayChord.Display(GalleryHotkey);

    public AppSettings Clone() => new()
    {
        CaptureHotkey = CaptureHotkey,
        EditorHotkey = EditorHotkey,
        HubHotkey = HubHotkey,
        GalleryHotkey = GalleryHotkey,
        StartWithWindows = StartWithWindows,
        ShowNotifications = ShowNotifications,
        OpenEditorAfterCapture = OpenEditorAfterCapture,
    };
}
