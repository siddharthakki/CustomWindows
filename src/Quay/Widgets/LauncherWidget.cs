using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Quay.Core;
using Quay.Interop;
using Quay.Services;
using Quay.UI;

namespace Quay.Widgets;

/// <summary>What the launcher needs from the dock: whether an app is kept in it, and keeping / removing it.</summary>
internal interface IDockPins
{
    bool IsPinned(string launch);
    void Pin(PinnedApp app);
    void Unpin(string launch);
}

/// <summary>
/// The first tile in the dock: opens a glass launcher with every installed app (classic and Store), instant search,
/// shortcuts to common places, and power options. Right-click an app in it to keep it in the dock.
/// </summary>
internal sealed class LauncherWidget : DockWidget
{
    private readonly IDockPins _pins;

    public LauncherWidget(IDockPins pins) => _pins = pins;

    public override string Key => "launcher";
    public override bool CanSitOnDesktop => false;
    public override string DisplayName => "App launcher";
    public override string Title => "Apps";

    public override void Start() => Redraw();

    /// <summary>Our own mark: a gradient tile in the accent colour with a 3×3 grid of soft squares.</summary>
    protected override void Redraw()
    {
        var accent = ((SolidColorBrush)Theme.Accent).Color;
        var fill = new LinearGradientBrush(Lighten(accent, 0.28), Darken(accent, 0.18), 45);
        fill.Freeze();
        var grid = new UniformGrid3();
        for (int i = 0; i < 9; i++)
            grid.Children.Add(new Border { Width = 9, Height = 9, CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(Color.FromArgb(i == 4 ? (byte)0xFF : (byte)0xD8, 255, 255, 255)) });
        var tile = Tile(grid);
        tile.Background = fill;
        tile.BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 255, 255, 255));
        Canvas.Children.Clear();
        Canvas.Children.Add(tile);
        RaiseChanged();
    }

    private static Color Lighten(Color c, double t) => Color.FromRgb((byte)(c.R + (255 - c.R) * t), (byte)(c.G + (255 - c.G) * t), (byte)(c.B + (255 - c.B) * t));
    private static Color Darken(Color c, double t) => Color.FromRgb((byte)(c.R * (1 - t)), (byte)(c.G * (1 - t)), (byte)(c.B * (1 - t)));

    public override bool Click(Point anchorPx, Action closed)
    {
        var panel = new LauncherPanel(Theme, _pins);
        var popup = GlassPopup.Open(panel, Theme, anchorPx, closed, centered: true);
        panel.Attach(popup);
        return true;
    }

    public override IEnumerable<MenuEntry> MenuEntries()
    {
        yield return MenuEntry.Action("Settings", () => Launcher.Start("ms-settings:"));
    }

    /// <summary>A 3×3 grid with even gaps, centred in the tile.</summary>
    private sealed class UniformGrid3 : System.Windows.Controls.Primitives.UniformGrid
    {
        public UniformGrid3()
        {
            Rows = 3; Columns = 3; Width = 36; Height = 36;
            HorizontalAlignment = HorizontalAlignment.Center; VerticalAlignment = VerticalAlignment.Center;
        }
    }
}

/// <summary>A launchable app from Start's app list.</summary>
internal sealed record AppEntry(string Name, string ParsingName)
{
    public string Launch => "shell:AppsFolder\\" + ParsingName;
}

/// <summary>The installed-app list, cached between openings and refreshed in the background.</summary>
internal static class AppCatalog
{
    private static List<AppEntry>? _apps;
    private static readonly Dictionary<string, ImageSource?> Icons = new(StringComparer.OrdinalIgnoreCase);
    private static readonly string[] Skip = { ".url", ".txt", ".chm", ".pdf", ".htm", ".html", ".ini", ".rtf", ".log" };

    public static List<AppEntry> Apps => _apps ??= Load();

    public static void RefreshLater(Dispatcher d) =>
        d.BeginInvoke(DispatcherPriority.ApplicationIdle, () => { try { _apps = Load(); } catch (Exception ex) { Log.Error("App list refresh failed", ex); } });

