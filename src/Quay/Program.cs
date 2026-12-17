using System.Windows;
using System.Windows.Threading;
using Quay.Core;
using Quay.Services;
using Quay.UI;

namespace Quay;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // Apps opened from the dock inherit this folder as their working folder. If it were the install folder,
        // every one of them would hold it open, and uninstalling could not remove it until they all closed.
        try { Environment.CurrentDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); }
        catch (Exception) { /* keep the folder we were started in */ }

        var paths = AppPaths.Default();
        Log.Init(paths.Log);

        // Escape hatch: always puts the Windows taskbar back, even if the dock is not running.
        if (args.Any(a => a.Equals("--restore-taskbar", StringComparison.OrdinalIgnoreCase)))
        {
            new TaskbarController(paths.TaskbarJournal).RecoverFromPreviousRun();
            return 0;
        }

        // Installer and uninstaller: ask a running dock to close properly (it gives the taskbar back), then wait.
        if (args.Any(a => a.Equals("--quit", StringComparison.OrdinalIgnoreCase)))
            return QuitRunning() ? 0 : 1;

        using var mutex = new Mutex(true, SingleInstanceName, out bool first);
        if (!first)
        {
            Log.Info("Quay is already running; this launch exits");
            return 0;
        }

        var app = new App(paths);
        return app.Run();
    }

    internal const string SingleInstanceName = @"Local\Quay.Dock.SingleInstance";
    internal const string QuitEventName = @"Local\Quay.Dock.Quit";

    /// <summary>Signals a running Quay to quit and waits up to 10 s for it to be gone. True when none is left running.</summary>
    private static bool QuitRunning()
    {
        if (!EventWaitHandle.TryOpenExisting(QuitEventName, out var quit)) return true; // not running
        using (quit) quit.Set();
        for (int i = 0; i < 100; i++)
        {
            if (!Mutex.TryOpenExisting(SingleInstanceName, out var m)) return true;
            m.Dispose();
            Thread.Sleep(100);
        }
        return false;
    }
}

internal sealed class App : Application
{
    private readonly AppPaths _paths;
    private TaskbarController? _taskbar;
    private WindowTracker? _tracker;
    private DockWindow? _dock;

    public App(AppPaths paths)
    {
        _paths = paths;
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Log.Info($"Quay {typeof(App).Assembly.GetName().Version} starting");

        _taskbar = new TaskbarController(_paths.TaskbarJournal);
        _taskbar.RecoverFromPreviousRun();

        // Whatever happens, the user gets their taskbar back.
        DispatcherUnhandledException += OnUiException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            Log.Error("Fatal error", args.ExceptionObject as Exception);
            _taskbar?.Restore();
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => _taskbar?.Restore();
        SessionEnding += (_, _) => _taskbar?.Restore();

        var store = new SettingsStore(_paths.Settings);
        var settings = store.Load();
        if (!settings.PinsImported)
        {
            settings.Pins = PinImporter.FromWindowsTaskbar();
            settings.PinsImported = true;
            try { store.Save(settings); } catch (Exception ex) { Log.Error("Saving imported pins failed", ex); }
        }

        // Store apps pinned as their exe (older "Keep in Dock") get their proper Start entry: icon, name and launch.
        if (settings.Pins.Any(p => string.IsNullOrEmpty(p.AppId) && DockModel.PackageFamilyFromPath(p.ExePath ?? p.Launch) is not null))
        {
            try
            {
                if (DockModel.RepairStorePins(settings.Pins, Quay.Interop.Shell.EnumerateAppsFolder()))
                {
                    store.Save(settings);
                    Log.Info("Repaired Store app pins");
                }
            }
            catch (Exception ex) { Log.Error("Repairing Store app pins failed", ex); }
        }

        _tracker = new WindowTracker();
        _tracker.Start();
        _dock = new DockWindow(settings, store, _tracker, _taskbar);
        _dock.ShowDock();

        // "Quay.exe --quit" (used by the installer) sets this event: shut down the normal way.
        var quit = new EventWaitHandle(false, EventResetMode.AutoReset, Program.QuitEventName);
        new Thread(() =>
        {
            quit.WaitOne();
            Log.Info("Asked to quit");
            Dispatcher.BeginInvoke(() => Shutdown());
        }) { IsBackground = true, Name = "Quay quit listener" }.Start();

        // One line in the log a minute in, so memory use can be compared between versions.
        var memory = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(1) };
        memory.Tick += (_, _) => { memory.Stop(); LogMemory(); };
        memory.Start();
#if DEBUG
        var preview = Environment.GetCommandLineArgs().Select(a =>
            a == "--preview-menu" ? "menu" : a == "--preview-settings" ? "settings" : a == "--preview-notch" ? "notch" : a.StartsWith("--preview-widget=", StringComparison.Ordinal) ? a["--preview-widget=".Length..] : a.StartsWith("--preview-hover=", StringComparison.Ordinal) ? "hover:" + a["--preview-hover=".Length..] : null)
            .FirstOrDefault(a => a is not null);
        if (preview is not null)
        {
            var dock = _dock;
            var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
            t.Tick += (_, _) => { t.Stop(); dock.Preview(preview); };
            t.Start();
        }
#endif
    }

    private static void LogMemory()
    {
        var gc = GC.GetGCMemoryInfo();
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        Log.Info($"Memory after 1 min: {self.PrivateMemorySize64 / 1048576} MB private, {self.WorkingSet64 / 1048576} MB working set, " +
                 $"managed heap {gc.HeapSizeBytes / 1048576} MB ({gc.TotalCommittedBytes / 1048576} MB committed), " +
                 $"rendering {(System.Windows.Media.RenderCapability.Tier >> 16 == 0 ? "software" : "GPU")}");
    }

    private void OnUiException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("UI error", e.Exception);
        _taskbar?.Restore();
        e.Handled = true;
        Shutdown(1);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _dock?.Close(); } catch (Exception ex) { Log.Error("Closing dock failed", ex); }
        _tracker?.Dispose();
        _taskbar?.Dispose();
        Log.Info("Quay exited");
        base.OnExit(e);
    }
}
