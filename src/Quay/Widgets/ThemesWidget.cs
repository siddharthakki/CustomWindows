using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Quay.Core;
using Quay.UI;

namespace Quay.Widgets;

/// <summary>What widgets may ask of the dock beyond pins: its settings, saving them, and re-applying the look.</summary>
internal interface IDockHost : IDockPins
{
    DockSettings Settings { get; }
    void SaveSettings();
    /// <summary>Colours changed; <paramref name="layout"/> when sizes changed too (icon size, magnification).</summary>
    void AppearanceChanged(bool layout);
}

/// <summary>A palette tile that opens the appearance panel: glass presets, glass opacity, icon size, magnification.</summary>
internal sealed class ThemesWidget : DockWidget
{
    private readonly IDockHost _host;

    public ThemesWidget(IDockHost host) => _host = host;

    public override string Key => "themes";
    public override bool CanSitOnDesktop => false;
    public override string DisplayName => "Themes";
    public override string Title => "Themes · " + Theme.PresetFor(_host.Settings.Theme).Name;

    public override void Start() => Redraw();

    protected override void Redraw()
    {
        var fill = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0), EndPoint = new Point(1, 1),
            GradientStops =
            {
                new GradientStop(Color.FromRgb(0xFF, 0x8A, 0x65), 0),
                new GradientStop(Color.FromRgb(0xF0, 0x62, 0x92), 0.35),
                new GradientStop(Color.FromRgb(0x7C, 0x6C, 0xF2), 0.7),
                new GradientStop(Color.FromRgb(0x2C, 0xB5, 0xE8), 1),
            },
        };
        fill.Freeze();
        var tile = Tile(PopupParts.Glyph("", Brushes.White, 26));
        tile.Background = fill;
        tile.BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 255, 255, 255));
        Canvas.Children.Clear();
        Canvas.Children.Add(tile);
        RaiseChanged();
    }

    public override bool Click(Point anchorPx, Action closed)
    {
        GlassPopup.Open(new AppearancePanel(_host, Theme), Theme, anchorPx, closed, centered: true);
        return true;
    }

    public override IEnumerable<MenuEntry> MenuEntries()
    {
        foreach (var p in Theme.Presets.Take(4))
            yield return MenuEntry.Action((p.Key == _host.Settings.Theme ? "✓  " : "     ") + p.Name, () =>
            {
                _host.Settings.Theme = p.Key;
                _host.SaveSettings();
                _host.AppearanceChanged(layout: false);
            });
    }
}

/// <summary>Glass presets as small previews, plus sliders for glass opacity, icon size and magnification. Changes apply live.</summary>
internal sealed class AppearancePanel : StackPanel
{
    private const double MinIcon = 32, MaxIcon = 80, MinMag = 1.0, MaxMag = 2.5;

    private readonly IDockHost _host;
    private readonly Theme _theme;
    private readonly WrapPanel _swatches = new() { Width = 5 * 104 };

    public AppearancePanel(IDockHost host, Theme theme)
    {
        _host = host; _theme = theme;
        Margin = new Thickness(18, 16, 18, 16);
        Width = 5 * 104;

        Children.Add(PopupParts.Label("Appearance", theme.MenuText, 16, FontWeights.SemiBold));
        var sub = PopupParts.Label("Pick a glass style. Changes apply right away.", theme.MenuMuted, 12);
        sub.Margin = new Thickness(0, 2, 0, 12);
        Children.Add(sub);
        Children.Add(_swatches);
        BuildSwatches();

        var s = host.Settings;
        Children.Add(SliderRow("Glass opacity", "Clear", "Frosted", s.GlassOpacity, v =>
        {
            s.GlassOpacity = v;
            host.AppearanceChanged(layout: false);
            BuildSwatches();
        }, _ => host.SaveSettings()));
        Children.Add(SliderRow("Icon size", "Small", "Large", (s.IconSize - MinIcon) / (MaxIcon - MinIcon), _ => { }, v =>
        {
            s.IconSize = Math.Round(MinIcon + v * (MaxIcon - MinIcon));
            host.SaveSettings();
            host.AppearanceChanged(layout: true);
        }));
        Children.Add(SliderRow("Magnification", "Off", "Large", (s.Magnification - MinMag) / (MaxMag - MinMag), _ => { }, v =>
        {
            s.Magnification = Math.Round(MinMag + v * (MaxMag - MinMag), 2);
            host.SaveSettings();
            host.AppearanceChanged(layout: true);
        }));
    }

