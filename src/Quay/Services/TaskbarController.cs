using System.Text.Json;
using Quay.Core;
using Quay.Interop;

namespace Quay.Services;

/// <summary>
/// Hides and restores the Windows taskbar. Safety rules:
/// <list type="bullet">
/// <item>The original state is written to a journal BEFORE anything changes, so a crash or kill can always be undone
/// (next launch, or <c>Quay.exe --restore-taskbar</c>).</item>
/// <item>Only non-persistent changes: the taskbar window is hidden and the work area set without SPIF_UPDATEINIFILE.
/// No registry writes, so restarting Explorer or rebooting also restores everything.</item>
/// </list>
/// </summary>
internal sealed class TaskbarController : IDisposable
{
    private sealed record Journal(int Left, int Top, int Right, int Bottom, DateTime SavedUtc);

    private readonly string _journalPath;
    private Win32.RECT _originalWorkArea;
    private int _reservePx;
    private IntPtr _hook;
    private DateTime _hideWindowStart;
    private int _hidesInWindow;
    private readonly Win32.WinEventProc _proc;

    public bool IsHidden { get; private set; }

    public TaskbarController(string journalPath)
    {
        _journalPath = journalPath;
        _proc = OnShowEvent;
    }

    /// <summary>Undo whatever a previous run left behind. Idempotent.</summary>
    public void RecoverFromPreviousRun()
    {
        if (!File.Exists(_journalPath)) return;
        try
        {
            var j = JsonSerializer.Deserialize<Journal>(File.ReadAllText(_journalPath));
            SetTaskbarsVisible(true);
            if (j is not null && j.Right > j.Left && j.Bottom > j.Top) SetWorkArea(new Win32.RECT(j.Left, j.Top, j.Right, j.Bottom));
            Log.Info("Restored the taskbar left hidden by a previous run");
        }
        catch (Exception ex) { Log.Error("Taskbar recovery failed", ex); SetTaskbarsVisible(true); }
        TryDelete();
    }

    /// <param name="reserveBottomPx">Screen space kept free at the bottom for the dock (0 when the dock auto-hides).</param>
    public void Hide(int reserveBottomPx)
    {
        _reservePx = Math.Max(0, reserveBottomPx);
        if (!IsHidden)
        {
            _originalWorkArea = GetWorkArea();
            var r = _originalWorkArea;
            Directory.CreateDirectory(Path.GetDirectoryName(_journalPath)!);
            File.WriteAllText(_journalPath, JsonSerializer.Serialize(new Journal(r.Left, r.Top, r.Right, r.Bottom, DateTime.UtcNow)));
            IsHidden = true;
            InstallHook();
            Log.Info($"Hiding taskbar; original work area {r}");
        }
        SetTaskbarsVisible(false);
        ApplyWorkArea();
    }

    public void Restore()
    {
        if (!IsHidden) return;
        IsHidden = false;
        RemoveHook();
        SetTaskbarsVisible(true);
        SetWorkArea(_originalWorkArea);
        TryDelete();
        Log.Info("Taskbar restored");
    }

    /// <summary>Explorer restarted (TaskbarCreated) or the display changed: re-assert our state.</summary>
    public void Reapply()
    {
        if (!IsHidden) return;
        RemoveHook();
        InstallHook(); // Explorer may have a new process id
        SetTaskbarsVisible(false);
        ApplyWorkArea();
    }

    private void ApplyWorkArea()
    {
        var mon = Win32.GetPrimaryMonitorRect(workArea: false);
        SetWorkArea(new Win32.RECT(mon.Left, mon.Top, mon.Right, mon.Bottom - _reservePx));
    }

    private static Win32.RECT GetWorkArea()
    {
        var r = new Win32.RECT();
        Win32.SystemParametersInfo(Win32.SPI_GETWORKAREA, 0, ref r, 0);
        return r;
    }

