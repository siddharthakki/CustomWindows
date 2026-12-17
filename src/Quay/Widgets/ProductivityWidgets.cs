using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Quay.Core;
using Quay.UI;
using Path = System.Windows.Shapes.Path;

namespace Quay.Widgets;

/// <summary>Shared pieces for the small productivity widgets.</summary>
internal static class WidgetParts
{
    public static UIElement Caption(string text, Theme theme, double top = 12)
    {
        var c = PopupParts.Label(text, theme.MenuMuted, 10.5, FontWeights.SemiBold);
        c.Margin = new Thickness(0, top, 0, 4);
        return c;
    }

    public static Border Chip(string text, Theme theme, Action click, bool accent = false)
    {
        var b = PopupParts.Button(PopupParts.Label(text, accent ? Brushes.White : theme.MenuText, 12.5, FontWeights.SemiBold), theme, click, 8, new Thickness(12, 5, 12, 5));
        var rest = accent ? theme.Accent : theme.MenuHover;
        b.Background = rest;
        b.MouseLeave += (_, _) => b.Background = rest;
        b.Margin = new Thickness(0, 0, 6, 0);
        return b;
    }

    public static TextBox Input(Theme theme, out Border field, string placeholder)
    {
        var box = new TextBox
        {
            FontSize = 13.5, FontFamily = PopupParts.Text, Foreground = theme.MenuText, CaretBrush = theme.MenuText,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), VerticalContentAlignment = VerticalAlignment.Center,
        };
        var hint = PopupParts.Label(placeholder, theme.MenuMuted, 13.5);
        hint.IsHitTestVisible = false;
        hint.Margin = new Thickness(2, 0, 0, 0);
        hint.VerticalAlignment = VerticalAlignment.Center;
        box.TextChanged += (_, _) => hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var grid = new Grid();
        grid.Children.Add(hint);
        grid.Children.Add(box);
        field = new Border
        {
            CornerRadius = new CornerRadius(10), Background = theme.MenuHover, BorderBrush = theme.MenuSeparator,
            BorderThickness = new Thickness(1), Padding = new Thickness(10, 7, 10, 7), Child = grid,
        };
        box.Dispatcher.BeginInvoke(() => { box.Focus(); Keyboard.Focus(box); }, DispatcherPriority.Input);
        return box;
    }

    /// <summary>A ring from twelve o'clock, as on the CPU tile.</summary>
    public static Grid Ring(double fraction, Brush fill, Brush track, double radius, double thickness, double box = 56)
    {
        var g = new Grid { Width = box, Height = box };
        g.Children.Add(new Path { Data = new EllipseGeometry(new Point(box / 2, box / 2), radius, radius), Stroke = track, StrokeThickness = thickness });
        g.Children.Add(new Path
        {
            Data = SystemWidget.Arc(radius, fraction, box / 2, box / 2), Stroke = fill, StrokeThickness = thickness,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
        });
        return g;
    }

    public static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
}

// ==================================================================== Stopwatch

