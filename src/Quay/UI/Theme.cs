using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace Quay.UI;

/// <summary>
/// A named look for the glass: a light or dark base (or the Windows setting), an optional tint, and an optional accent
/// for switches, today's date and other highlights (otherwise the Windows accent colour). Group sorts the picker.
/// </summary>
internal sealed record ThemePreset(string Key, string Name, ThemeBase Base, Color? TintFrom = null, Color? TintTo = null,
    double OpacityScale = 1, Color? Accent = null, string Group = "Glass");

internal enum ThemeBase { System, Light, Dark }

/// <summary>
/// Colours for the glass. The fill is deliberately thin: the blur underneath does the work, the fill only adds a tint
/// and a top-lit sheen. A preset picks the base and tint; the glass-opacity setting decides how much tint there is.
/// </summary>
internal sealed record Theme
{
    public static readonly ThemePreset[] Presets =
    {
        new("auto", "Automatic", ThemeBase.System),
        new("crystal", "Crystal", ThemeBase.System, OpacityScale: 0.4),
        new("frost", "Frost", ThemeBase.Light),
        new("graphite", "Graphite", ThemeBase.Dark),

        new("ocean", "Ocean", ThemeBase.Dark, C(0x1E7FE0), C(0x0B3D8C), Accent: C(0x60A5FA), Group: "Color"),
        new("aurora", "Aurora", ThemeBase.Dark, C(0x14B8A6), C(0x6D28D9), Accent: C(0x2DD4BF), Group: "Color"),
        new("forest", "Forest", ThemeBase.Dark, C(0x2FA35A), C(0x0E4D2A), Accent: C(0x4ADE80), Group: "Color"),
        new("sunset", "Sunset", ThemeBase.Light, C(0xFFB067), C(0xF0609E), Accent: C(0xEA580C), Group: "Color"),
        new("rose", "Rose", ThemeBase.Light, C(0xFFC2DD), C(0xF08BBE), Accent: C(0xDB2777), Group: "Color"),
        new("lavender", "Lavender", ThemeBase.Light, C(0xD9CFFF), C(0xA78BFA), Accent: C(0x7C3AED), Group: "Color"),

        new("midnight", "Midnight", ThemeBase.Dark, C(0x1C2B52), C(0x04060E), Accent: C(0x38BDF8), Group: "Bold"),
        new("neon", "Neon", ThemeBase.Dark, C(0xE11D74), C(0x3B0E8C), Accent: C(0x22D3EE), Group: "Bold"),
        new("ember", "Ember", ThemeBase.Dark, C(0xEA580C), C(0x5C0E0E), Accent: C(0xFBBF24), Group: "Bold"),
        new("obsidian", "Obsidian", ThemeBase.Dark, C(0x2A2A30), C(0x000000), Accent: C(0xA3E635), Group: "Bold"),
        new("arctic", "Arctic", ThemeBase.Light, C(0xE6F4FF), C(0x9CC8F5), Accent: C(0x0284C7), Group: "Bold"),
        new("mint", "Mint", ThemeBase.Light, C(0xD8FBEA), C(0x6EE7CF), Accent: C(0x0D9488), Group: "Bold"),
        new("champagne", "Champagne", ThemeBase.Light, C(0xFFF3DC), C(0xE8C27A), Accent: C(0xB45309), Group: "Bold"),
        new("bubblegum", "Bubblegum", ThemeBase.Light, C(0xFCD3EA), C(0xC4B5FD), Accent: C(0xDB2777), Group: "Bold"),
    };

