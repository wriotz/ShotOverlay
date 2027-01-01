using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using ShotOverlay.Services;

namespace ShotOverlay;

public partial class App : Application
{
    private Mutex? _mutex;
    private bool _ownsMutex;
    private EventWaitHandle? _activateEvent;
    private RegisteredWaitHandle? _registeredWait;
    private AppController? _controller;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            // WinForms-селектор области работает в нашем же цикле сообщений. В режиме ThrowException
            // исключение из его обработчика всплывает в CaptureFlowAsync, а не открывает системный
            // ThreadExceptionDialog, которому в single-file сборке может не хватать зависимостей.
            System.Windows.Forms.Application.SetUnhandledExceptionMode(System.Windows.Forms.UnhandledExceptionMode.ThrowException);
            string? dataDir = GetArgValue(e.Args, "--data-dir");
            bool minimized = e.Args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));
#if DEBUG
            // Только для отладочной сборки: позволяет средствам автоматизации снимать окна оверлея.
            if (e.Args.Any(a => string.Equals(a, "--no-capture-exclusion", StringComparison.OrdinalIgnoreCase)))
                NativeMethods.CaptureExclusionDisabled = true;
            if (e.Args.Any(a => string.Equals(a, "--skip-hotkeys", StringComparison.OrdinalIgnoreCase)))
                AppController.DebugSkipHotkeyRegistration = true;
            if (e.Args.Any(a => string.Equals(a, "--demo-topmost", StringComparison.OrdinalIgnoreCase)))
                AppController.DebugMainTopmost = true;
            if (e.Args.Any(a => string.Equals(a, "--resize-selftest", StringComparison.OrdinalIgnoreCase)))
                AppController.DebugResizeSelfTest = true;
            if (e.Args.Any(a => string.Equals(a, "--open-hub", StringComparison.OrdinalIgnoreCase)))
                AppController.DebugOpenHub = true;
            if (e.Args.Any(a => string.Equals(a, "--hub-selftest", StringComparison.OrdinalIgnoreCase)))
                AppController.DebugHubChordSelfTest = true;
            if (e.Args.Any(a => string.Equals(a, "--open-gallery", StringComparison.OrdinalIgnoreCase)))
                AppController.DebugOpenGallery = true;
#endif
            string key = BuildInstanceKey(dataDir);

            _mutex = new Mutex(initiallyOwned: true, name: @"Local\ShotOverlay_" + key, out bool createdNew);
            _ownsMutex = createdNew;
            if (!createdNew)
            {
                // Второй экземпляр просто показывает уже работающее окно и завершается.
                try
                {
                    using EventWaitHandle existing = EventWaitHandle.OpenExisting(@"Local\ShotOverlay_Activate_" + key);
                    existing.Set();
                }
                catch { /* первый экземпляр мог ещё не создать событие */ }
                _mutex.Dispose();
                _mutex = null;
                Shutdown();
                return;
            }

            _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\ShotOverlay_Activate_" + key);
            _registeredWait = ThreadPool.RegisterWaitForSingleObject(_activateEvent,
                (_, _) => Dispatcher.BeginInvoke(new Action(() => _controller?.ShowMainWindow())),
                null, Timeout.Infinite, executeOnlyOnce: false);

            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;

            var store = new DataStore(dataDir);
            _controller = new AppController(store);
            _controller.Start(minimized);
        }
        catch (Exception ex)
        {
            try
            {
                MessageBox.Show("Не удалось запустить ShotOverlay:\n\n" + ex.Message, "ShotOverlay",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch { /* ignore */ }
            Shutdown(1);
        }
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        try { _controller?.RequestExit(); } catch { /* ignore */ }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try { _controller?.Store.Log("Необработанное исключение UI: " + e.Exception); } catch { /* ignore */ }
        e.Handled = true;
        try
        {
            MessageBox.Show("Произошла непредвиденная ошибка, но приложение продолжает работу:\n\n" + e.Exception.Message,
                "ShotOverlay", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch { /* ignore */ }
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        try { _controller?.Store.Log("Необработанное исключение: " + e.ExceptionObject); } catch { /* ignore */ }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _registeredWait?.Unregister(null); } catch { /* ignore */ }
        _registeredWait = null;
        _activateEvent?.Dispose();
        _activateEvent = null;

        try { _controller?.Dispose(); } catch { /* ignore */ }
        _controller = null;

        if (_ownsMutex && _mutex != null)
        {
            try { _mutex.ReleaseMutex(); } catch { /* ignore */ }
        }
        _mutex?.Dispose();
        _mutex = null;
        _ownsMutex = false;
        base.OnExit(e);
    }

    private static string? GetArgValue(string[] args, string name)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                return i + 1 < args.Length ? args[i + 1] : null;
            string prefix = name + "=";
            if (args[i].StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return args[i][prefix.Length..];
        }
        return null;
    }

    private static string BuildInstanceKey(string? dataDir)
    {
        string root = string.IsNullOrWhiteSpace(dataDir)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ShotOverlay")
            : Path.GetFullPath(dataDir);
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(root.ToLowerInvariant()));
        return Convert.ToHexString(hash)[..16];
    }
}
