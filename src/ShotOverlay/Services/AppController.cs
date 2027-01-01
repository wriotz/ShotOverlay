using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using ShotOverlay.Models;
using ShotOverlay.Views;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;
using WpfInput = System.Windows.Input;

namespace ShotOverlay.Services;

/// <summary>Связывает захват, библиотеку, редактор, карточки, трей и глобальные горячие клавиши.</summary>
public sealed class AppController : IDisposable
{
    private readonly HotkeyManager _hotkeys;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _resizeWatch;
    private readonly bool[] _digitWasDown = new bool[10];
    private readonly Dictionary<int, Guid> _itemByRegistrationId = new();
    private MainWindow? _main;
    private EditorWindow? _editor;
    private ToastWindow? _toast;
    private Forms.NotifyIcon? _tray;
    private Forms.ContextMenuStrip? _trayMenu;
    private Forms.ToolStripMenuItem? _trayCaptureItem;
    private Forms.ToolStripMenuItem? _trayEditorItem;
    private Forms.ToolStripMenuItem? _trayHubItem;
    private Drawing.Icon? _trayIcon;
    private bool _ownsTrayIcon;
    private bool _capturing;
    private bool _isModalOpen;
    private bool _disposed;
    private IntPtr _foregroundBeforeEditor;
    private bool _restoreFocusAfterEditor;
    private HubWindow? _hub;
    private IntPtr _foregroundBeforeHub;
    private GalleryWindow? _gallery;
    private IntPtr _foregroundBeforeGallery;
    private OverlayChord _hubChord;
    private OverlayChord _galleryChord;
    private bool _hubChordHeld;
    private bool _galleryChordHeld;
    private DateTime _lastResizeHintUtc = DateTime.MinValue;

    public DataStore Store { get; }
    public AppData Data => Store.Data;
    public CardManager Cards { get; }
    public string? HotkeyWarning { get; private set; }
    public bool IsExiting { get; private set; }
    public bool IsCapturing => _capturing;
    public bool IsEditorOpen => _editor != null;
    /// <summary>Только для отладочных UI-проверок: не занимать глобальные клавиши (чтобы не конфликтовать с запущенной копией).</summary>
    public static bool DebugSkipHotkeyRegistration { get; set; }
    /// <summary>Только для отладочных скриншотов документации: показать главное окно поверх демонстрационного фона.</summary>
    public static bool DebugMainTopmost { get; set; }
    /// <summary>Только для отладочной самопроверки механики размера карточки.</summary>
    public static bool DebugResizeSelfTest { get; set; }
    /// <summary>Только для отладочных скриншотов документации: открыть центр оверлея после запуска.</summary>
    public static bool DebugOpenHub { get; set; }
    /// <summary>Только для отладочной самопроверки переключения центра по Tab + A.</summary>
    public static bool DebugHubChordSelfTest { get; set; }
    /// <summary>Только для отладочных скриншотов документации: открыть меню всех скриншотов после запуска.</summary>
    public static bool DebugOpenGallery { get; set; }
#if DEBUG
    public static Func<int, bool>? DebugKeyStateProvider { get; set; }
#endif

    public AppController(DataStore store)
    {
        Store = store;
        _dispatcher = Application.Current.Dispatcher;
        _hotkeys = new HotkeyManager();
        _hotkeys.Pressed += OnHotkeyMessage;
        Cards = new CardManager(this);
        _resizeWatch = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(15) };
        _resizeWatch.Tick += ResizeWatch_Tick;
    }

    public void Start(bool minimized)
    {
        bool hardFailure;
#if DEBUG
        if (DebugSkipHotkeyRegistration)
        {
            HotkeyWarning = null;
            _hotkeys.Suspend();
            hardFailure = false;
        }
        else
#endif
        {
            hardFailure = InitializeHotkeys();
        }
        foreach (ScreenshotItem item in Data.Items)
            item.Thumbnail ??= ImageLoader.Load(Store.GetImagePath(item), 448);
        foreach (NoteItem note in Data.Notes) SyncNoteAttachmentItems(note);
        CreateTray();
        Cards.SyncAllFromData();
        UpdateOverlayChords();
        _resizeWatch.Start();
#if DEBUG
        if (DebugResizeSelfTest) _ = RunResizeSelfTestAsync();
        if (DebugOpenHub) _dispatcher.BeginInvoke(new Action(ShowHub), DispatcherPriority.ApplicationIdle);
        if (DebugOpenGallery) _dispatcher.BeginInvoke(new Action(ShowGallery), DispatcherPriority.ApplicationIdle);
        if (DebugHubChordSelfTest) _ = RunHubChordSelfTestAsync();
#endif

        if (!minimized || Store.IsFirstRun || hardFailure) ShowMainWindow();

        if (!string.IsNullOrEmpty(HotkeyWarning))
        {
            string warning = HotkeyWarning;
            _dispatcher.BeginInvoke(new Action(() =>
                Notify("Горячие клавиши", warning, ToastKind.Warning, 5600, force: true)), DispatcherPriority.ApplicationIdle);
        }
    }

    // ---------------------------------------------------------------------
    // Горячие клавиши
    // ---------------------------------------------------------------------

    private void OnHotkeyMessage(int id)
    {
        // WM_HOTKEY приходит из цикла сообщений скрытого окна; выполняем действие через диспетчер WPF.
        _dispatcher.BeginInvoke(new Action(() => HandleHotkey(id)), DispatcherPriority.Input);
    }

    private void HandleHotkey(int id)
    {
        if (_disposed || _isModalOpen) return;
        try
        {
            if (id == 1)
            {
                BeginCapture();
                return;
            }
            if (id == 2)
            {
                OpenEditorForLatest();
                return;
            }
            if (_itemByRegistrationId.TryGetValue(id, out Guid itemId))
            {
                ScreenshotItem? item = Data.Items.FirstOrDefault(i => i.Id == itemId);
                if (item != null) Cards.ToggleByHotkey(item);
            }
        }
        catch (Exception ex)
        {
            Store.Log($"Ошибка обработки горячей клавиши {id}: {ex}");
            Notify("Ошибка оверлея", ex.Message, ToastKind.Warning, 4400, force: true);
        }
    }

    // ---------------------------------------------------------------------
    // Изменение размера закреплённых карточек: удерживайте личную клавишу снимка и нажимайте 1–9
    // ---------------------------------------------------------------------

    private void ResizeWatch_Tick(object? sender, EventArgs e)
    {
        if (_disposed) return;

        bool hubChord = IsOverlayChordHeld(_hubChord);
        bool galleryChord = IsOverlayChordHeld(_galleryChord);

        // Пока открыт редактор или модальный диалог, не перехватываем ввод — только запоминаем состояние клавиш.
        if (_isModalOpen || _editor != null || _capturing)
        {
            _hubChordHeld = hubChord;
            _galleryChordHeld = galleryChord;
            for (int i = 1; i <= 9; i++) _digitWasDown[i] = IsDigitDown(i);
            return;
        }

        // Центр оверлея и меню всех скриншотов: одно нажатие сочетания — одно переключение.
        if (hubChord && !_hubChordHeld) ToggleHub();
        _hubChordHeld = hubChord;
        if (galleryChord && !_galleryChordHeld) ToggleGallery();
        _galleryChordHeld = galleryChord;

        int newDigits = 0;
        for (int i = 1; i <= 9; i++)
        {
            bool down = IsDigitDown(i);
            if (down && !_digitWasDown[i]) newDigits |= 1 << i;
            _digitWasDown[i] = down;
        }
        if (newDigits == 0) return;

        List<ScreenshotItem>? changed = null;
        foreach (ScreenshotItem item in Data.Items)
        {
            if (!item.IsPinned) continue;
            if (!HotkeyGesture.TryParse(item.Hotkey, out HotkeyGesture chord) || !chord.IsValid) continue;
            if (!IsChordHeld(chord)) continue;

            for (int digit = 1; digit <= 9; digit++)
            {
                if ((newDigits & (1 << digit)) == 0) continue;
                if (Cards.ResizePinnedCard(item, digit))
                {
                    item.UpdatedAt = DateTime.Now;
                    (changed ??= new List<ScreenshotItem>()).Add(item);
                }
            }
        }

        if (changed != null)
        {
            TrySaveQuietly();
            return;
        }

        // Клавиша снимка удерживается, но закреплённой карточки нет — подсказываем, что нужно сделать.
        foreach (ScreenshotItem item in Data.Items)
        {
            if (!HotkeyGesture.TryParse(item.Hotkey, out HotkeyGesture chord) || !chord.IsValid) continue;
            if (!IsChordHeld(chord)) continue;
            ShowResizeHint();
            break;
        }
    }

    private void ShowResizeHint()
    {
        DateTime now = DateTime.UtcNow;
        if ((now - _lastResizeHintUtc).TotalMilliseconds < 1400) return;
        _lastResizeHintUtc = now;
        Notify("Размер меняется у закреплённых снимков",
            "Закрепите снимок в редакторе, затем удерживайте его личную клавишу и нажимайте 1–9.",
            ToastKind.Info, 3400);
    }

    private static bool IsKeyDown(int virtualKey)
    {
#if DEBUG
        if (DebugKeyStateProvider != null) return DebugKeyStateProvider(virtualKey);
#endif
        return (NativeMethods.GetAsyncKeyState(virtualKey) & 0x8000) != 0;
    }