    private static List<AppEntry> Load() =>
        Shell.EnumerateAppsFolder()
            .Where(a => !a.Name.Contains("uninstall", StringComparison.OrdinalIgnoreCase)
                        && !Skip.Any(x => a.ParsingName.EndsWith(x, StringComparison.OrdinalIgnoreCase))
                        && !a.ParsingName.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            .Select(a => new AppEntry(a.Name, a.ParsingName))
            .DistinctBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    public static bool TryGetIcon(AppEntry app, out ImageSource? icon) => Icons.TryGetValue(app.ParsingName, out icon);

    public static ImageSource? LoadIcon(AppEntry app)
    {
        if (Icons.TryGetValue(app.ParsingName, out var cached)) return cached;
        ImageSource? icon = null;
        try { icon = Shell.GetIcon(app.Launch, 96); }
        catch (Exception ex) { Log.Error($"Launcher icon failed for {app.Name}", ex); }
        return Icons[app.ParsingName] = icon;
    }

    /// <summary>Simple search: names that start with the query first, then words that start with it, then anywhere.</summary>
    internal static List<AppEntry> Search(IEnumerable<AppEntry> apps, string query)
    {
        query = query.Trim();
        if (query.Length == 0) return apps.ToList();
        int Rank(AppEntry a)
        {
            if (a.Name.StartsWith(query, StringComparison.CurrentCultureIgnoreCase)) return 0;
            if (a.Name.Split(' ', '-', '.').Any(w => w.StartsWith(query, StringComparison.CurrentCultureIgnoreCase))) return 1;
            return a.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ? 2 : 3;
        }
        return apps.Select(a => (a, r: Rank(a))).Where(x => x.r < 3).OrderBy(x => x.r).ThenBy(x => x.a.Name.Length).Select(x => x.a).ToList();
    }

    /// <summary>A pin for the dock. Store apps match running windows by their AppUserModelID, classic apps by exe path.</summary>
    public static PinnedApp ToPin(AppEntry app)
    {
        var pin = new PinnedApp { Name = app.Name, Launch = app.Launch };
        string p = app.ParsingName;
        if (p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) pin.ExePath = ResolveKnownFolder(p);
        else if (!p.Contains('\\')) pin.AppId = p;
        return pin;
    }

    /// <summary>"{GUID}\sub\app.exe" (how Start names classic apps) to a real path.</summary>
    private static string? ResolveKnownFolder(string p)
    {
        if (!p.StartsWith('{')) return File.Exists(p) ? p : null;
        int end = p.IndexOf('}');
        if (end < 0 || !Guid.TryParse(p[..(end + 1)], out var id)) return null;
        if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out IntPtr path) != 0) return null;
        try { return Path.Combine(Marshal.PtrToStringUni(path)!, p[(end + 1)..].TrimStart('\\')); }
        finally { Marshal.FreeCoTaskMem(path); }
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);
}

/// <summary>The launcher's content: search box, app grid, shortcuts and power row.</summary>
internal sealed class LauncherPanel : StackPanel
{
    private const int Columns = 6;
    private const double Cell = 96;