internal sealed class StopwatchWidget : DockWidget
{
    // Shared by every instance, so the dock tile and a desktop card show the same stopwatch.
    private static readonly Stopwatch _watch = new();
    private static readonly List<TimeSpan> _laps = new();
    private static event Action? StateChanged;
    private readonly DispatcherTimer _tick = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(100) };
    private TextBlock? _tileText, _panelText;
    private StackPanel? _panel;

    public StopwatchWidget()
    {
        _tick.Tick += (_, _) => UpdateText();
        StateChanged += OnStateChanged;
    }

    public override string Key => "stopwatch";
    public override string DisplayName => "Stopwatch";
    public override string Title => _watch.Elapsed == TimeSpan.Zero ? "Stopwatch" : $"Stopwatch · {Format(_watch.Elapsed, false)}";

    public override void Start()
    {
        if (_watch.IsRunning) _tick.Start();
        Redraw();
    }

    public override void Dispose()
    {
        StateChanged -= OnStateChanged;
        _tick.Stop();
    }

    private void OnStateChanged()
    {
        _tick.IsEnabled = _watch.IsRunning;
        UpdateText();
        Redraw();
        FillPanel();
    }

    internal static string Format(TimeSpan t, bool tenths) =>
        (t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}")
        + (tenths ? $".{t.Milliseconds / 100}" : "");

    protected override void Redraw()
    {
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var glyph = PopupParts.Glyph("", _watch.IsRunning ? Theme.Accent : Theme.TileMuted, 15); // stopwatch
        stack.Children.Add(glyph);
        _tileText = Text(Format(_watch.Elapsed, false), Theme.TileText, _watch.Elapsed.TotalHours >= 1 ? 10 : 13, FontWeights.SemiBold);
        _tileText.FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI");
        _tileText.Margin = new Thickness(0, 2, 0, 0);
        stack.Children.Add(_tileText);
        Canvas.Children.Clear();
        Canvas.Children.Add(Tile(stack));
        RaiseChanged();
    }

    private void UpdateText()
    {
        if (_tileText is not null) _tileText.Text = Format(_watch.Elapsed, false);
        if (_panelText is not null) _panelText.Text = Format(_watch.Elapsed, true);
    }

    private void Toggle()
    {
        if (_watch.IsRunning) _watch.Stop(); else _watch.Start();
        StateChanged?.Invoke();
    }

    private void Reset()
    {
        _watch.Reset(); _laps.Clear();
        StateChanged?.Invoke();
    }

    public override bool Click(Point anchorPx, Action closed)
    {
        _panel = new StackPanel { Width = 260, Margin = new Thickness(18, 14, 18, 14) };
        FillPanel();
        OpenPanel(_panel, anchorPx, () => { _panel = null; _panelText = null; closed(); });
        return true;
    }

    private void FillPanel()
    {
        if (_panel is null) return;
        _panel.Children.Clear();
        _panel.Children.Add(PopupParts.Label("Stopwatch", Theme.MenuText, 16, FontWeights.SemiBold));
        _panelText = new TextBlock
        {
            Text = Format(_watch.Elapsed, true), FontSize = 40, FontWeight = FontWeights.Light, FontFamily = PopupParts.Display,
            Foreground = Theme.MenuText, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 10),
        };
        System.Windows.Documents.Typography.SetNumeralAlignment(_panelText, FontNumeralAlignment.Tabular);
        _panel.Children.Add(_panelText);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        buttons.Children.Add(WidgetParts.Chip(_watch.IsRunning ? "Pause" : _watch.Elapsed > TimeSpan.Zero ? "Resume" : "Start", Theme, Toggle, accent: true));
        if (_watch.IsRunning) buttons.Children.Add(WidgetParts.Chip("Lap", Theme, () => { _laps.Insert(0, _watch.Elapsed); StateChanged?.Invoke(); }));
        if (_watch.Elapsed > TimeSpan.Zero) buttons.Children.Add(WidgetParts.Chip("Reset", Theme, Reset));
        _panel.Children.Add(buttons);
        if (_laps.Count > 0)
        {
            _panel.Children.Add(WidgetParts.Caption("LAPS", Theme));
            for (int i = 0; i < Math.Min(_laps.Count, 8); i++)
            {
                var split = i + 1 < _laps.Count ? _laps[i] - _laps[i + 1] : _laps[i];
                var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(PopupParts.Label($"Lap {_laps.Count - i}   +{Format(split, true)}", Theme.MenuMuted, 12.5));
                var total = PopupParts.Label(Format(_laps[i], true), Theme.MenuText, 12.5, FontWeights.SemiBold);
                Grid.SetColumn(total, 1);
                row.Children.Add(total);
                _panel.Children.Add(row);
            }
        }
    }

    public override IEnumerable<MenuEntry> MenuEntries()
    {
        yield return MenuEntry.Action(_watch.IsRunning ? "Pause" : "Start", Toggle);
        if (_watch.Elapsed > TimeSpan.Zero) yield return MenuEntry.Action("Reset", Reset);
    }
}

// ==================================================================== World time