#if DEBUG
    /// <summary>Самопроверка: имитирует клавиши центра и меню снимков, удержание и повторное нажатие.</summary>
    private async Task RunHubChordSelfTestAsync()
    {
        try
        {
            await Task.Delay(1200);
            _resizeWatch.Stop();
            var pressed = new HashSet<int>();
            DebugKeyStateProvider = vk => pressed.Contains(vk);
            Store.Log($"HUB-SELFTEST: hub={_hubChord.ToCanonicalString()}, gallery={_galleryChord.ToCanonicalString()}");

            // Центр: нажатие открывает, удержание не переключает, отпускание и повторное нажатие закрывают.
            foreach (int vk in OverlayChordVks(_hubChord)) pressed.Add(vk);
            ResizeWatch_Tick(null, EventArgs.Empty);
            await Task.Delay(650);
            Store.Log($"HUB-SELFTEST: hub down -> hubOpen={_hub != null}, galleryOpen={_gallery != null}");

            ResizeWatch_Tick(null, EventArgs.Empty);
            await Task.Delay(200);
            Store.Log($"HUB-SELFTEST: hub held -> hubOpen={_hub != null}, galleryOpen={_gallery != null}");

            pressed.Clear();
            ResizeWatch_Tick(null, EventArgs.Empty);
            foreach (int vk in OverlayChordVks(_hubChord)) pressed.Add(vk);
            ResizeWatch_Tick(null, EventArgs.Empty);
            await Task.Delay(650);
            Store.Log($"HUB-SELFTEST: hub again -> hubOpen={_hub != null}, galleryOpen={_gallery != null}");

            pressed.Clear();
            ResizeWatch_Tick(null, EventArgs.Empty);

            // Меню всех скриншотов: то же переключение своей клавишей.
            foreach (int vk in OverlayChordVks(_galleryChord)) pressed.Add(vk);
            ResizeWatch_Tick(null, EventArgs.Empty);
            await Task.Delay(650);
            Store.Log($"HUB-SELFTEST: gallery down -> hubOpen={_hub != null}, galleryOpen={_gallery != null}");

            ResizeWatch_Tick(null, EventArgs.Empty);
            await Task.Delay(200);
            Store.Log($"HUB-SELFTEST: gallery held -> hubOpen={_hub != null}, galleryOpen={_gallery != null}");

            pressed.Clear();
            ResizeWatch_Tick(null, EventArgs.Empty);
            foreach (int vk in OverlayChordVks(_galleryChord)) pressed.Add(vk);
            ResizeWatch_Tick(null, EventArgs.Empty);
            await Task.Delay(650);
            Store.Log($"HUB-SELFTEST: gallery again -> hubOpen={_hub != null}, galleryOpen={_gallery != null}");

            Store.Log("HUB-SELFTEST: done");
            DebugKeyStateProvider = null;
            Application.Current.Shutdown(0);
        }
        catch (Exception ex)
        {
            DebugKeyStateProvider = null;
            Store.Log("HUB-SELFTEST: error " + ex);
            Application.Current.Shutdown(3);
        }
    }

    private static IEnumerable<int> OverlayChordVks(OverlayChord chord)
    {
        if (chord.Modifiers.HasFlag(WpfInput.ModifierKeys.Control)) yield return 0x11;
        if (chord.Modifiers.HasFlag(WpfInput.ModifierKeys.Alt)) yield return 0x12;
        if (chord.Modifiers.HasFlag(WpfInput.ModifierKeys.Shift)) yield return 0x10;
        if (chord.Modifiers.HasFlag(WpfInput.ModifierKeys.Windows)) yield return 0x5B;
        if (chord.Tab) yield return 0x09;
        yield return WpfInput.KeyInterop.VirtualKeyFromKey(chord.Key);
    }

    /// <summary>Самопроверка: имитирует удержание личной клавиши снимка и нажатия цифр 3, 9, 1, 6.</summary>
    private async Task RunResizeSelfTestAsync()

    {
        try
        {
            await Task.Delay(1200);
            _resizeWatch.Stop();
            ScreenshotItem? item = Data.Items.FirstOrDefault(i => i.IsPinned);
            if (item == null || !HotkeyGesture.TryParse(item.Hotkey, out HotkeyGesture chord) || !chord.IsValid)
            {
                Store.Log("RESIZE-SELFTEST: нет закреплённого снимка с личной клавишей");
                Application.Current.Shutdown(2);
                return;
            }

            var pressed = new HashSet<int>();
            DebugKeyStateProvider = vk => pressed.Contains(vk);
            Store.Log($"RESIZE-SELFTEST: start chord={chord.ToCanonicalString()}, level={item.CardSizeLevel}");
            foreach (int modifierVk in ChordVks(chord)) pressed.Add(modifierVk);

            foreach (int level in new[] { 3, 9, 1, 6 })
            {
                pressed.Add(0x30 + level);
                ResizeWatch_Tick(null, EventArgs.Empty);
                pressed.Remove(0x30 + level);
                ResizeWatch_Tick(null, EventArgs.Empty);
                await Task.Delay(750);
                CardWindow? window = Cards.GetPinnedWindow(item.Id);
                NativeMethods.RECT rect = window != null ? WindowPlacement.PhysicalRect(window) : default;
                Store.Log($"RESIZE-SELFTEST: digit={level} -> level={item.CardSizeLevel}, window={rect.Width}x{rect.Height} at {rect.Left},{rect.Top}");
            }

            pressed.Clear();
            pressed.Add(0x33);
            ResizeWatch_Tick(null, EventArgs.Empty);
            pressed.Clear();
            ResizeWatch_Tick(null, EventArgs.Empty);
            await Task.Delay(300);
            Store.Log($"RESIZE-SELFTEST: digit without chord -> level={item.CardSizeLevel}");
            Store.Log("RESIZE-SELFTEST: done");
            DebugKeyStateProvider = null;
            Application.Current.Shutdown(0);
        }
        catch (Exception ex)
        {
            DebugKeyStateProvider = null;
            Store.Log("RESIZE-SELFTEST: error " + ex);
            Application.Current.Shutdown(3);
        }
    }

    private static IEnumerable<int> ChordVks(HotkeyGesture chord)
    {
        if (chord.Modifiers.HasFlag(WpfInput.ModifierKeys.Control)) yield return 0x11;
        if (chord.Modifiers.HasFlag(WpfInput.ModifierKeys.Alt)) yield return 0x12;
        if (chord.Modifiers.HasFlag(WpfInput.ModifierKeys.Shift)) yield return 0x10;
        if (chord.Modifiers.HasFlag(WpfInput.ModifierKeys.Windows)) yield return 0x5B;
        yield return (int)chord.VirtualKey;
    }