    private readonly Theme _theme;
    private readonly IDockPins _pins;
    private readonly TextBox _search = new();
    private readonly TextBlock _placeholder;
    private readonly WrapPanel _grid = new() { Width = Columns * Cell };
    private readonly ScrollViewer _scroll;
    private readonly TextBlock _status;
    private readonly StackPanel _power = new() { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 8, 0, 0) };
    private List<AppEntry> _shown = new();
    private readonly List<Border> _cells = new();
    private int _selected;
    private GlassPopup? _popup;
    private DispatcherOperation? _iconLoad;

    public LauncherPanel(Theme theme, IDockPins pins)
    {
        _theme = theme; _pins = pins;
        Margin = new Thickness(16, 16, 16, 12);
        Width = Columns * Cell;

        // Search
        var box = new Border { CornerRadius = new CornerRadius(10), Background = theme.MenuHover, Padding = new Thickness(12, 0, 12, 0), Height = 38 };
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        var glass = PopupParts.Glyph("", theme.MenuMuted, 14);
        glass.Margin = new Thickness(0, 0, 10, 0);
        row.Children.Add(glass);
        _search.Background = Brushes.Transparent;
        _search.BorderThickness = new Thickness(0);
        _search.Foreground = theme.MenuText;
        _search.CaretBrush = theme.MenuText;
        _search.FontFamily = PopupParts.Text;
        _search.FontSize = 14;
        _search.VerticalContentAlignment = VerticalAlignment.Center;
        _search.TextChanged += (_, _) => { _placeholder!.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; Fill(); };
        _search.PreviewKeyDown += OnKey;
        _placeholder = PopupParts.Label("Search apps", theme.MenuMuted, 14);
        _placeholder.IsHitTestVisible = false;
        _placeholder.VerticalAlignment = VerticalAlignment.Center;
        _placeholder.Margin = new Thickness(2, 0, 0, 0);
        var field = new Grid();
        field.Children.Add(_placeholder);
        field.Children.Add(_search);
        Grid.SetColumn(field, 1);
        row.Children.Add(field);
        box.Child = row;
        Children.Add(box);

        _status = PopupParts.Label("", theme.MenuMuted, 11, FontWeights.SemiBold);
        _status.Margin = new Thickness(4, 14, 0, 6);
        Children.Add(_status);

        _scroll = new ScrollViewer
        {
            Content = _grid, Height = 4 * Cell + 8, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, PanningMode = PanningMode.VerticalOnly,
        };
        Children.Add(_scroll);

        Children.Add(new System.Windows.Shapes.Rectangle { Height = 1, Fill = theme.MenuSeparator, Margin = new Thickness(0, 8, 0, 8) });
        Children.Add(Footer());
        Children.Add(_power);
        BuildPowerRow();

        Loaded += (_, _) => { Keyboard.Focus(_search); _search.Focus(); };
        Fill();
        AppCatalog.RefreshLater(Dispatcher);
    }

    public void Attach(GlassPopup popup) => _popup = popup;

    private void Close() => _popup?.CloseNow();

    // ---------------------------------------------------------------- grid

    private void Fill()
    {
        _shown = AppCatalog.Search(AppCatalog.Apps, _search.Text);
        _status.Text = _search.Text.Trim().Length == 0 ? "ALL APPS" : _shown.Count == 0 ? "NO MATCHES" : "RESULTS";
        _grid.Children.Clear();
        _cells.Clear();
        foreach (var app in _shown) _grid.Children.Add(BuildCell(app));
        _selected = 0;
        Highlight();
        _scroll.ScrollToTop();
        LoadIconsSoon();
    }

    private Border BuildCell(AppEntry app)
    {
        var image = new Image { Width = 44, Height = 44, Stretch = Stretch.Uniform, Margin = new Thickness(0, 8, 0, 6) };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        if (AppCatalog.TryGetIcon(app, out var icon)) image.Source = icon;
        var name = new TextBlock
        {
            Text = app.Name, Foreground = _theme.MenuText, FontFamily = PopupParts.Text, FontSize = 11.5,
            TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis,
            MaxHeight = 32, Margin = new Thickness(4, 0, 4, 0),
        };
        var stack = new StackPanel();
        stack.Children.Add(image);
        stack.Children.Add(name);
        var cell = new Border
        {
            Width = Cell - 6, Height = Cell - 6, Margin = new Thickness(3), CornerRadius = new CornerRadius(12),
            Background = Brushes.Transparent, Child = stack, Tag = app, ToolTip = app.Name, Cursor = Cursors.Hand,
        };
        int index = _cells.Count;
        cell.MouseEnter += (_, _) => { _selected = index; Highlight(); };
        cell.MouseLeftButtonUp += (_, e) => { e.Handled = true; Launch(app); };
        cell.MouseRightButtonUp += (_, e) => { e.Handled = true; TogglePin(app); };
        _cells.Add(cell);
        return cell;
    }

    /// <summary>Icons load after the panel is up, a few at a time, so opening is instant.</summary>
    private void LoadIconsSoon()
    {
        _iconLoad?.Abort();
        var pending = _cells.Where(c => c.Child is StackPanel { Children: [Image { Source: null }, ..] }).ToList();
        int i = 0;
        void Next()
        {
            for (int n = 0; n < 6 && i < pending.Count; n++, i++)
            {
                var cell = pending[i];
                if (cell.Child is StackPanel { Children: [Image img, ..] } && cell.Tag is AppEntry app) img.Source = AppCatalog.LoadIcon(app);
            }
            if (i < pending.Count) _iconLoad = Dispatcher.BeginInvoke(DispatcherPriority.Background, Next);
        }
        _iconLoad = Dispatcher.BeginInvoke(DispatcherPriority.Background, Next);
    }

    private void Highlight()
    {
        for (int i = 0; i < _cells.Count; i++) _cells[i].Background = i == _selected ? _theme.MenuHover : Brushes.Transparent;
        if (_selected >= 0 && _selected < _cells.Count) _cells[_selected].BringIntoView();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        int move = e.Key switch { Key.Right => 1, Key.Left => -1, Key.Down => Columns, Key.Up => -Columns, _ => 0 };
        if (move != 0 && _cells.Count > 0 && (e.Key is Key.Up or Key.Down || _search.Text.Length == 0 || _search.CaretIndex == _search.Text.Length))
        {
            _selected = Math.Clamp(_selected + move, 0, _cells.Count - 1);
            Highlight();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && _selected < _shown.Count)
        {
            Launch(_shown[_selected]);
            e.Handled = true;
        }
    }

    private void Launch(AppEntry app)
    {
        Close();
        Launcher.Start(app.Launch);
    }

    private void TogglePin(AppEntry app)
    {
        if (_pins.IsPinned(app.Launch))
        {
            _pins.Unpin(app.Launch);
            _status.Text = $"REMOVED {app.Name.ToUpperInvariant()} FROM THE DOCK";
        }
        else
        {
            _pins.Pin(AppCatalog.ToPin(app));
            _status.Text = $"ADDED {app.Name.ToUpperInvariant()} TO THE DOCK";
        }
    }

    // ---------------------------------------------------------------- footer & power

    private UIElement Footer()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(Shortcut("", "Files", "shell:MyComputerFolder"));
        left.Children.Add(Shortcut("", "Downloads", "shell:Downloads"));
        left.Children.Add(Shortcut("", "Settings", "ms-settings:"));
        grid.Children.Add(left);
        var power = PopupParts.Button(PopupParts.Glyph("", _theme.MenuText, 14), _theme,
            () => _power.Visibility = _power.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible, 9, new Thickness(10, 7, 10, 7));
        power.ToolTip = "Power";
        Grid.SetColumn(power, 1);
        grid.Children.Add(power);
        return grid;
    }

    private Border Shortcut(string glyph, string text, string target)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var g = PopupParts.Glyph(glyph, _theme.MenuMuted, 13);
        g.Margin = new Thickness(0, 0, 7, 0);
        row.Children.Add(g);
        row.Children.Add(PopupParts.Label(text, _theme.MenuText, 12.5));
        return PopupParts.Button(row, _theme, () => { Close(); Launcher.Start(target); }, 9, new Thickness(10, 7, 12, 7));
    }

    private void BuildPowerRow()
    {
        _power.HorizontalAlignment = HorizontalAlignment.Right;
        _power.Children.Add(PowerButton("", "Lock", () => LockWorkStation()));
        _power.Children.Add(PowerButton("", "Sleep", () => SetSuspendState(false, false, false)));
        _power.Children.Add(PowerButton("", "Sign out", () => Run("shutdown.exe", "/l")));
        _power.Children.Add(PowerButton("", "Restart", () => Run("shutdown.exe", "/r /t 0")));
        _power.Children.Add(PowerButton("", "Shut down", () => Run("shutdown.exe", "/s /t 0")));
    }

    private Border PowerButton(string glyph, string text, Action act)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var g = PopupParts.Glyph(glyph, _theme.MenuMuted, 12);
        g.Margin = new Thickness(0, 0, 6, 0);
        row.Children.Add(g);
        row.Children.Add(PopupParts.Label(text, _theme.MenuText, 12));
        var b = PopupParts.Button(row, _theme, () => { Close(); act(); }, 9, new Thickness(10, 6, 10, 6));
        b.Margin = new Thickness(4, 0, 0, 0);
        return b;
    }

    private static void Run(string exe, string args) => Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true });

    [DllImport("user32.dll")] private static extern bool LockWorkStation();
    [DllImport("powrprof.dll")] private static extern bool SetSuspendState(bool hibernate, bool force, bool disableWakeEvents);
}
