using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Quay.Core;
using Quay.Interop;

namespace Quay.Services;

/// <summary>A running app that has (or had) an icon in the Windows tray.</summary>
internal sealed record BackgroundApp(string Name, string Path, ImageSource? Icon, IReadOnlyList<uint> Pids);

/// <summary>
/// The apps running in the background, read the safe way: Windows 11 keeps a record of every tray icon
/// (HKCU\Control Panel\NotifyIconSettings: the app's path and a PNG of its icon). Quay only reads those records and
/// matches them to running processes. It never stands between apps and the tray and never sends them messages,
/// so nothing it does can make another app wait. Call <see cref="Read"/> off the UI thread.
/// </summary>
internal static partial class BackgroundApps
{
    private const string Key = @"Control Panel\NotifyIconSettings";
    private static readonly Dictionary<string, (string Name, ImageSource? Icon)> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A tray record: the app's path as Windows stores it, its tooltip and its icon snapshot.</summary>
    internal sealed record Record(string StoredPath, string? Tip, byte[]? Snapshot);

    public static IReadOnlyList<BackgroundApp> Read()
    {
        try
        {
            var records = ReadRecords();
            var running = RunningProcesses();
            string self = Environment.ProcessPath ?? "";
            var apps = new List<BackgroundApp>();
            foreach (var group in Match(records, running, ResolveKnownFolder))
            {
                if (group.Path.Equals(self, StringComparison.OrdinalIgnoreCase)) continue;
                if (System.IO.Path.GetFileName(group.Path).Equals("explorer.exe", StringComparison.OrdinalIgnoreCase)) continue;
                var (name, icon) = Describe(group.Path, group.Record);
                apps.Add(new BackgroundApp(name, group.Path, icon, group.Pids));
            }
            return Disambiguate(apps).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        catch (Exception ex)
        {
            Log.Error("Reading background apps failed", ex);
            return Array.Empty<BackgroundApp>();
        }
    }

    /// <summary>Apps that share a name (several Electron apps all say "Electron") get their folder's name instead.</summary>
    internal static List<BackgroundApp> Disambiguate(List<BackgroundApp> apps)
    {
        var shared = apps.GroupBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).Where(g => g.Count() > 1)
            .Select(g => g.Key).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        return apps.Select(a => shared.Contains(a.Name) ? a with { Name = FolderName(a.Path) ?? a.Name } : a).ToList();
    }

    /// <summary>The app's own folder: skips version folders ("app-1.2.3", "1.0.4") and plain "bin".</summary>
    internal static string? FolderName(string path)
    {
        var dir = System.IO.Path.GetDirectoryName(path);
        while (!string.IsNullOrEmpty(dir))
        {
            var name = System.IO.Path.GetFileName(dir);
            bool generic = name.Length == 0 || name.Equals("bin", StringComparison.OrdinalIgnoreCase)
                || Regex.IsMatch(name, @"^(app-)?v?\d+(\.\d+)*", RegexOptions.IgnoreCase);
            if (!generic) return name;
            dir = System.IO.Path.GetDirectoryName(dir);
        }
        return null;
    }