internal sealed class WorldClockWidget : DockWidget
{
    private readonly IDockHost _host;
    private readonly DispatcherTimer _tick = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(15) };
    private StackPanel? _panel;

    public WorldClockWidget(IDockHost host)
    {
        _host = host;
        _tick.Tick += (_, _) => { Redraw(); if (_panel is not null && !_adding) FillPanel(); };
    }

    private bool _adding;
    /// <summary>Saved as "zone id|label": the label is the city the user searched for ("Tokyo", not the zone's first city).</summary>
    private List<(TimeZoneInfo Zone, string Label, string Entry)> Clocks => _host.Settings.WorldClocks
        .Select(entry =>
        {
            var parts = entry.Split('|', 2);
            try
            {
                var z = TimeZoneInfo.FindSystemTimeZoneById(parts[0]);
                return ((TimeZoneInfo, string, string)?)(z, parts.Length > 1 && parts[1].Length > 0 ? parts[1] : Short(z), entry);
            }
            catch { return null; }
        })
        .Where(c => c is not null).Select(c => c!.Value).ToList();

    private List<TimeZoneInfo> Zones => Clocks.Select(c => c.Zone).ToList();

    /// <summary>The city in a zone's name that the query names, else the zone's short name.</summary>
    internal static string LabelFor(TimeZoneInfo z, string query)
    {
        string name = z.DisplayName;
        int close = name.IndexOf(')');
        if (close >= 0) name = name[(close + 1)..];
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var city = name.Split(',').Select(c => c.Trim())
            .FirstOrDefault(c => words.Length > 0 && words.All(w => c.Contains(w, StringComparison.OrdinalIgnoreCase)));
        return city is { Length: > 0 and <= 24 } ? city : Short(z);
    }

    public override string Key => "worldtime";
    public override string DisplayName => "World time";
    public override string Title => Zones.Count == 0 ? "World time · add a city"
        : string.Join("  ·  ", Clocks.Take(3).Select(c => $"{c.Label} {Time(c.Zone)}"));

    public override void Start() { Redraw(); _tick.Start(); }
    public override void Dispose() => _tick.Stop();

    /// <summary>A short place name from a zone: "(UTC-05:00) Eastern Time (US &amp; Canada)" → "Eastern Time".</summary>
    internal static string Short(TimeZoneInfo z)
    {
        string name = z.DisplayName;
        int close = name.IndexOf(')');
        if (close >= 0 && name.StartsWith("(UTC", StringComparison.Ordinal)) name = name[(close + 1)..].Trim();
        int paren = name.IndexOf(" (", StringComparison.Ordinal);
        if (paren > 0) name = name[..paren];
        string first = name.Split(',')[0].Trim();
        return first.Length > 18 ? first[..17] + "…" : first;
    }

    private static string Time(TimeZoneInfo z) =>
        TimeZoneInfo.ConvertTime(DateTime.Now, z).ToString(CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern, CultureInfo.CurrentCulture);

    /// <summary>"+5 h", "−30 min", "Same time" relative to this PC.</summary>
    internal static string Offset(TimeZoneInfo z, DateTime utcNow)
    {
        var diff = z.GetUtcOffset(utcNow) - TimeZoneInfo.Local.GetUtcOffset(utcNow);
        if (diff == TimeSpan.Zero) return "Same time";
        string sign = diff > TimeSpan.Zero ? "+" : "−";
        diff = diff.Duration();
        return diff.Minutes == 0 ? $"{sign}{(int)diff.TotalHours} h" : $"{sign}{(int)diff.TotalHours} h {diff.Minutes} min";
    }

    protected override void Redraw()
    {
        var zones = Clocks;
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        if (zones.Count == 0)
        {
            stack.Children.Add(PopupParts.Glyph("", Theme.Accent, 22)); // globe
            var t = Text("Add city", Theme.TileMuted, 9, FontWeights.SemiBold);
            t.Margin = new Thickness(0, 4, 0, 0);
            stack.Children.Add(t);
        }
        else
        {
            foreach (var (z, label, _) in zones.Take(2))
            {
                var local = TimeZoneInfo.ConvertTime(DateTime.Now, z);
                stack.Children.Add(Text(label.ToUpperInvariant() is var n && n.Length > 8 ? n[..8] : n, Theme.TileMuted, 7.5, FontWeights.SemiBold));
                var time = Text(local.ToString(CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Contains('H') ? "HH:mm" : "h:mm", CultureInfo.CurrentCulture),
                    Theme.TileText, zones.Count == 1 ? 17 : 12.5, FontWeights.SemiBold);
                time.Margin = new Thickness(0, 0, 0, 2);
                stack.Children.Add(time);
            }
        }
        Canvas.Children.Clear();
        Canvas.Children.Add(Tile(stack));
        RaiseChanged();
    }

    public override bool Click(Point anchorPx, Action closed)
    {
        _panel = new StackPanel { Width = 320, Margin = new Thickness(16, 14, 16, 12) };
        _adding = Zones.Count == 0;
        if (_adding) FillAdd(); else FillPanel();
        OpenPanel(_panel, anchorPx, () => { _panel = null; closed(); });
        return true;
    }

    private void FillPanel()
    {
        if (_panel is null) return;
        _adding = false;
        var p = _panel;
        p.Children.Clear();
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(PopupParts.Label("World time", Theme.MenuText, 16, FontWeights.SemiBold));
        var add = PopupParts.Button(PopupParts.Glyph("", Theme.MenuMuted, 13), Theme, FillAdd, 8, new Thickness(7));
        add.ToolTip = "Add a city";
        Grid.SetColumn(add, 1);
        head.Children.Add(add);
        p.Children.Add(head);

        var now = DateTime.UtcNow;
        foreach (var (z, label, entry) in Clocks)
        {
            var local = TimeZoneInfo.ConvertTime(DateTime.Now, z);
            bool day = local.Hour is >= 7 and < 19;
            var row = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var icon = WeatherIcon.Create(day ? "clearsky_day" : "clearsky_night", 18);
            row.Children.Add(icon);
            var names = new StackPanel();
            names.Children.Add(PopupParts.Label(label, Theme.MenuText, 13.5, FontWeights.SemiBold));
            string dayNote = local.Date == DateTime.Now.Date ? "Today" : local.Date > DateTime.Now.Date ? "Tomorrow" : "Yesterday";
            names.Children.Add(PopupParts.Label($"{dayNote} · {Offset(z, now)}", Theme.MenuMuted, 11.5));
            Grid.SetColumn(names, 1);
            row.Children.Add(names);
            var time = new TextBlock
            {
                Text = Time(z), FontSize = 22, FontWeight = FontWeights.Light, FontFamily = PopupParts.Display, Foreground = Theme.MenuText,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(time, 2);
            row.Children.Add(time);
            var remove = PopupParts.Button(PopupParts.Glyph("", Theme.MenuMuted, 10), Theme, () =>
            {
                _host.Settings.WorldClocks.Remove(entry);
                _host.SaveSettings();
                Redraw();
                FillPanel();
            }, 7, new Thickness(7));
            remove.ToolTip = "Remove";
            remove.Margin = new Thickness(8, 0, 0, 0);
            remove.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(remove, 3);
            row.Children.Add(remove);
            p.Children.Add(row);
        }
    }

    private void FillAdd()
    {
        if (_panel is null) return;
        _adding = true;
        var p = _panel;
        p.Children.Clear();
        p.Children.Add(PopupParts.Label("Add a city", Theme.MenuText, 16, FontWeights.SemiBold));
        var hint = PopupParts.Label("Search by city, region or UTC offset.", Theme.MenuMuted, 12);
        hint.Margin = new Thickness(0, 2, 0, 10);
        p.Children.Add(hint);
        var box = WidgetParts.Input(Theme, out var field, "Tokyo, New York, UTC+5…");
        p.Children.Add(field);
        var list = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        p.Children.Add(list);

        void Show()
        {
            list.Children.Clear();
            foreach (var z in Search(box.Text).Take(7))
            {
                var s = new StackPanel();
                string label = LabelFor(z, box.Text);
                s.Children.Add(PopupParts.Label(label, Theme.MenuText, 13, FontWeights.SemiBold));
                s.Children.Add(PopupParts.Label(z.DisplayName, Theme.MenuMuted, 11));
                string entry = z.Id + "|" + label;
                list.Children.Add(PopupParts.Button(s, Theme, () =>
                {
                    if (!_host.Settings.WorldClocks.Contains(entry)) _host.Settings.WorldClocks.Add(entry);
                    _host.SaveSettings();
                    Redraw();
                    FillPanel();
                }, 9, new Thickness(10, 5, 10, 5)));
            }
        }
        box.TextChanged += (_, _) => Show();
        box.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape && Zones.Count > 0) { e.Handled = true; FillPanel(); } };
        Show();
    }

    /// <summary>Windows time zones whose name or offset contain every typed word.</summary>
    internal static IEnumerable<TimeZoneInfo> Search(string query)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return TimeZoneInfo.GetSystemTimeZones()
            .Where(z => words.All(w => z.DisplayName.Contains(w, StringComparison.OrdinalIgnoreCase) || z.Id.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(z => z.BaseUtcOffset);
    }
}

