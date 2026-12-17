using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;
using System.Windows.Threading;
using Quay.Core;
using Quay.Services;
using Quay.UI;

namespace Quay.Widgets;

/// <summary>
/// The temperature on a sky-coloured tile; click for now, the next hours, seven days, and a city search.
/// Nothing is fetched until the user picks a city or asks for their location.
/// </summary>
internal sealed class WeatherWidget : DockWidget
{
    private readonly IDockHost _host;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(5) };
    private WeatherReport? _report;
    private DateTimeOffset _nextAllowed;
    private bool _fetching;
    private string? _error;
    private StackPanel? _panel;
    private bool _searching;

    public WeatherWidget(IDockHost host)
    {
        _host = host;
        _timer.Tick += (_, _) => Refresh();
    }

    private WeatherPlace? Place => _host.Settings.WeatherPlace;
    private bool Fahrenheit => WeatherService.UseFahrenheit(_host.Settings.TemperatureUnit);

    public override string Key => "weather";
    public override string DisplayName => "Weather";
    public override string Title => Place is null ? "Weather · choose a city"
        : _report is null ? $"Weather · {Place.Name}"
        : $"{Place.Name} · {WeatherService.Temp(_report.Now.TempC, Fahrenheit)} {WeatherService.Describe(_report.Now.Symbol)}";

    public override bool HasMediumSize => true;

    public override void Start()
    {
        Redraw();
        Refresh();
        _timer.Start();
    }

    public override void Dispose() => _timer.Stop();

    /// <summary>Fetches when due: every 30 minutes, never before MET's Expires time.</summary>
    private void Refresh(bool force = false)
    {
        if (Place is not { } place || _fetching) return;
        var now = DateTimeOffset.UtcNow;
        if (!force && _report is not null && (now < _nextAllowed || now - _report.Fetched < TimeSpan.FromMinutes(30))) return;
        _fetching = true;
        Task.Run(() => WeatherService.FetchAsync(place.Latitude, place.Longitude)).ContinueWith(t => OnUi(() =>
        {
            _fetching = false;
            if (t.IsCompletedSuccessfully && Place == place)
            {
                (_report, _nextAllowed) = t.Result;
                _error = null;
            }
            else if (t.Exception is not null)
            {
                Log.Error("Weather fetch failed", t.Exception.GetBaseException());
                _error = "Couldn't reach the weather service.";
            }
            Redraw();
            if (_panel is not null && !_searching) FillPanel();
        }));
    }

    // ---------------------------------------------------------------- tile

    protected override void Redraw()
    {
        var sym = _report?.Now.Symbol ?? "partlycloudy_day";
        var tile = Tile();
        tile.Background = Sky(sym);
        tile.BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 255, 255, 255));
        var grid = new Grid();
        var icon = WeatherIcon.Create(sym, 24);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = new Thickness(0, 5, 0, 0);
        if (_report is null) icon.Opacity = 0.75;
        grid.Children.Add(icon);
        var text = Place is null
            ? Text("Set city", Brushes.White, 10, FontWeights.SemiBold)
            : Text(_report is null ? "–°" : WeatherService.Temp(_report.Now.TempC, Fahrenheit), Brushes.White, 17, FontWeights.SemiBold);
        text.VerticalAlignment = VerticalAlignment.Bottom;
        text.Margin = new Thickness(0, 0, 0, Place is null ? 8 : 4);
        text.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 3, ShadowDepth = 0.5, Direction = 270, Opacity = 0.35 };
        grid.Children.Add(text);
        tile.Child = grid;
        Canvas.Children.Clear();
        Canvas.Children.Add(tile);
        RaiseChanged();
    }

    /// <summary>A sky gradient that matches the weather and time of day.</summary>
    internal static Brush Sky(string symbol)
    {
        string s = WeatherService.Base(symbol);
        bool night = WeatherService.IsNight(symbol);
        (uint top, uint bottom) = s switch
        {
            _ when s.Contains("thunder") => (0x4A4C6Bu, 0x23243Au),
            _ when night => (0x24366Bu, 0x0D1633u),
            "clearsky" or "fair" => (0x5AB0FFu, 0x2A6FDBu),
            "partlycloudy" => (0x6FA8E8u, 0x4677B8u),
            _ when s.Contains("snow") || s.Contains("sleet") => (0xA9C1DAu, 0x7189A6u),
            _ when s.Contains("rain") => (0x6A7D95u, 0x3E4E66u),
            _ => (0x95A3B5u, 0x637287u), // cloudy, fog
        };
        var b = new LinearGradientBrush(C(top), C(bottom), 90);
        b.Freeze();
        return b;
    }

    private static Color C(uint rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    // ---------------------------------------------------------------- panel

    public override bool Click(Point anchorPx, Action closed)
    {
        _panel = new StackPanel { Width = Compact ? 300 : 330, Margin = new Thickness(16, 14, 16, 12) };
        _searching = Place is null;
        if (_searching) FillSearch(); else FillPanel();
        Refresh();
        OpenPanel(_panel, anchorPx, () => { _panel = null; closed(); });
        return true;
    }

    private void FillPanel()
    {
        if (_panel is null || Place is not { } place) return;
        _searching = false;
        var p = _panel;
        p.Children.Clear();
        bool f = Fahrenheit;

        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new StackPanel();
        title.Children.Add(PopupParts.Label(place.Name, Theme.MenuText, 16, FontWeights.SemiBold));
        if (_report is not null)
            title.Children.Add(PopupParts.Label($"Updated {_report.Fetched.ToLocalTime():t}", Theme.MenuMuted, 11));
        head.Children.Add(title);
        var change = PopupParts.Button(PopupParts.Glyph("", Theme.MenuMuted, 14), Theme, FillSearch, 8, new Thickness(7));
        change.ToolTip = "Change city";
        change.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(change, 1);
        head.Children.Add(change);
        p.Children.Add(head);

        if (_report is not { } r)
        {
            var msg = PopupParts.Label(_error ?? "Loading the forecast…", Theme.MenuMuted, 13);
            msg.Margin = new Thickness(0, 18, 0, 18);
            p.Children.Add(msg);
            if (_error is not null) p.Children.Add(TextButton("Try again", () => Refresh(force: true)));
            p.Children.Add(Credit());
            return;
        }

        // Now
        var now = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        now.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        now.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        now.ColumnDefinitions.Add(new ColumnDefinition());
        now.Children.Add(WeatherIcon.Create(r.Now.Symbol, 58));
        var temp = new TextBlock
        {
            Text = WeatherService.Temp(r.Now.TempC, f), FontSize = 44, FontWeight = FontWeights.Light,
            FontFamily = PopupParts.Display, Foreground = Theme.MenuText, Margin = new Thickness(10, -6, 12, 0),
        };
        Grid.SetColumn(temp, 1);
        now.Children.Add(temp);
        var cond = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        cond.Children.Add(PopupParts.Label(WeatherService.Describe(r.Now.Symbol), Theme.MenuText, 14, FontWeights.SemiBold));
        if (r.Days.Count > 0)
            cond.Children.Add(PopupParts.Label($"H {WeatherService.Temp(r.Days[0].MaxC, f)}  L {WeatherService.Temp(r.Days[0].MinC, f)}", Theme.MenuMuted, 12.5));
        Grid.SetColumn(cond, 2);
        now.Children.Add(cond);
        p.Children.Add(now);

        // Details
        if (!Compact)
        {
        var details = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Margin = new Thickness(0, 10, 0, 0) };
        details.Children.Add(Detail(DropIcon, true, "Humidity", double.IsNaN(r.Now.Humidity) ? "–" : $"{Math.Round(r.Now.Humidity):0}%"));
        details.Children.Add(Detail(WindIcon, false, "Wind", WeatherService.Wind(r.Now.WindMs, f)));
        details.Children.Add(Detail(UmbrellaIcon, false, "Next hour", r.Now.RainNextHourMm is { } mm ? (mm < 0.05 ? "Dry" : f ? $"{mm / 25.4:0.00} in" : $"{mm:0.#} mm") : "–"));
        p.Children.Add(details);
        }

        // Next hours
        if (r.Hours.Count > 0)
        {
            p.Children.Add(Caption("NEXT HOURS"));
            var hours = new Grid();
            var shown = r.Hours.Take(Compact ? 6 : 8).ToList();
            for (int i = 0; i < shown.Count; i++)
            {
                hours.ColumnDefinitions.Add(new ColumnDefinition());
                var col = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
                var hour = PopupParts.Label(shown[i].Time.ToLocalTime().ToString(HourFormat(), CultureInfo.CurrentCulture), Theme.MenuMuted, 11);
                hour.HorizontalAlignment = HorizontalAlignment.Center;
                col.Children.Add(hour);
                var icon = WeatherIcon.Create(shown[i].Symbol, 22);
                icon.Margin = new Thickness(0, 4, 0, 4);
                col.Children.Add(icon);
                var t = PopupParts.Label(WeatherService.Temp(shown[i].TempC, f), Theme.MenuText, 12.5, FontWeights.SemiBold);
                t.HorizontalAlignment = HorizontalAlignment.Center;
                col.Children.Add(t);
                Grid.SetColumn(col, i);
                hours.Children.Add(col);
            }
            p.Children.Add(hours);
        }

        // Seven days, with temperature-range bars on a shared scale
        if (r.Days.Count > 0 && !Compact)
        {
            p.Children.Add(Caption($"{r.Days.Count}-DAY FORECAST"));
            double lo = r.Days.Min(d => d.MinC), hi = Math.Max(lo + 1, r.Days.Max(d => d.MaxC));
            var today = DateOnly.FromDateTime(DateTime.Now);
            foreach (var d in r.Days)
            {
                var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
                string name = d.Day == today ? "Today" : d.Day.ToString("ddd", CultureInfo.CurrentCulture);
                var dn = PopupParts.Label(name, Theme.MenuText, 13, FontWeights.SemiBold);
                dn.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(dn);
                var icon = WeatherIcon.Create(d.Symbol, 20);
                icon.ToolTip = WeatherService.Describe(d.Symbol);
                Grid.SetColumn(icon, 1);
                row.Children.Add(icon);
                var low = PopupParts.Label(WeatherService.Temp(d.MinC, f), Theme.MenuMuted, 12.5);
                low.HorizontalAlignment = HorizontalAlignment.Right;
                low.VerticalAlignment = VerticalAlignment.Center;
                low.Margin = new Thickness(0, 0, 8, 0);
                Grid.SetColumn(low, 2);
                row.Children.Add(low);
                Grid.SetColumn(RangeBar(row, (d.MinC - lo) / (hi - lo), (d.MaxC - lo) / (hi - lo)), 3);
                var high = PopupParts.Label(WeatherService.Temp(d.MaxC, f), Theme.MenuText, 12.5, FontWeights.SemiBold);
                high.VerticalAlignment = VerticalAlignment.Center;
                high.Margin = new Thickness(8, 0, 0, 0);
                Grid.SetColumn(high, 4);
                row.Children.Add(high);
                p.Children.Add(row);
            }
        }

        // Footer: unit switch and credit
        var foot = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        foot.ColumnDefinitions.Add(new ColumnDefinition());
        var units = new StackPanel { Orientation = Orientation.Horizontal };
        if (!Compact)
        {
            units.Children.Add(UnitChip("°C", !f, "c"));
            units.Children.Add(UnitChip("°F", f, "f"));
        }
        foot.Children.Add(units);
        var credit = Credit();
        credit.HorizontalAlignment = HorizontalAlignment.Right;
        credit.VerticalAlignment = VerticalAlignment.Center;
        credit.Margin = new Thickness(0);
        Grid.SetColumn(credit, 1);
        foot.Children.Add(credit);
        p.Children.Add(foot);
    }

    private static string HourFormat() =>
        CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Contains('H') ? "HH" : "h tt";

    private UIElement RangeBar(Grid row, double from, double to)
    {
        from = Math.Clamp(from, 0, 1); to = Math.Clamp(to, from, 1);
        var track = new Grid { Height = 5, VerticalAlignment = VerticalAlignment.Center };
        track.Children.Add(new Border { CornerRadius = new CornerRadius(2.5), Background = Theme.SwitchOff });
        var fill = new Border
        {
            CornerRadius = new CornerRadius(2.5),
            Background = new LinearGradientBrush(Color.FromRgb(0x5B, 0xC0, 0xF8), Color.FromRgb(0xFF, 0xA9, 0x3A), 0),
        };
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(from, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.04, to - from), GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - to, GridUnitType.Star) });
        Grid.SetColumn(fill, 1);
        g.Children.Add(fill);
        track.Children.Add(g);
        row.Children.Add(track);
        return track;
    }

    private UIElement UnitChip(string text, bool selected, string unit)
    {
        var b = PopupParts.Button(PopupParts.Label(text, selected ? Theme.MenuText : Theme.MenuMuted, 12, selected ? FontWeights.SemiBold : FontWeights.Normal), Theme, () =>
        {
            _host.Settings.TemperatureUnit = unit;
            _host.SaveSettings();
            Redraw();
            FillPanel();
        }, 7, new Thickness(9, 3, 9, 3));
        if (selected) { b.Background = Theme.MenuHover; b.MouseLeave += (_, _) => b.Background = Theme.MenuHover; }
        b.Margin = new Thickness(0, 0, 4, 0);
        return b;
    }

    private FrameworkElement Credit()
    {
        var t = PopupParts.Label("Data: MET Norway · Places: © OpenStreetMap", Theme.MenuMuted, 10.5);
        t.Margin = new Thickness(0, 12, 0, 0);
        return t;
    }

    private UIElement Caption(string text)
    {
        var c = PopupParts.Label(text, Theme.MenuMuted, 10.5, FontWeights.SemiBold);
        c.Margin = new Thickness(0, 14, 0, 6);
        return c;
    }

    // Small drawn symbols: the icon fonts have no reliable drop, wind or umbrella glyphs.
    private static readonly Geometry DropIcon = Geometry.Parse("M5,0 C5,0 0,6 0,9 A5,5 0 0 0 10,9 C10,6 5,0 5,0 Z");
    private static readonly Geometry WindIcon = Geometry.Parse("M0,3 H8 A2,2 0 1 0 6,1 M0,6.5 H11 A2.5,2.5 0 1 1 9,9.5 M0,10 H5");
    private static readonly Geometry UmbrellaIcon = Geometry.Parse("M0,6 A6,6 0 0 1 12,6 Z M6,6 V11 A1.5,1.5 0 0 1 3,11");

    private UIElement Detail(Geometry icon, bool filled, string label, string value)
    {
        var b = new Border { CornerRadius = new CornerRadius(9), Background = Theme.MenuHover, Padding = new Thickness(9, 6, 9, 7), Margin = new Thickness(2) };
        var s = new StackPanel();
        var top = new StackPanel { Orientation = Orientation.Horizontal };
        var g = new Path
        {
            Data = icon, Width = 11, Height = 11, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center,
            Fill = filled ? Theme.MenuMuted : null, Stroke = filled ? null : Theme.MenuMuted, StrokeThickness = 1.3,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Margin = new Thickness(0, 0, 5, 0),
        };
        top.Children.Add(g);
        top.Children.Add(PopupParts.Label(label, Theme.MenuMuted, 11));
        s.Children.Add(top);
        s.Children.Add(PopupParts.Label(value, Theme.MenuText, 13.5, FontWeights.SemiBold));
        b.Child = s;
        return b;
    }

    private Border TextButton(string text, Action click)
    {
        var b = PopupParts.Button(PopupParts.Label(text, Theme.Accent, 13, FontWeights.SemiBold), Theme, click, 8, new Thickness(8, 5, 8, 5));
        b.HorizontalAlignment = HorizontalAlignment.Left;
        return b;
    }

    // ---------------------------------------------------------------- city search

    private void FillSearch()
    {
        if (_panel is null) return;
        _searching = true;
        var p = _panel;
        p.Children.Clear();
        p.Children.Add(PopupParts.Label("Weather location", Theme.MenuText, 16, FontWeights.SemiBold));
        var hint = PopupParts.Label("Type a city and press Enter.", Theme.MenuMuted, 12);
        hint.Margin = new Thickness(0, 2, 0, 10);
        p.Children.Add(hint);

        var box = new TextBox
        {
            FontSize = 14, FontFamily = PopupParts.Text, Foreground = Theme.MenuText, CaretBrush = Theme.MenuText,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), VerticalContentAlignment = VerticalAlignment.Center,
        };
        var field = new Border
        {
            CornerRadius = new CornerRadius(10), Background = Theme.MenuHover, BorderBrush = Theme.MenuSeparator,
            BorderThickness = new Thickness(1), Padding = new Thickness(10, 7, 10, 7),
        };
        var row = new DockPanel();
        var glass = PopupParts.Glyph("", Theme.MenuMuted, 14);
        glass.Margin = new Thickness(0, 0, 8, 0);
        DockPanel.SetDock(glass, Dock.Left);
        row.Children.Add(glass);
        row.Children.Add(box);
        field.Child = row;
        p.Children.Add(field);

        var results = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        p.Children.Add(results);

        box.KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape && Place is not null) { e.Handled = true; FillPanel(); return; }
            if (e.Key != System.Windows.Input.Key.Enter || box.Text.Trim().Length < 2) return;
            e.Handled = true;
            string query = box.Text;
            results.Children.Clear();
            results.Children.Add(PopupParts.Label("Searching…", Theme.MenuMuted, 12.5));
            Task.Run(() => WeatherService.SearchAsync(query)).ContinueWith(t => OnUi(() =>
            {
                results.Children.Clear();
                if (!t.IsCompletedSuccessfully)
                {
                    Log.Error("Place search failed", t.Exception?.GetBaseException());
                    results.Children.Add(PopupParts.Label("Search failed. Check the connection and try again.", Theme.MenuMuted, 12.5));
                    return;
                }
                if (t.Result.Count == 0) results.Children.Add(PopupParts.Label("No places found.", Theme.MenuMuted, 12.5));
                foreach (var place in t.Result)
                {
                    var s = new StackPanel();
                    s.Children.Add(PopupParts.Label(place.Name, Theme.MenuText, 13.5, FontWeights.SemiBold));
                    if (place.Detail.Length > 0) s.Children.Add(PopupParts.Label(place.Detail, Theme.MenuMuted, 11.5));
                    var item = PopupParts.Button(s, Theme, () => Choose(place.Name, place.Latitude, place.Longitude), 9, new Thickness(10, 6, 10, 6));
                    results.Children.Add(item);
                }
            }));
        };

        var locate = TextButton("Use my location", () =>
        {
            results.Children.Clear();
            results.Children.Add(PopupParts.Label("Asking Windows for your location…", Theme.MenuMuted, 12.5));
            Task.Run(async () =>
            {
                var pos = await WeatherService.LocateAsync().ConfigureAwait(false);
                string? name = pos is { } q ? await WeatherService.NameForAsync(q.Lat, q.Lon).ConfigureAwait(false) : null;
                return (pos, name);
            }).ContinueWith(t => OnUi(() =>
            {
                if (t.IsCompletedSuccessfully && t.Result.pos is { } q) { Choose(t.Result.name ?? "My location", q.Lat, q.Lon); return; }
                results.Children.Clear();
                results.Children.Add(PopupParts.Label("Location is off or not allowed. Turn it on in Settings › Privacy › Location, or search for a city.", Theme.MenuMuted, 12.5));
                ((TextBlock)results.Children[0]).TextWrapping = TextWrapping.Wrap;
            }));
        });
        locate.Margin = new Thickness(-8, 8, 0, 0);
        p.Children.Add(locate);
        p.Children.Add(Credit());

        box.Dispatcher.BeginInvoke(() => { box.Focus(); Keyboard.Focus(box); }, DispatcherPriority.Input);
    }

    private void Choose(string name, double lat, double lon)
    {
        _host.Settings.WeatherPlace = new WeatherPlace { Name = name, Latitude = WeatherService.Round(lat), Longitude = WeatherService.Round(lon) };
        _host.SaveSettings();
        _report = null;
        _error = null;
        FillPanel();
        Redraw();
        Refresh(force: true);
    }

    public override IEnumerable<MenuEntry> MenuEntries()
    {
        yield return MenuEntry.Action("Refresh", () => Refresh(force: true));
        yield return MenuEntry.Switch("Fahrenheit", Fahrenheit, v =>
        {
            _host.Settings.TemperatureUnit = v ? "f" : "c";
            _host.SaveSettings();
            Redraw();
        });
    }
}