    private void BuildSwatches()
    {
        _swatches.Children.Clear();
        bool light = Theme.SystemIsLight();
        foreach (var preset in Theme.Presets)
        {
            var t = Theme.Build(preset, _host.Settings.GlassOpacity, light);
            bool selected = preset.Key == _host.Settings.Theme;

            // A tiny scene: colourful "wallpaper" with a mini dock in this preset's glass.
            var scene = new Grid { Height = 62 };
            scene.Children.Add(new Border { CornerRadius = new CornerRadius(10), Background = SampleWallpaper });
            var bar = new Border
            {
                Height = 24, Margin = new Thickness(8, 0, 8, 6), VerticalAlignment = VerticalAlignment.Bottom,
                CornerRadius = new CornerRadius(7), Background = t.BarFill, BorderBrush = t.BarStroke, BorderThickness = new Thickness(0.75),
            };
            var dots = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            foreach (var c in new[] { 0xFF5F57u, 0x3B82F6u, 0x22C55Eu, 0xF59E0Bu })
                dots.Children.Add(new Border
                {
                    Width = 11, Height = 11, Margin = new Thickness(2, 0, 2, 0), CornerRadius = new CornerRadius(3),
                    Background = new SolidColorBrush(Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c)),
                });
            bar.Child = dots;
            scene.Children.Add(bar);

            var frame = new Border
            {
                Child = scene, CornerRadius = new CornerRadius(12), Padding = new Thickness(2),
                BorderThickness = new Thickness(2), BorderBrush = selected ? _theme.Accent : Brushes.Transparent,
            };
            var name = PopupParts.Label(preset.Name, selected ? _theme.MenuText : _theme.MenuMuted, 11.5, selected ? FontWeights.SemiBold : FontWeights.Normal);
            name.HorizontalAlignment = HorizontalAlignment.Center;
            name.Margin = new Thickness(0, 3, 0, 0);
            var stack = new StackPanel();
            stack.Children.Add(frame);
            stack.Children.Add(name);

            var cell = PopupParts.Button(stack, _theme, () =>
            {
                _host.Settings.Theme = preset.Key;
                _host.SaveSettings();
                _host.AppearanceChanged(layout: false);
                BuildSwatches();
            }, 12, new Thickness(3));
            cell.Width = 100;
            cell.Margin = new Thickness(2, 0, 2, 8);
            cell.ToolTip = preset.Name;
            _swatches.Children.Add(cell);
        }
    }

    private static readonly Brush SampleWallpaper = MakeWallpaper();

    private static Brush MakeWallpaper()
    {
        var b = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0), EndPoint = new Point(1, 1),
            GradientStops =
            {
                // Neutral, so each style's own colour is what you see.
                new GradientStop(Color.FromRgb(0xD5, 0xDB, 0xE3), 0),
                new GradientStop(Color.FromRgb(0xA4, 0xAE, 0xBC), 0.55),
                new GradientStop(Color.FromRgb(0x6B, 0x76, 0x86), 1),
            },
        };
        b.Freeze();
        return b;
    }

    private UIElement SliderRow(string title, string low, string high, double value, Action<double> changed, Action<double> committed)
    {
        var stack = new StackPanel { Margin = new Thickness(4, 10, 4, 0) };
        stack.Children.Add(PopupParts.Label(title, _theme.MenuText, 13, FontWeights.SemiBold));
        var row = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
        var l = PopupParts.Label(low, _theme.MenuMuted, 11.5);
        l.VerticalAlignment = VerticalAlignment.Center;
        var h = PopupParts.Label(high, _theme.MenuMuted, 11.5);
        h.VerticalAlignment = VerticalAlignment.Center;
        h.HorizontalAlignment = HorizontalAlignment.Right;
        var slider = new GlassSlider(Math.Clamp(value, 0, 1), changed, _theme.SwitchOff, _theme.Accent, committed);
        row.Children.Add(l);
        Grid.SetColumn(slider, 1);
        row.Children.Add(slider);
        Grid.SetColumn(h, 2);
        row.Children.Add(h);
        stack.Children.Add(row);
        return stack;
    }
}