// ==================================================================== To-do

internal sealed class TodoWidget : DockWidget
{
    private readonly IDockHost _host;
    private StackPanel? _panel;

    private static event Action? ListChanged;

    public TodoWidget(IDockHost host)
    {
        _host = host;
        ListChanged += OnListChanged;
    }

    public override void Dispose() => ListChanged -= OnListChanged;

    private void OnListChanged()
    {
        Redraw();
        FillPanel();
    }

    private List<TodoItem> Items => _host.Settings.Todos;
    private int Open => Items.Count(t => !t.Done);

    public override string Key => "todo";
    public override string DisplayName => "To-do list";
    public override string Title => Open == 0 ? "To-do · all done" : $"To-do · {Open} left";

    public override void Start() => Redraw();

    protected override void Redraw()
    {
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(PopupParts.Glyph("", Open == 0 ? WidgetParts.Frozen(Color.FromRgb(0x30, 0xD1, 0x58)) : Theme.Accent, 20)); // checkbox
        var t = Text(Open == 0 ? "Done" : $"{Open} left", Theme.TileText, Open == 0 ? 10 : 11, FontWeights.SemiBold);
        t.Margin = new Thickness(0, 4, 0, 0);
        stack.Children.Add(t);
        Canvas.Children.Clear();
        Canvas.Children.Add(Tile(stack));
        RaiseChanged();
    }

