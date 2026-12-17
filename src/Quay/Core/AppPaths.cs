namespace Quay.Core;

public sealed record AppPaths(string Root)
{
    public string Settings => Path.Combine(Root, "settings.json");
    public string TaskbarJournal => Path.Combine(Root, "taskbar-state.json");
    public string Log => Path.Combine(Root, "quay.log");

    public static AppPaths Default()
    {
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Quay");
        Directory.CreateDirectory(root);
        return new AppPaths(root);
    }
}

/// <summary>Tiny file log, capped at 1 MB with one rollover file.</summary>
public static class Log
{
    private static readonly object Gate = new();
    private static string? _path;
    private const long MaxBytes = 1024 * 1024;

    public static void Init(string path) => _path = path;

    public static void Info(string message) => Write("INFO ", message);
    public static void Error(string message, Exception? ex = null) => Write("ERROR", ex is null ? message : $"{message}: {ex}");

    private static void Write(string level, string message)
    {
        if (_path is null) return;
        lock (Gate)
        {
            try
            {
                var fi = new FileInfo(_path);
                if (fi.Exists && fi.Length > MaxBytes) File.Move(_path, _path + ".old", overwrite: true);
                File.AppendAllText(_path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level} {message}{Environment.NewLine}");
            }
            catch { /* logging must never take the dock down */ }
        }
    }
}
