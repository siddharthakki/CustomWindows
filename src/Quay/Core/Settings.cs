using System.Text.Json;

namespace Quay.Core;

public sealed class PinnedApp
{
    public string Name { get; set; } = "";
    /// <summary>A .lnk, an .exe, or shell:AppsFolder\{AUMID}.</summary>
    public string Launch { get; set; } = "";
    public string? ExePath { get; set; }
    public string? AppId { get; set; }
}

/// <summary>A place the user chose for the weather. Coordinates are stored rounded (about 1 km).</summary>
public sealed class WeatherPlace
{
    public string Name { get; set; } = "";
    public double Latitude { get; set; }
    public double Longitude { get; set; }
}

public sealed class TodoItem
{
    public string Text { get; set; } = "";
    public bool Done { get; set; }
}

/// <summary>A widget placed on the desktop: which one, and its top-left corner in screen pixels.</summary>
public sealed class DesktopWidgetSpot
{
    public string Key { get; set; } = "";
    public int X { get; set; }
    public int Y { get; set; }
    public CardSize Size { get; set; } = CardSize.Large;
}

/// <summary>How much a desktop card shows: a glance, the main facts, or the whole panel.</summary>
public enum CardSize { Small, Medium, Large }

public sealed class DockSettings
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;
    public List<PinnedApp> Pins { get; set; } = new();
    /// <summary>Set once the user's Windows taskbar pins were imported, so we never re-import over their edits.</summary>
    public bool PinsImported { get; set; }
    public double IconSize { get; set; } = 48;
    public double Magnification { get; set; } = 1.8;
    public bool HideWindowsTaskbar { get; set; }
    public bool AutoHide { get; set; }
    public bool AcrylicGlass { get; set; }
    /// <summary>The black island at the top of the screen.</summary>
    public bool ShowNotch { get; set; } = true;
    /// <summary>Glass preset key (see Theme.Presets).</summary>
    public string Theme { get; set; } = "auto";
    /// <summary>How tinted the glass is: 0 clearest, 1 most frosted.</summary>
    public double GlassOpacity { get; set; } = 0.45;
    /// <summary>0 = matte glass, 1 = a deep wet shine on cards, panels and the dock.</summary>
    public double Gloss { get; set; } = 0.6;
    public WeatherPlace? WeatherPlace { get; set; }
    /// <summary>"auto" follows the region (°F in the US), or "c" / "f".</summary>
    public string TemperatureUnit { get; set; } = "auto";
    /// <summary>World Time widget: Windows time zone ids, in the user's order.</summary>
    public List<string> WorldClocks { get; set; } = new();
    /// <summary>To-Do widget items, stored with the rest of the settings on this PC only.</summary>
    public List<TodoItem> Todos { get; set; } = new();
    /// <summary>Widgets the user switched off, by key. Stored as an opt-out list so new widgets appear by default.</summary>
    public List<string> HiddenWidgets { get; set; } = new();
    /// <summary>Widgets floating on the desktop, one card per widget.</summary>
    public List<DesktopWidgetSpot> DesktopWidgets { get; set; } = new();

    public void Clamp()
    {
        HiddenWidgets ??= new();
        DesktopWidgets ??= new();
        DesktopWidgets.RemoveAll(d => d is null || string.IsNullOrWhiteSpace(d.Key));
        DesktopWidgets = DesktopWidgets.GroupBy(d => d.Key).Select(g => g.First()).ToList();
        foreach (var d in DesktopWidgets)
            if (!Enum.IsDefined(d.Size)) d.Size = CardSize.Large;
        WorldClocks ??= new();
        Todos ??= new();
        Todos.RemoveAll(t => t is null || string.IsNullOrWhiteSpace(t.Text));
        Theme = string.IsNullOrWhiteSpace(Theme) ? "auto" : Theme;
        GlassOpacity = Math.Clamp(double.IsFinite(GlassOpacity) ? GlassOpacity : 0.45, 0, 1);
        Gloss = Math.Clamp(double.IsFinite(Gloss) ? Gloss : 0.6, 0, 1);
        TemperatureUnit = TemperatureUnit is "c" or "f" ? TemperatureUnit : "auto";
        if (WeatherPlace is { } wp && (!double.IsFinite(wp.Latitude) || !double.IsFinite(wp.Longitude) || Math.Abs(wp.Latitude) > 90 || Math.Abs(wp.Longitude) > 180))
            WeatherPlace = null;
        IconSize = Math.Clamp(double.IsFinite(IconSize) ? IconSize : 48, 32, 96);
        Magnification = Math.Clamp(double.IsFinite(Magnification) ? Magnification : 1.8, 1.0, 2.5);
        Pins ??= new();
        Pins.RemoveAll(p => p is null || string.IsNullOrWhiteSpace(p.Launch));
    }
}

/// <summary>JSON settings with atomic writes. A corrupt file is set aside, never silently overwritten.</summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string _path;

    public SettingsStore(string path) => _path = path;

    public DockSettings Load()
    {
        if (!File.Exists(_path)) return new DockSettings();
        try
        {
            var s = JsonSerializer.Deserialize<DockSettings>(File.ReadAllText(_path), Json) ?? new DockSettings();
            s.Clamp();
            return s;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            Log.Error("Settings unreadable; starting with defaults", ex);
            try { File.Move(_path, _path + ".corrupt-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), overwrite: true); } catch { }
            return new DockSettings();
        }
    }

    public void Save(DockSettings s)
    {
        s.Version = DockSettings.CurrentVersion;
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        string tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(s, Json));
        File.Move(tmp, _path, overwrite: true);
    }
}