    public override bool Click(Point anchorPx, Action closed)
    {
        _panel = new StackPanel { Width = 300, Margin = new Thickness(16, 14, 16, 12) };
        FillPanel();
        OpenPanel(_panel, anchorPx, () => { _panel = null; closed(); });
        return true;
    }

    private void ItemsChanged()
    {
        _host.SaveSettings();
        ListChanged?.Invoke();
    }

    private void FillPanel()
    {
        if (_panel is null) return;
        var p = _panel;
        p.Children.Clear();
        p.Children.Add(PopupParts.Label("To-do", Theme.MenuText, 16, FontWeights.SemiBold));
        var box = WidgetParts.Input(Theme, out var field, "Add a task and press Enter");
        field.Margin = new Thickness(0, 10, 0, 6);
        box.KeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Enter || string.IsNullOrWhiteSpace(box.Text)) return;
            e.Handled = true;
            Items.Insert(Items.FindIndex(t => t.Done) is var i and >= 0 ? i : Items.Count, new TodoItem { Text = box.Text.Trim() });
            ItemsChanged();
        };
        p.Children.Add(field);

        if (Items.Count == 0)
        {
            var empty = PopupParts.Label("Nothing to do. Nice.", Theme.MenuMuted, 12.5);
            empty.Margin = new Thickness(4, 6, 0, 4);
            p.Children.Add(empty);
        }
        foreach (var item in Items.OrderBy(t => t.Done).ToList())
        {
            var row = new Grid { Margin = new Thickness(0, 1, 0, 1) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var circle = new Border
            {
                Width = 16, Height = 16, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1.5),
                BorderBrush = item.Done ? Theme.Accent : Theme.MenuMuted, Background = item.Done ? Theme.Accent : Brushes.Transparent,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                Child = item.Done ? PopupParts.Glyph("", Brushes.White, 9) : null,
            };
            row.Children.Add(circle);
            var text = PopupParts.Label(item.Text, item.Done ? Theme.MenuMuted : Theme.MenuText, 13);
            text.TextWrapping = TextWrapping.Wrap;
            text.VerticalAlignment = VerticalAlignment.Center;
            if (item.Done) text.TextDecorations = TextDecorations.Strikethrough;
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            var del = PopupParts.Button(PopupParts.Glyph("", Theme.MenuMuted, 9), Theme, () => { Items.Remove(item); ItemsChanged(); }, 6, new Thickness(6));
            del.ToolTip = "Delete";
            del.Opacity = 0.7;
            Grid.SetColumn(del, 2);
            row.Children.Add(del);
            p.Children.Add(PopupParts.Button(row, Theme, () => { item.Done = !item.Done; ItemsChanged(); }, 8, new Thickness(6, 4, 2, 4)));
        }
        if (Items.Any(t => t.Done))
        {
            var clear = PopupParts.Button(PopupParts.Label("Clear completed", Theme.Accent, 12.5, FontWeights.SemiBold), Theme,
                () => { Items.RemoveAll(t => t.Done); ItemsChanged(); }, 8, new Thickness(8, 5, 8, 5));
            clear.HorizontalAlignment = HorizontalAlignment.Left;
            clear.Margin = new Thickness(-2, 6, 0, 0);
            p.Children.Add(clear);
        }
    }
}

// ==================================================================== Day / week / month / year progress