    /// <summary>
    /// Sets the work area without ever waiting on other apps. SPIF_SENDCHANGE would wait on every window on the PC
    /// while Quay's UI thread is blocked, so one hung app could freeze the dock and anything waiting on it. Instead
    /// the change is announced from a background thread, and windows that don't answer within a second are skipped.
    /// </summary>
    private static void SetWorkArea(Win32.RECT r)
    {
        if (r.Width <= 0 || r.Height <= 0) return;
        var current = GetWorkArea();
        if (current.Left == r.Left && current.Top == r.Top && current.Right == r.Right && current.Bottom == r.Bottom) return;
        Win32.SystemParametersInfo(Win32.SPI_SETWORKAREA, 0, ref r, 0);
        new Thread(() =>
        {
            try
            {
                Win32.SendMessageTimeout(Win32.HWND_BROADCAST, Win32.WM_SETTINGCHANGE, (IntPtr)Win32.SPI_SETWORKAREA, null,
                    Win32.SMTO_ABORTIFHUNG, 1000, out _);
            }
            catch (Exception ex) { Log.Error("Work area broadcast failed", ex); }
        }) { IsBackground = true, Name = "Quay work area broadcast" }.Start();
    }

    /// <summary>The taskbar windows, Explorer's only: another program could register a window of the same class.</summary>
    private static IEnumerable<IntPtr> TaskbarWindows()
    {
        foreach (var cls in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd" })
        {
            IntPtr h = IntPtr.Zero;
            while ((h = Win32.FindWindowEx(IntPtr.Zero, h, cls, null)) != IntPtr.Zero)
                if (IsExplorer(h)) yield return h;
        }
    }

    private static bool IsExplorer(IntPtr hwnd)
    {
        Win32.GetWindowThreadProcessId(hwnd, out uint pid);
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById((int)pid);
            return p.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private static void SetTaskbarsVisible(bool visible)
    {
        foreach (var h in TaskbarWindows()) Win32.ShowWindowAsync(h, visible ? Win32.SW_SHOWNA : Win32.SW_HIDE);
    }

    // Explorer re-shows the taskbar in some situations (e.g. the Start menu). Hide it again when it does.
    private void InstallHook()
    {
        IntPtr tray = TaskbarWindows().FirstOrDefault();
        if (tray == IntPtr.Zero) return;
        Win32.GetWindowThreadProcessId(tray, out uint explorerPid);
        _hook = Win32.SetWinEventHook(Win32.EVENT_OBJECT_SHOW, Win32.EVENT_OBJECT_SHOW, IntPtr.Zero, _proc, explorerPid, 0, Win32.WINEVENT_OUTOFCONTEXT);
    }

    private void RemoveHook()
    {
        if (_hook != IntPtr.Zero) Win32.UnhookWinEvent(_hook);
        _hook = IntPtr.Zero;
    }

    private void OnShowEvent(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (!IsHidden || idObject != Win32.OBJID_WINDOW || hwnd == IntPtr.Zero) return;
        string cls = Win32.GetClass(hwnd);
        if (cls is not ("Shell_TrayWnd" or "Shell_SecondaryTrayWnd")) return;
        // Never fight Explorer: if it keeps showing the taskbar, stop re-hiding it for a while.
        var now = DateTime.UtcNow;
        if (now - _hideWindowStart > TimeSpan.FromSeconds(10)) { _hideWindowStart = now; _hidesInWindow = 0; }
        if (++_hidesInWindow > 6)
        {
            if (_hidesInWindow == 7) Log.Info("Explorer keeps showing the taskbar; not re-hiding it for now");
            return;
        }
        Win32.ShowWindowAsync(hwnd, Win32.SW_HIDE);
    }

    private void TryDelete()
    {
        try { File.Delete(_journalPath); } catch (Exception ex) { Log.Error("Could not delete taskbar journal", ex); }
    }

    public void Dispose()
    {
        Restore();
        RemoveHook();
    }
}
