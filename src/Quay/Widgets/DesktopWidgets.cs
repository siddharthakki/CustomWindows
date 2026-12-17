using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Quay.Core;
using Quay.UI;
using Path = System.Windows.Shapes.Path;

namespace Quay.Widgets;

// Widgets made mainly for the desktop. They start off the dock (DesktopFirst) so the dock doesn't grow;
// each can still be switched on in the dock from its settings menu.

// ==================================================================== Analog clock

internal sealed class AnalogClockWidget : DockWidget
{
    private static readonly string[] Styles = { "minimal", "classic", "numerals", "glow" };
    private static event Action? StyleChanged;

    private readonly IDockHost _host;
    private readonly DispatcherTimer _tick = new(DispatcherPriority.Render) { Interval = TimeSpan.FromSeconds(1) };
    private ClockFace? _tileFace, _bigFace;
    private TextBlock? _date;

    public AnalogClockWidget(IDockHost host)
    {
        _host = host;
        _tick.Tick += (_, _) => Update();
        StyleChanged += OnStyleChanged;
    }

    public override string Key => "analog";
    public override string DisplayName => "Analog clock";
    public override string Title => DateTime.Now.ToString("t", CultureInfo.CurrentCulture);
    public override bool DesktopFirst => true;
    public override bool HasMediumSize => true;

    private string Style => _host.Settings.AnalogStyle;

    public override void Start() { Redraw(); _tick.Start(); }

    public override void Dispose()
    {
        _tick.Stop();
        StyleChanged -= OnStyleChanged;
    }

    private void OnStyleChanged()
    {
        Redraw();
        _bigFace?.Build(Style, Theme);
        Update();
    }

    private void Update()
    {
        var now = DateTime.Now;
        _tileFace?.Set(now);
        _bigFace?.Set(now);
        if (_date is not null) _date.Text = now.ToString("dddd, MMMM d", CultureInfo.CurrentCulture);
    }

    protected override void Redraw()
    {
        _tileFace = new ClockFace(50, tile: true);
        _tileFace.Build(Style, Theme);
        _tileFace.Set(DateTime.Now);
        var tile = Tile(_tileFace);
        Canvas.Children.Clear();
        Canvas.Children.Add(tile);
        RaiseChanged();
    }

    public override bool Click(Point anchorPx, Action closed)
    {
        var panel = new StackPanel { Margin = new Thickness(18, 16, 18, 14) };
        _bigFace = new ClockFace(Compact ? 160 : 220, tile: false);
        _bigFace.Build(Style, Theme);
        _bigFace.Set(DateTime.Now);
        panel.Children.Add(_bigFace);
        _date = PopupParts.Label("", Theme.MenuMuted, 13);
        _date.HorizontalAlignment = HorizontalAlignment.Center;
        _date.Margin = new Thickness(0, 10, 0, 0);
        panel.Children.Add(_date);
        Update();
        OpenPanel(panel, anchorPx, () => { _bigFace = null; _date = null; closed(); });
        return true;
    }

    public override IEnumerable<MenuEntry> MenuEntries()
    {
        foreach (var s in Styles)
        {
            string style = s;
            string name = char.ToUpperInvariant(s[0]) + s[1..];
            yield return MenuEntry.Action((style == Style ? "✓  " : "     ") + name + " face", () =>
            {
                _host.Settings.AnalogStyle = style;
                _host.SaveSettings();
                StyleChanged?.Invoke();
            });
        }
    }
}

/// <summary>A clock dial with hour, minute and (outside the dock tile) second hands.</summary>
internal sealed class ClockFace : Grid
{
    private readonly double _size;
    private readonly bool _tile;
    private readonly RotateTransform _hour = new(), _minute = new(), _second = new();

    public ClockFace(double size, bool tile)
    {
        _size = size; _tile = tile;
        Width = Height = size;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
    }

    private static bool IsDark(Brush text) => text is SolidColorBrush b && b.Color.R + b.Color.G + b.Color.B > 384;