#endif

    private static bool IsDigitDown(int digit) => IsKeyDown(0x30 + digit) || IsKeyDown(0x60 + digit);

    /// <summary>Проверяет, что все клавиши сочетания физически удерживаются прямо сейчас.</summary>
    private static bool IsChordHeld(HotkeyGesture chord)
    {
        if (chord.Key == WpfInput.Key.None) return false;
        if (chord.Modifiers.HasFlag(WpfInput.ModifierKeys.Control) && !IsKeyDown(0x11)) return false; // VK_CONTROL
        if (chord.Modifiers.HasFlag(WpfInput.ModifierKeys.Alt) && !IsKeyDown(0x12)) return false;     // VK_MENU
        if (chord.Modifiers.HasFlag(WpfInput.ModifierKeys.Shift) && !IsKeyDown(0x10)) return false;   // VK_SHIFT
        if (chord.Modifiers.HasFlag(WpfInput.ModifierKeys.Windows) && !(IsKeyDown(0x5B) || IsKeyDown(0x5C))) return false;
        return IsKeyDown((int)chord.VirtualKey);
    }

    /// <summary>Проверяет, что все клавиши сочетания центра или меню снимков удерживаются прямо сейчас.</summary>
    private static bool IsOverlayChordHeld(OverlayChord chord)
    {
        if (!chord.IsValid) return false;
        if (chord.Modifiers.HasFlag(WpfInput.ModifierKeys.Control) && !IsKeyDown(0x11)) return false;
        if (chord.Modifiers.HasFlag(WpfInput.ModifierKeys.Alt) && !IsKeyDown(0x12)) return false;
        if (chord.Modifiers.HasFlag(WpfInput.ModifierKeys.Shift) && !IsKeyDown(0x10)) return false;
        if (chord.Modifiers.HasFlag(WpfInput.ModifierKeys.Windows) && !(IsKeyDown(0x5B) || IsKeyDown(0x5C))) return false;
        if (chord.Tab && !IsKeyDown(0x09)) return false;
        int key = WpfInput.KeyInterop.VirtualKeyFromKey(chord.Key);
        return key != 0 && IsKeyDown(key);
    }

    private void UpdateOverlayChords()
    {
        OverlayChord.TryParse(AppSettings.DefaultHubHotkey, out OverlayChord defaultHub);
        OverlayChord.TryParse(AppSettings.DefaultGalleryHotkey, out OverlayChord defaultGallery);
        _hubChord = OverlayChord.TryParse(Data.Settings.HubHotkey, out OverlayChord hub) ? hub : defaultHub;
        _galleryChord = OverlayChord.TryParse(Data.Settings.GalleryHotkey, out OverlayChord gallery) ? gallery : defaultGallery;
    }

    private bool InitializeHotkeys()
    {
        HotkeyWarning = null;
        if (TryApplyAll(out string error)) return false;

        if (Data.Settings.CaptureHotkey == AppSettings.DefaultCaptureHotkey)
        {
            string oldCapture = Data.Settings.CaptureHotkey;
            Data.Settings.CaptureHotkey = AppSettings.FallbackCaptureHotkey;
            if (TryApplyAll(out _))
            {
                string defaultDisplay = HotkeyGesture.Display(AppSettings.DefaultCaptureHotkey);
                HotkeyWarning = $"Клавиша {defaultDisplay} занята другой программой — для захвата назначена {Data.Settings.CaptureDisplay}.";
                TrySaveQuietly();
                return false;
            }
            Data.Settings.CaptureHotkey = oldCapture;
            TryApplyAll(out _);
        }

        HotkeyWarning = "Не удалось назначить глобальные клавиши. " + error + " Откройте «Настройки» и выберите другие сочетания.";
        Store.Log("Ошибка первичной регистрации горячих клавиш: " + error);
        return true;
    }

    private HotkeyGesture ParseSetting(string? text, string fallback)
    {
        if (HotkeyGesture.TryParse(text, out HotkeyGesture gesture) && gesture.IsValid) return gesture;
        if (HotkeyGesture.TryParse(fallback, out gesture)) return gesture;
        return new HotkeyGesture(System.Windows.Input.ModifierKeys.None, System.Windows.Input.Key.Snapshot);
    }

    private bool TryApplyAll(out string error)
    {
        var desired = new List<HotkeyBinding>
        {
            new(1, ParseSetting(Data.Settings.CaptureHotkey, AppSettings.DefaultCaptureHotkey), "Захват области"),
            new(2, ParseSetting(Data.Settings.EditorHotkey, AppSettings.DefaultEditorHotkey), "Открыть редактор"),
        };
        var map = new Dictionary<int, Guid>();
        int registrationId = 100;
        foreach (ScreenshotItem item in Data.Items)
        {
            if (!string.IsNullOrWhiteSpace(item.Hotkey) &&
                HotkeyGesture.TryParse(item.Hotkey, out HotkeyGesture gesture) && gesture.IsValid)
            {
                desired.Add(new HotkeyBinding(registrationId, gesture, "Скриншот"));
                map[registrationId] = item.Id;
            }
            registrationId++;
        }

        bool ok = _hotkeys.TryApply(desired, out error);
        if (ok)
        {
            _itemByRegistrationId.Clear();
            foreach (KeyValuePair<int, Guid> pair in map) _itemByRegistrationId[pair.Key] = pair.Value;
        }
        return ok;
    }

    private void TrySaveQuietly()
    {
        try { Store.Save(); }
        catch (Exception ex) { Store.Log("Не удалось сохранить данные: " + ex.Message); }
    }

    /// <summary>Записывает сочетание в модальном диалоге. Возвращает null при отмене или очистке (см. cleared).</summary>
    public HotkeyGesture? ShowHotkeyDialog(Window? owner, HotkeyGesture? current, bool allowClear, bool allowStandalonePrintScreen, out bool cleared)
    {
        cleared = false;
        if (_disposed || _isModalOpen) return null;

        _isModalOpen = true;
        bool wasSuspended = _hotkeys.IsSuspended;
        if (!wasSuspended) _hotkeys.Suspend();

        bool accepted = false;
        HotkeyGesture? chosen = null;
        bool wasCleared = false;
        try
        {
            var dialog = new HotkeyDialog(current, allowClear, allowStandalonePrintScreen);
            if (owner != null && owner.IsVisible) dialog.Owner = owner;
            bool? result = dialog.ShowDialog();
            if (result == true)
            {
                accepted = true;
                chosen = dialog.Result;
                wasCleared = dialog.Cleared;
            }
        }
        catch (Exception ex)
        {
            Store.Log("Ошибка диалога горячей клавиши: " + ex.Message);
        }
        finally
        {
            _isModalOpen = false;
            if (!wasSuspended && !TryApplyAll(out string resumeError))
            {
                Store.Log("Не удалось восстановить горячие клавиши после диалога: " + resumeError);
                HotkeyWarning = "Не удалось вернуть горячие клавиши после диалога. Откройте «Настройки» и сохраните сочетания.";
                _main?.RefreshHotkeyLabels();
            }
        }

        if (!accepted) return null;
        cleared = wasCleared;
        return wasCleared ? null : chosen;
    }

    /// <summary>Записывает сочетание для центра оверлея или меню всех скриншотов (можно с префиксом Tab).</summary>
    public OverlayChord? ShowOverlayChordDialog(Window? owner, OverlayChord? current, out bool cleared)
    {
        cleared = false;
        if (_disposed || _isModalOpen) return null;

        _isModalOpen = true;
        bool wasSuspended = _hotkeys.IsSuspended;
        if (!wasSuspended) _hotkeys.Suspend();

        bool accepted = false;
        OverlayChord? chosen = null;
        bool wasCleared = false;
        try
        {
            var dialog = new HotkeyDialog(current, allowClear: false);
            if (owner != null && owner.IsVisible) dialog.Owner = owner;
            if (dialog.ShowDialog() == true)
            {
                accepted = true;
                chosen = dialog.OverlayResult;
                wasCleared = dialog.Cleared;
            }
        }
        catch (Exception ex)
        {
            Store.Log("Ошибка диалога сочетания оверлея: " + ex.Message);
        }
        finally
        {
            _isModalOpen = false;
            if (!wasSuspended && !TryApplyAll(out string resumeError))
            {
                Store.Log("Не удалось восстановить горячие клавиши после диалога: " + resumeError);
                HotkeyWarning = "Не удалось вернуть горячие клавиши после диалога. Откройте «Настройки» и сохраните сочетания.";
                _main?.RefreshHotkeyLabels();
            }
        }

        if (!accepted) return null;
        cleared = wasCleared;
        return wasCleared ? null : chosen;
    }

    public bool AssignHotkey(Window? owner, ScreenshotItem item)
    {
        if (_disposed) return false;
        string? oldValue = item.Hotkey;
        HotkeyGesture? current = HotkeyGesture.TryParse(oldValue, out HotkeyGesture parsed) ? parsed : null;

        HotkeyGesture? chosen = ShowHotkeyDialog(owner, current, allowClear: true, allowStandalonePrintScreen: false, out bool cleared);
        if (chosen == null && !cleared) return false;

        string? newValue = cleared ? null : chosen?.ToCanonicalString();
        if (string.Equals(newValue, oldValue, StringComparison.Ordinal)) return false;

        item.Hotkey = newValue;
        if (!TryApplyAll(out string error))
        {
            item.Hotkey = oldValue;
            TryApplyAll(out _);
            Alert(owner, "Клавиша не назначена", error + "\n\nПопробуйте выбрать другое сочетание.");
            return false;
        }

        item.UpdatedAt = DateTime.Now;
        try { Store.Save(); }
        catch (Exception ex)
        {
            Store.Log("Не удалось сохранить горячую клавишу снимка: " + ex.Message);
            Alert(owner, "Не удалось сохранить", "Клавиша назначена, но данные не записались на диск: " + ex.Message);
        }
        _main?.RefreshLibrary();
        _editor?.RefreshFromModel();
        UpdateTrayMenu();
        return true;
    }

    // ---------------------------------------------------------------------
    // Захват области
    // ---------------------------------------------------------------------

    public void BeginCapture()
    {
        if (_disposed || _capturing || _isModalOpen) return;
        _ = CaptureFlowAsync();
    }

    private async Task CaptureFlowAsync()
    {
        if (_capturing || _disposed) return;
        _capturing = true;
        bool suspendedHere = false;
        try
        {
            CloseEditorIfOpen();
            if (_hub != null) CloseHub(restoreFocus: false);
            if (_gallery != null) CloseGallery(restoreFocus: false);
            _toast?.HideImmediately();

            if (!_hotkeys.IsSuspended)
            {
                _hotkeys.Suspend();
                suspendedHere = true;
            }
            await Task.Delay(90);

            CaptureSelection? selection = ScreenCaptureSession.CaptureInteractive();
            if (selection == null) return;

            ScreenshotItem item;
            using (selection)
            {
                item = Store.AddScreenshot(selection.Image, new System.Drawing.Rectangle(0, 0, selection.Image.Width, selection.Image.Height));
                item.Thumbnail = ImageLoader.Load(Store.GetImagePath(item), 448);
            }

            _main?.RefreshLibrary();
            UpdateTrayMenu();
            Notify("Скриншот добавлен в оверлей", $"{Data.Settings.EditorDisplay} — открыть и добавить заголовок, подзаголовок и подпись.", ToastKind.Success, 4000);

            if (Data.Settings.OpenEditorAfterCapture)
            {
                ImageSource? image = ImageLoader.Load(Store.GetImagePath(item));
                if (image != null) OpenEditor(item, image);
            }
        }
        catch (Exception ex)
        {
            Store.Log("Ошибка захвата области: " + ex);
            Notify("Не удалось сделать скриншот",
                "Попробуйте ещё раз. Если игра работает в эксклюзивном полноэкранном режиме, переключите её на «Оконный без рамки».",
                ToastKind.Warning, 5600, force: true);
        }
        finally
        {
            _capturing = false;
            if (suspendedHere || _hotkeys.IsSuspended)
            {
                if (!TryApplyAll(out string error))
                {
                    Store.Log("Не удалось вернуть горячие клавиши после захвата: " + error);
                    HotkeyWarning = "Не удалось вернуть горячие клавиши после захвата. Откройте «Настройки» и сохраните сочетания.";
                    _main?.RefreshHotkeyLabels();
                }
            }
        }
    }

    // ---------------------------------------------------------------------
    // Редактор и библиотека
    // ---------------------------------------------------------------------

    public void OpenEditorForLatest()
    {
        if (_disposed || _isModalOpen) return;
        if (_editor != null)
        {
            CloseEditorIfOpen();
            return;
        }

        ScreenshotItem? item = null;
        if (Data.LastCaptureId is Guid lastId)
            item = Data.Items.FirstOrDefault(i => i.Id == lastId);
        item ??= Data.Items.OrderByDescending(i => i.CreatedAt).FirstOrDefault();

        if (item == null)
        {
            ShowMainWindow();
            Notify("Скриншотов пока нет", $"{Data.Settings.CaptureDisplay} — создать первый снимок области.", ToastKind.Info, 3800);
            return;
        }
        OpenEditor(item);
    }

    public void OpenEditor(ScreenshotItem item, ImageSource? preloadedImage = null)
    {
        if (_disposed) return;
        if (_hub != null) CloseHub(restoreFocus: false);
        if (_gallery != null) CloseGallery(restoreFocus: false);
        if (_editor != null)
        {
            if (ReferenceEquals(_editor.Item, item))
            {
                _editor.Activate();
                return;
            }
            CloseEditorIfOpen();
        }

        string path = Store.GetImagePath(item);
        if (!File.Exists(path))
        {
            Store.Log($"Не удалось открыть редактор: файл {item.ImageFile} отсутствует.");
            Alert(null, "Не удалось открыть снимок", "Файл изображения не найден. Возможно, он был перемещён или удалён.");
            _main?.RefreshLibrary();
            return;
        }

        ImageSource? image = preloadedImage ?? ImageLoader.Load(path);
        if (image == null)
        {
            Alert(null, "Не удалось открыть снимок", "Файл изображения повреждён или имеет неподдерживаемый формат.");
            return;
        }

        Cards.ClosePreview(item.Id);
        _foregroundBeforeEditor = NativeMethods.GetForegroundWindow();
        _restoreFocusAfterEditor = _foregroundBeforeEditor != IntPtr.Zero;
        _editor = new EditorWindow(this, item, image);
        _editor.Show();
        _editor.Activate();
        IntPtr editorHandle = WindowPlacement.HandleOf(_editor);
        if (editorHandle != IntPtr.Zero) NativeMethods.SetForegroundWindow(editorHandle);
    }

    private void CloseEditorIfOpen()
    {
        EditorWindow? editor = _editor;
        if (editor == null) return;
        try { editor.Close(); }
        catch (Exception ex)
        {
            Store.Log("Ошибка закрытия редактора: " + ex.Message);
            if (ReferenceEquals(_editor, editor)) _editor = null;
        }
    }

    public void HandleEditorClosed(EditorWindow window, ScreenshotItem item)
    {
        if (!ReferenceEquals(_editor, window)) return;
        _editor = null;
        _main?.RefreshLibrary();
        Cards.RefreshItem(item);

        if (_restoreFocusAfterEditor && !IsExiting && _foregroundBeforeEditor != IntPtr.Zero && NativeMethods.IsWindow(_foregroundBeforeEditor))
        {
            IntPtr previous = _foregroundBeforeEditor;
            _restoreFocusAfterEditor = false;
            _dispatcher.BeginInvoke(new Action(() =>
            {
                if (!IsExiting && NativeMethods.IsWindow(previous)) NativeMethods.SetForegroundWindow(previous);
            }), DispatcherPriority.ApplicationIdle);
        }
    }

    public void OnEditorTextEdited(ScreenshotItem item)
    {
        Cards.RefreshItem(item);
    }

    public bool SaveEditorChanges(ScreenshotItem item)
    {
        item.UpdatedAt = DateTime.Now;
        try
        {
            Store.Save();
            return true;
        }
        catch (Exception ex)
        {
            Store.Log("Не удалось сохранить подписи: " + ex.Message);
            return false;
        }
    }

    public void SaveCardPosition(ScreenshotItem item)
    {
        item.UpdatedAt = DateTime.Now;
        TrySaveQuietly();
    }

    public void ShowPreview(ScreenshotItem item)
    {
        if (_disposed) return;
        Cards.ShowPreview(item);
    }

    public void TogglePinned(ScreenshotItem item, Window? owner)
    {
        if (_disposed || !Data.Items.Contains(item)) return;
        bool old = item.IsPinned;
        bool next = !old;
        if (next) Cards.ClosePreview(item.Id);
        item.IsPinned = next;

        try { Store.Save(); }
        catch (Exception ex)
        {
            item.IsPinned = old;
            Store.Log("Не удалось сохранить состояние закрепления: " + ex.Message);
            Alert(owner, "Не удалось изменить закрепление", "Данные не записались на диск: " + ex.Message);
            return;
        }

        Cards.SyncPinned(item);
        if (next && !Cards.HasPinnedWindow(item.Id))
        {
            item.IsPinned = false;
            TrySaveQuietly();
            Alert(owner, "Не удалось показать карточку", "Файл изображения не найден или повреждён.");
        }

        _main?.RefreshLibrary();
    }

    public void HandleCardCloseRequested(CardWindow window)
    {
        // Карточки сами уведомляют CardManager; метод оставлен для полноты контракта.
    }

    public void RequestDeleteItem(Window owner, ScreenshotItem item)
    {
        if (_disposed || !Data.Items.Contains(item)) return;
        bool confirmed = Confirm(owner, "Удалить снимок?",
            $"Снимок «{item.TitleOrPlaceholder}» будет удалён из библиотеки вместе с файлом изображения, подписями, закреплением, личной горячей клавишей и прикреплением к заметкам. Это действие нельзя отменить.",
            "Удалить", danger: true);
        if (!confirmed) return;

        if (_editor != null && ReferenceEquals(_editor.Item, item))
            CloseEditorIfOpen();

        Cards.CloseForItem(item.Id);
        _restoreFocusAfterEditor = false;

        string? oldHotkey = item.Hotkey;
        bool wasPinned = item.IsPinned;
        item.Hotkey = null;
        item.IsPinned = false;
        if (!TryApplyAll(out string error))
        {
            item.Hotkey = oldHotkey;
            item.IsPinned = wasPinned;
            TryApplyAll(out _);
            Cards.SyncPinned(item);
            Alert(owner, "Не удалось удалить снимок", "Не получилось освободить его горячую клавишу: " + error);
            return;
        }

        foreach (NoteItem note in Data.Notes.Where(n => n.AttachmentIds.Contains(item.Id)).ToList())
        {
            note.AttachmentIds.Remove(item.Id);
            note.AttachmentItems = note.AttachmentItems.Where(i => i.Id != item.Id).ToList();
            note.UpdatedAt = DateTime.Now;
        }

        try
        {
            Store.DeleteScreenshot(item);
        }
        catch (Exception ex)
        {
            Store.Log("Ошибка удаления снимка: " + ex.Message);
            Alert(owner, "Не удалось удалить снимок", ex.Message);
        }

        _main?.RefreshLibrary();
        _hub?.RefreshFromController();
        UpdateTrayMenu();
    }

    // ---------------------------------------------------------------------
    // Настройки, диалоги, уведомления
    // ---------------------------------------------------------------------

    public bool TrySaveSettings(AppSettings pending, out string error)
    {
        error = string.Empty;
        if (_disposed) { error = "Приложение закрывается."; return false; }

        AppSettings old = Data.Settings;
        AppSettings normalized = pending.Clone();

        if (!HotkeyGesture.TryParse(normalized.CaptureHotkey, out HotkeyGesture capture) ||
            !HotkeyGesture.IsAllowedInDialog(capture, allowStandalonePrintScreen: true))
        {
            error = "Некорректное сочетание для захвата области.";
            return false;
        }
        if (!HotkeyGesture.TryParse(normalized.EditorHotkey, out HotkeyGesture editor) ||
            !HotkeyGesture.IsAllowedInDialog(editor, allowStandalonePrintScreen: false))
        {
            error = "Некорректное сочетание для открытия редактора.";
            return false;
        }
        normalized.CaptureHotkey = capture.ToCanonicalString();
        normalized.EditorHotkey = editor.ToCanonicalString();

        if (capture == editor)
        {
            error = "Захват области и открытие редактора не могут использовать одно и то же сочетание.";
            return false;
        }

        if (!OverlayChord.TryParse(normalized.HubHotkey, out OverlayChord hub))
        {
            error = "Некорректное сочетание для центра оверлея. Используйте Tab + клавишу, модификатор + клавишу или F1–F24.";
            return false;
        }
        if (!OverlayChord.TryParse(normalized.GalleryHotkey, out OverlayChord gallery))
        {
            error = "Некорректное сочетание для меню всех скриншотов. Используйте Tab + клавишу, модификатор + клавишу или F1–F24.";
            return false;
        }
        normalized.HubHotkey = hub.ToCanonicalString();
        normalized.GalleryHotkey = gallery.ToCanonicalString();

        if (hub == gallery)
        {
            error = "Центр оверлея и меню всех скриншотов не могут открываться одним сочетанием.";
            return false;
        }
        if (hub.ConflictsWith(capture) || hub.ConflictsWith(editor))
        {
            error = $"Сочетание центра оверлея ({hub.ToDisplayString()}) уже занято захватом области или редактором. Выберите другое.";
            return false;
        }
        if (gallery.ConflictsWith(capture) || gallery.ConflictsWith(editor))
        {
            error = $"Сочетание меню всех скриншотов ({gallery.ToDisplayString()}) уже занято захватом области или редактором. Выберите другое.";
            return false;
        }
        foreach (ScreenshotItem item in Data.Items)
        {
            if (!HotkeyGesture.TryParse(item.Hotkey, out HotkeyGesture itemChord) || !itemChord.IsValid) continue;
            if (hub.ConflictsWith(itemChord))
            {
                error = $"Сочетание центра оверлея ({hub.ToDisplayString()}) уже назначено снимку «{item.TitleOrPlaceholder}». Выберите другое.";
                return false;
            }
            if (gallery.ConflictsWith(itemChord))
            {
                error = $"Сочетание меню всех скриншотов ({gallery.ToDisplayString()}) уже назначено снимку «{item.TitleOrPlaceholder}». Выберите другое.";
                return false;
            }
        }

        bool startChanged = normalized.StartWithWindows != old.StartWithWindows;
        if (startChanged && !StartupService.SetEnabled(normalized.StartWithWindows, Environment.ProcessPath ?? string.Empty, out string? startupError))
        {
            error = "Не удалось изменить автозапуск: " + (startupError ?? "неизвестная ошибка") + ".";
            return false;
        }

        Data.Settings = normalized;
        if (!TryApplyAll(out error))
        {
            Data.Settings = old;
            TryApplyAll(out _);
            if (startChanged) StartupService.SetEnabled(old.StartWithWindows, Environment.ProcessPath ?? string.Empty, out _);
            return false;
        }

        try
        {
            Store.Save();
        }
        catch (Exception ex)
        {
            Store.Log("Не удалось сохранить настройки: " + ex.Message);
            Data.Settings = old;
            TryApplyAll(out _);
            if (startChanged) StartupService.SetEnabled(old.StartWithWindows, Environment.ProcessPath ?? string.Empty, out _);
            error = "Не удалось сохранить настройки на диск: " + ex.Message + "\n\nПроверьте доступ к папке данных и попробуйте снова.";
            return false;
        }

        HotkeyWarning = null;
        UpdateOverlayChords();
        UpdateTrayMenu();
        return true;
    }

    private void WithHotkeysPaused(Action showDialog)
    {
        if (_isModalOpen)
        {
            showDialog();
            return;
        }
        _isModalOpen = true;
        bool wasSuspended = _hotkeys.IsSuspended;
        if (!wasSuspended) _hotkeys.Suspend();
        try
        {
            showDialog();
        }
        finally
        {
            _isModalOpen = false;
            if (!wasSuspended && !TryApplyAll(out string error))
            {
                Store.Log("Не удалось вернуть горячие клавиши после диалога: " + error);
                HotkeyWarning = "Не удалось вернуть горячие клавиши после диалога. Откройте «Настройки» и сохраните сочетания.";
                _main?.RefreshHotkeyLabels();
            }
        }
    }

    public bool Confirm(Window? owner, string title, string message, string confirmText, bool danger = false)
    {
        bool result = false;
        WithHotkeysPaused(() => result = MessageDialog.Confirm(owner, title, message, confirmText, danger));
        return result;
    }

    public void Alert(Window? owner, string title, string message)
    {
        WithHotkeysPaused(() => MessageDialog.Info(owner, title, message));
    }

    public void Notify(string title, string message, ToastKind kind = ToastKind.Success, int durationMs = 3600, bool force = false)
    {
        if (!force && !Data.Settings.ShowNotifications) return;
        try
        {
            _toast ??= new ToastWindow();
            _toast.ShowMessage(title, message, kind, durationMs);
        }
        catch (Exception ex)
        {
            Store.Log("Не удалось показать уведомление: " + ex.Message);
        }
    }

    // ---------------------------------------------------------------------
    // Центр оверлея (Tab + A) и заметки
    // ---------------------------------------------------------------------

    public void ToggleHub()
    {
        if (_disposed || _isModalOpen || _editor != null || _capturing) return;
        if (_hub != null) CloseHub();
        else ShowHub();
    }

    public void ShowHub()
    {
        if (_disposed || _isModalOpen) return;
        if (_hub != null)
        {
            _hub.Activate();
            return;
        }
        if (_gallery != null) CloseGallery(restoreFocus: false);

        _foregroundBeforeHub = NativeMethods.GetForegroundWindow();
        var hub = new HubWindow(this);
        _hub = hub;
        hub.Show();
        hub.Activate();
        IntPtr hwnd = WindowPlacement.HandleOf(hub);
        if (hwnd != IntPtr.Zero) NativeMethods.SetForegroundWindow(hwnd);
    }

    public void CloseHub(bool restoreFocus = true)
    {
        HubWindow? hub = _hub;
        if (hub == null) return;
        _hub = null;

        bool wasForeground = false;
        try { wasForeground = NativeMethods.GetForegroundWindow() == WindowPlacement.HandleOf(hub); } catch { /* ignore */ }
        try { hub.Close(); } catch (Exception ex) { Store.Log("Ошибка закрытия центра оверлея: " + ex.Message); }

        if (!restoreFocus || !wasForeground || IsExiting) return;
        IntPtr previous = _foregroundBeforeHub;
        _foregroundBeforeHub = IntPtr.Zero;
        if (previous == IntPtr.Zero || !NativeMethods.IsWindow(previous)) return;
        _dispatcher.BeginInvoke(new Action(() =>
        {
            if (!IsExiting && NativeMethods.IsWindow(previous)) NativeMethods.SetForegroundWindow(previous);
        }), DispatcherPriority.ApplicationIdle);
    }

    public void HandleHubClosed(HubWindow window)
    {
        if (ReferenceEquals(_hub, window)) _hub = null;
    }

    // ---------------------------------------------------------------------
    // Меню всех скриншотов (только по горячей клавише, без кнопок в интерфейсе)
    // ---------------------------------------------------------------------

    public void ToggleGallery()
    {
        if (_disposed || _isModalOpen || _editor != null || _capturing) return;
        if (_gallery != null) CloseGallery();
        else ShowGallery();
    }

    public void ShowGallery()
    {
        if (_disposed || _isModalOpen || _editor != null || _capturing) return;
        if (_hub != null) CloseHub(restoreFocus: false);
        if (_gallery != null)
        {
            _gallery.Activate();
            return;
        }

        _foregroundBeforeGallery = NativeMethods.GetForegroundWindow();
        var gallery = new GalleryWindow(this);
        _gallery = gallery;
        gallery.Show();
        gallery.Activate();
        IntPtr hwnd = WindowPlacement.HandleOf(gallery);
        if (hwnd != IntPtr.Zero) NativeMethods.SetForegroundWindow(hwnd);
    }

    public void CloseGallery(bool restoreFocus = true)
    {
        GalleryWindow? gallery = _gallery;
        if (gallery == null) return;
        _gallery = null;

        bool wasForeground = false;
        try { wasForeground = NativeMethods.GetForegroundWindow() == WindowPlacement.HandleOf(gallery); } catch { /* ignore */ }
        try { gallery.Close(); } catch (Exception ex) { Store.Log("Ошибка закрытия меню скриншотов: " + ex.Message); }

        if (!restoreFocus || !wasForeground || IsExiting) return;
        IntPtr previous = _foregroundBeforeGallery;
        _foregroundBeforeGallery = IntPtr.Zero;
        if (previous == IntPtr.Zero || !NativeMethods.IsWindow(previous)) return;
        _dispatcher.BeginInvoke(new Action(() =>
        {
            if (!IsExiting && NativeMethods.IsWindow(previous)) NativeMethods.SetForegroundWindow(previous);
        }), DispatcherPriority.ApplicationIdle);
    }

    public void HandleGalleryClosed(GalleryWindow window)
    {
        if (ReferenceEquals(_gallery, window)) _gallery = null;
    }

    private void SyncNoteAttachmentItems(NoteItem note)
    {
        var byId = Data.Items.ToDictionary(i => i.Id);
        note.AttachmentItems = note.AttachmentIds.Where(byId.ContainsKey).Select(id => byId[id]).ToList();
    }

    public bool SaveNotes(out string error)
    {
        error = string.Empty;
        try
        {
            Store.Save();
            return true;
        }
        catch (Exception ex)
        {
            Store.Log("Не удалось сохранить заметки: " + ex.Message);
            error = "Не удалось сохранить заметки на диск: " + ex.Message;
            return false;
        }
    }

    public bool AddNote(string? text, out NoteItem? created, Window? owner = null)
    {
        created = null;
        string clean = (text ?? string.Empty).Trim();
        if (clean.Length == 0) return false;
        if (clean.Length > NoteItem.MaxTextLength) clean = clean[..NoteItem.MaxTextLength];

        DateTime now = DateTime.Now;
        var note = new NoteItem { Id = Guid.NewGuid(), Text = clean, CreatedAt = now, UpdatedAt = now };
        Data.Notes.Insert(0, note);
        if (!SaveNotes(out string error))
        {
            Data.Notes.Remove(note);
            Alert(owner, "Не удалось сохранить заметку", error);
            return false;
        }
        created = note;
        return true;
    }

    public bool UpdateNoteText(NoteItem note, string? text, Window? owner = null)
    {
        if (!Data.Notes.Contains(note)) return false;
        string clean = (text ?? string.Empty).Trim();
        if (clean.Length == 0) return false;
        if (clean.Length > NoteItem.MaxTextLength) clean = clean[..NoteItem.MaxTextLength];
        if (string.Equals(clean, note.Text, StringComparison.Ordinal)) return true;

        string oldText = note.Text;
        DateTime oldUpdated = note.UpdatedAt;
        note.Text = clean;
        note.UpdatedAt = DateTime.Now;
        if (!SaveNotes(out string error))
        {
            note.Text = oldText;
            note.UpdatedAt = oldUpdated;
            Alert(owner, "Не удалось сохранить заметку", error);
            return false;
        }
        return true;
    }

    public bool RequestDeleteNote(Window owner, NoteItem note)
    {
        if (!Data.Notes.Contains(note)) return false;
        string preview = note.Text.Length > 60 ? note.Text[..60] + "…" : note.Text;
        bool confirmed = Confirm(owner, "Удалить заметку?",
            $"Заметка «{preview}» будет удалена. Прикреплённые к ней скриншоты останутся в библиотеке.",
            "Удалить", danger: true);
        if (!confirmed) return false;

        int index = Data.Notes.IndexOf(note);
        Data.Notes.RemoveAt(index);
        if (!SaveNotes(out string error))
        {
            Data.Notes.Insert(index, note);
            Alert(owner, "Не удалось удалить заметку", error);
            return false;
        }
        return true;
    }

    public bool RemoveNoteAttachment(Window owner, NoteItem note, ScreenshotItem item)
    {
        return ApplyNoteAttachments(note, note.AttachmentIds.Where(id => id != item.Id), owner);
    }

    public bool PickNoteScreenshots(Window owner, NoteItem note)
    {
        if (!Data.Notes.Contains(note)) return false;
        if (Data.Items.Count == 0)
        {
            Alert(owner, "Пока нет скриншотов", "Сначала сделайте скриншот области, затем прикрепите его к заметке.");
            return false;
        }

        List<Guid>? chosen = null;
        bool accepted = false;
        WithHotkeysPaused(() =>
        {
            var dialog = new ScreenshotPickerDialog(Data.Items, note.AttachmentIds) { Owner = owner };
            if (dialog.ShowDialog() == true)
            {
                chosen = dialog.SelectedIds;
                accepted = true;
            }
        });
        if (!accepted || chosen == null) return false;
        return ApplyNoteAttachments(note, chosen, owner);
    }

    private bool ApplyNoteAttachments(NoteItem note, IEnumerable<Guid> ids, Window? owner)
    {
        if (!Data.Notes.Contains(note)) return false;
        var valid = Data.Items.Select(i => i.Id).ToHashSet();
        List<Guid> newIds = ids.Where(valid.Contains).Distinct().ToList();
        if (newIds.SequenceEqual(note.AttachmentIds)) return false;

        List<Guid> oldIds = note.AttachmentIds;
        List<ScreenshotItem> oldItems = note.AttachmentItems;
        DateTime oldUpdated = note.UpdatedAt;
        note.AttachmentIds = newIds;
        SyncNoteAttachmentItems(note);
        note.UpdatedAt = DateTime.Now;
        if (!SaveNotes(out string error))
        {
            note.AttachmentIds = oldIds;
            note.AttachmentItems = oldItems;
            note.UpdatedAt = oldUpdated;
            Alert(owner, "Не удалось сохранить заметку", error);
            return false;
        }
        return true;
    }

    // ---------------------------------------------------------------------
    // Главное окно и трей
    // ---------------------------------------------------------------------

    public void ShowMainWindow()
    {
        if (_disposed) return;
        if (_hub != null) CloseHub(restoreFocus: false);
        if (_gallery != null) CloseGallery(restoreFocus: false);
        try
        {
            _main ??= new MainWindow(this);
            if (!_main.IsVisible) _main.Show();
            if (_main.WindowState == WindowState.Minimized) _main.WindowState = WindowState.Normal;
            _main.Activate();
            IntPtr hwnd = WindowPlacement.HandleOf(_main);
            if (hwnd != IntPtr.Zero) NativeMethods.SetForegroundWindow(hwnd);
        }
        catch (Exception ex)
        {
            Store.Log("Не удалось открыть главное окно: " + ex);
        }
    }

    private void CreateTray()
    {
        _trayMenu = new Forms.ContextMenuStrip();
        var openItem = new Forms.ToolStripMenuItem("Открыть ShotOverlay") { Font = new Drawing.Font(_trayMenu.Font, Drawing.FontStyle.Bold) };
        openItem.Click += (_, _) => ShowMainWindow();

        _trayCaptureItem = new Forms.ToolStripMenuItem("Сделать скриншот области");
        _trayCaptureItem.Click += (_, _) => BeginCapture();

        _trayEditorItem = new Forms.ToolStripMenuItem("Редактор последнего снимка");
        _trayEditorItem.Click += (_, _) => OpenEditorForLatest();

        _trayHubItem = new Forms.ToolStripMenuItem("Центр оверлея и заметки");
        _trayHubItem.Click += (_, _) => ToggleHub();

        var exitItem = new Forms.ToolStripMenuItem("Выход");
        exitItem.Click += (_, _) => RequestExit();

        _trayMenu.Items.Add(openItem);
        _trayMenu.Items.Add(new Forms.ToolStripSeparator());
        _trayMenu.Items.Add(_trayCaptureItem);
        _trayMenu.Items.Add(_trayEditorItem);
        _trayMenu.Items.Add(_trayHubItem);
        _trayMenu.Items.Add(new Forms.ToolStripSeparator());
        _trayMenu.Items.Add(exitItem);

        try
        {
            _trayIcon = Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? string.Empty);
            _ownsTrayIcon = _trayIcon != null;
        }
        catch
        {
            _trayIcon = null;
        }
        _trayIcon ??= Drawing.SystemIcons.Application;
        _tray = new Forms.NotifyIcon
        {
            Icon = _trayIcon,
            Text = "ShotOverlay — скриншоты и оверлей",
            ContextMenuStrip = _trayMenu,
            Visible = true,
        };
        _tray.DoubleClick += (_, _) => ShowMainWindow();
        UpdateTrayMenu();
    }

    private void UpdateTrayMenu()
    {
        if (_trayCaptureItem == null || _trayEditorItem == null) return;
        _trayCaptureItem.ShortcutKeyDisplayString = Data.Settings.CaptureDisplay;
        _trayEditorItem.ShortcutKeyDisplayString = Data.Settings.EditorDisplay;
        if (_trayHubItem != null) _trayHubItem.ShortcutKeyDisplayString = Data.Settings.HubDisplay;
    }

    public void RequestExit()
    {
        if (IsExiting) return;
        IsExiting = true;
        CloseHub(restoreFocus: false);
        CloseGallery(restoreFocus: false);
        try { CloseEditorIfOpen(); } catch (Exception ex) { Store.Log("Ошибка закрытия редактора при выходе: " + ex.Message); }
        try { Cards.CloseAll(); } catch (Exception ex) { Store.Log("Ошибка закрытия карточек при выходе: " + ex.Message); }
        try { _toast?.HideImmediately(); } catch { /* ignore */ }
        Application.Current.Shutdown();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        IsExiting = true;
        _resizeWatch.Stop();
        CloseHub(restoreFocus: false);
        CloseGallery(restoreFocus: false);

        try { CloseEditorIfOpen(); } catch (Exception ex) { Store.Log("Ошибка закрытия редактора: " + ex.Message); }
        try { Cards.Dispose(); } catch (Exception ex) { Store.Log("Ошибка закрытия карточек: " + ex.Message); }
        try { _toast?.HideImmediately(); _toast?.Close(); } catch { /* ignore */ }

        try
        {
            _hotkeys.Pressed -= OnHotkeyMessage;
            _hotkeys.Dispose();
        }
        catch (Exception ex) { Store.Log("Ошибка освобождения горячих клавиш: " + ex.Message); }

        try
        {
            if (_tray != null)
            {
                _tray.Visible = false;
                _tray.Dispose();
            }
            _trayMenu?.Dispose();
            if (_ownsTrayIcon) _trayIcon?.Dispose();
        }
        catch (Exception ex) { Store.Log("Ошибка освобождения трея: " + ex.Message); }
    }
}