internal sealed class ProgressWidget : DockWidget
{
    private readonly DispatcherTimer _tick = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(1) };
    private static readonly Brush DayBrush = WidgetParts.Frozen(Color.FromRgb(0xFF, 0x9F, 0x0A));

    public ProgressWidget() => _tick.Tick += (_, _) => Redraw();

    public override string Key => "progress";
    public override TimeSpan? DesktopRefresh => TimeSpan.FromSeconds(60);
    public override string DisplayName => "Day & month progress";
    public override string Title
    {
        get
        {
            var (d, _, m, y) = Fractions(DateTime.Now, CultureInfo.CurrentCulture);
            return $"Day {d:P0} · Month {m:P0} · Year {y:P0}";
        }
    }

    public override void Start() { Redraw(); _tick.Start(); }
    public override void Dispose() => _tick.Stop();

    /// <summary>How far through the day, week (from the culture's first day), month and year <paramref name="now"/> is.</summary>
    internal static (double Day, double Week, double Month, double Year) Fractions(DateTime now, CultureInfo culture)
    {
        double day = now.TimeOfDay.TotalSeconds / 86400;
        int dow = ((int)now.DayOfWeek - (int)culture.DateTimeFormat.FirstDayOfWeek + 7) % 7;
        double week = (dow + day) / 7;
        double month = (now.Day - 1 + day) / DateTime.DaysInMonth(now.Year, now.Month);
        double year = (now.DayOfYear - 1 + day) / (DateTime.IsLeapYear(now.Year) ? 366 : 365);
        return (day, week, month, year);
    }

    protected override void Redraw()
    {
        var (d, _, m, _) = Fractions(DateTime.Now, CultureInfo.CurrentCulture);
        var grid = new Grid();
        grid.Children.Add(WidgetParts.Ring(d, DayBrush, Theme.SwitchOff, 21, 4.5));
        grid.Children.Add(WidgetParts.Ring(m, Theme.Accent, Theme.SwitchOff, 14, 4));
        var t = Text($"{Math.Floor(d * 100)}", Theme.TileText, 10, FontWeights.SemiBold);
        t.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(t);
        Canvas.Children.Clear();
        Canvas.Children.Add(Tile(grid));
        RaiseChanged();
    }

    public override bool Click(Point anchorPx, Action closed)
    {
        var now = DateTime.Now;
        var c = CultureInfo.CurrentCulture;
        var (d, w, m, y) = Fractions(now, c);
        var p = new StackPanel { Width = 290, Margin = new Thickness(16, 14, 16, 14) };
        p.Children.Add(PopupParts.Label("Progress", Theme.MenuText, 16, FontWeights.SemiBold));
        var end = now.Date.AddDays(1);
        Bar(p, "Today", d, $"{Left(end - now)} left", DayBrush);
        Bar(p, "This week", w, $"{7 - ((int)now.DayOfWeek - (int)c.DateTimeFormat.FirstDayOfWeek + 7) % 7 - 1} days after today", WidgetParts.Frozen(Color.FromRgb(0x30, 0xD1, 0x58)));
        Bar(p, now.ToString("MMMM", c), m, $"{DateTime.DaysInMonth(now.Year, now.Month) - now.Day} days left", Theme.Accent);
        Bar(p, now.Year.ToString(c), y, $"{(new DateTime(now.Year, 12, 31) - now.Date).Days} days left", WidgetParts.Frozen(Color.FromRgb(0xBF, 0x5A, 0xF2)));
        OpenPanel(p, anchorPx, closed);
        return true;
    }

    private static string Left(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes} min" : $"{t.Minutes} min";

    private void Bar(StackPanel p, string name, double fraction, string note, Brush brush)
    {
        var head = new Grid { Margin = new Thickness(0, 12, 0, 4) };
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(PopupParts.Label(name, Theme.MenuText, 13, FontWeights.SemiBold));
        var pct = PopupParts.Label($"{Math.Floor(fraction * 100)}%", brush, 13, FontWeights.SemiBold);
        Grid.SetColumn(pct, 1);
        head.Children.Add(pct);
        p.Children.Add(head);
        var track = new Grid { Height = 6 };
        track.Children.Add(new Border { CornerRadius = new CornerRadius(3), Background = Theme.SwitchOff });
        track.Children.Add(new Border { CornerRadius = new CornerRadius(3), Background = brush, HorizontalAlignment = HorizontalAlignment.Left, Width = Math.Max(6, 290 * fraction) });
        p.Children.Add(track);
        var n = PopupParts.Label(note, Theme.MenuMuted, 11.5);
        n.Margin = new Thickness(0, 3, 0, 0);
        p.Children.Add(n);
    }
}

// ==================================================================== 7-day strip