    public void Build(string style, Theme theme)
    {
        Children.Clear();
        double s = _size, r = s / 2;
        bool glow = style == "glow";
        Brush text = glow ? Brushes.White : _tile ? theme.TileText : theme.MenuText;
        Brush muted = glow ? new SolidColorBrush(Color.FromArgb(0x80, 255, 255, 255)) : _tile ? theme.TileMuted : theme.MenuMuted;
        bool dark = glow || IsDark(text);
        var accent = theme.Accent is SolidColorBrush ab ? ab.Color : Color.FromRgb(0x1E, 0x7C, 0xF2);

        Brush dial = glow
            ? new RadialGradientBrush(Color.FromRgb(0x1C, 0x20, 0x33), Color.FromRgb(0x05, 0x06, 0x0C))
            : dark
                ? new RadialGradientBrush(Color.FromArgb(0x60, 0x50, 0x50, 0x5C), Color.FromArgb(0x30, 0x10, 0x10, 0x16))
                : new RadialGradientBrush(Color.FromArgb(0xF0, 0xFF, 0xFF, 0xFF), Color.FromArgb(0xC0, 0xEC, 0xEE, 0xF4));
        var face = new Ellipse
        {
            Fill = dial, Stroke = glow ? new SolidColorBrush(Color.FromArgb(0x90, accent.R, accent.G, accent.B)) : muted,
            StrokeThickness = Math.Max(0.75, s * 0.006),
        };
        if (!_tile) face.Effect = new DropShadowEffect { BlurRadius = s * 0.08, ShadowDepth = s * 0.012, Direction = 270, Opacity = dark ? 0.5 : 0.18 };
        Children.Add(face);

        var canvas = new Canvas { Width = s, Height = s };
        Children.Add(canvas);
        if (glow) canvas.Effect = new DropShadowEffect { Color = accent, BlurRadius = s * 0.06, ShadowDepth = 0, Opacity = 0.9 };

        // Ticks
        double inset = s * 0.05;
        for (int i = 0; i < 60; i++)
        {
            bool major = i % 5 == 0;
            if (style == "minimal" && i % 15 != 0) continue;
            if ((_tile || style == "numerals") && !major) continue;
            if (style == "numerals" && !_tile) continue; // numerals stand in for the ticks
            double len = style == "minimal" ? s * 0.05 : major ? s * 0.08 : s * 0.035;
            var line = new Line
            {
                X1 = r, Y1 = inset, X2 = r, Y2 = inset + len,
                Stroke = major ? text : muted, StrokeThickness = major ? Math.Max(1, s * 0.016) : Math.Max(0.6, s * 0.007),
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                RenderTransform = new RotateTransform(i * 6, r, r),
            };
            canvas.Children.Add(line);
        }
        if (style == "numerals" && !_tile)
            for (int h = 1; h <= 12; h++)
            {
                double a = h * Math.PI / 6;
                var n = new TextBlock
                {
                    Text = h.ToString(CultureInfo.CurrentCulture), FontSize = s * 0.105, FontWeight = h % 3 == 0 ? FontWeights.SemiBold : FontWeights.Normal,
                    FontFamily = PopupParts.Display, Foreground = h % 3 == 0 ? text : muted, Width = s * 0.2, TextAlignment = TextAlignment.Center,
                };
                Canvas.SetLeft(n, r + Math.Sin(a) * r * 0.78 - s * 0.1);
                Canvas.SetTop(n, r - Math.Cos(a) * r * 0.78 - s * 0.075);
                canvas.Children.Add(n);
            }

        Line Hand(double length, double tail, double thickness, Brush brush, RotateTransform rotate) => new()
        {
            X1 = r, Y1 = r + tail, X2 = r, Y2 = r - length, Stroke = brush, StrokeThickness = thickness,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, RenderTransform = rotate,
        };
        _hour.CenterX = _minute.CenterX = _second.CenterX = r;
        _hour.CenterY = _minute.CenterY = _second.CenterY = r;
        canvas.Children.Add(Hand(r * 0.5, r * 0.08, Math.Max(2, s * 0.04), text, _hour));
        canvas.Children.Add(Hand(r * 0.76, r * 0.08, Math.Max(1.5, s * 0.026), text, _minute));
        var accentBrush = new SolidColorBrush(glow ? accent : Color.FromRgb(0xFF, 0x6A, 0x3D));
        if (!_tile) canvas.Children.Add(Hand(r * 0.86, r * 0.18, Math.Max(1, s * 0.009), accentBrush, _second));
        var pin = new Ellipse { Width = s * 0.06, Height = s * 0.06, Fill = _tile ? text : accentBrush };
        Canvas.SetLeft(pin, r - s * 0.03);
        Canvas.SetTop(pin, r - s * 0.03);
        canvas.Children.Add(pin);
    }

    public void Set(DateTime t)
    {
        _hour.Angle = (t.Hour % 12 + t.Minute / 60.0) * 30;
        _minute.Angle = (t.Minute + t.Second / 60.0) * 6;
        _second.Angle = t.Second * 6;
    }
}

// ==================================================================== Countdown

internal sealed class CountdownWidget : DockWidget
{
    private static event Action? ListChanged;