/// <summary>Weather symbols drawn as vectors, so they stay sharp at any size and need no image files.</summary>
internal static class WeatherIcon
{
    private static readonly Brush SunFill = Frozen(new RadialGradientBrush(Color.FromRgb(0xFF, 0xE0, 0x6A), Color.FromRgb(0xFF, 0xB3, 0x1F)));
    private static readonly Brush SunRay = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0xC2, 0x33)));
    private static readonly Brush MoonFill = Frozen(new SolidColorBrush(Color.FromRgb(0xF4, 0xEB, 0xC4)));
    private static readonly Brush CloudLight = Frozen(new LinearGradientBrush(Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0xDC, 0xE3, 0xEC), 90));
    private static readonly Brush CloudDark = Frozen(new LinearGradientBrush(Color.FromRgb(0xB4, 0xBE, 0xCB), Color.FromRgb(0x84, 0x90, 0xA0), 90));
    private static readonly Brush Drop = Frozen(new SolidColorBrush(Color.FromRgb(0x4F, 0xB0, 0xFF)));
    private static readonly Brush Flake = Frozen(new SolidColorBrush(Colors.White));
    private static readonly Brush Bolt = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0xD2, 0x3F)));
    private static readonly Brush FogLine = Frozen(new SolidColorBrush(Color.FromRgb(0xD6, 0xDC, 0xE4)));

    private static Brush Frozen(Brush b) { b.Freeze(); return b; }

    /// <summary>An icon for a MET symbol code, drawn on a 32×32 canvas scaled to <paramref name="size"/>.</summary>
    public static FrameworkElement Create(string symbol, double size)
    {
        string s = WeatherService.Base(symbol);
        bool night = WeatherService.IsNight(symbol);
        var c = new Canvas { Width = 32, Height = 32 };

        bool precip = s.Contains("rain") || s.Contains("snow") || s.Contains("sleet") || s.Contains("thunder");
        bool heavyCloud = s is "cloudy" || precip;
        bool showers = s.Contains("showers");

        if (s is "clearsky") Body(c, night, 16, 16, 1.0);
        else if (s is "fair") Body(c, night, 16, 15, 0.95);
        else if (s is "fog")
        {
            Cloud(c, 3, 4, 0.85, CloudLight);
            for (int i = 0; i < 3; i++)
                c.Children.Add(new Line { X1 = 5 + i * 2, X2 = 27 - i * 2, Y1 = 22 + i * 3.5, Y2 = 22 + i * 3.5, Stroke = FogLine, StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
        }
        else
        {
            if (s is "partlycloudy" || showers) Body(c, night, 11, 11, 0.7);
            Cloud(c, s is "partlycloudy" ? 6 : 3, precip ? 4 : 8, precip ? 0.92 : 0.95, heavyCloud && precip ? CloudDark : CloudLight);
            if (s.Contains("thunder"))
                c.Children.Add(new Polygon { Points = PointCollection.Parse("17,19 12,26 16,26 14,32 21,23 17,23 19,19"), Fill = Bolt });
            if (s.Contains("sleet")) { Drops(c, 2, 9); Flakes(c, 2, 18); }
            else if (s.Contains("snow")) Flakes(c, s.StartsWith("heavy") ? 4 : 3, 8);
            else if (s.Contains("rain")) Drops(c, s.StartsWith("light") ? 2 : s.StartsWith("heavy") ? 4 : 3, s.StartsWith("light") ? 11 : 8);
        }

        return new Viewbox { Width = size, Height = size, Child = c, IsHitTestVisible = false };
    }

    private static void Body(Canvas c, bool night, double cx, double cy, double scale)
    {
        if (night)
        {
            double r = 9 * scale;
            var moon = new CombinedGeometry(GeometryCombineMode.Exclude,
                new EllipseGeometry(new Point(cx, cy), r, r),
                new EllipseGeometry(new Point(cx + r * 0.55, cy - r * 0.45), r * 0.85, r * 0.85));
            c.Children.Add(new Path { Data = moon, Fill = MoonFill });
            return;
        }
        double core = 6.5 * scale;
        for (int i = 0; i < 8; i++)
        {
            double a = i * Math.PI / 4;
            c.Children.Add(new Line
            {
                X1 = cx + Math.Cos(a) * (core + 2.5 * scale), Y1 = cy + Math.Sin(a) * (core + 2.5 * scale),
                X2 = cx + Math.Cos(a) * (core + 5.5 * scale), Y2 = cy + Math.Sin(a) * (core + 5.5 * scale),
                Stroke = SunRay, StrokeThickness = 2 * scale, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            });
        }
        var sun = new Ellipse { Width = core * 2, Height = core * 2, Fill = SunFill };
        Canvas.SetLeft(sun, cx - core);
        Canvas.SetTop(sun, cy - core);
        c.Children.Add(sun);
    }

    /// <summary>A puffy cloud: three circles over a rounded base, merged into one shape.</summary>
    private static void Cloud(Canvas c, double x, double y, double scale, Brush fill)
    {
        Geometry g = new RectangleGeometry(new Rect(x + 1 * scale, y + 10 * scale, 24 * scale, 9 * scale), 4.5 * scale, 4.5 * scale);
        g = new CombinedGeometry(GeometryCombineMode.Union, g, new EllipseGeometry(new Point(x + 8 * scale, y + 12 * scale), 6 * scale, 6 * scale));
        g = new CombinedGeometry(GeometryCombineMode.Union, g, new EllipseGeometry(new Point(x + 15 * scale, y + 8.5 * scale), 7.5 * scale, 7.5 * scale));
        g = new CombinedGeometry(GeometryCombineMode.Union, g, new EllipseGeometry(new Point(x + 21 * scale, y + 13 * scale), 5 * scale, 5 * scale));
        c.Children.Add(new Path
        {
            Data = g, Fill = fill,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 3, ShadowDepth = 0.8, Direction = 270, Opacity = 0.25 },
        });
    }

    private static void Drops(Canvas c, int count, double startX)
    {
        for (int i = 0; i < count; i++)
        {
            double x = startX + i * 5;
            c.Children.Add(new Line { X1 = x + 1.5, Y1 = 24, X2 = x - 0.5, Y2 = 29, Stroke = Drop, StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
        }
    }

    private static void Flakes(Canvas c, int count, double startX)
    {
        for (int i = 0; i < count; i++)
        {
            var e = new Ellipse { Width = 3.4, Height = 3.4, Fill = Flake, Stroke = FogLine, StrokeThickness = 0.4 };
            Canvas.SetLeft(e, startX + i * 5);
            Canvas.SetTop(e, 24 + (i % 2) * 3);
            c.Children.Add(e);
        }
    }
}
