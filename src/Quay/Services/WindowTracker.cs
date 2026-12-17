using System.Diagnostics;
using System.Windows.Threading;
using Quay.Core;
using Quay.Interop;

namespace Quay.Services;

/// <summary>
/// Event-driven list of app windows. WinEvent hooks tell us something changed; we debounce and re-enumerate,
/// so there is no polling while nothing happens.
/// </summary>
internal sealed class WindowTracker : IDisposable
{
    private static readonly HashSet<string> IgnoredClasses = new(StringComparer.Ordinal)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow",
        "Windows.UI.Composition.DesktopWindowContentBridge", "XamlExplorerHostIslandWindow",
    };

    private readonly uint _ownPid = (uint)Environment.ProcessId;
    private readonly DispatcherTimer _debounce;
    private readonly List<IntPtr> _hooks = new();
    private readonly Win32.WinEventProc _proc; // kept alive for the native hook
    private readonly Dictionary<IntPtr, (string? Exe, string? AppId)> _identity = new();

    public event Action? Changed;
    public IReadOnlyList<WindowInfo> Windows { get; private set; } = Array.Empty<WindowInfo>();
    public IntPtr Foreground { get; private set; }

    public WindowTracker()
    {
        _proc = OnWinEvent;
        _debounce = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(90) };
        _debounce.Tick += (_, _) => { _debounce.Stop(); Refresh(); };
    }

    public void Start()
    {
        Hook(Win32.EVENT_SYSTEM_FOREGROUND, Win32.EVENT_SYSTEM_FOREGROUND);
        Hook(Win32.EVENT_SYSTEM_MINIMIZESTART, Win32.EVENT_SYSTEM_MINIMIZEEND);
        Hook(Win32.EVENT_OBJECT_DESTROY, Win32.EVENT_OBJECT_HIDE);
        Hook(Win32.EVENT_OBJECT_NAMECHANGE, Win32.EVENT_OBJECT_NAMECHANGE);
        Hook(Win32.EVENT_OBJECT_CLOAKED, Win32.EVENT_OBJECT_UNCLOAKED);
        Refresh();
    }

    private void Hook(uint min, uint max)
    {
        IntPtr h = Win32.SetWinEventHook(min, max, IntPtr.Zero, _proc, 0, 0, Win32.WINEVENT_OUTOFCONTEXT | Win32.WINEVENT_SKIPOWNPROCESS);
        if (h != IntPtr.Zero) _hooks.Add(h);
        else Log.Error($"SetWinEventHook {min:X}-{max:X} failed");
    }

    private void OnWinEvent(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != Win32.OBJID_WINDOW || idChild != Win32.CHILDID_SELF || hwnd == IntPtr.Zero) return;
        if (evt == Win32.EVENT_SYSTEM_FOREGROUND)
        {
            // Foreground changes should feel instant on the dock's active indicator.
            Foreground = hwnd;
            _debounce.Stop();
            Refresh();
            return;
        }
        if (!_debounce.IsEnabled) _debounce.Start();
    }

    public void Refresh()
    {
        var list = new List<WindowInfo>();
        var alive = new HashSet<IntPtr>();
        Win32.EnumWindows((hwnd, _) =>
        {
            if (IsAppWindow(hwnd))
            {
                alive.Add(hwnd);
                var (exe, appId) = IdentityOf(hwnd);
                list.Add(new WindowInfo(hwnd, Win32.GetText(hwnd), exe, appId, Win32.IsIconic(hwnd)));
            }
            return true;
        }, IntPtr.Zero);

        foreach (var dead in _identity.Keys.Where(k => !alive.Contains(k)).ToList()) _identity.Remove(dead);

        Foreground = Win32.GetForegroundWindow();
        Windows = list;
        Changed?.Invoke();
    }

    private bool IsAppWindow(IntPtr hwnd)
    {
        if (!Win32.IsWindowVisible(hwnd) || Win32.GetWindow(hwnd, Win32.GW_OWNER) != IntPtr.Zero) return false;
        long ex = Win32.GetExStyle(hwnd);
        bool appWindow = (ex & Win32.WS_EX_APPWINDOW) != 0;
        if (!appWindow && ((ex & Win32.WS_EX_TOOLWINDOW) != 0 || (ex & Win32.WS_EX_NOACTIVATE) != 0)) return false;
        if (Win32.IsCloaked(hwnd)) return false; // suspended UWP frames, windows on other virtual desktops
        if (Win32.GetWindowTextLength(hwnd) == 0) return false;
        Win32.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == _ownPid) return false;
        return !IgnoredClasses.Contains(Win32.GetClass(hwnd));
    }

    private (string? Exe, string? AppId) IdentityOf(IntPtr hwnd)
    {
        if (_identity.TryGetValue(hwnd, out var id)) return id;
        Win32.GetWindowThreadProcessId(hwnd, out uint pid);
        string? exe = Win32.GetProcessPath(pid);
        string? appId = null;
        try { appId = Shell.GetWindowAppId(hwnd); }
        catch (Exception ex) { Log.Error("AppId lookup failed", ex); }
        appId ??= Win32.GetPackagedAppId(pid); // packaged apps that don't label their windows
        id = (exe, appId);
        // Don't cache UWP frames that haven't announced their app yet; they do so a moment after creation.
        if (appId is not null || exe is null || !exe.EndsWith("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
            _identity[hwnd] = id;
        return id;
    }

    public void Dispose()
    {
        _debounce.Stop();
        foreach (var h in _hooks) Win32.UnhookWinEvent(h);
        _hooks.Clear();
    }
}

internal static class Launcher
{
    public static bool Start(string target)
    {
        try
        {
            // Inside an MSIX package, start apps through the shell so they don't inherit our package context.
            bool viaShell = target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) || Win32.IsPackaged();
            var psi = viaShell
                ? new ProcessStartInfo("explorer.exe", Quote(target)) { UseShellExecute = true }
                : new ProcessStartInfo(target) { UseShellExecute = true };
            Process.Start(psi);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error($"Launch failed: {target}", ex);
            return false;
        }
    }

    private static string Quote(string s) => s.Contains(' ') ? $"\"{s}\"" : s;

    public static void Activate(IntPtr hwnd)
    {
        if (Win32.IsIconic(hwnd)) Win32.ShowWindowAsync(hwnd, Win32.SW_RESTORE); // async: a hung app can't stall the dock
        Win32.SetForegroundWindow(hwnd);
    }

    public static void Minimize(IntPtr hwnd) => Win32.ShowWindowAsync(hwnd, Win32.SW_MINIMIZE);

    public static void Close(IntPtr hwnd) => Win32.PostMessage(hwnd, Win32.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
}

internal static class PinImporter
{
    /// <summary>First run: copy the user's existing Windows taskbar pins so the dock feels like theirs immediately.</summary>
    public static List<PinnedApp> FromWindowsTaskbar()
    {
        var pins = new List<PinnedApp>();
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
        try
        {
            if (Directory.Exists(dir))
            {
                foreach (var lnk in Directory.EnumerateFiles(dir, "*.lnk").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    string? target = Shell.GetFileProperty(lnk, Shell.PKEY_Link_TargetParsingPath);
                    string? appId = Shell.GetFileProperty(lnk, Shell.PKEY_AppUserModel_ID);
                    string? exe = target is not null && target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? target : null;
                    // Explorer's pin carries an AppId, but Explorer's own windows don't report one: match them by exe.
                    if (exe is null && string.Equals(appId, ExplorerAppId, StringComparison.OrdinalIgnoreCase)) exe = ExplorerExe;
                    pins.Add(new PinnedApp
                    {
                        Name = Path.GetFileNameWithoutExtension(lnk),
                        Launch = lnk,
                        ExePath = exe,
                        AppId = appId,
                    });
                }
            }
        }
        catch (Exception ex) { Log.Error("Importing taskbar pins failed", ex); }

        // The user's own File Explorer pin often targets a shell folder rather than explorer.exe, so check all three.
        bool hasExplorer = pins.Any(p => p.ExePath?.EndsWith("explorer.exe", StringComparison.OrdinalIgnoreCase) == true
                                         || string.Equals(p.AppId, "Microsoft.Windows.Explorer", StringComparison.OrdinalIgnoreCase)
                                         || string.Equals(p.Name, "File Explorer", StringComparison.OrdinalIgnoreCase));
        if (!hasExplorer)
            pins.Insert(0, new PinnedApp { Name = "File Explorer", Launch = ExplorerExe, ExePath = ExplorerExe });
        return pins;
    }

    private const string ExplorerAppId = "Microsoft.Windows.Explorer";
    private static string ExplorerExe => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
}