    private readonly IDockHost _host;
    private readonly DispatcherTimer _day = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(1) };
    private DateTime _today = DateTime.Today;
    private StackPanel? _panel;
    private bool _adding;

    public CountdownWidget(IDockHost host)
    {
        _host = host;
        ListChanged += OnListChanged;
        _day.Tick += (_, _) =>
        {
            if (DateTime.Today == _today) return;
            _today = DateTime.Today;
            OnListChanged();
        };
    }

    public override string Key => "countdown";
    public override string DisplayName => "Countdown";
    public override bool DesktopFirst => true;

    private List<CountdownItem> Upcoming => _host.Settings.Countdowns.Where(c => c.Date.Date >= DateTime.Today).OrderBy(c => c.Date).ToList();

    public override string Title => Upcoming.FirstOrDefault() is { } next ? $"{next.Name} · {DaysText(Days(next.Date))}" : "Countdown · add an event";

    internal static int Days(DateTime date) => (date.Date - DateTime.Today).Days;
    internal static string DaysText(int days) => days == 0 ? "today" : days == 1 ? "tomorrow" : $"in {days} days";

    /// <summary>"24 Dec", "2027-03-01", "March 3": a day without a year means its next occurrence.</summary>
    internal static DateTime? ParseDate(string text, DateTime today)
    {
        text = text.Trim();
        if (text.Length == 0) return null;
        var culture = CultureInfo.CurrentCulture;
        if (!DateTime.TryParse(text, culture, DateTimeStyles.AllowWhiteSpaces, out var d)
            && !DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out d))
            return null;
        bool hasYear = text.Any(char.IsDigit) && System.Text.RegularExpressions.Regex.IsMatch(text, @"\d{4}");
        if (!hasYear && d.Date < today) d = d.AddYears(1);
        return d.Date;
    }

    public override void Start() { Redraw(); _day.Start(); }

    public override void Dispose()
    {
        _day.Stop();
        ListChanged -= OnListChanged;
    }

    private void OnListChanged()
    {
        Redraw();
        if (!_adding) FillPanel();
    }

    protected override void Redraw()
    {
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        if (Upcoming.FirstOrDefault() is { } next)
        {
            int days = Days(next.Date);
            var n = Text(days == 0 ? "🎉" : days.ToString(CultureInfo.CurrentCulture), Theme.TileText, days >= 1000 ? 14 : 20, FontWeights.SemiBold);
            stack.Children.Add(n);
            var label = Text(days == 0 ? "Today" : days == 1 ? "day" : "days", Theme.TileMuted, 9, FontWeights.SemiBold);
            label.Margin = new Thickness(0, -2, 0, 0);
            stack.Children.Add(label);
        }
        else
        {
            stack.Children.Add(PopupParts.Glyph("", Theme.Accent, 20)); // calendar
            var t = Text("Add event", Theme.TileMuted, 9, FontWeights.SemiBold);
            t.Margin = new Thickness(0, 4, 0, 0);
            stack.Children.Add(t);
        }
        Canvas.Children.Clear();
        Canvas.Children.Add(Tile(stack));
        RaiseChanged();
    }

    public override bool Click(Point anchorPx, Action closed)
    {
        _panel = new StackPanel { Width = 300, Margin = new Thickness(16, 14, 16, 14) };
        if (Upcoming.Count == 0) FillAdd(); else FillPanel();
        OpenPanel(_panel, anchorPx, () => { _panel = null; _adding = false; closed(); });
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
        head.Children.Add(PopupParts.Label("Countdown", Theme.MenuText, 16, FontWeights.SemiBold));
        var add = PopupParts.Button(PopupParts.Glyph("", Theme.MenuMuted, 13), Theme, FillAdd, 8, new Thickness(7));
        add.ToolTip = "Add an event";
        Grid.SetColumn(add, 1);
        head.Children.Add(add);
        p.Children.Add(head);

        var items = Upcoming;
        if (items.Count == 0)
        {
            var empty = PopupParts.Label("Nothing to count down to yet.", Theme.MenuMuted, 13);
            empty.Margin = new Thickness(0, 12, 0, 6);
            p.Children.Add(empty);
            return;
        }
        foreach (var item in items.Take(6))
        {
            int days = Days(item.Date);
            var row = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(PopupParts.Label(item.Name, Theme.MenuText, 14, FontWeights.SemiBold));
            left.Children.Add(PopupParts.Label(item.Date.ToString("ddd, d MMM yyyy", CultureInfo.CurrentCulture), Theme.MenuMuted, 11.5));
            row.Children.Add(left);
            var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 4, 0) };
            var big = new TextBlock
            {
                Text = days == 0 ? "Today" : days.ToString(CultureInfo.CurrentCulture), FontSize = days == 0 ? 20 : 28, FontWeight = FontWeights.Light,
                FontFamily = PopupParts.Display, Foreground = days <= 7 ? Theme.Accent : Theme.MenuText, HorizontalAlignment = HorizontalAlignment.Right,
            };
            right.Children.Add(big);
            if (days > 0)
            {
                var unit = PopupParts.Label(days == 1 ? "day" : "days", Theme.MenuMuted, 11);
                unit.HorizontalAlignment = HorizontalAlignment.Right;
                unit.Margin = new Thickness(0, -4, 0, 0);
                right.Children.Add(unit);
            }
            Grid.SetColumn(right, 1);
            row.Children.Add(right);
            var entry = item;
            var remove = PopupParts.Button(PopupParts.Glyph("", Theme.MenuMuted, 9), Theme, () =>
            {
                _host.Settings.Countdowns.Remove(entry);
                SaveAndNotify();
            }, 6, new Thickness(5));
            remove.ToolTip = "Remove";
            remove.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(remove, 2);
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
        p.Children.Add(PopupParts.Label("New countdown", Theme.MenuText, 16, FontWeights.SemiBold));
        var name = WidgetParts.Input(Theme, out var nameField, "What's happening? (Holiday, Birthday…)");
        nameField.Margin = new Thickness(0, 10, 0, 6);
        p.Children.Add(nameField);
        var date = WidgetParts.Input(Theme, out var dateField, "When? e.g. 24 Dec or 2027-03-01");
        p.Children.Add(dateField);
        var error = PopupParts.Label("", Brushes.IndianRed, 12);
        error.Margin = new Thickness(2, 4, 0, 0);
        p.Children.Add(error);
        void Save()
        {
            if (string.IsNullOrWhiteSpace(name.Text)) { error.Text = "Give it a name."; name.Focus(); return; }
            if (ParseDate(date.Text, DateTime.Today) is not { } when) { error.Text = "Couldn't read that date."; date.Focus(); return; }
            _host.Settings.Countdowns.Add(new CountdownItem { Name = name.Text.Trim(), Date = when });
            _adding = false;
            SaveAndNotify();
        }
        name.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { date.Focus(); e.Handled = true; } };
        date.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { Save(); e.Handled = true; } };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(WidgetParts.Chip("Add", Theme, Save, accent: true));
        if (Upcoming.Count > 0) buttons.Children.Add(WidgetParts.Chip("Cancel", Theme, FillPanel));
        p.Children.Add(buttons);
    }

    private void SaveAndNotify()
    {
        _host.SaveSettings();
        ListChanged?.Invoke();
    }
}

