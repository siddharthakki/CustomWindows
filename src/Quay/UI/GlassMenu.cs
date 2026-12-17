using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Ellipse = System.Windows.Shapes.Ellipse;
using Rectangle = System.Windows.Shapes.Rectangle;

namespace Quay.UI;

/// <summary>One row of a <see cref="GlassMenu"/>.</summary>
internal sealed record MenuEntry(MenuEntryKind Kind, string Text = "", bool IsOn = false, Action? Invoke = null, Action<bool>? Toggle = null)
{
    public static MenuEntry Header(string text) => new(MenuEntryKind.Header, text);
    public static MenuEntry Action(string text, Action invoke) => new(MenuEntryKind.Action, text, Invoke: invoke);
    public static MenuEntry Switch(string text, bool isOn, Action<bool> toggle) => new(MenuEntryKind.Switch, text, isOn, Toggle: toggle);
    public static readonly MenuEntry Separator = new(MenuEntryKind.Separator);
}

internal enum MenuEntryKind { Header, Action, Switch, Separator }

/// <summary>The dock's context menu: rows of actions and settings switches inside a <see cref="GlassPopup"/>.</summary>
internal sealed class GlassMenu
{
    private const double RowHeight = 30;

    private readonly List<(Border Row, MenuEntry Entry, Action<bool>? SetSwitch)> _rows = new();
    private readonly Theme _theme;
    private GlassPopup? _popup;
    private int _hot = -1;
    private bool _done;

    private GlassMenu(Theme theme) => _theme = theme;

    public static void Open(IReadOnlyList<MenuEntry> entries, Theme theme, Point anchorPx, Action closed)
    {
        var menu = new GlassMenu(theme);
        var stack = new StackPanel { Margin = new Thickness(5), MinWidth = 220 };
        foreach (var e in entries) stack.Children.Add(menu.BuildRow(e));
        stack.MouseLeave += (_, _) => menu.SetHot(-1);
        menu._popup = GlassPopup.Open(stack, theme, anchorPx, closed);
        menu._popup.PreviewKeyDown += menu.OnKey;
    }

    private UIElement BuildRow(MenuEntry entry)
    {
        if (entry.Kind == MenuEntryKind.Separator)
            return new Rectangle { Height = 1, Fill = _theme.MenuSeparator, Margin = new Thickness(10, 5, 10, 5), SnapsToDevicePixels = true };

        bool header = entry.Kind == MenuEntryKind.Header;
        var text = PopupParts.Label(entry.Text, header ? _theme.MenuMuted : _theme.MenuText, header ? 12 : 13, header ? FontWeights.SemiBold : null);
        text.VerticalAlignment = VerticalAlignment.Center;
        text.MaxWidth = 300;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(text);

        var row = new Border
        {
            Child = grid,
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(11, 0, 9, 0),
            Height = header ? 26 : RowHeight,
            Background = Brushes.Transparent,
        };
        if (header) return row;

        Action<bool>? setSwitch = null;
        if (entry.Kind == MenuEntryKind.Switch)
        {
            var (sw, set) = BuildSwitch(entry.IsOn);
            Grid.SetColumn(sw, 1);
            grid.Children.Add(sw);
            setSwitch = set;
            text.Margin = new Thickness(0, 0, 18, 0);
        }

        int index = _rows.Count;
        _rows.Add((row, entry, setSwitch));
        row.MouseEnter += (_, _) => SetHot(index);
        row.MouseLeftButtonUp += (_, e) => { e.Handled = true; Choose(index); };
        return row;
    }

    private (FrameworkElement, Action<bool>) BuildSwitch(bool on)
    {
        var track = new Border { Width = 30, Height = 18, CornerRadius = new CornerRadius(9), VerticalAlignment = VerticalAlignment.Center };
        var knob = new Ellipse
        {
            Width = 14, Height = 14, Fill = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left,
            Effect = new DropShadowEffect { BlurRadius = 3, ShadowDepth = 0.6, Direction = 270, Opacity = 0.3 },
            RenderTransform = new TranslateTransform(),
        };
        track.Child = knob;

        void Set(bool value, bool animate)
        {
            track.Background = value ? _theme.Accent : _theme.SwitchOff;
            double to = value ? 14 : 2;
            var t = (TranslateTransform)knob.RenderTransform;
            if (animate)
                t.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(120)) { EasingFunction = new CubicEase() });
            else t.X = to;
        }
        Set(on, animate: false);
        return (track, v => Set(v, animate: true));
    }

    private void SetHot(int index)
    {
        if (index == _hot) return;
        if (_hot >= 0) _rows[_hot].Row.Background = Brushes.Transparent;
        _hot = index;
        if (_hot >= 0) _rows[_hot].Row.Background = _theme.MenuHover;
    }

    private void Choose(int index)
    {
        if (_done || index < 0 || index >= _rows.Count) return;
        _done = true;
        var (_, entry, setSwitch) = _rows[index];
        if (entry.Kind == MenuEntryKind.Switch)
        {
            bool value = !entry.IsOn;
            setSwitch?.Invoke(value);
            // Let the switch visibly flip before the menu goes away.
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(170) };
            timer.Tick += (_, _) => { timer.Stop(); _popup?.CloseNow(); Run(() => entry.Toggle?.Invoke(value)); };
            timer.Start();
            return;
        }
        _popup?.CloseNow();
        Run(entry.Invoke);
    }

    private static void Run(Action? action)
    {
        if (action is null) return;
        try { action(); }
        catch (Exception ex) { Quay.Core.Log.Error("Menu action failed", ex); }
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down: SetHot(_rows.Count == 0 ? -1 : (_hot + 1) % _rows.Count); break;
            case Key.Up: SetHot(_rows.Count == 0 ? -1 : (_hot <= 0 ? _rows.Count : _hot) - 1); break;
            case Key.Enter: case Key.Space: Choose(_hot); break;
            default: return;
        }
        e.Handled = true;
    }
}
