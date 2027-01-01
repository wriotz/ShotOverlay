using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using ShotOverlay.Models;

namespace ShotOverlay.Services;

/// <summary>Хранит настройки, метаданные снимков и PNG-файлы в одной папке данных.</summary>
public sealed class DataStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly object _saveLock = new();
    private readonly object _logLock = new();
    private bool _needsSaveAfterLoad;

    public string RootDir { get; }
    public string ImagesDir { get; }
    public string LogsDir { get; }
    public string DataFile { get; }
    public string LogFile { get; }
    public AppData Data { get; private set; } = new();
    public bool IsFirstRun { get; private set; }

    public DataStore(string? rootOverride = null)
    {
        string root = !string.IsNullOrWhiteSpace(rootOverride)
            ? Path.GetFullPath(rootOverride)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ShotOverlay");
        RootDir = root;
        ImagesDir = Path.Combine(root, "screenshots");
        LogsDir = Path.Combine(root, "logs");
        DataFile = Path.Combine(root, "data.json");
        LogFile = Path.Combine(LogsDir, "app.log");
        Directory.CreateDirectory(RootDir);
        Directory.CreateDirectory(ImagesDir);
        Directory.CreateDirectory(LogsDir);
        Load();
        if (_needsSaveAfterLoad)
        {
            _needsSaveAfterLoad = false;
            try { Save(); }
            catch (Exception ex) { Log("Не удалось сохранить миграцию настроек: " + ex.Message); }
        }
    }

    public string GetImagePath(ScreenshotItem item) => Path.Combine(ImagesDir, item.ImageFile);

    public void Log(string message)
    {
        try
        {
            lock (_logLock)
            {
                Directory.CreateDirectory(LogsDir);
                var info = new FileInfo(LogFile);
                if (info.Exists && info.Length > 1_500_000)
                {
                    string old = LogFile + ".old";
                    File.Move(LogFile, old, true);
                }
                File.AppendAllText(LogFile, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}{Environment.NewLine}", Encoding.UTF8);
            }
        }
        catch
        {
            // Журнал не должен влиять на работу приложения.
        }
    }

    private void Load()
    {
        IsFirstRun = !File.Exists(DataFile);
        if (IsFirstRun)
        {
            Data = new AppData { SettingsVersion = AppData.CurrentVersion };
            Log($"Первый запуск. Папка данных: {RootDir}");
            return;
        }

        try
        {
            string json = File.ReadAllText(DataFile, Encoding.UTF8);
            AppData loaded = JsonSerializer.Deserialize<AppData>(json, JsonOptions) ?? new AppData();
            IsFirstRun = false;
            Data = Normalize(loaded);
            Log($"Данные загружены: снимков — {Data.Items.Count}.");
        }
        catch (JsonException ex)
        {
            Data = new AppData { SettingsVersion = AppData.CurrentVersion };
            IsFirstRun = false;
            string backup = Path.Combine(RootDir, $"data.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            try { File.Copy(DataFile, backup, true); } catch { /* ignore */ }
            Log($"Файл данных повреждён, создана резервная копия {Path.GetFileName(backup)}: {ex.Message}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Data = new AppData { SettingsVersion = AppData.CurrentVersion };
            IsFirstRun = false;
            Log($"Не удалось прочитать данные: {ex.Message}");
        }
    }

    private AppData Normalize(AppData loaded)
    {
        loaded.Settings ??= new AppSettings();
        loaded.Items ??= new List<ScreenshotItem>();

        if (!HotkeyGesture.TryParse(loaded.Settings.CaptureHotkey, out var capture) ||
            !HotkeyGesture.IsAllowedInDialog(capture, allowStandalonePrintScreen: true))
            loaded.Settings.CaptureHotkey = AppSettings.DefaultCaptureHotkey;
        else
            loaded.Settings.CaptureHotkey = capture.ToCanonicalString();
        if (!HotkeyGesture.TryParse(loaded.Settings.EditorHotkey, out var editor) ||
            !HotkeyGesture.IsAllowedInDialog(editor, allowStandalonePrintScreen: false))
            loaded.Settings.EditorHotkey = AppSettings.DefaultEditorHotkey;
        else
            loaded.Settings.EditorHotkey = editor.ToCanonicalString();

        // Одноразовая миграция старых значений по умолчанию:
        // 1.0.0 (SettingsVersion < 2) — PrintScreen, 1.0.1 (SettingsVersion < 3) — Shift+S.
        // Явный выбор пользователя в файлах с SettingsVersion >= 3 не трогаем.
        if (loaded.SettingsVersion < AppData.CurrentVersion &&
            loaded.Settings.CaptureHotkey is "PrintScreen" or "Shift+S")
            loaded.Settings.CaptureHotkey = AppSettings.DefaultCaptureHotkey;
        if (loaded.SettingsVersion < AppData.CurrentVersion)
        {
            loaded.SettingsVersion = AppData.CurrentVersion;
            _needsSaveAfterLoad = true;
        }

        var seenIds = new HashSet<Guid>();
        var valid = new List<ScreenshotItem>();
        foreach (ScreenshotItem item in loaded.Items)
        {
            if (item == null) continue;
            if (item.Id == Guid.Empty) item.Id = Guid.NewGuid();
            if (!seenIds.Add(item.Id)) continue;

            string fileName = Path.GetFileName(item.ImageFile ?? string.Empty);
            if (string.IsNullOrWhiteSpace(fileName) || !File.Exists(Path.Combine(ImagesDir, fileName)))
            {
                Log($"Снимок {item.Id} пропущен: файл изображения не найден.");
                continue;
            }
            item.ImageFile = fileName;
            item.CardSizeLevel = CardSize.Normalize(item.CardSizeLevel);
            item.Title = TrimLength(item.Title, 80);
            item.Subtitle = TrimLength(item.Subtitle, 140);
            item.Caption = TrimLength(item.Caption, 700);

            if (!string.IsNullOrWhiteSpace(item.Hotkey))
            {
                if (HotkeyGesture.TryParse(item.Hotkey, out var gesture) &&
                    HotkeyGesture.IsAllowedInDialog(gesture, allowStandalonePrintScreen: false))
                    item.Hotkey = gesture.ToCanonicalString();
                else
                    item.Hotkey = null;
            }
            valid.Add(item);
        }

        loaded.Items = valid.OrderByDescending(i => i.CreatedAt).ToList();
        if (loaded.LastCaptureId is Guid last && valid.All(i => i.Id != last))
            loaded.LastCaptureId = loaded.Items.FirstOrDefault()?.Id;

        // Заметки: пустые пропускаем, привязки к несуществующим снимкам удаляем.
        loaded.Notes ??= new List<NoteItem>();
        var itemIds = valid.Select(i => i.Id).ToHashSet();
        var notes = new List<NoteItem>();
        var seenNotes = new HashSet<Guid>();
        foreach (NoteItem? note in loaded.Notes)
        {
            if (note == null) continue;
            if (note.Id == Guid.Empty) note.Id = Guid.NewGuid();
            if (!seenNotes.Add(note.Id)) continue;
            note.Text = TrimLength((note.Text ?? string.Empty).Trim(), NoteItem.MaxTextLength);
            if (string.IsNullOrWhiteSpace(note.Text)) continue;
            note.AttachmentIds = (note.AttachmentIds ?? new List<Guid>()).Where(itemIds.Contains).Distinct().ToList();
            note.AttachmentItems = note.AttachmentIds.Select(id => valid.FirstOrDefault(i => i.Id == id)).Where(i => i != null).Cast<ScreenshotItem>().ToList();
            if (note.CreatedAt == default) note.CreatedAt = DateTime.Now;
            if (note.UpdatedAt == default) note.UpdatedAt = note.CreatedAt;
            notes.Add(note);
        }
        loaded.Notes = notes.OrderByDescending(n => n.CreatedAt).ToList();

        // Клавиши центра оверлея и меню всех скриншотов: проверяем формат и конфликты.
        OverlayChord.TryParse(AppSettings.DefaultHubHotkey, out OverlayChord defaultHub);
        OverlayChord.TryParse(AppSettings.DefaultGalleryHotkey, out OverlayChord defaultGallery);
        if (!OverlayChord.TryParse(loaded.Settings.HubHotkey, out OverlayChord hub)) hub = defaultHub;
        if (!OverlayChord.TryParse(loaded.Settings.GalleryHotkey, out OverlayChord gallery)) gallery = defaultGallery;

        HotkeyGesture.TryParse(loaded.Settings.CaptureHotkey, out HotkeyGesture captureGesture);
        HotkeyGesture.TryParse(loaded.Settings.EditorHotkey, out HotkeyGesture editorGesture);
        var itemGestures = new List<HotkeyGesture>();
        foreach (ScreenshotItem item in loaded.Items)
            if (HotkeyGesture.TryParse(item.Hotkey, out HotkeyGesture itemGesture) && itemGesture.IsValid)
                itemGestures.Add(itemGesture);

        bool OverlayConflicts(OverlayChord chord) => chord.ConflictsWith(captureGesture) || chord.ConflictsWith(editorGesture) || itemGestures.Any(chord.ConflictsWith);
        if (OverlayConflicts(hub)) hub = defaultHub;
        if (OverlayConflicts(gallery) || gallery == hub) gallery = defaultGallery;
        loaded.Settings.HubHotkey = hub.ToCanonicalString();
        loaded.Settings.GalleryHotkey = gallery.ToCanonicalString();
        return loaded;
    }

    private static string TrimLength(string? value, int max)
    {
        value ??= string.Empty;
        return value.Length <= max ? value : value[..max];
    }

    public void Save()
    {
        lock (_saveLock)
        {
            try
            {
                string json = JsonSerializer.Serialize(Data, JsonOptions);
                string temp = DataFile + ".tmp";
                File.WriteAllText(temp, json, new UTF8Encoding(false));
                File.Move(temp, DataFile, overwrite: true);
            }
            catch (Exception ex)
            {
                Log($"Ошибка сохранения данных: {ex.Message}");
                throw;
            }
        }
    }

    /// <summary>Вырезает область из общего снимка виртуального экрана, сохраняет PNG и добавляет запись в библиотеку.</summary>
    public ScreenshotItem AddScreenshot(Bitmap fullVirtualScreen, Rectangle region)
    {
        region.Intersect(new Rectangle(0, 0, fullVirtualScreen.Width, fullVirtualScreen.Height));
        if (region.Width < 1 || region.Height < 1)
            throw new ArgumentException("Область снимка пуста.", nameof(region));

        var now = DateTime.Now;
        var item = new ScreenshotItem
        {
            Id = Guid.NewGuid(),
            CreatedAt = now,
            UpdatedAt = now,
            ImageWidth = region.Width,
            ImageHeight = region.Height,
        };
        item.ImageFile = item.Id.ToString("N") + ".png";
        string path = GetImagePath(item);

        try
        {
            using (Bitmap cropped = fullVirtualScreen.Clone(region, PixelFormat.Format24bppRgb))
                cropped.Save(path, ImageFormat.Png);
        }
        catch
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { /* ignore */ }
            throw;
        }

        Data.Items.Insert(0, item);
        Data.LastCaptureId = item.Id;
        Save();
        Log($"Скриншот сохранён: {item.ImageFile}, {item.ImageWidth}×{item.ImageHeight}.");
        return item;
    }

    public void DeleteScreenshot(ScreenshotItem item)
    {
        Data.Items.Remove(item);
        if (Data.LastCaptureId == item.Id)
            Data.LastCaptureId = Data.Items.FirstOrDefault()?.Id;
        string path = GetImagePath(item);
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) { Log($"Не удалось удалить файл {item.ImageFile}: {ex.Message}"); }
        Save();
        Log($"Скриншот удалён: {item.Id}.");
    }
}