// ==================================================================== Focus timer

internal sealed class FocusTimerWidget : DockWidget
{
    // One timer shared by every instance: the dock tile and a desktop card show the same session.
    private static bool _break, _running;
    private static DateTime _endsAt;
    private static TimeSpan _left = TimeSpan.Zero;
    private static int _sessions;
    private static DateTime _sessionsDay = DateTime.Today;
    private static event Action? StateChanged;

    private readonly IDockHost _host;
    private readonly DispatcherTimer _tick = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(500) };
    private StackPanel? _panel;
    private TextBlock? _bigText, _tileText;
    private Path? _bigArc, _tileArc;

    public FocusTimerWidget(IDockHost host)
    {
        _host = host;
        _tick.Tick += (_, _) => OnTick();
        StateChanged += OnStateChanged;
    }

    public override string Key => "focus";
    public override string DisplayName => "Focus timer";
    public override bool DesktopFirst => true;
    public override bool HasMediumSize => true;
    public override string Title => _running ? $"{(_break ? "Break" : "Focus")} · {Format(Remaining)} left" : $"Focus timer · {_host.Settings.FocusMinutes} min";

    private TimeSpan Length => TimeSpan.FromMinutes(_break ? (_sessions > 0 && _sessions % 4 == 0 ? 15 : _host.Settings.BreakMinutes) : _host.Settings.FocusMinutes);
    private TimeSpan Remaining => _running ? (_endsAt - DateTime.Now) is var r && r > TimeSpan.Zero ? r : TimeSpan.Zero : _left > TimeSpan.Zero ? _left : Length;
    private double Fraction => Length.TotalSeconds <= 0 ? 0 : Math.Clamp(Remaining.TotalSeconds / Length.TotalSeconds, 0, 1);
    private Brush PhaseBrush => _break ? WidgetParts.Frozen(Color.FromRgb(0x30, 0xD1, 0x58)) : Theme.Accent;

    internal static string Format(TimeSpan t) => $"{(int)t.TotalMinutes:00}:{t.Seconds:00}";

    public override void Start()
    {
        _tick.IsEnabled = _running;
        Redraw();
    }

    public override void Dispose()
    {
        _tick.Stop();
        StateChanged -= OnStateChanged;
    }

    private void OnStateChanged()
    {
        _tick.IsEnabled = _running;
        Redraw();
        FillPanel();
    }

    private void OnTick()
    {
        if (DateTime.Today != _sessionsDay) { _sessions = 0; _sessionsDay = DateTime.Today; }
        if (_running && DateTime.Now >= _endsAt)
        {
            PhaseDone();
            return;
        }
        UpdateLive();
    }

    /// <summary>Focus ends: chime and start the break. Break ends: chime and wait for the next focus.</summary>
    private void PhaseDone()
    {
        try { SystemSounds.Asterisk.Play(); } catch { }
        if (!_break)
        {
            _sessions++;
            _break = true;
            _endsAt = DateTime.Now + Length;
            _running = true;
        }
        else
        {
            _break = false;
            _running = false;
            _left = TimeSpan.Zero;
        }
        StateChanged?.Invoke();
    }

    private void Toggle()
    {
        if (_running) { _left = Remaining; _running = false; }
        else { _endsAt = DateTime.Now + Remaining; _running = true; _left = TimeSpan.Zero; }
        StateChanged?.Invoke();
    }

    private void Skip()
    {
        _endsAt = DateTime.Now;
        _running = true;
        PhaseDone();
    }

    private void Reset()
    {
        _running = false; _break = false; _left = TimeSpan.Zero;
        StateChanged?.Invoke();
    }

    private void UpdateLive()
    {
        var left = Remaining;
        if (_tileText is not null) _tileText.Text = Format(left);
        if (_bigText is not null) _bigText.Text = Format(left);
        if (_tileArc is not null) _tileArc.Data = SystemWidget.Arc(22, Math.Min(Fraction, 0.9999), 28, 28);
        if (_bigArc is not null) _bigArc.Data = SystemWidget.Arc(BigRadius, Math.Min(Fraction, 0.9999), BigBox / 2, BigBox / 2);
    }

    private double BigBox => Compact ? 130 : 170;
    private double BigRadius => BigBox / 2 - 8;

    protected override void Redraw()
    {
        var ring = WidgetParts.Ring(Math.Min(Fraction, 0.9999), PhaseBrush, Theme.SwitchOff, 22, 4);
        _tileArc = ring.Children[1] as Path;
        _tileText = Text(Format(Remaining), Theme.TileText, 11.5, FontWeights.SemiBold);
        _tileText.VerticalAlignment = VerticalAlignment.Center;
        ring.Children.Add(_tileText);
        Canvas.Children.Clear();
        Canvas.Children.Add(Tile(ring));
        RaiseChanged();
    }

    public override bool Click(Point anchorPx, Action closed)
    {
        _panel = new StackPanel { Width = Compact ? 220 : 260, Margin = new Thickness(18, 14, 18, 14) };
        FillPanel();
        OpenPanel(_panel, anchorPx, () => { _panel = null; _bigText = null; _bigArc = null; closed(); });
        return true;
    }

    private void FillPanel()
    {
        if (_panel is null) return;
        var p = _panel;
        p.Children.Clear();
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(PopupParts.Label(_break ? "Break" : "Focus", Theme.MenuText, 16, FontWeights.SemiBold));
        var dots = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < 4; i++)
            dots.Children.Add(new Ellipse
            {
                Width = 8, Height = 8, Margin = new Thickness(3, 0, 0, 0),
                Fill = i < _sessions % 4 || (_sessions > 0 && _sessions % 4 == 0 && _break) ? Theme.Accent : Theme.SwitchOff,
            });
        dots.ToolTip = $"{_sessions} focus session{(_sessions == 1 ? "" : "s")} today";
        Grid.SetColumn(dots, 1);
        head.Children.Add(dots);
        p.Children.Add(head);

        var ring = WidgetParts.Ring(Math.Min(Fraction, 0.9999), PhaseBrush, Theme.SwitchOff, BigRadius, Compact ? 7 : 9, BigBox);
        ring.Margin = new Thickness(0, 10, 0, 10);
        ring.HorizontalAlignment = HorizontalAlignment.Center;
        _bigArc = ring.Children[1] as Path;
        _bigText = new TextBlock
        {
            Text = Format(Remaining), FontSize = Compact ? 30 : 38, FontWeight = FontWeights.Light, FontFamily = PopupParts.Display,
            Foreground = Theme.MenuText, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        System.Windows.Documents.Typography.SetNumeralAlignment(_bigText, FontNumeralAlignment.Tabular);
        ring.Children.Add(_bigText);
        p.Children.Add(ring);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        bool fresh = !_running && _left == TimeSpan.Zero;
        buttons.Children.Add(WidgetParts.Chip(_running ? "Pause" : fresh ? "Start" : "Resume", Theme, Toggle, accent: true));
        buttons.Children.Add(WidgetParts.Chip("Skip", Theme, Skip));
        if (!fresh || _break) buttons.Children.Add(WidgetParts.Chip("Reset", Theme, Reset));
        p.Children.Add(buttons);

        if (!Compact)
        {
            var lengths = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };
            foreach (var (focus, brk) in new[] { (25, 5), (50, 10), (90, 15) })
            {
                bool on = _host.Settings.FocusMinutes == focus;
                var chip = PopupParts.Button(PopupParts.Label($"{focus}/{brk}", on ? Theme.MenuText : Theme.MenuMuted, 11.5, on ? FontWeights.SemiBold : FontWeights.Normal), Theme, () =>
                {
                    _host.Settings.FocusMinutes = focus;
                    _host.Settings.BreakMinutes = brk;
                    _host.SaveSettings();
                    if (!_running) _left = TimeSpan.Zero;
                    StateChanged?.Invoke();
                }, 7, new Thickness(8, 3, 8, 3));
                chip.ToolTip = $"{focus} min focus, {brk} min break";
                chip.Margin = new Thickness(2, 0, 2, 0);
                lengths.Children.Add(chip);
            }
            p.Children.Add(lengths);
        }
    }

    public override IEnumerable<MenuEntry> MenuEntries()
    {
        yield return MenuEntry.Action(_running ? "Pause" : "Start", Toggle);
        yield return MenuEntry.Action("Skip to " + (_break ? "focus" : "break"), Skip);
        yield return MenuEntry.Action("Reset", Reset);
    }
}

