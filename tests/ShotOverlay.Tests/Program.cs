using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Input;
using ShotOverlay.Models;
using ShotOverlay.Services;

namespace ShotOverlay.Tests;

internal static class Program
{
    private static int _passed;
    private static int _failed;
    private static readonly List<string> _tempRoots = new();

    [STAThread]
    public static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        Console.WriteLine("ShotOverlay — smoke-тесты");
        Console.WriteLine();

        Run("Горячие клавиши: разбор и формат", TestHotkeyParsing);
        Run("Сочетания оверлея: Tab, модификаторы, конфликты", TestOverlayChords);
        Run("Размер карточки: девять уровней", TestCardSize);
        Run("Заметки: хранение и прикреплённые скриншоты", TestNotes);
        Run("Хранилище: сохранение, загрузка, удаление", TestDataStore);
        Run("Хранилище: миграция настроек 1.0.0 / 1.0.1 → 1.1.0", TestSettingsMigration);
        Run("Хранилище: отсутствующий файл и повреждённый JSON", TestDataStoreRecovery);
        Run("Горячие клавиши: регистрация, конфликты, откат", TestHotkeyManager);

        CleanupTemp();
        Console.WriteLine();
        Console.WriteLine($"Итого: пройдено {_passed}, провалено {_failed}.");
        return _failed == 0 ? 0 : 1;
    }

    private static void Run(string title, Action test)
    {
        Console.WriteLine($"== {title} ==");
        try { test(); }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine("  FAIL  необработанное исключение: " + ex.GetType().Name + ": " + ex.Message);
            Console.WriteLine(ex.StackTrace);
        }
        Console.WriteLine();
    }

    private static void Check(bool condition, string name)
    {
        if (condition) { _passed++; Console.WriteLine("  OK    " + name); }
        else { _failed++; Console.WriteLine("  FAIL  " + name); }
    }

    private static string NewRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "ShotOverlaySmoke", Guid.NewGuid().ToString("N"));
        _tempRoots.Add(root);
        return root;
    }

    private static void CleanupTemp()
    {
        foreach (string root in _tempRoots)
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, true); }
            catch { /* временная папка */ }
        }
        _tempRoots.Clear();
    }

    // -----------------------------------------------------------------
    private static void TestHotkeyParsing()
    {
        Check(HotkeyGesture.TryParse("Alt+W", out HotkeyGesture altW) &&
              altW.Modifiers == ModifierKeys.Alt && altW.Key == Key.W,
            "Alt+W разбирается в Alt + W");
        Check(altW.ToCanonicalString() == "Alt+W" && altW.ToDisplayString() == "Alt + W",
            "Alt+W: каноническая и отображаемая запись");
        Check(altW.VirtualKey == 0x57, "Alt+W: виртуальный код клавиши W");
        Check(altW.IsValid && HotkeyGesture.IsAllowedInDialog(altW, false),
            "Alt+W допустимо для глобальной клавиши");

        Check(AppSettings.DefaultCaptureHotkey == "Alt+S" && AppSettings.DefaultEditorHotkey == "Alt+W",
            "Клавиша захвата по умолчанию — Alt+S, редактора — Alt+W");
        Check(HotkeyGesture.TryParse(AppSettings.DefaultCaptureHotkey, out HotkeyGesture defaultCapture) &&
              defaultCapture == new HotkeyGesture(ModifierKeys.Alt, Key.S) &&
              defaultCapture.ToDisplayString() == "Alt + S" && defaultCapture.VirtualKey == 0x53,
            "Alt+S: разбор, отображение «Alt + S» и виртуальный код S");
        Check(HotkeyGesture.TryParse(AppSettings.FallbackCaptureHotkey, out HotkeyGesture fallbackCapture) &&
              fallbackCapture == new HotkeyGesture(ModifierKeys.Control | ModifierKeys.Alt, Key.S),
            "Резервное сочетание захвата — Ctrl+Alt+S");

        Check(HotkeyGesture.TryParse("Shift+Ctrl+S", out HotkeyGesture normalized) &&
              normalized.ToCanonicalString() == "Ctrl+Shift+S",
            "Порядок модификаторов нормализуется: Shift+Ctrl+S → Ctrl+Shift+S");

        Check(HotkeyGesture.TryParse("Ctrl+Shift+1", out HotkeyGesture digit) &&
              digit.Key == Key.D1 && digit.ToDisplayString() == "Ctrl + Shift + 1",
            "Цифровая клавиша 1 отображается как «1», а не «D1»");
        Check(HotkeyGesture.TryParse("Ctrl+Shift+D1", out HotkeyGesture digitAlias) && digitAlias == digit,
            "Старая запись D1 совместима с новой 1");

        Check(HotkeyGesture.TryParse("PrintScreen", out HotkeyGesture printScreen) &&
              printScreen.Key == Key.Snapshot && printScreen.VirtualKey == 0x2C,
            "PrintScreen распознаётся как VK_SNAPSHOT (0x2C)");
        Check(HotkeyGesture.IsAllowedInDialog(printScreen, allowStandalonePrintScreen: true),
            "PrintScreen без модификаторов разрешён для захвата");
        Check(!HotkeyGesture.IsAllowedInDialog(printScreen, allowStandalonePrintScreen: false),
            "PrintScreen без модификаторов запрещён для редактора и личных клавиш");

        Check(HotkeyGesture.TryParse("Ctrl+Alt+Shift+Win+F12", out HotkeyGesture longGesture) &&
              longGesture.ToCanonicalString() == "Ctrl+Alt+Shift+Win+F12" &&
              HotkeyGesture.TryParse(longGesture.ToCanonicalString(), out HotkeyGesture roundTrip) &&
              roundTrip == longGesture,
            "Полное сочетание Ctrl+Alt+Shift+Win+F12 обратимо");

        string[] invalid = { "", "   ", "W", "Ctrl+", "Ctrl+Alt", "Ctrl+Shift+1+2", "Ctrl+Неизвестная", "Shift" };
        foreach (string text in invalid)
            Check(!HotkeyGesture.TryParse(text, out _), $"Некорректная запись отклонена: «{text}»");

        Check(!HotkeyGesture.IsAllowedInDialog(new HotkeyGesture(ModifierKeys.None, Key.A), true),
            "Одиночная буква без модификатора запрещена");
        Check(HotkeyGesture.IsAllowedInDialog(new HotkeyGesture(ModifierKeys.None, Key.F9), false),
            "Одиночная функциональная клавиша F9 разрешена");
        Check(HotkeyGesture.Display("Alt+W") == "Alt + W" && HotkeyGesture.Display(null) == "Не назначена",
            "Display возвращает читаемый текст и запасное значение");
    }

    // -----------------------------------------------------------------
    private static void TestOverlayChords()
    {
        Check(AppSettings.DefaultHubHotkey == "Tab+A" && AppSettings.DefaultGalleryHotkey == "Tab+S",
            "Центр — Tab+A, меню всех скриншотов — Tab+S по умолчанию");
        Check(OverlayChord.TryParse("Tab+A", out OverlayChord hub) && hub.IsValid &&
              hub.Tab && hub.Modifiers == ModifierKeys.None && hub.Key == Key.A,
            "Tab+A разбирается как удерживаемый Tab и клавиша A");
        Check(hub.ToCanonicalString() == "Tab+A" && hub.ToDisplayString() == "Tab + A",
            "Tab+A: каноническая и отображаемая запись");
        Check(OverlayChord.TryParse("Tab+Shift+Ctrl+S", out OverlayChord normalized) &&
              normalized.ToCanonicalString() == "Ctrl+Shift+Tab+S" &&
              normalized.ToDisplayString() == "Ctrl + Shift + Tab + S",
            "Порядок модификаторов с Tab нормализуется");
        Check(OverlayChord.TryParse("Ctrl+Alt+H", out OverlayChord custom) &&
              OverlayChord.TryParse(custom.ToCanonicalString(), out OverlayChord roundTrip) && roundTrip == custom,
            "Обычное сочетание без Tab сохраняется и читается обратно");
        Check(OverlayChord.TryParse("F9", out OverlayChord fKey) && fKey.IsValid && !fKey.Tab,
            "Отдельная F-клавиша допустима для центра и меню");
        Check(OverlayChord.TryParse("Tab+F9", out _) && !OverlayChord.TryParse("A", out _) &&
              !OverlayChord.TryParse("Tab", out _) && !OverlayChord.TryParse("Tab+Ctrl", out _) &&
              !OverlayChord.TryParse("Tab+A+S", out _),
            "Некорректные сочетания оверлея отклоняются");

        Check(new OverlayChord(ModifierKeys.Alt, true, Key.S).ConflictsWith(new HotkeyGesture(ModifierKeys.Alt, Key.S)) &&
              new OverlayChord(ModifierKeys.Alt, false, Key.S).ConflictsWith(new HotkeyGesture(ModifierKeys.Alt, Key.S)),
            "Tab + Alt + S конфликтует с глобальной Alt+S: удерживаемый Tab не отменяет её срабатывание");
        Check(!hub.ConflictsWith(new HotkeyGesture(ModifierKeys.Alt, Key.S)),
            "Tab+A не конфликтует с Alt+S");

        string root = NewRoot();
        Directory.CreateDirectory(Path.Combine(root, "screenshots"));
        File.WriteAllText(Path.Combine(root, "data.json"),
            "{\"Settings\":{\"CaptureHotkey\":\"Alt+S\",\"EditorHotkey\":\"Alt+W\",\"HubHotkey\":\"Ctrl+Alt+H\",\"GalleryHotkey\":\"Tab+G\"},\"Items\":[]}");
        var customStore = new DataStore(root);
        Check(customStore.Data.Settings.HubHotkey == "Ctrl+Alt+H" &&
              customStore.Data.Settings.GalleryHotkey == "Tab+G",
            "Настраиваемые клавиши центра и меню читаются из data.json");

        string rootConflict = NewRoot();
        Directory.CreateDirectory(Path.Combine(rootConflict, "screenshots"));
        File.WriteAllText(Path.Combine(rootConflict, "data.json"),
            "{\"Settings\":{\"CaptureHotkey\":\"Alt+S\",\"EditorHotkey\":\"Alt+W\",\"HubHotkey\":\"Tab+Alt+S\",\"GalleryHotkey\":\"Tab+A\"},\"Items\":[]}");
        var conflictStore = new DataStore(rootConflict);
        Check(conflictStore.Data.Settings.HubHotkey == "Tab+A" &&
              conflictStore.Data.Settings.GalleryHotkey == "Tab+S",
            "Конфликтующие клавиши оверлея из файла заменяются значениями по умолчанию");

        string rootLegacy = NewRoot();
        Directory.CreateDirectory(Path.Combine(rootLegacy, "screenshots"));
        File.WriteAllText(Path.Combine(rootLegacy, "data.json"),
            "{\"SettingsVersion\":3,\"Settings\":{\"CaptureHotkey\":\"Alt+S\",\"EditorHotkey\":\"Alt+W\"},\"Items\":[]}");
        var legacyStore = new DataStore(rootLegacy);
        Check(legacyStore.Data.Settings.HubHotkey == "Tab+A" && legacyStore.Data.Settings.GalleryHotkey == "Tab+S",
            "Старый data.json без новых полей получает Tab+A и Tab+S");
    }

    // -----------------------------------------------------------------
    private static void TestCardSize()
    {
        Check(CardSize.Normalize(0) == 1 && CardSize.Normalize(10) == 9 && CardSize.Normalize(6) == 6,
            "Уровень размера ограничивается диапазоном 1–9");

        double previous = 0;
        bool increasing = true;
        for (int level = CardSize.MinLevel; level <= CardSize.MaxLevel; level++)
        {
            double scale = CardSize.ScaleFor(level);
            if (scale <= previous) increasing = false;
            previous = scale;
        }
        Check(increasing && Math.Abs(CardSize.ScaleFor(CardSize.DefaultLevel) - 1.0) < 1e-9,
            "Все 9 уровней дают возрастающий масштаб, уровень 6 — исходный");
        Check(CardSize.ScaleFor(1) >= 0.45 && CardSize.ScaleFor(9) <= 1.5 &&
              CardSize.ScaleFor(9) / CardSize.ScaleFor(1) > 2.5,
            "Диапазон размеров: от компактной карточки до крупной");
    }

    // -----------------------------------------------------------------
    private static void TestNotes()
    {
        string root = NewRoot();
        var store = new DataStore(root);
        ScreenshotItem shot1, shot2;
        using (var a = new Bitmap(64, 48, PixelFormat.Format32bppRgb))
        using (var g = Graphics.FromImage(a)) { g.Clear(Color.DarkSlateBlue); shot1 = store.AddScreenshot(a, new Rectangle(0, 0, 64, 48)); }
        using (var b = new Bitmap(64, 48, PixelFormat.Format32bppRgb))
        using (var g = Graphics.FromImage(b)) { g.Clear(Color.Teal); shot2 = store.AddScreenshot(b, new Rectangle(0, 0, 64, 48)); }

        DateTime now = DateTime.Now;
        var first = new NoteItem
        {
            Text = "  Первая заметка  ",
            CreatedAt = now,
            UpdatedAt = now,
            AttachmentIds = new List<Guid> { shot1.Id, shot2.Id, Guid.NewGuid() },
        };
        var empty = new NoteItem { Text = "   ", CreatedAt = now.AddMinutes(-1) };
        var longNote = new NoteItem
        {
            Text = new string('x', NoteItem.MaxTextLength + 50),
            CreatedAt = now.AddMinutes(-5),
            UpdatedAt = now.AddMinutes(-5),
            AttachmentIds = new List<Guid> { shot2.Id, shot2.Id },
        };
        store.Data.Notes.Add(first);
        store.Data.Notes.Add(empty);
        store.Data.Notes.Add(longNote);
        store.Save();

        string json = File.ReadAllText(Path.Combine(root, "data.json"));
        Check(json.Contains("\"Notes\"") && json.Contains("AttachmentIds") && !json.Contains("AttachmentItems"),
            "Заметки и их привязки сохраняются в JSON без служебных списков");

        var reloaded = new DataStore(root);
        Check(reloaded.Data.Notes.Count == 2, "Пустая заметка пропускается при загрузке, остальные сохраняются");
        NoteItem loadedFirst = reloaded.Data.Notes[0];
        Check(loadedFirst.Text == "Первая заметка" && loadedFirst.AttachmentIds.Count == 2 &&
              loadedFirst.AttachmentIds[0] == shot1.Id && loadedFirst.AttachmentIds[1] == shot2.Id,
            "Текст заметки обрезается по краям, несуществующая привязка удаляется");
        Check(loadedFirst.AttachmentItems.Count == 2 && loadedFirst.AttachmentItems[0].Id == shot1.Id &&
              loadedFirst.AttachmentItems[1].Id == shot2.Id && loadedFirst.HasAttachments,
            "Прикреплённые скриншоты восстанавливаются как миниатюры заметки");
        NoteItem loadedLong = reloaded.Data.Notes[1];
        Check(loadedLong.Text.Length == NoteItem.MaxTextLength && loadedLong.AttachmentIds.Count == 1,
            "Длинный текст ограничивается, дубликаты привязок удаляются");

        reloaded.DeleteScreenshot(shot1);
        var afterDelete = new DataStore(root);
        Check(afterDelete.Data.Notes[0].AttachmentIds.Count == 1 && afterDelete.Data.Notes[0].AttachmentIds[0] == shot2.Id,
            "После удаления снимка его привязка к заметке исчезает при загрузке");
    }

    // -----------------------------------------------------------------
    private static void TestDataStore()
    {
        string root = NewRoot();
        var store = new DataStore(root);
        Check(store.IsFirstRun && store.Data.Items.Count == 0, "Новое хранилище: первый запуск, пустая библиотека");

        ScreenshotItem item;
        using (var source = new Bitmap(60, 40, PixelFormat.Format32bppRgb))
        {
            using (Graphics g = Graphics.FromImage(source)) g.Clear(Color.FromArgb(255, 200, 50, 90));
            item = store.AddScreenshot(source, new Rectangle(5, 4, 20, 12));
        }

        string path = store.GetImagePath(item);
        Check(File.Exists(path), "PNG-файл создан в папке screenshots");
        Check(item.ImageWidth == 20 && item.ImageHeight == 12, "Размеры обрезанного снимка: 20×12");
        Check(item.CardSizeLevel == CardSize.DefaultLevel, "Новый снимок получает размер карточки по умолчанию (6)");
        Check(item.Title == "" && item.Subtitle == "" && item.Caption == "" && !item.IsPinned && item.Hotkey == null,
            "Новый снимок: пустые подписи, не закреплён, без клавиши");
        Check(store.Data.LastCaptureId == item.Id && store.Data.Items[0] == item, "Снимок добавлен в начало библиотеки");

        using (var saved = new Bitmap(path))
        {
            Color c = saved.GetPixel(0, 0);
            Check(c.R == 200 && c.G == 50 && c.B == 90, "Содержимое PNG соответствует выбранной области");
        }

        item.Thumbnail = ImageLoader.Load(path);
        if (item.Thumbnail == null) Console.WriteLine("  ...   ImageLoader.LastError = " + ImageLoader.LastError);
        Check(item.Thumbnail is System.Windows.Media.Imaging.BitmapSource bitmap &&
              bitmap.PixelWidth == 20 && bitmap.PixelHeight == 12,
            "ImageLoader загружает PNG в память (20×12 пикселей)");

        item.Title = "Удачный момент";
        item.Subtitle = "Финальный раунд · счёт 2 : 1";
        item.Caption = "Ключевая развязка матча.";
        item.Hotkey = "Ctrl+Shift+D1";
        item.IsPinned = true;
        item.CardLeft = 111;
        item.CardTop = 222;
        item.CardSizeLevel = 9;
        store.Save();

        string json = File.ReadAllText(Path.Combine(root, "data.json"));
        Check(json.Contains("Удачный момент") && json.Contains("Финальный раунд"), "JSON сохраняет кириллицу в UTF-8");
        Check(!json.Contains("Thumbnail"), "Служебная миниатюра не попадает в JSON");

        var reloaded = new DataStore(root);
        Check(!reloaded.IsFirstRun && reloaded.Data.Items.Count == 1, "Повторная загрузка: один снимок");
        ScreenshotItem loaded = reloaded.Data.Items[0];
        Check(loaded.Title == "Удачный момент" && loaded.Subtitle == "Финальный раунд · счёт 2 : 1" &&
              loaded.Caption == "Ключевая развязка матча.", "Подписи восстановлены после перезапуска");
        Check(loaded.Hotkey == "Ctrl+Shift+1", "Горячая клавиша нормализована при загрузке");
        Check(loaded.IsPinned && loaded.CardLeft == 111 && loaded.CardTop == 222, "Закрепление и позиция карточки сохранены");
        Check(loaded.CardSizeLevel == 9, "Выбранный размер карточки сохраняется после перезапуска");
        Check(reloaded.Data.Settings.CaptureHotkey == "Alt+S" &&
              reloaded.Data.Settings.EditorHotkey == "Alt+W", "Настройки по умолчанию сохранены");
        Check(reloaded.Data.SettingsVersion == AppData.CurrentVersion, "Версия схемы настроек сохранена в data.json");
        Check(loaded.Thumbnail == null, "После загрузки миниатюра заполняется контроллером, а не хранилищем");
        Check(reloaded.StoreImageStillExists(loaded), "Файл изображения на месте после перезагрузки");

        reloaded.DeleteScreenshot(loaded);
        Check(reloaded.Data.Items.Count == 0 && reloaded.Data.LastCaptureId == null, "Удаление убирает запись и LastCaptureId");
        Check(!File.Exists(path), "Удаление убирает PNG-файл");
        Check(new DataStore(root).Data.Items.Count == 0, "После удаления пустая библиотека сохраняется на диске");
    }

    private static bool StoreImageStillExists(this DataStore store, ScreenshotItem item) => File.Exists(store.GetImagePath(item));

    // -----------------------------------------------------------------
    private static void TestSettingsMigration()
    {
        // Так выглядел data.json версии 1.0.0: поля SettingsVersion ещё нет, сохранён старый дефолт PrintScreen.
        string oldProfile = "{\n  \"Settings\": {\n    \"CaptureHotkey\": \"PrintScreen\",\n    \"EditorHotkey\": \"Alt+W\",\n    \"StartWithWindows\": true,\n    \"ShowNotifications\": true,\n    \"OpenEditorAfterCapture\": false\n  },\n  \"Items\": []\n}";
        string rootOld = NewRoot();
        Directory.CreateDirectory(Path.Combine(rootOld, "screenshots"));
        File.WriteAllText(Path.Combine(rootOld, "data.json"), oldProfile, new UTF8Encoding(false));

        var migrated = new DataStore(rootOld);
        Check(migrated.Data.Settings.CaptureHotkey == "Alt+S" &&
              migrated.Data.Settings.EditorHotkey == "Alt+W" &&
              migrated.Data.Settings.StartWithWindows,
            "Профиль 1.0.0: PrintScreen → Alt+S, остальные настройки сохранены");
        Check(migrated.Data.SettingsVersion == AppData.CurrentVersion, "Миграция выставляет версию схемы настроек");

        string savedJson = File.ReadAllText(Path.Combine(rootOld, "data.json"));
        Check(savedJson.Contains("\"CaptureHotkey\": \"Alt+S\"") &&
              savedJson.Contains("\"StartWithWindows\": true") &&
              savedJson.Contains("\"SettingsVersion\": 3"),
            "Результат миграции сразу записан в data.json");

        migrated.Data.Settings.CaptureHotkey = "PrintScreen";
        migrated.Save();
        var afterExplicitChoice = new DataStore(rootOld);
        Check(afterExplicitChoice.Data.Settings.CaptureHotkey == "PrintScreen",
            "Явно выбранный PrintScreen после миграции не перезаписывается");

        string customProfile = "{\"Settings\":{\"CaptureHotkey\":\"Ctrl+Shift+D1\",\"EditorHotkey\":\"Alt+W\"},\"Items\":[]}";
        string rootCustom = NewRoot();
        Directory.CreateDirectory(Path.Combine(rootCustom, "screenshots"));
        File.WriteAllText(Path.Combine(rootCustom, "data.json"), customProfile, new UTF8Encoding(false));
        var custom = new DataStore(rootCustom);
        Check(custom.Data.Settings.CaptureHotkey == "Ctrl+Shift+1" &&
              custom.Data.SettingsVersion == AppData.CurrentVersion,
            "Старый профиль с другой клавишей захвата сохраняет её (и нормализует запись)");

        // Профиль 1.0.1: SettingsVersion = 2, сохранён дефолт Shift+S.
        string profile101 = "{\"SettingsVersion\":2,\"Settings\":{\"CaptureHotkey\":\"Shift+S\",\"EditorHotkey\":\"Alt+W\",\"StartWithWindows\":true,\"ShowNotifications\":true,\"OpenEditorAfterCapture\":false},\"Items\":[]}";
        string root101 = NewRoot();
        Directory.CreateDirectory(Path.Combine(root101, "screenshots"));
        File.WriteAllText(Path.Combine(root101, "data.json"), profile101, new UTF8Encoding(false));
        var from101 = new DataStore(root101);
        Check(from101.Data.Settings.CaptureHotkey == "Alt+S" &&
              from101.Data.Settings.StartWithWindows &&
              from101.Data.SettingsVersion == AppData.CurrentVersion,
            "Профиль 1.0.1: Shift+S → Alt+S, автозапуск сохранён");

        from101.Data.Settings.CaptureHotkey = "Shift+S";
        from101.Save();
        var explicitShift = new DataStore(root101);
        Check(explicitShift.Data.Settings.CaptureHotkey == "Shift+S" &&
              explicitShift.Data.SettingsVersion == AppData.CurrentVersion,
            "Явно выбранный Shift+S в профиле версии 3 не перезаписывается");
    }

    // -----------------------------------------------------------------
    private static void TestDataStoreRecovery()
    {
        string rootMissing = NewRoot();
        var storeMissing = new DataStore(rootMissing);
        ScreenshotItem item;
        using (var bmp = new Bitmap(30, 20, PixelFormat.Format32bppRgb))
        using (Graphics g = Graphics.FromImage(bmp)) { g.Clear(Color.Teal); item = storeMissing.AddScreenshot(bmp, new Rectangle(0, 0, 30, 20)); }
        File.Delete(storeMissing.GetImagePath(item));
        var afterMissing = new DataStore(rootMissing);
        Check(afterMissing.Data.Items.Count == 0, "Снимок без файла изображения пропускается при загрузке");

        string rootCorrupt = NewRoot();
        var storeCorrupt = new DataStore(rootCorrupt);
        storeCorrupt.Save();
        File.WriteAllText(Path.Combine(rootCorrupt, "data.json"), "{ это не json", Encoding.UTF8);
        DataStore afterCorrupt = null!;
        Exception? error = null;
        try { afterCorrupt = new DataStore(rootCorrupt); } catch (Exception ex) { error = ex; }
        Check(error == null, "Повреждённый data.json не роняет приложение");
        Check(afterCorrupt != null && afterCorrupt.Data.Items.Count == 0 && afterCorrupt.Data.Settings.EditorHotkey == "Alt+W",
            "После повреждения используются настройки по умолчанию");
        Check(Directory.GetFiles(rootCorrupt, "data.corrupt-*.json").Length == 1, "Повреждённый файл сохранён как резервная копия");

        string rootInvalid = NewRoot();
        Directory.CreateDirectory(Path.Combine(rootInvalid, "screenshots"));
        File.WriteAllText(Path.Combine(rootInvalid, "data.json"), "{\"Settings\":{\"CaptureHotkey\":\"W\",\"EditorHotkey\":\"Ctrl+\"},\"Items\":[]}");
        var afterInvalid = new DataStore(rootInvalid);
        Check(afterInvalid.Data.Settings.CaptureHotkey == "Alt+S" &&
              afterInvalid.Data.Settings.EditorHotkey == "Alt+W", "Некорректные клавиши из файла заменяются значениями по умолчанию");
    }

    // -----------------------------------------------------------------
    private static void TestHotkeyManager()
    {
        HotkeyGesture g1 = Parse("Ctrl+Alt+Shift+F11");
        HotkeyGesture g2 = Parse("Ctrl+Alt+Shift+F10");
        using var m1 = new HotkeyManager();
        int received100 = 0, received101 = 0;
        m1.Pressed += id => { if (id == 100) received100++; else if (id == 101) received101++; };

        bool applied1 = m1.TryApply(new[] { new HotkeyBinding(100, g1, "тест-1") }, out string error1);
        Check(applied1, "Ctrl+Alt+Shift+F11 зарегистрирована" + (applied1 ? "" : ": " + error1));
        SendHotkey(m1, 100);
        Check(received100 == 1, "WM_HOTKEY доставляется обработчику");

        using (var m2 = new HotkeyManager())
        {
            bool conflict = m2.TryApply(new[] { new HotkeyBinding(200, g1, "конфликт") }, out string conflictError);
            Check(!conflict && conflictError.Length > 0, "Занятое сочетание не регистрируется второй раз");
            Check(m2.Active.Count == 0, "После конфликта у второго менеджера нет активных клавиш");

            bool applied2 = m2.TryApply(new[] { new HotkeyBinding(200, g2, "тест-2") }, out string error2);
            Check(applied2, "Второй менеджер занимает Ctrl+Alt+Shift+F10" + (applied2 ? "" : ": " + error2));

            bool mixed = m1.TryApply(new[]
            {
                new HotkeyBinding(100, g1, "тест-1"),
                new HotkeyBinding(101, g2, "занято"),
            }, out string mixedError);
            Check(!mixed && mixedError.Length > 0, "Ошибка регистрации одного сочетания отменяет всю операцию");
            Check(m1.Active.Count == 1 && m1.Active[0].Id == 100 && m1.Active[0].Gesture == g1,
                "После ошибки восстановлен прежний набор клавиш");
            SendHotkey(m1, 100);
            Check(received100 == 2, "Восстановленная клавиша продолжает срабатывать");
        }

        bool duplicate = m1.TryApply(new[]
        {
            new HotkeyBinding(100, g1, "дубль-1"),
            new HotkeyBinding(101, g1, "дубль-2"),
        }, out string duplicateError);
        Check(!duplicate && duplicateError.Contains("уже используется"), "Дубликат сочетания отклоняется с понятной ошибкой");
        SendHotkey(m1, 100);
        Check(received100 == 3 && received101 == 0, "После дубликата старая клавиша активна, новая — нет");

        m1.Suspend();
        Check(m1.IsSuspended, "Suspend снимает регистрацию");
        bool afterSuspend = m1.TryApply(new[] { new HotkeyBinding(100, g2, "новый") }, out string error3);
        Check(afterSuspend && !m1.IsSuspended && m1.Active[0].Gesture == g2,
            "TryApply из режима паузы регистрирует новый набор" + (afterSuspend ? "" : ": " + error3));
        SendHotkey(m1, 100);
        Check(received100 == 4, "Новая клавиша срабатывает после замены");
    }

    private static HotkeyGesture Parse(string text)
    {
        if (!HotkeyGesture.TryParse(text, out HotkeyGesture gesture))
            throw new InvalidOperationException("Не удалось разобрать тестовое сочетание " + text);
        return gesture;
    }

    private static void SendHotkey(HotkeyManager manager, int id)
    {
        NativeMethods.SendMessage(manager.HandleForTests, (uint)NativeMethods.WM_HOTKEY, new IntPtr(id), IntPtr.Zero);
    }
}