    private static Color C(uint rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private static string _preset = "auto";
    private static double _opacity = 0.45;
    private static double _gloss = 0.6;

    /// <summary>Set by the dock from settings; every later <see cref="Current"/> uses it.</summary>
    public static void Configure(string preset, double opacity, double gloss = 0.6)
    {
        _preset = preset;
        _opacity = Math.Clamp(opacity, 0, 1);
        _gloss = Math.Clamp(gloss, 0, 1);
    }

    public static ThemePreset PresetFor(string key) => Presets.FirstOrDefault(p => p.Key == key) ?? Presets[0];

    public static Theme Current() => Build(PresetFor(_preset), _opacity, SystemIsLight(), _gloss);

    /// <summary>
    /// The theme for <paramref name="preset"/> at a glass opacity of 0 (clearest) to 1 (most tinted), with a gloss
    /// of 0 (matte) to 1 (a deep, wet shine on cards, panels and the dock).
    /// </summary>
    public static Theme Build(ThemePreset preset, double opacity, bool systemIsLight, double gloss = 0.6)
    {
        bool light = preset.Base switch { ThemeBase.Light => true, ThemeBase.Dark => false, _ => systemIsLight };
        var b = (light ? Light : Dark) with { Gloss = GlossBrush(light, gloss), BarGloss = BarGlossBrush(gloss), Rim = RimBrush(light, gloss) };
        if (preset.Accent is { } accent) b = b with { Accent = Frozen(new SolidColorBrush(accent)) };
        double o = Math.Clamp(opacity, 0, 1) * preset.OpacityScale;
        byte A(double v) => (byte)Math.Clamp(Math.Round(v * 255), 0, 255);

        if (preset.TintFrom is { } from && preset.TintTo is { } to)
        {
            // Colour has to read on any wallpaper, so tinted glass never gets as clear as neutral glass.
            double top = 0.58 + 0.38 * o, bottom = 0.66 + 0.32 * o;
            return b with
            {
                BarFill = Diagonal(Color.FromArgb(A(top), from.R, from.G, from.B), Color.FromArgb(A(bottom), to.R, to.G, to.B)),
                MenuFill = Diagonal(Color.FromArgb(0xE6, from.R, from.G, from.B), Color.FromArgb(0xF0, to.R, to.G, to.B)),
                LabelFill = Solid(0xEC, (byte)((from.R + to.R) / 2), (byte)((from.G + to.G) / 2), (byte)((from.B + to.B) / 2)),
                Key = preset.Key,
            };
        }

        // Neutral glass: the base colours with the amount of frosting set by opacity.
        double ntop = light ? 0.06 + 0.74 * o : 0.08 + 0.70 * o;
        double nbottom = light ? 0.03 + 0.50 * o : 0.14 + 0.72 * o;
        var fill = light
            ? Vertical((0, A(ntop), 0xFF, 0xFF, 0xFF), (1, A(nbottom), 0xF4, 0xF4, 0xF8))
            : Vertical((0, A(ntop), 0x3A, 0x3A, 0x44), (1, A(nbottom), 0x14, 0x14, 0x1A));
        return b with { BarFill = fill, Key = preset.Key };
    }

    /// <summary>The preset this theme was built from.</summary>
    public string Key { get; init; } = "auto";

    public required Brush BarFill { get; init; }       // faint tint over the blur, lighter at the top
    public required Brush BarStroke { get; init; }     // outer hairline that defines the edge on any wallpaper
    public required Brush BarHighlight { get; init; }  // inner rim light, bright along the top edge only
    public required Color ShadowColor { get; init; }
    public required double ShadowOpacity { get; init; }
    public required Brush Dot { get; init; }
    public required Brush Separator { get; init; }
    public required Brush LabelFill { get; init; }
    public required Brush LabelStroke { get; init; }
    public required Brush LabelText { get; init; }
    public required Brush MenuFill { get; init; }       // denser than the bar: text has to stay readable on any wallpaper
    public required Brush MenuText { get; init; }
    public required Brush MenuMuted { get; init; }
    public required Brush MenuHover { get; init; }
    public required Brush MenuSeparator { get; init; }
    public required Brush SwitchOff { get; init; }
    public required Brush TileFill { get; init; }       // widget tiles: a solid little glass block, like an app icon
    public required Brush TileStroke { get; init; }
    public required Brush TileText { get; init; }
    public required Brush TileMuted { get; init; }
    public Brush TileRed { get; } = Solid(0xFF, 0xF2, 0x4A, 0x4A);
    public Brush Accent { get; init; } = AccentBrush();
    /// <summary>Over cards and panels: a soft specular sweep at the top and a little shade at the bottom.</summary>
    public Brush Gloss { get; init; } = Brushes.Transparent;
    /// <summary>The same shine for the thin dock bar.</summary>
    public Brush BarGloss { get; init; } = Brushes.Transparent;
    /// <summary>Rim light around cards and panels: bright along the top edge, fading down the sides.</summary>
    public Brush Rim { get; init; } = Brushes.Transparent;

    private static Brush GlossBrush(bool light, double gloss)
    {
        double g = Math.Clamp(gloss, 0, 1);
        byte A(double v) => (byte)Math.Clamp(Math.Round(v * g * 255), 0, 255);
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0.25, 1) };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(A(light ? 0.55 : 0.30), 255, 255, 255), 0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(A(light ? 0.22 : 0.10), 255, 255, 255), 0.30));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.52));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(A(light ? 0.06 : 0.22), 0, 0, 0), 1));
        return Frozen(brush);
    }

    private static Brush BarGlossBrush(double gloss)
    {
        double g = Math.Clamp(gloss, 0, 1);
        byte A(double v) => (byte)Math.Clamp(Math.Round(v * g * 255), 0, 255);
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(A(0.42), 255, 255, 255), 0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(A(0.12), 255, 255, 255), 0.45));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.5));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(A(0.12), 0, 0, 0), 1));
        return Frozen(brush);
    }

    private static Brush RimBrush(bool light, double gloss)
    {
        double g = 0.45 + 0.55 * Math.Clamp(gloss, 0, 1);
        byte A(double v) => (byte)Math.Clamp(Math.Round(v * g * 255), 0, 255);
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(A(light ? 0.95 : 0.55), 255, 255, 255), 0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(A(light ? 0.35 : 0.14), 255, 255, 255), 0.35));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(A(light ? 0.18 : 0.06), 255, 255, 255), 1));
        return Frozen(brush);
    }

    private static Brush Frozen(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    /// <summary>The user's Windows accent colour (read-only), used for switches that are on.</summary>
    private static Brush AccentBrush()
    {
        var color = Color.FromRgb(0x1E, 0x7C, 0xF2);
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
            if (key?.GetValue("AccentColor") is int abgr)
                color = Color.FromRgb((byte)abgr, (byte)(abgr >> 8), (byte)(abgr >> 16));
        }
        catch { }
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    public static bool SystemIsLight()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("SystemUsesLightTheme") is int v && v != 0;
        }
        catch { return false; }
    }

    private static Brush Diagonal(Color from, Color to)
    {
        var brush = new LinearGradientBrush(from, to, new Point(0, 0), new Point(1, 1));
        brush.Freeze();
        return brush;
    }

    private static Brush Solid(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private static Brush Vertical(params (double at, byte a, byte r, byte g, byte b)[] stops)
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        foreach (var (at, a, r, g, b) in stops) brush.GradientStops.Add(new GradientStop(Color.FromArgb(a, r, g, b), at));
        brush.Freeze();
        return brush;
    }

    private static Brush FadedLine(byte a, byte r, byte g, byte b) =>
        Vertical((0, 0, r, g, b), (0.25, a, r, g, b), (0.75, a, r, g, b), (1, 0, r, g, b));

    private static readonly Theme Dark = new()
    {
        BarFill = Vertical((0, 0x46, 0x3A, 0x3A, 0x44), (1, 0x5C, 0x14, 0x14, 0x1A)),
        BarStroke = Solid(0x66, 0x00, 0x00, 0x00),
        BarHighlight = Vertical((0, 0x5C, 0xFF, 0xFF, 0xFF), (0.45, 0x10, 0xFF, 0xFF, 0xFF), (1, 0x08, 0xFF, 0xFF, 0xFF)),
        ShadowColor = Colors.Black,
        ShadowOpacity = 0.45,
        Dot = Solid(0xD8, 0xFF, 0xFF, 0xFF),
        Separator = FadedLine(0x3A, 0xFF, 0xFF, 0xFF),
        LabelFill = Solid(0xD8, 0x2A, 0x2A, 0x30),
        LabelStroke = Solid(0x30, 0xFF, 0xFF, 0xFF),
        LabelText = Solid(0xFF, 0xF2, 0xF2, 0xF5),
        MenuFill = Vertical((0, 0xB4, 0x30, 0x30, 0x38), (1, 0xC4, 0x1C, 0x1C, 0x22)),
        MenuText = Solid(0xFF, 0xF2, 0xF2, 0xF5),
        MenuMuted = Solid(0x99, 0xF2, 0xF2, 0xF5),
        MenuHover = Solid(0x24, 0xFF, 0xFF, 0xFF),
        MenuSeparator = Solid(0x22, 0xFF, 0xFF, 0xFF),
        SwitchOff = Solid(0x40, 0xFF, 0xFF, 0xFF),
        TileFill = Vertical((0, 0xFF, 0x3C, 0x3C, 0x44), (1, 0xFF, 0x22, 0x22, 0x28)),
        TileStroke = Solid(0x30, 0xFF, 0xFF, 0xFF),
        TileText = Solid(0xFF, 0xF4, 0xF4, 0xF7),
        TileMuted = Solid(0xA0, 0xF4, 0xF4, 0xF7),
    };

    private static readonly Theme Light = new()
    {
        BarFill = Vertical((0, 0x6A, 0xFF, 0xFF, 0xFF), (1, 0x3A, 0xF4, 0xF4, 0xF8)),
        BarStroke = Solid(0x22, 0x00, 0x00, 0x00),
        BarHighlight = Vertical((0, 0xC8, 0xFF, 0xFF, 0xFF), (0.45, 0x30, 0xFF, 0xFF, 0xFF), (1, 0x18, 0xFF, 0xFF, 0xFF)),
        ShadowColor = Color.FromRgb(0x10, 0x14, 0x24),
        ShadowOpacity = 0.28,
        Dot = Solid(0xB0, 0x14, 0x14, 0x1A),
        Separator = FadedLine(0x30, 0x00, 0x00, 0x00),
        LabelFill = Solid(0xE6, 0xFA, 0xFA, 0xFC),
        LabelStroke = Solid(0x1C, 0x00, 0x00, 0x00),
        LabelText = Solid(0xFF, 0x1C, 0x1C, 0x22),
        MenuFill = Vertical((0, 0xC0, 0xFF, 0xFF, 0xFF), (1, 0xB0, 0xF4, 0xF4, 0xF8)),
        MenuText = Solid(0xFF, 0x1C, 0x1C, 0x22),
        MenuMuted = Solid(0x8C, 0x1C, 0x1C, 0x22),
        MenuHover = Solid(0x14, 0x00, 0x00, 0x00),
        MenuSeparator = Solid(0x18, 0x00, 0x00, 0x00),
        SwitchOff = Solid(0x2C, 0x00, 0x00, 0x00),
        TileFill = Vertical((0, 0xFF, 0xFF, 0xFF, 0xFF), (1, 0xFF, 0xEC, 0xEC, 0xF1)),
        TileStroke = Solid(0x26, 0x00, 0x00, 0x00),
        TileText = Solid(0xFF, 0x1C, 0x1C, 0x22),
        TileMuted = Solid(0x99, 0x1C, 0x1C, 0x22),
    };
}