// ==================================================================== Sticky note

internal sealed class StickyNoteWidget : DockWidget
{
    internal static readonly (string Key, Color Top, Color Bottom)[] Papers =
    {
        ("yellow", Color.FromRgb(0xFF, 0xF4, 0xA8), Color.FromRgb(0xFF, 0xE4, 0x7A)),
        ("pink", Color.FromRgb(0xFF, 0xD6, 0xE7), Color.FromRgb(0xFF, 0xB5, 0xD0)),
        ("blue", Color.FromRgb(0xD3, 0xEB, 0xFF), Color.FromRgb(0xA8, 0xD3, 0xFF)),
        ("green", Color.FromRgb(0xD9, 0xF8, 0xCB), Color.FromRgb(0xB4, 0xEC, 0x9E)),
        ("purple", Color.FromRgb(0xE7, 0xDC, 0xFF), Color.FromRgb(0xCC, 0xB7, 0xFF)),
        ("glass", Colors.Transparent, Colors.Transparent),
    };
    private static readonly FontFamily Hand = new("Ink Free, Segoe Print, Segoe UI");
    private static event Action<StickyNoteWidget>? NoteChanged;

    private readonly IDockHost _host;
    private readonly DispatcherTimer _save = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(600) };
    private Border? _paper;
    private TextBox? _box;

    public StickyNoteWidget(IDockHost host)
    {
        _host = host;
        _save.Tick += (_, _) => { _save.Stop(); _host.SaveSettings(); Redraw(); };
        NoteChanged += OnNoteChanged;
    }

    public override string Key => "note";
    public override string DisplayName => "Sticky note";
    public override bool DesktopFirst => true;
    public override bool HasMediumSize => true;
    public override string Title => FirstLine is { Length: > 0 } line ? line : "Sticky note";

    private string FirstLine => _host.Settings.NoteText.Split('\n', 2)[0].Trim() is var l && l.Length > 40 ? l[..39] + "…" : _host.Settings.NoteText.Split('\n', 2)[0].Trim();
    private bool Glass => _host.Settings.NoteColor == "glass";
    private Brush Ink => Glass ? Theme.MenuText : WidgetParts.Frozen(Color.FromRgb(0x2B, 0x27, 0x1E));

    private Brush PaperBrush()
    {
        var (_, top, bottom) = Papers.FirstOrDefault(p => p.Key == _host.Settings.NoteColor);
        if (Glass || top == default) return Brushes.Transparent;
        var b = new LinearGradientBrush(top, bottom, 90);
        b.Freeze();
        return b;
    }

    public override void Start() => Redraw();

    public override void Dispose()
    {
        if (_save.IsEnabled) { _save.Stop(); _host.SaveSettings(); }
        NoteChanged -= OnNoteChanged;
    }

    private void OnNoteChanged(StickyNoteWidget from)
    {
        if (from == this) return;
        if (_box is not null && !_box.IsKeyboardFocusWithin && _box.Text != _host.Settings.NoteText) _box.Text = _host.Settings.NoteText;
        if (_paper is not null) { _paper.Background = PaperBrush(); if (_box is not null) _box.Foreground = Ink; }
        Redraw();
    }

    protected override void Redraw()
    {
        var tile = Tile();
        if (!Glass) tile.Background = PaperBrush();
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(PopupParts.Glyph("", Glass ? Theme.Accent : Ink, 18)); // note
        string word = FirstLine.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "Note";
        var t = Text(word.Length > 7 ? word[..7] : word, Glass ? Theme.TileText : Ink, 9.5, FontWeights.SemiBold);
        t.Margin = new Thickness(0, 3, 0, 0);
        stack.Children.Add(t);
        tile.Child = stack;
        Canvas.Children.Clear();
        Canvas.Children.Add(tile);
        RaiseChanged();
    }

    public override bool Click(Point anchorPx, Action closed)
    {
        _box = new TextBox
        {
            Text = _host.Settings.NoteText, AcceptsReturn = true, AcceptsTab = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            FontFamily = Hand, FontSize = 17, Foreground = Ink, CaretBrush = Ink, MinHeight = Compact ? 120 : 180, MaxHeight = 420,
            Padding = new Thickness(0),
        };
        var hint = PopupParts.Label("Write something…", Ink, 17);
        hint.FontFamily = Hand;
        hint.Opacity = 0.45;
        hint.IsHitTestVisible = false;
        hint.VerticalAlignment = VerticalAlignment.Top;
        hint.Margin = new Thickness(2, 0, 0, 0);
        hint.Visibility = _box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _box.TextChanged += (_, _) =>
        {
            hint.Visibility = _box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_host.Settings.NoteText == _box.Text) return;
            _host.Settings.NoteText = _box.Text;
            _save.Stop(); _save.Start();
            NoteChanged?.Invoke(this);
        };
        var text = new Grid();
        text.Children.Add(hint);
        text.Children.Add(_box);

        var colours = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 0, 6) };
        foreach (var (key, top, bottom) in Papers)
        {
            string k = key;
            bool on = _host.Settings.NoteColor == k;
            var dot = new Border
            {
                Width = 13, Height = 13, CornerRadius = new CornerRadius(7), Margin = new Thickness(4, 0, 0, 0), Cursor = Cursors.Hand,
                Background = k == "glass" ? Theme.MenuHover : new LinearGradientBrush(top, bottom, 90),
                BorderBrush = on ? Theme.Accent : WidgetParts.Frozen(Color.FromArgb(0x40, 0, 0, 0)), BorderThickness = new Thickness(on ? 2 : 1),
                ToolTip = char.ToUpperInvariant(k[0]) + k[1..],
            };
            dot.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                _host.Settings.NoteColor = k;
                _host.SaveSettings();
                if (_paper is not null) _paper.Background = PaperBrush();
                if (_box is not null) { _box.Foreground = Ink; _box.CaretBrush = Ink; }
                hint.Foreground = Ink;
                foreach (Border other in colours.Children) { other.BorderThickness = new Thickness(1); other.BorderBrush = WidgetParts.Frozen(Color.FromArgb(0x40, 0, 0, 0)); }
                dot.BorderThickness = new Thickness(2); dot.BorderBrush = Theme.Accent;
                NoteChanged?.Invoke(this);
                Redraw();
            };
            colours.Children.Add(dot);
        }

        var inner = new StackPanel();
        inner.Children.Add(colours);
        inner.Children.Add(text);
        _paper = new Border
        {
            Width = Compact ? 220 : 270, CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10, 14, 14),
            Margin = new Thickness(8), Background = PaperBrush(), Child = inner,
        };
        if (!Glass) _paper.Effect = new DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Direction = 270, Opacity = 0.2 };
        OpenPanel(_paper, anchorPx, () => { _paper = null; _box = null; closed(); });
        return true;
    }
}

