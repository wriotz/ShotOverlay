using System;
using System.Collections.Generic;

namespace ShotOverlay.Models;

public sealed class AppData
{
    /// <summary>Версия схемы сохранённых настроек. 2 — Shift+S в 1.0.1; 3 — Alt+S в 1.1.0.</summary>
    public const int CurrentVersion = 3;

    // 0 у файлов старой версии, где поле отсутствует: так работает миграция.
    public int SettingsVersion { get; set; }
    public AppSettings Settings { get; set; } = new();
    public List<ScreenshotItem> Items { get; set; } = new();
    public List<NoteItem> Notes { get; set; } = new();
    public Guid? LastCaptureId { get; set; }
}