internal sealed class WeekWidget : DockWidget
{
    private readonly DispatcherTimer _tick = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(5) };
    private DateTime _shown;

    public WeekWidget() => _tick.Tick += (_, _) => { if (DateTime.Today != _shown) Redraw(); };

    public override string Key => "week";
    public override TimeSpan? DesktopRefresh => TimeSpan.FromSeconds(60);
    public override string DisplayName => "7-day strip";
    public override string Title => $"Week {Week(DateTime.Today)} · {DateTime.Today.ToString("D", CultureInfo.CurrentCulture)}";

    public override void Start() { Redraw(); _tick.Start(); }
    public override void Dispose() => _tick.Stop();

    /// <summary>ISO-8601 week number (what calendars in Europe print).</summary>
    internal static int Week(DateTime d) => ISOWeek.GetWeekOfYear(d);

    /// <summary>The 7 days of the week containing <paramref name="d"/>, starting on the culture's first weekday.</summary>
    internal static List<DateTime> Days(DateTime d, CultureInfo c)
    {
        int back = ((int)d.DayOfWeek - (int)c.DateTimeFormat.FirstDayOfWeek + 7) % 7;
        var start = d.Date.AddDays(-back);
        return Enumerable.Range(0, 7).Select(i => start.AddDays(i)).ToList();
    }

    protected override void Redraw()
    {
        _shown = DateTime.Today;
        var c = CultureInfo.CurrentCulture;
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var wk = Text($"WEEK {Week(_shown)}", Theme.TileRed, 7.5, FontWeights.Bold);
        stack.Children.Add(wk);
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
        foreach (var day in Days(_shown, c))
        {
            bool today = day == _shown;
            var cell = new StackPanel { Width = 6.6 };
            var letter = Text(c.DateTimeFormat.GetShortestDayName(day.DayOfWeek)[..1], Theme.TileMuted, 5.5, FontWeights.SemiBold);
            cell.Children.Add(letter);
            var dot = new Border
            {
                Width = 6, Height = 14, CornerRadius = new CornerRadius(3), Margin = new Thickness(0.3, 1, 0.3, 0),
                Background = today ? Theme.TileRed : Theme.SwitchOff,
            };
            cell.Children.Add(dot);
            row.Children.Add(cell);
        }
        stack.Children.Add(row);
        var date = Text(_shown.Day.ToString(c), Theme.TileText, 11, FontWeights.SemiBold);
        date.Margin = new Thickness(0, 2, 0, 0);
        stack.Children.Add(date);
        Canvas.Children.Clear();
        Canvas.Children.Add(Tile(stack));
        RaiseChanged();
    }

    public override bool Click(Point anchorPx, Action closed)
    {
        var c = CultureInfo.CurrentCulture;
        var today = DateTime.Today;
        var p = new StackPanel { Margin = new Thickness(16, 14, 16, 14) };
        p.Children.Add(PopupParts.Label($"Week {Week(today)}", Theme.MenuText, 16, FontWeights.SemiBold));
        p.Children.Add(PopupParts.Label(today.ToString("MMMM yyyy", c), Theme.MenuMuted, 12));
        var strip = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 4) };
        foreach (var day in Days(today, c).Concat(Days(today.AddDays(7), c)).Where(d => d >= today).Take(7))
        {
            bool isToday = day == today;
            bool weekend = day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
            var cell = new Border
            {
                Width = 44, Margin = new Thickness(2), Padding = new Thickness(0, 7, 0, 8), CornerRadius = new CornerRadius(12),
                Background = isToday ? Theme.Accent : Theme.MenuHover,
            };
            var s = new StackPanel();
            var dn = PopupParts.Label(c.DateTimeFormat.GetAbbreviatedDayName(day.DayOfWeek), isToday ? Brushes.White : weekend ? Theme.TileRed : Theme.MenuMuted, 11, FontWeights.SemiBold);
            dn.HorizontalAlignment = HorizontalAlignment.Center;
            s.Children.Add(dn);
            var num = new TextBlock
            {
                Text = day.Day.ToString(c), FontSize = 19, FontFamily = PopupParts.Display, FontWeight = FontWeights.SemiBold,
                Foreground = isToday ? Brushes.White : Theme.MenuText, HorizontalAlignment = HorizontalAlignment.Center,
            };
            s.Children.Add(num);
            cell.Child = s;
            strip.Children.Add(cell);
        }
        p.Children.Add(strip);
        int left = (new DateTime(today.Year, 12, 31) - today).Days;
        var note = PopupParts.Label($"{left} days left in {today.Year}", Theme.MenuMuted, 11.5);
        note.Margin = new Thickness(2, 6, 0, 0);
        p.Children.Add(note);
        OpenPanel(p, anchorPx, closed);
        return true;
    }
}

// ==================================================================== Input language