// ==================================================================== Photo frame

internal sealed class PhotoFrameWidget : DockWidget
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff", ".webp", ".jxr" };
    private const int MaxFiles = 5000;

    private readonly IDockHost _host;
    private readonly DispatcherTimer _next = new(DispatcherPriority.Background);
    private readonly Random _random = new();
    private List<string> _files = new();
    private int _index = -1;
    private string? _current;
    private BitmapSource? _image;
    private bool _scanning, _loading;
    private Grid? _stage;
    private TextBlock? _caption;

    public PhotoFrameWidget(IDockHost host)
    {
        _host = host;
        _next.Tick += (_, _) => Step(1);
    }

    public override string Key => "photos";
    public override string DisplayName => "Photo frame";
    public override bool DesktopFirst => true;
    public override bool HasMediumSize => true;
    public override string Title => _current is null ? "Photo frame" : $"Photo frame · {System.IO.Path.GetFileNameWithoutExtension(_current)}";

    private string Folder => _host.Settings.PhotoFolder ?? Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);

    public override void Start()
    {
        Redraw();
        Scan();
    }

    public override void Dispose() => _next.Stop();

    /// <summary>Lists the folder's pictures (and its subfolders') on a background thread, in shuffled order.</summary>
    private void Scan()
    {
        if (_scanning) return;
        _scanning = true;
        string folder = Folder;
        Task.Run(() => FindPhotos(folder)).ContinueWith(t => OnUi(() =>
        {
            _scanning = false;
            _files = t.IsCompletedSuccessfully ? t.Result.OrderBy(_ => _random.Next()).ToList() : new();
            _index = -1;
            _next.Interval = TimeSpan.FromSeconds(_host.Settings.PhotoSeconds);
            _next.Start();
            Step(1);
            if (_files.Count == 0) { _image = null; _current = null; Redraw(); Show(); }
        }));
    }

    internal static List<string> FindPhotos(string folder)
    {
        var found = new List<string>();
        if (!Directory.Exists(folder)) return found;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 4,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
        };
        foreach (var f in Directory.EnumerateFiles(folder, "*", options))
        {
            if (Extensions.Contains(System.IO.Path.GetExtension(f))) found.Add(f);
            if (found.Count >= MaxFiles) break;
        }
        return found;
    }

    private void Step(int by)
    {
        if (_files.Count == 0 || _loading) return;
        _index = ((_index + by) % _files.Count + _files.Count) % _files.Count;
        string path = _files[_index];
        _loading = true;
        Task.Run(() => Load(path, 720)).ContinueWith(t => OnUi(() =>
        {
            _loading = false;
            if (t.IsCompletedSuccessfully && t.Result is { } img)
            {
                _image = img;
                _current = path;
                Redraw();
                Show();
            }
            else if (_files.Count > 1)
            {
                _files.RemoveAt(_index); // unreadable: drop it and try the next one
                _index--;
                Step(1);
            }
        }));
    }

    /// <summary>Decodes a photo at a modest size, turned the right way up from its EXIF orientation.</summary>
    internal static BitmapSource? Load(string path, int width)
    {
        try
        {
            int rotation = 0;
            using (var fs = File.OpenRead(path))
            {
                var frame = BitmapFrame.Create(fs, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                if (frame.Metadata is BitmapMetadata meta && meta.ContainsQuery("System.Photo.Orientation") && meta.GetQuery("System.Photo.Orientation") is ushort o)
                    rotation = o switch { 6 => 90, 3 => 180, 8 => 270, _ => 0 };
            }
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri(path);
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (rotation is 90 or 270) bmp.DecodePixelHeight = width; else bmp.DecodePixelWidth = width;
            bmp.EndInit();
            bmp.Freeze();
            if (rotation == 0) return bmp;
            var turned = new TransformedBitmap(bmp, new RotateTransform(rotation));
            turned.Freeze();
            return turned;
        }
        catch { return null; }
    }

    protected override void Redraw()
    {
        var tile = Tile();
        if (_image is not null)
            tile.Background = new ImageBrush(_image) { Stretch = Stretch.UniformToFill };
        else
            tile.Child = PopupParts.Glyph("", Theme.Accent, 22); // pictures
        Canvas.Children.Clear();
        Canvas.Children.Add(tile);
        RaiseChanged();
    }

    private (double W, double H) StageSize => Compact ? (240, 170) : (320, 228);

    public override bool Click(Point anchorPx, Action closed)
    {
        var (w, h) = StageSize;
        var panel = new StackPanel { Margin = new Thickness(10) };
        _stage = new Grid { Width = w, Height = h, ClipToBounds = true, Cursor = Cursors.Hand };
        _stage.Clip = new RectangleGeometry(new Rect(0, 0, w, h), 10, 10);
        _stage.MouseLeftButtonUp += (_, _) =>
        {
            if (_current is null) return;
            try { Process.Start(new ProcessStartInfo(_current) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Error("Opening a photo failed", ex); }
        };
        panel.Children.Add(_stage);

        var foot = new Grid { Margin = new Thickness(4, 8, 2, 0) };
        foot.ColumnDefinitions.Add(new ColumnDefinition());
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _caption = PopupParts.Label("", Theme.MenuMuted, 11.5);
        _caption.VerticalAlignment = VerticalAlignment.Center;
        foot.Children.Add(_caption);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(Small("", "Previous", () => Step(-1)));
        buttons.Children.Add(Small("", "Next", () => Step(1)));
        buttons.Children.Add(Small("", "Choose a folder", ChooseFolder));
        Grid.SetColumn(buttons, 1);
        foot.Children.Add(buttons);
        panel.Children.Add(foot);

        Show(animate: false);
        OpenPanel(panel, anchorPx, () => { _stage = null; _caption = null; closed(); });
        return true;
    }

    private Border Small(string glyph, string tip, Action click)
    {
        var b = PopupParts.Button(PopupParts.Glyph(glyph, Theme.MenuMuted, 11), Theme, click, 6, new Thickness(7, 5, 7, 5));
        b.ToolTip = tip;
        return b;
    }

    /// <summary>Puts the current photo on the stage, fading it in over the last one.</summary>
    private void Show(bool animate = true)
    {
        if (_caption is not null)
            _caption.Text = _files.Count == 0 && !_scanning ? $"No photos in {new DirectoryInfo(Folder).Name}" : new DirectoryInfo(Folder).Name;
        if (_stage is null) return;
        if (_image is null)
        {
            _stage.Children.Clear();
            var empty = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            empty.Children.Add(PopupParts.Glyph("", Theme.MenuMuted, 34));
            var choose = WidgetParts.Chip("Choose a folder", Theme, ChooseFolder, accent: true);
            choose.Margin = new Thickness(0, 12, 0, 0);
            empty.Children.Add(choose);
            _stage.Children.Add(new Border { Background = Theme.MenuHover, CornerRadius = new CornerRadius(10) });
            _stage.Children.Add(empty);
            return;
        }
        var img = new Image { Source = _image, Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        _stage.Children.Add(img);
        if (!animate || _stage.Children.Count == 1)
        {
            while (_stage.Children.Count > 1) _stage.Children.RemoveAt(0);
            return;
        }
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(700)) { EasingFunction = new SineEase() };
        var stage = _stage;
        fade.Completed += (_, _) => { while (stage.Children.Count > 1) stage.Children.RemoveAt(0); };
        img.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    private void ChooseFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a folder of photos", InitialDirectory = Folder };
        if (dialog.ShowDialog() != true) return;
        _host.Settings.PhotoFolder = dialog.FolderName;
        _host.SaveSettings();
        _image = null; _current = null;
        if (_stage is not null) _stage.Children.Clear();
        Scan();
    }

    public override IEnumerable<MenuEntry> MenuEntries()
    {
        yield return MenuEntry.Action("Next photo", () => Step(1));
        yield return MenuEntry.Action("Choose a folder…", ChooseFolder);
        if (_current is not null)
            yield return MenuEntry.Action("Show in folder", () =>
            {
                try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_current}\"") { UseShellExecute = true }); }
                catch (Exception ex) { Log.Error("Showing a photo failed", ex); }
            });
        foreach (var (secs, name) in new[] { (10, "Every 10 seconds"), (30, "Every 30 seconds"), (60, "Every minute"), (300, "Every 5 minutes") })
        {
            int s = secs;
            yield return MenuEntry.Action((_host.Settings.PhotoSeconds == s ? "✓  " : "     ") + name, () =>
            {
                _host.Settings.PhotoSeconds = s;
                _host.SaveSettings();
                _next.Interval = TimeSpan.FromSeconds(s);
            });
        }
    }
}