    /// <summary>Records whose app is running, one per app path, with that app's process ids.</summary>
    internal static List<(string Path, Record Record, IReadOnlyList<uint> Pids)> Match(
        IEnumerable<Record> records, IReadOnlyDictionary<string, List<uint>> running, Func<string, string?> resolve)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<(string, Record, IReadOnlyList<uint>)>();
        foreach (var r in records)
        {
            var path = resolve(r.StoredPath);
            if (path is null || !running.TryGetValue(path, out var pids) || !seen.Add(path)) continue;
            result.Add((path, r, pids));
        }
        return result;
    }

    /// <summary>Windows stores paths under known folders as "{folder id}\rest"; this turns them back into real paths.</summary>
    internal static string? ResolveKnownFolder(string stored) => ResolveKnownFolder(stored, KnownFolderPath);

    internal static string? ResolveKnownFolder(string stored, Func<Guid, string?> folder)
    {
        var m = KnownFolderPattern().Match(stored);
        if (!m.Success) return stored.Length > 0 ? stored : null;
        var root = folder(Guid.Parse(m.Groups[1].Value));
        return root is null ? null : System.IO.Path.Combine(root, m.Groups[2].Value.TrimStart('\\'));
    }

    [GeneratedRegex(@"^\{([0-9A-Fa-f-]{36})\}(.*)$")]
    private static partial Regex KnownFolderPattern();

    private static List<Record> ReadRecords()
    {
        var list = new List<Record>();
        using var root = Registry.CurrentUser.OpenSubKey(Key); // read-only
        if (root is null) return list;
        foreach (var name in root.GetSubKeyNames())
        {
            using var k = root.OpenSubKey(name);
            if (k?.GetValue("ExecutablePath") is not string path) continue;
            list.Add(new Record(path, k.GetValue("InitialTooltip") as string, k.GetValue("IconSnapshot") as byte[]));
        }
        return list;
    }

    private static Dictionary<string, List<uint>> RunningProcesses()
    {
        var map = new Dictionary<string, List<uint>>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                if (p.Id <= 4) continue;
                var path = Win32.GetProcessPath((uint)p.Id);
                if (path is null) continue;
                if (!map.TryGetValue(path, out var pids)) map[path] = pids = new List<uint>();
                pids.Add((uint)p.Id);
            }
        }
        return map;
    }

    private static (string Name, ImageSource? Icon) Describe(string path, Record r)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(path, out var known)) return known;
            string name = "";
            try { name = FileVersionInfo.GetVersionInfo(path).FileDescription ?? ""; } catch { }
            if (string.IsNullOrWhiteSpace(name)) name = FirstLine(r.Tip) ?? System.IO.Path.GetFileNameWithoutExtension(path);
            var described = (name.Trim(), Png(r.Snapshot));
            Cache[path] = described;
            return described;
        }
    }

    private static string? FirstLine(string? s) =>
        string.IsNullOrWhiteSpace(s) ? null : s.Split('\n', '\r').FirstOrDefault(l => l.Trim().Length > 0)?.Trim();

    private static ImageSource? Png(byte[]? bytes)
    {
        if (bytes is null || bytes.Length < 8) return null;
        try
        {
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.StreamSource = new MemoryStream(bytes);
            img.EndInit();
            img.Freeze(); // made off the UI thread: frozen so the UI thread may use it
            return img;
        }
        catch { return null; }
    }

    // ------------------------------------------------------------------ actions (UI thread, user-initiated)

    /// <summary>Brings the app's window forward; if it has none showing, starts the app again, which for a
    /// tray app usually opens its window (the same as clicking its tray icon).</summary>
    public static void Open(BackgroundApp app)
    {
        var window = VisibleWindow(app.Pids);
        if (window != IntPtr.Zero) { Launcher.Activate(window); return; }
        var aumid = app.Pids.Select(AppUserModelId).FirstOrDefault(a => a is not null);
        Launcher.Start(aumid is not null ? @"shell:AppsFolder\" + aumid : app.Path);
    }

    /// <summary>Ends the app's processes, like End task in Task Manager. Returns false if Windows refused
    /// (for example an app running as administrator).</summary>
    public static bool ForceQuit(BackgroundApp app)
    {
        bool all = true;
        foreach (var pid in app.Pids)
        {
            try
            {
                using var p = Process.GetProcessById((int)pid);
                if (string.Equals(Win32.GetProcessPath(pid), app.Path, StringComparison.OrdinalIgnoreCase)) p.Kill();
            }
            catch (ArgumentException) { } // already gone
            catch (Exception ex) { all = false; Log.Error($"Could not end {app.Name} ({pid})", ex); }
        }
        return all;
    }

    private static IntPtr VisibleWindow(IReadOnlyList<uint> pids)
    {
        IntPtr found = IntPtr.Zero;
        Win32.EnumWindows((h, _) =>
        {
            Win32.GetWindowThreadProcessId(h, out uint pid);
            if (pids.Contains(pid) && Win32.IsWindowVisible(h) && !Win32.IsCloaked(h) && Win32.GetWindow(h, 4 /* GW_OWNER */) == IntPtr.Zero
                && (GetWindowLong(h, -20 /* GWL_EXSTYLE */) & 0x80 /* WS_EX_TOOLWINDOW */) == 0)
            {
                found = h;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    private static string? AppUserModelId(uint pid)
    {
        IntPtr h = Win32.OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            uint len = 256;
            var sb = new StringBuilder((int)len);
            return GetApplicationUserModelId(h, ref len, sb) == 0 ? sb.ToString() : null;
        }
        finally { Win32.CloseHandle(h); }
    }

    private static string? KnownFolderPath(Guid id)
    {
        if (SHGetKnownFolderPath(id, 0, IntPtr.Zero, out var p) != 0) return null;
        try { return Marshal.PtrToStringUni(p); }
        finally { Marshal.FreeCoTaskMem(p); }
    }

    [DllImport("shell32.dll")] private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetApplicationUserModelId(IntPtr process, ref uint length, StringBuilder id);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
}
