using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using Quay.Core;
using Quay.Interop;
using Quay.Services;
using Quay.Widgets;

namespace Quay.UI;

/// <summary>
/// The notch: a black island hanging from the top edge of the primary screen. Collapsed, it shows what is live
/// (a running timer, the current track). Clicked, it opens into a hub of cards: media, focus timer, clipboard history,
/// volume and today's date. It closes when the pointer leaves it. Transparent pixels around it pass clicks through.
/// </summary>
internal sealed class NotchWindow : Window
{
    private const double WindowW = 600, WindowH = 360, IdleW = 170, CollapsedH = 30, HubW = 540;

    private static readonly Brush Ink = Frozen(Color.FromRgb(0xF4, 0xF4, 0xF6));
    private static readonly Brush InkMuted = Frozen(Color.FromArgb(0x99, 0xF4, 0xF4, 0xF6));
    private static readonly Brush CardFill = Frozen(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF));
    private static readonly Brush CardHover = Frozen(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
    private static readonly Brush Orange = Frozen(Color.FromRgb(0xFF, 0x9F, 0x0A));

    private readonly Border _island = new();
    private readonly Grid _compact = new();
    private readonly Grid _hubHost = new();
    private readonly DispatcherTimer _leaveTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly ClipboardHistory _clipboard = new();
    private readonly FocusTimer _timer = new();
    private Theme _theme = Theme.Current();
    private bool _expanded;
    private double _fromW, _fromH, _toW, _toH;
    private Size _hubSize;
    private string _alert = "";
    private DateTime _alertUntil;

    private static readonly DependencyProperty MorphProperty =
        DependencyProperty.Register(nameof(Morph), typeof(double), typeof(NotchWindow), new PropertyMetadata(1.0, (d, _) => ((NotchWindow)d).ApplyMorph()));

    private double Morph { get => (double)GetValue(MorphProperty); set => SetValue(MorphProperty, value); }

    public NotchWindow()
    {
        Title = "Quay Notch";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        Width = WindowW; Height = WindowH;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        _island.Background = Frozen(Color.FromRgb(0x08, 0x08, 0x0A));
        _island.BorderBrush = Frozen(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
        _island.BorderThickness = new Thickness(1, 0, 1, 1);
        _island.HorizontalAlignment = HorizontalAlignment.Center;
        _island.VerticalAlignment = VerticalAlignment.Top;
        _island.ClipToBounds = true;
        _island.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Direction = 270, Opacity = 0.35 };
        _island.Cursor = Cursors.Hand;

        var layers = new Grid();
        _compact.Height = CollapsedH;
        _compact.VerticalAlignment = VerticalAlignment.Top;
        _hubHost.Opacity = 0;
        _hubHost.Visibility = Visibility.Collapsed;
        _hubHost.VerticalAlignment = VerticalAlignment.Top;
        _hubHost.HorizontalAlignment = HorizontalAlignment.Center;
        layers.Children.Add(_compact);
        layers.Children.Add(_hubHost);
        _island.Child = layers;
        Content = _island;

        _island.MouseLeftButtonUp += (_, e) => { if (!_expanded) { Expand(); e.Handled = true; } };
        _island.MouseEnter += (_, _) => _leaveTimer.Stop();
        _island.MouseLeave += (_, _) => { if (_expanded) _leaveTimer.Start(); };
        _leaveTimer.Tick += (_, _) => { _leaveTimer.Stop(); Collapse(); };
        _tick.Tick += (_, _) => OnTick();

        MediaService.Instance.Changed += OnLiveChanged;
        _clipboard.Changed += () => { if (_expanded) BuildHub(); };
        _timer.Finished += OnTimerFinished;
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;

        _toW = _fromW = IdleW; _toH = _fromH = CollapsedH;
        ApplyMorph();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        Win32.AddExStyle(hwnd, Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE);
        _clipboard.Attach(hwnd);
        Place();
    }

    public void ShowNotch()
    {
        Show();
        MediaService.Instance.Start(Dispatcher);
        RefreshCompact(animate: false);
        _tick.Start();
    }

    protected override void OnClosed(EventArgs e)
    {
        _tick.Stop();
        _leaveTimer.Stop();
        MediaService.Instance.Changed -= OnLiveChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        _clipboard.Detach();
        base.OnClosed(e);
    }

    private void OnDisplayChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(Place);

    private void Place()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var mon = Win32.GetPrimaryMonitorRect(workArea: false);
        Left = Math.Round(mon.Left / dpi.DpiScaleX + (mon.Width / dpi.DpiScaleX - WindowW) / 2);
        Top = mon.Top / dpi.DpiScaleY;
    }

    public void ApplyTheme() => _theme = Theme.Current();