/// <summary>The keyboard language of the app in front ("EN", "DE"); click to pick another, like the taskbar's language button.</summary>
internal sealed class InputLanguageWidget : DockWidget
{
    private readonly DispatcherTimer _poll = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(700) };
    private IntPtr _lastForeign; // the last window in front that isn't ours: the one to switch
    private IntPtr _current;
    private TextBlock? _code;

    public InputLanguageWidget() => _poll.Tick += (_, _) => Poll();

    public override string Key => "language";
    public override TimeSpan? DesktopRefresh => TimeSpan.FromSeconds(3);
    public override string DisplayName => "Input language";
    public override string Title => "Keyboard · " + Name(_current);
    public override void Start()
    {
        IsAvailable = Layouts().Count > 1; // one keyboard: nothing to switch, no tile
        Poll();
        Redraw();
        _poll.Start();
    }

    public override void Dispose() => _poll.Stop();

    private void Poll()
    {
        IntPtr fg = GetForegroundWindow();
        GetWindowThreadProcessId(fg, out uint pid);
        if (fg != IntPtr.Zero && pid != (uint)Environment.ProcessId) _lastForeign = fg;
        IntPtr hkl = GetKeyboardLayout(GetWindowThreadProcessId(_lastForeign, out _));
        if (hkl == IntPtr.Zero || hkl == _current) return;
        _current = hkl;
        if (_code is not null) _code.Text = Code(hkl);
        else Redraw();
    }

    internal static CultureInfo? Culture(IntPtr hkl)
    {
        try { return CultureInfo.GetCultureInfo((int)((long)hkl & 0xFFFF)); }
        catch { return null; }
    }

    internal static string Code(IntPtr hkl) => Culture(hkl)?.TwoLetterISOLanguageName.ToUpperInvariant() ?? "??";
    private static string Name(IntPtr hkl) => Culture(hkl)?.DisplayName ?? "Unknown layout";

    private static List<IntPtr> Layouts()
    {
        int n = GetKeyboardLayoutList(0, null);
        var list = new IntPtr[Math.Max(0, n)];
        if (n > 0) GetKeyboardLayoutList(n, list);
        return list.ToList();
    }

    protected override void Redraw()
    {
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(PopupParts.Glyph("", Theme.TileMuted, 13)); // keyboard
        _code = Text(Code(_current), Theme.TileText, 17, FontWeights.SemiBold);
        stack.Children.Add(_code);
        Canvas.Children.Clear();
        Canvas.Children.Add(Tile(stack));
        RaiseChanged();
    }

    public override bool Click(Point anchorPx, Action closed)
    {
        var layouts = Layouts();
        var p = new StackPanel { Width = 250, Margin = new Thickness(12, 12, 12, 10) };
        var title = PopupParts.Label("Keyboard", Theme.MenuText, 15, FontWeights.SemiBold);
        title.Margin = new Thickness(6, 0, 0, 6);
        p.Children.Add(title);
        bool duplicates = layouts.Select(Code).Distinct().Count() < layouts.Count;
        foreach (var hkl in layouts)
        {
            bool on = hkl == _current;
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            var code = PopupParts.Label(Code(hkl), on ? Theme.Accent : Theme.MenuMuted, 13, FontWeights.Bold);
            row.Children.Add(code);
            string label = Name(hkl) + (duplicates ? $" ({((long)hkl >> 16) & 0xFFFF:X4})" : "");
            var name = PopupParts.Label(label, Theme.MenuText, 13, on ? FontWeights.SemiBold : FontWeights.Normal);
            Grid.SetColumn(name, 1);
            row.Children.Add(name);
            IntPtr target = hkl;
            p.Children.Add(PopupParts.Button(row, Theme, () =>
            {
                GlassPopup.Current?.CloseNow();
                // Ask the app that was in front to switch, as the taskbar's language button does.
                if (_lastForeign != IntPtr.Zero) PostMessage(_lastForeign, 0x0050 /* WM_INPUTLANGCHANGEREQUEST */, IntPtr.Zero, target);
            }, 8, new Thickness(8, 6, 8, 6)));
        }
        var settings = PopupParts.Button(PopupParts.Label("Language settings", Theme.MenuMuted, 12), Theme,
            () => { GlassPopup.Current?.CloseNow(); Quay.Services.Launcher.Start("ms-settings:regionlanguage"); }, 8, new Thickness(8, 6, 8, 4));
        settings.Margin = new Thickness(0, 6, 0, 0);
        p.Children.Add(settings);
        OpenPanel(p, anchorPx, closed);
        return true;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern IntPtr GetKeyboardLayout(uint thread);
    [DllImport("user32.dll")] private static extern int GetKeyboardLayoutList(int n, [Out] IntPtr[]? list);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
}