#if DEBUG
    /// <summary>Debug builds only (--preview-notch): open the hub for a screenshot.</summary>
    public void PreviewExpand() => Expand();
#endif

    // ---------------------------------------------------------------- shape

    private void ApplyMorph()
    {
        double t = Morph;
        double w = _fromW + (_toW - _fromW) * t, h = _fromH + (_toH - _fromH) * t;
        // The spring overshoots, so keep every derived value in range.
        w = Math.Max(10, double.IsFinite(w) ? w : IdleW);
        h = Math.Max(10, double.IsFinite(h) ? h : CollapsedH);
        _island.Width = w;
        _island.Height = h;
        double r = Math.Clamp(h / 2, 0, 28);
        _island.CornerRadius = new CornerRadius(0, 0, r, r);
    }

    private void MorphTo(double w, double h, bool animate = true)
    {
        _fromW = _island.Width > 0 ? _island.Width : w;
        _fromH = _island.Height > 0 ? _island.Height : h;
        _toW = w; _toH = h;
        if (!animate) { BeginAnimation(MorphProperty, null); Morph = 1; return; }
        var anim = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(380)) { EasingFunction = new BackEase { Amplitude = 0.28, EasingMode = EasingMode.EaseOut } };
        BeginAnimation(MorphProperty, anim);
    }

    private void Expand()
    {
        _expanded = true;
        BuildHub();
        _hubHost.Visibility = Visibility.Visible; // a collapsed element measures as zero
        _hubHost.Measure(new Size(HubW, double.PositiveInfinity));
        _hubSize = _hubHost.DesiredSize;
        _compact.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(120)));
        _hubHost.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(260)) { BeginTime = TimeSpan.FromMilliseconds(120) });
        MorphTo(HubW, Math.Min(WindowH - 24, _hubSize.Height));
    }

    private void Collapse()
    {
        if (!_expanded) return;
        _expanded = false;
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(120));
        fade.Completed += (_, _) => { if (!_expanded) _hubHost.Visibility = Visibility.Collapsed; };
        _hubHost.BeginAnimation(OpacityProperty, fade);
        _compact.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(220)) { BeginTime = TimeSpan.FromMilliseconds(140) });
        RefreshCompact(animate: true);
    }

    // ---------------------------------------------------------------- collapsed: what's live

    private void OnLiveChanged()
    {
        if (_expanded) BuildHub();
        else RefreshCompact(animate: true);
    }

    private void OnTick()
    {
        HideOverFullscreen();
        if (!_expanded && (_timer.IsRunning || _alert.Length > 0)) RefreshCompact(animate: false);
        if (_alert.Length > 0 && DateTime.Now > _alertUntil) { _alert = ""; RefreshCompact(animate: true); }
        if (_expanded && _timer.IsRunning) _timerText?.SetValue(TextBlock.TextProperty, Format(_timer.Remaining));
    }

    /// <summary>Out of the way of games and full-screen video.</summary>
    private void HideOverFullscreen()
    {
        IntPtr fg = Win32.GetForegroundWindow();
        bool full = false;
        if (fg != IntPtr.Zero && Win32.GetWindowRect(fg, out var r))
        {
            var mon = Win32.GetPrimaryMonitorRect(workArea: false);
            string cls = Win32.GetClass(fg);
            full = r.Left <= mon.Left && r.Top <= mon.Top && r.Right >= mon.Right && r.Bottom >= mon.Bottom
                   && cls is not ("Progman" or "WorkerW");
        }
        var want = full ? Visibility.Hidden : Visibility.Visible;
        if (Visibility != want) Visibility = want;
    }

    private void RefreshCompact(bool animate)
    {
        _compact.Children.Clear();
        _compact.ColumnDefinitions.Clear();
        var media = MediaService.Instance;
        double width = IdleW;

        if (_alert.Length > 0)
        {
            _compact.Children.Add(Row(PopupParts.Glyph("", Orange, 13), Text(_alert, Ink, 12.5, FontWeights.SemiBold), null));
            width = 230;
        }
        else if (_timer.IsRunning)
        {
            _compact.Children.Add(Row(PopupParts.Glyph("", Orange, 13), null, Text(Format(_timer.Remaining), Orange, 13, FontWeights.SemiBold)));
            width = 220;
        }
        else if (media.HasMedia)
        {
            UIElement art = media.Art is { } a
                ? new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(5), Background = new ImageBrush(a) { Stretch = Stretch.UniformToFill } }
                : PopupParts.Glyph("", _theme.Accent, 13);
            var right = PopupParts.Glyph(media.IsPlaying ? "" : "", InkMuted, 11);
            var title = Text(media.Title, Ink, 12, FontWeights.SemiBold);
            title.MaxWidth = 190;
            _compact.Children.Add(Row(art, title, right));
            width = 300;
        }

        if (!_expanded) MorphTo(width, CollapsedH, animate);
    }

    private static Grid Row(UIElement? left, UIElement? middle, UIElement? right)
    {
        var g = new Grid { Margin = new Thickness(12, 0, 14, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        void Put(UIElement? e, int col)
        {
            if (e is null) return;
            if (e is FrameworkElement fe) { fe.VerticalAlignment = VerticalAlignment.Center; if (col == 1) fe.Margin = new Thickness(10, 0, 10, 0); }
            Grid.SetColumn(e, col);
            g.Children.Add(e);
        }
        Put(left, 0); Put(middle, 1); Put(right, 2);
        return g;
    }

    // ---------------------------------------------------------------- expanded: the hub

    private TextBlock? _timerText;

    private void BuildHub()
    {
        _hubHost.Children.Clear();
        var root = new StackPanel { Width = HubW, Margin = new Thickness(0, 0, 0, 0) };

        // Header: date on the left, time on the right.
        var head = new Grid { Margin = new Thickness(22, 14, 22, 10) };
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var date = Text(DateTime.Now.ToString("dddd, d MMMM"), InkMuted, 12.5, FontWeights.SemiBold);
        date.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(date);
        var time = Text(DateTime.Now.ToString("t"), Ink, 13, FontWeights.SemiBold);
        Grid.SetColumn(time, 1);
        head.Children.Add(time);
        root.Children.Add(head);

        var grid = new Grid { Margin = new Thickness(14, 0, 14, 14) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.25, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition());
        grid.RowDefinitions.Add(new RowDefinition());

        Put(grid, MediaCard(), 0, 0);
        Put(grid, TimerCard(), 0, 1);
        Put(grid, ClipboardCard(), 1, 0);
        Put(grid, VolumeCard(), 1, 1);
        root.Children.Add(grid);
        _hubHost.Children.Add(root);
    }

    private static void Put(Grid grid, UIElement card, int row, int col)
    {
        Grid.SetRow(card, row);
        Grid.SetColumn(card, col);
        grid.Children.Add(card);
    }

    private static Border Card(UIElement child, double height = 118) => new()
    {
        Child = child, Background = CardFill, CornerRadius = new CornerRadius(16),
        Padding = new Thickness(12), Margin = new Thickness(4), Height = height,
    };

    private static TextBlock Caption(string text) => new()
    {
        Text = text.ToUpperInvariant(), Foreground = InkMuted, FontSize = 10, FontWeight = FontWeights.SemiBold,
        FontFamily = PopupParts.Text, Margin = new Thickness(0, 0, 0, 6),
    };

    private UIElement MediaCard()
    {
        var media = MediaService.Instance;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var art = new Border
        {
            Width = 54, Height = 54, CornerRadius = new CornerRadius(10), VerticalAlignment = VerticalAlignment.Top,
            Background = media.Art is { } a ? new ImageBrush(a) { Stretch = Stretch.UniformToFill } : CardFill,
            Child = media.Art is null ? PopupParts.Glyph("", InkMuted, 20) : null,
        };
        grid.Children.Add(art);
        var info = new StackPanel();
        info.Children.Add(Text(media.HasMedia ? media.Title : "Nothing playing", Ink, 13, FontWeights.SemiBold));
        info.Children.Add(Text(media.HasMedia ? (media.Artist.Length > 0 ? media.Artist : media.App) : "Play something to control it here", InkMuted, 11.5, FontWeights.Normal));
        Grid.SetColumn(info, 1);
        grid.Children.Add(info);

        var stack = new StackPanel();
        stack.Children.Add(grid);
        if (media.HasMedia) stack.Children.Add(NowPlayingWidget.Transport(_theme, Ink, CardHover, 0.8));
        return Card(stack);
    }

    private UIElement TimerCard()
    {
        var stack = new StackPanel();
        stack.Children.Add(Caption("Focus timer"));
        _timerText = Text(Format(_timer.Remaining), _timer.IsRunning ? Orange : Ink, 26, FontWeights.SemiBold);
        _timerText.FontFamily = PopupParts.Display;
        stack.Children.Add(_timerText);

        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        row.Children.Add(Chip(_timer.IsRunning ? "" : "", () => { if (_timer.IsRunning) _timer.Pause(); else _timer.Start(); BuildHub(); }, glyph: true));
        row.Children.Add(Chip("", () => { _timer.Reset(); BuildHub(); }, glyph: true));
        foreach (int m in new[] { 5, 15, 25 })
            row.Children.Add(Chip($"{m}m", () => { _timer.Set(TimeSpan.FromMinutes(m)); BuildHub(); }));
        stack.Children.Add(row);
        return Card(stack);
    }

    private UIElement ClipboardCard()
    {
        var stack = new StackPanel();
        stack.Children.Add(Caption("Clipboard"));
        var items = _clipboard.Items.Take(3).ToList();
        if (items.Count == 0)
            stack.Children.Add(Text("Text you copy shows up here", InkMuted, 11.5, FontWeights.Normal));
        foreach (var item in items)
        {
            string one = item.ReplaceLineEndings(" ").Trim();
            var t = Text(one, Ink, 12, FontWeights.Normal);
            var b = new Border { Child = t, CornerRadius = new CornerRadius(7), Padding = new Thickness(7, 3, 7, 4), Background = Brushes.Transparent, ToolTip = item.Length > 300 ? item[..300] + "…" : item };
            b.MouseEnter += (_, _) => b.Background = CardHover;
            b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
            b.MouseLeftButtonUp += (_, e) => { e.Handled = true; _clipboard.CopyBack(item); Flash("Copied"); Collapse(); };
            stack.Children.Add(b);
        }
        return Card(stack);
    }

    private UIElement VolumeCard()
    {
        var stack = new StackPanel();
        stack.Children.Add(Caption("Volume"));
        float? level = AudioVolume.Get();
        bool muted = AudioVolume.IsMuted();
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        var mute = Chip(muted ? "" : "", () => { AudioVolume.SetMuted(!AudioVolume.IsMuted()); BuildHub(); }, glyph: true);
        mute.Margin = new Thickness(0, 0, 8, 0);
        row.Children.Add(mute);
        var slider = new GlassSlider(level ?? 0, v => AudioVolume.Set((float)v)) { IsEnabled = level is not null, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(slider, 1);
        row.Children.Add(slider);
        stack.Children.Add(row);

        var settings = Text("Sound settings", InkMuted, 11.5, FontWeights.Normal);
        var link = new Border { Child = settings, Margin = new Thickness(0, 12, 0, 0), Cursor = Cursors.Hand, Background = Brushes.Transparent };
        link.MouseLeftButtonUp += (_, e) => { e.Handled = true; Collapse(); Launcher.Start("ms-settings:sound"); };
        stack.Children.Add(link);
        return Card(stack);
    }

    private static Border Chip(string text, Action click, bool glyph = false)
    {
        UIElement content = glyph ? PopupParts.Glyph(text, Ink, 12) : Text(text, Ink, 11.5, FontWeights.SemiBold);
        var b = new Border
        {
            Child = content, CornerRadius = new CornerRadius(9), Background = CardFill, Padding = new Thickness(9, 5, 9, 5),
            Margin = new Thickness(0, 0, 5, 0), Cursor = Cursors.Hand, MinWidth = 30,
        };
        b.MouseEnter += (_, _) => b.Background = CardHover;
        b.MouseLeave += (_, _) => b.Background = CardFill;
        b.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            try { click(); } catch (Exception ex) { Log.Error("Notch action failed", ex); }
        };
        return b;
    }

    // ---------------------------------------------------------------- timer & alerts

    private void OnTimerFinished()
    {
        SystemSounds.Asterisk.Play();
        Flash("Time's up", 8);
        if (_expanded) BuildHub();
    }

    private void Flash(string message, int seconds = 2)
    {
        _alert = message;
        _alertUntil = DateTime.Now.AddSeconds(seconds);
        if (!_expanded) RefreshCompact(animate: true);
    }

    internal static string Format(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"mm\:ss");

    private static TextBlock Text(string text, Brush brush, double size, FontWeight weight) => new()
    {
        Text = text, Foreground = brush, FontSize = size, FontWeight = weight, FontFamily = PopupParts.Text,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    private static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}

/// <summary>A minimal slider: thin track, filled part, round knob. White on the notch; themed in glass panels.</summary>
internal sealed class GlassSlider : Grid
{
    private readonly Border _fill = new() { Height = 6, CornerRadius = new CornerRadius(3), Background = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly System.Windows.Shapes.Ellipse _knob = new() { Width = 14, Height = 14, Fill = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Action<double> _changed;
    private readonly Action<double>? _committed;
    private double _value;

    /// <param name="committed">Runs once when the drag ends: for changes too heavy to apply on every move.</param>
    public GlassSlider(double value, Action<double> changed, Brush? track = null, Brush? fill = null, Action<double>? committed = null)
    {
        _changed = changed;
        _committed = committed;
        _value = Math.Clamp(value, 0, 1);
        Height = 22;
        Background = Brushes.Transparent;
        Cursor = Cursors.Hand;
        if (fill is not null) _fill.Background = fill;
        _knob.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 4, ShadowDepth = 1, Direction = 270, Opacity = 0.3 };
        Children.Add(new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = track ?? new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)) });
        Children.Add(_fill);
        Children.Add(_knob);
        SizeChanged += (_, _) => Layout();
        MouseLeftButtonDown += (_, e) => { CaptureMouse(); Drag(e.GetPosition(this).X); e.Handled = true; };
        MouseMove += (_, e) => { if (IsMouseCaptured) Drag(e.GetPosition(this).X); };
        MouseLeftButtonUp += (_, e) => { ReleaseMouseCapture(); e.Handled = true; _committed?.Invoke(_value); };
    }

    private void Drag(double x)
    {
        if (!IsEnabled || ActualWidth <= 14) return;
        _value = Math.Clamp((x - 7) / (ActualWidth - 14), 0, 1);
        Layout();
        _changed(_value);
    }

    private void Layout()
    {
        double usable = Math.Max(0, ActualWidth - 14);
        _knob.Margin = new Thickness(usable * _value, 0, 0, 0);
        _fill.Width = usable * _value + 7;
    }
}
