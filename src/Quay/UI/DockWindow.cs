using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Quay.Core;
using Quay.Interop;
using Quay.Services;
using Quay.Widgets;
using Ellipse = System.Windows.Shapes.Ellipse;
using Rectangle = System.Windows.Shapes.Rectangle;

namespace Quay.UI;

/// <summary>
/// The dock: a transparent, click-through-where-empty window along the bottom of the primary screen.
/// It renders only while something moves (hover, magnification, bounce, auto-hide) and is idle otherwise.
/// </summary>
internal sealed class DockWindow : Window, IDockHost
{
    private const double Pad = 9, Spacing = 6, DotSpace = 6, BottomMargin = 8, LabelSpace = 44,
        SeparatorWidth = 15, Spread = 2.6, Radius = 22, ShadowBlur = 26, ShadowDrop = 6;

    private readonly DockSettings _settings;
    private readonly SettingsStore _store;
    private readonly WindowTracker _tracker;
    private readonly TaskbarController _taskbar;
    private readonly PlateWindow _plate = new();
    private readonly Canvas _stage = new();
    private readonly Border _shadow = new();   // soft shadow under the glass
    private readonly Canvas _shadowHost = new() { IsHitTestVisible = false }; // clipped so the shadow never darkens the glass itself
    private readonly Border _bar = new();      // outer hairline + tint
    private readonly Border _sheen = new();    // inner rim light along the top edge
    private readonly Border _label = new();
    private readonly TextBlock _labelText = new();
    private readonly List<string> _runningOrder = new();
    private readonly List<Slot> _slots = new();
    private readonly Dictionary<string, ImageSource> _icons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _edgeTimer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private Theme _theme = Theme.Current();

    private uint _taskbarCreatedMsg;
    private readonly List<DockWidget> _widgets;
    private NotchWindow? _notch;
    private bool _renderHooked, _hovering, _dragging;
    // A glass menu or widget panel is open: the dock stays revealed and hides its name label.
    // Asked of the popup itself rather than counted, so a missed "closed" can never leave the dock stuck.
    private static bool _menuOpen => GlassPopup.Current is not null;
    private double _lastFrame, _revealUntil, _hideOffset, _barLeft;
    private int _pressedIndex = -1;
    private Point _cursor;
    private SlotRect[] _layout = Array.Empty<SlotRect>();

    private sealed class Slot
    {
        public DockItem? Item;              // an app...
        public DockWidget? Widget;          // ...or a widget; neither = separator
        public required FrameworkElement Visual;
        public Ellipse? Dot;
        public double RestWidth;
        public double Scale = 1;
        public double BounceStart = -10;
        public bool IsSeparator => Item is null && Widget is null;
        public string Key => Item?.Key ?? (Widget is not null ? "widget:" + Widget.Key : "|separator|");
        public string Name => Item?.Name ?? Widget?.Title ?? "";
    }

    private double IconSize => _settings.IconSize;
    private double BarHeight => IconSize + Pad * 2 + DotSpace;
    private double MaxIcon => IconSize * Math.Max(1, _settings.Magnification);
    private double DockHeight => MaxIcon + Pad * 2 + DotSpace + BottomMargin + LabelSpace;
    private double HiddenOffset => BarHeight + BottomMargin + 4;
    private double Now => _clock.Elapsed.TotalSeconds;

    public DockWindow(DockSettings settings, SettingsStore store, WindowTracker tracker, TaskbarController taskbar)
    {
        _settings = settings; _store = store; _tracker = tracker; _taskbar = taskbar;

        Title = "Quay";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        UseLayoutRounding = true;

        _shadow.CornerRadius = new CornerRadius(Radius);
        _shadow.IsHitTestVisible = false;
        _shadow.Effect = new System.Windows.Media.Effects.BlurEffect { Radius = ShadowBlur, KernelType = System.Windows.Media.Effects.KernelType.Gaussian };
        _bar.CornerRadius = new CornerRadius(Radius);
        _bar.BorderThickness = new Thickness(1);
        _bar.Child = _sheen;
        _sheen.CornerRadius = new CornerRadius(Radius - 1);
        _sheen.BorderThickness = new Thickness(1);
        _labelText.FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        _labelText.FontSize = 12.5;
        _labelText.FontWeight = FontWeights.Medium;
        _label.Child = _labelText;
        _label.CornerRadius = new CornerRadius(8);
        _label.BorderThickness = new Thickness(1);
        _label.Padding = new Thickness(11, 4, 11, 5);
        _label.Visibility = Visibility.Collapsed;
        _label.IsHitTestVisible = false;
        _label.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Direction = 270, Opacity = 0.25 };
        _shadowHost.Children.Add(_shadow);
        _stage.Children.Add(_shadowHost);
        _stage.Children.Add(_bar);
        _stage.Children.Add(_label);
        Content = _stage;
        ApplyTheme();

        MouseEnter += (_, _) => { _hovering = true; HookRender(); };
        MouseMove += (_, _) => { _hovering = true; HookRender(); };
        MouseLeftButtonDown += (_, _) => _pressedIndex = IndexAtMouse();
        MouseLeftButtonUp += OnLeftUp;
        MouseRightButtonUp += OnRightUp;

        _widgets = WidgetKeys.Select(CreateWidget).OfType<DockWidget>().ToList();
        foreach (var w in _widgets) w.Changed += RebuildItems;

        AllowDrop = true;
        DragEnter += OnDragOver;
        DragOver += OnDragOver;
        DragLeave += (_, _) => { _dragging = false; HookRender(); };
        Drop += OnDrop;

        _edgeTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(80) };
        _edgeTimer.Tick += (_, _) => CheckEdgeReveal();
        _tracker.Changed += RebuildItems;
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
    }

    /// <summary>Every widget, in dock order.</summary>
    private static readonly string[] WidgetKeys =
    {
        "launcher", "now-playing", "weather", "clock", "worldtime", "week", "progress", "stopwatch", "todo",
        "system", "status", "language", "running", "themes", "trash",
        "analog", "countdown", "focus", "note", "photos", // desktop-first
    };

    private DockWidget? CreateWidget(string key) => key switch
    {
        "launcher" => new LauncherWidget(this),
        "now-playing" => new NowPlayingWidget(),
        "weather" => new WeatherWidget(this),
        "clock" => new ClockWidget(),
        "worldtime" => new WorldClockWidget(this),
        "week" => new WeekWidget(),
        "progress" => new ProgressWidget(),
        "stopwatch" => new StopwatchWidget(),
        "todo" => new TodoWidget(this),
        "system" => new SystemWidget(),
        "status" => new StatusWidget(),
        "language" => new InputLanguageWidget(),
        "running" => new RunningWidget(RunningApps),
        "themes" => new ThemesWidget(this),
        "trash" => new TrashWidget(),
        "analog" => new AnalogClockWidget(this),
        "countdown" => new CountdownWidget(this),
        "focus" => new FocusTimerWidget(this),
        "note" => new StickyNoteWidget(this),
        "photos" => new PhotoFrameWidget(this),
        _ => null,
    };

    // ---------------------------------------------------------------- desktop widgets

    private readonly Dictionary<string, DesktopWidgetWindow> _desktop = new();

    private bool IsOnDesktop(string key) => _desktop.ContainsKey(key);

    private void RestoreDesktopWidgets()
    {
        foreach (var spot in _settings.DesktopWidgets.ToList()) OpenDesktopCard(spot);
    }

    private void SetOnDesktop(string key, bool on)
    {
        if (on == IsOnDesktop(key)) return;
        if (on)
        {
            // New cards cascade down the left of the main screen; the user drags them where they like.
            var work = Win32.GetPrimaryMonitorRect(workArea: true);
            double s = VisualTreeHelper.GetDpi(this).DpiScaleX;
            int n = _desktop.Count;
            var spot = new DesktopWidgetSpot
            {
                Key = key,
                X = work.Left + (int)Math.Round((40 + 30 * (n % 6)) * s),
                Y = work.Top + (int)Math.Round((60 + 40 * (n % 6)) * s),
            };
            _settings.DesktopWidgets.Add(spot);
            OpenDesktopCard(spot);
        }
        else
        {
            _settings.DesktopWidgets.RemoveAll(d => d.Key == key);
            if (_desktop.Remove(key, out var card)) card.Close();
        }
        Save();
    }

    private void OpenDesktopCard(DesktopWidgetSpot spot)
    {
        if (_desktop.ContainsKey(spot.Key) || CreateWidget(spot.Key) is not { CanSitOnDesktop: true } widget) return;
        var card = new DesktopWidgetWindow(widget, _theme, spot, Save, () => DesktopCardMenu(widget));
        _desktop[spot.Key] = card;
        try { card.Open(); }
        catch (Exception ex)
        {
            Log.Error($"Desktop widget {spot.Key} failed to open", ex);
            _desktop.Remove(spot.Key);
            try { card.Close(); } catch { }
        }
    }

    private IEnumerable<MenuEntry> DesktopCardMenu(DockWidget widget)
    {
        yield return MenuEntry.Header(widget.DisplayName);
        foreach (var e in widget.MenuEntries()) yield return e;
        yield return MenuEntry.Action("Remove from desktop", () => SetOnDesktop(widget.Key, false));
        yield return MenuEntry.Separator;
        yield return MenuEntry.Action("Desktop widgets…", () => Dispatcher.BeginInvoke(() => OpenDesktopMenu(CursorPx())));
    }

    /// <summary>A list of every widget that can float on the desktop, each with a switch.</summary>
    private void OpenDesktopMenu(Point anchorPx)
    {
        if (_menuOpen) return;
        var entries = new List<MenuEntry> { MenuEntry.Header("Widgets on the desktop") };
        foreach (var w in _widgets.Where(w => w.CanSitOnDesktop))
        {
            string key = w.Key;
            entries.Add(MenuEntry.Switch(w.DisplayName, IsOnDesktop(key), v => SetOnDesktop(key, v)));
        }
        GlassMenu.Open(entries, _theme, anchorPx, HookRender);
    }

    private static Point CursorPx() => Win32.GetCursorPos(out var p) ? new Point(p.X, p.Y) : new Point(200, 200);

    public void ShowDock()
    {
        _plate.AcrylicGlass = _settings.AcrylicGlass;
        _plate.Show();
        Owner = _plate; // owned windows always sit above their owner: icons stay above the glass
        PositionWindow();
        Show();
        ApplyTaskbarMode();
        foreach (var w in _widgets)
        {
            try { w.ApplyTheme(_theme); w.Start(); }
            catch (Exception ex) { Log.Error($"Widget {w.Key} failed to start", ex); }
        }
        RebuildItems();
        ApplyNotch();
        RestoreDesktopWidgets();
        _revealUntil = Now + 2;
        HookRender();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        Win32.AddExStyle(hwnd, Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE);
        _taskbarCreatedMsg = Win32.RegisterWindowMessage("TaskbarCreated");
        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == (int)_taskbarCreatedMsg && _taskbarCreatedMsg != 0)
            Dispatcher.BeginInvoke(() => { _taskbar.Reapply(); PositionWindow(); HookRender(); });
        else if (msg == Win32.WM_SETTINGCHANGE)
            Dispatcher.BeginInvoke(ApplyTheme);
        return IntPtr.Zero;
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        PositionWindow();
        HookRender();
    }

    private void OnDisplayChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(() => { _taskbar.Reapply(); PositionWindow(); HookRender(); });

    protected override void OnClosed(EventArgs e)
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        _tracker.Changed -= RebuildItems;
        foreach (var w in _widgets) { w.Changed -= RebuildItems; w.Dispose(); }
        // The notch closes with the application; closing it here would race the shutdown.
        _edgeTimer.Stop();
        if (_renderHooked) CompositionTarget.Rendering -= OnRendering;
        base.OnClosed(e);
        // When the whole app shuts down, WPF is already closing the plate: closing it again throws.
        if (Application.Current?.Dispatcher.HasShutdownStarted != true)
        {
            try { _plate.Close(); } catch (InvalidOperationException) { }
        }
    }

    // ---------------------------------------------------------------- placement & taskbar

    private void PositionWindow()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        // Over the hidden taskbar's space when we replace it, otherwise just above the taskbar.
        var r = Win32.GetPrimaryMonitorRect(workArea: !_taskbar.IsHidden);
        Left = r.Left / dpi.DpiScaleX;
        Width = r.Width / dpi.DpiScaleX;
        Height = DockHeight;
        Top = r.Bottom / dpi.DpiScaleY - DockHeight;
    }

    private void ApplyTaskbarMode()
    {
        try
        {
            if (_settings.HideWindowsTaskbar)
            {
                double sy = VisualTreeHelper.GetDpi(this).DpiScaleY;
                int reserve = _settings.AutoHide ? 0 : (int)Math.Ceiling((BarHeight + BottomMargin) * sy);
                _taskbar.Hide(reserve);
            }
            else _taskbar.Restore();
        }
        catch (Exception ex) { Log.Error("Taskbar mode change failed", ex); _taskbar.Restore(); }
        PositionWindow();
        _edgeTimer.IsEnabled = _settings.AutoHide;
        _revealUntil = Now + 1.5;
        HookRender();
    }

    private void CheckEdgeReveal()
    {
        if (_hideOffset < 1 || !Win32.GetCursorPos(out var pt)) return;
        var mon = Win32.GetPrimaryMonitorRect(workArea: false);
        if (pt.Y >= mon.Bottom - 2 && pt.X >= mon.Left && pt.X < mon.Right)
        {
            _revealUntil = Now + 1.0;
            HookRender();
        }
    }

    // ---------------------------------------------------------------- items

    private sealed record SlotSpec(DockItem? Item, DockWidget? Widget)
    {
        public string Key => Item?.Key ?? (Widget is not null ? "widget:" + Widget.Key : "|separator|");
        public bool IsSeparator => Item is null && Widget is null;
    }

    private void RebuildItems()
    {
        var items = DockModel.Build(_settings.Pins, _tracker.Windows, _runningOrder, NameFor);
        var shown = _widgets.Where(w => w.IsAvailable && InDock(w)).ToList();
        var leading = shown.Where(w => w is LauncherWidget).ToList(); // the launcher opens the dock, like Start
        var desired = new List<SlotSpec>(leading.Select(w => new SlotSpec(null, w)));
        if (desired.Count > 0) desired.Add(new SlotSpec(null, null));
        desired.AddRange(items.Where(i => i.IsPinned).Select(i => new SlotSpec(i, null)));
        var others = items.Where(i => !i.IsPinned).ToList();
        if (desired.Count > 0 && others.Count > 0 && !desired[^1].IsSeparator) desired.Add(new SlotSpec(null, null));
        desired.AddRange(others.Select(i => new SlotSpec(i, null)));

        var widgets = shown.Except(leading).ToList();
        if (desired.Count > 0 && widgets.Count > 0 && !desired[^1].IsSeparator) desired.Add(new SlotSpec(null, null));
        desired.AddRange(widgets.Select(w => new SlotSpec(null, w)));

        bool sameShape = desired.Count == _slots.Count && desired.Select(d => d.Key).SequenceEqual(_slots.Select(s => s.Key));
        if (sameShape)
            for (int i = 0; i < desired.Count; i++) _slots[i].Item = desired[i].Item;
        else
            RebuildSlots(desired);

        UpdateDots();
        HookRender();
    }

    private void RebuildSlots(List<SlotSpec> desired)
    {
        var previous = _slots.GroupBy(s => s.Key).ToDictionary(g => g.Key, g => g.First());
        foreach (var s in _slots)
        {
            _stage.Children.Remove(s.Visual);
            if (s.Dot is not null) _stage.Children.Remove(s.Dot);
        }
        _slots.Clear();

        foreach (var d in desired)
        {
            Slot slot;
            if (d.Widget is { } widget)
            {
                widget.Visual.Effect = IconShadow.Value;
                slot = new Slot { Widget = widget, Visual = widget.Visual, RestWidth = IconSize };
            }
            else if (d.Item is null)
            {
                slot = new Slot { Visual = new Rectangle { Width = 1, Fill = _theme.Separator, IsHitTestVisible = false }, RestWidth = SeparatorWidth };
            }
            else
            {
                var img = new Image { Source = IconFor(d.Item), Stretch = Stretch.Uniform, Effect = IconShadow.Value };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                slot = new Slot
                {
                    Item = d.Item, Visual = img, RestWidth = IconSize,
                    Dot = new Ellipse { Width = 4, Height = 4, Fill = _theme.Dot, IsHitTestVisible = false },
                };
            }
            if (previous.TryGetValue(slot.Key, out var old)) { slot.Scale = old.Scale; slot.BounceStart = old.BounceStart; }

            int at = _stage.Children.IndexOf(_label);
            _stage.Children.Insert(at, slot.Visual);
            if (slot.Dot is not null) _stage.Children.Insert(at + 1, slot.Dot);
            _slots.Add(slot);
        }
    }

    private void UpdateDots()
    {
        IntPtr fg = _tracker.Foreground;
        foreach (var s in _slots)
        {
            if (s.Item is null || s.Dot is null) continue;
            s.Dot.Visibility = s.Item.IsRunning ? Visibility.Visible : Visibility.Collapsed;
            bool active = s.Item.Windows.Any(w => w.Handle == fg);
            s.Dot.Width = s.Dot.Height = active ? 5 : 4;
            s.Dot.Opacity = active ? 1 : 0.6;
        }
    }

    private ImageSource IconFor(DockItem item)
    {
        foreach (var source in new[] { item.IconSource, item.ExePath })
        {
            if (string.IsNullOrEmpty(source)) continue;
            if (_icons.TryGetValue(source, out var cached)) return cached;
            try
            {
                var icon = Shell.GetIcon(source, 256);
                // Apps that ship only small icons come back as a tiny glyph inside an empty frame at 256 px;
                // their own 48 px icon, scaled, looks far better than that.
                if (icon is BitmapSource bmp && Coverage(bmp) < 0.12 && Shell.GetIcon(source, 48) is { } small) icon = small;
                if (icon is not null) return _icons[source] = icon;
            }
            catch (Exception ex) { Log.Error($"Icon failed for {source}", ex); }
        }
        return FallbackIcon.Value;
    }

    /// <summary>Share of pixels that are mostly opaque.</summary>
    private static double Coverage(BitmapSource bmp)
    {
        if (bmp.Format != PixelFormats.Pbgra32 && bmp.Format != PixelFormats.Bgra32) return 1;
        int w = bmp.PixelWidth, h = bmp.PixelHeight, stride = w * 4;
        var px = new byte[stride * h];
        bmp.CopyPixels(px, stride, 0);
        int opaque = 0;
        for (int i = 3; i < px.Length; i += 4) if (px[i] > 128) opaque++;
        return (double)opaque / (w * h);
    }

    // One shared, frozen effect: icons sit slightly above the glass instead of being printed on it.
    private static readonly Lazy<System.Windows.Media.Effects.Effect> IconShadow = new(() =>
    {
        var fx = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 8, ShadowDepth = 2, Direction = 270, Opacity = 0.3, RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance };
        fx.Freeze();
        return fx;
    });

    private static readonly Lazy<ImageSource> FallbackIcon = new(() =>
    {
        var g = new GeometryDrawing(new SolidColorBrush(Color.FromRgb(0x8E, 0x8E, 0x96)), null, new RectangleGeometry(new Rect(0, 0, 64, 64), 14, 14));
        var img = new DrawingImage(g);
        img.Freeze();
        return img;
    });

    private string NameFor(WindowInfo w)
    {
        string key = w.AppId ?? w.ExePath ?? w.Title;
        if (_names.TryGetValue(key, out var cached)) return cached;
        string? name = null;
        try
        {
            if (DockModel.IsPackagedAppId(w.AppId)) name = Shell.GetDisplayName("shell:AppsFolder\\" + w.AppId);
            if (string.IsNullOrWhiteSpace(name) && w.ExePath is { } exe && File.Exists(exe))
                name = FileVersionInfo.GetVersionInfo(exe).FileDescription;
        }
        catch (Exception ex) { Log.Error($"Name lookup failed for {key}", ex); }
        if (string.IsNullOrWhiteSpace(name)) name = w.ExePath is not null ? Path.GetFileNameWithoutExtension(w.ExePath) : w.Title;
        return _names[key] = name!.Trim();
    }

    // ---------------------------------------------------------------- frame loop

    private void HookRender()
    {
        if (_renderHooked) return;
        _renderHooked = true;
        _lastFrame = Now;
        CompositionTarget.Rendering += OnRendering;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        double now = Now;
        double dt = Math.Min(0.05, now - _lastFrame);
        _lastFrame = now;
        bool busy;
        try
        {
            busy = Step(now, dt);
            Render(now);
        }
        catch (Exception ex) { Log.Error("Frame failed", ex); busy = false; }
        if (!busy)
        {
            CompositionTarget.Rendering -= OnRendering;
            _renderHooked = false;
        }
    }

    private bool Step(double now, double dt)
    {
        var rest = _slots.Select(s => s.RestWidth).ToList();
        var (_, restBarWidth) = DockLayout.Arrange(rest, Array.Empty<double>(), Pad, Spacing);
        double width = ActualWidth > 0 ? ActualWidth : Width;
        double restLeft = (width - restBarWidth) / 2;

        if (_hovering)
        {
            _cursor = CursorInWindow();
            double barTop = (ActualHeight > 0 ? ActualHeight : Height) - BottomMargin - BarHeight;
            double zoneTop = barTop - (MaxIcon - IconSize) - 6;
            double currentWidth = _layout.Length > 0 ? _layout[^1].X + _layout[^1].Width + Pad : restBarWidth;
            bool inZone = _cursor.Y >= zoneTop && _cursor.Y <= DockHeight + 2
                          && _cursor.X >= _barLeft - 16 && _cursor.X <= _barLeft + currentWidth + 16;
            if (!inZone && !_menuOpen && !_dragging)
            {
                _hovering = false;
                _revealUntil = now + 0.7;
            }
        }

        bool busy = _hovering;
        var centers = DockLayout.RestCenters(rest, Pad, Spacing);
        for (int i = 0; i < _slots.Count; i++)
        {
            var s = _slots[i];
            double target = _hovering && !s.IsSeparator
                ? Magnifier.Scale(_cursor.X - restLeft - centers[i], IconSize, _settings.Magnification, Spread)
                : 1;
            s.Scale = Magnifier.Approach(s.Scale, target, dt, 16);
            if (s.Scale != target || now - s.BounceStart < 1) busy = true;
        }

        bool wantHidden = _settings.AutoHide && !_hovering && !_menuOpen && now > _revealUntil;
        double hideTarget = wantHidden ? HiddenOffset : 0;
        _hideOffset = Magnifier.Approach(_hideOffset, hideTarget, dt, 11);
        if (_hideOffset != hideTarget || (_settings.AutoHide && !wantHidden)) busy = true;
        return busy;
    }

    private void Render(double now)
    {
        var rest = _slots.Select(s => s.RestWidth).ToList();
        var scales = _slots.Select(s => s.Scale).ToList();
        var (layout, barWidth) = DockLayout.Arrange(rest, scales, Pad, Spacing);
        _layout = layout;

        double width = ActualWidth > 0 ? ActualWidth : Width;
        double height = ActualHeight > 0 ? ActualHeight : Height;
        _barLeft = Math.Round((width - barWidth) / 2);
        double barTop = height - BottomMargin - BarHeight + _hideOffset;
        double barBottom = barTop + BarHeight;

        Canvas.SetLeft(_bar, _barLeft);
        Canvas.SetTop(_bar, barTop);
        _bar.Width = barWidth;
        _bar.Height = BarHeight;
        PlaceShadow(barTop, barWidth);

        int hover = _hovering ? DockLayout.HitTest(layout, _cursor.X - _barLeft, Spacing) : -1;
        _label.Visibility = Visibility.Collapsed;

        for (int i = 0; i < _slots.Count; i++)
        {
            var s = _slots[i];
            var r = layout[i];
            if (s.IsSeparator)
            {
                var line = (Rectangle)s.Visual;
                line.Height = IconSize * 0.72;
                Canvas.SetLeft(line, _barLeft + r.X + r.Width / 2 - 0.5);
                Canvas.SetTop(line, barTop + Pad + (IconSize - line.Height) / 2);
                continue;
            }

            double size = r.Width;
            double bounce = Magnifier.Bounce(now - s.BounceStart, IconSize * 0.35);
            double iconTop = barBottom - Pad - DotSpace - size - bounce;
            s.Visual.Width = size;
            s.Visual.Height = size;
            Canvas.SetLeft(s.Visual, _barLeft + r.X);
            Canvas.SetTop(s.Visual, iconTop);
            if (s.Dot is not null)
            {
                Canvas.SetLeft(s.Dot, _barLeft + r.X + size / 2 - s.Dot.Width / 2);
                Canvas.SetTop(s.Dot, barBottom - 4 - s.Dot.Height);
            }

            if (i == hover && !_menuOpen)
            {
                _labelText.Text = s.Name;
                _label.Visibility = Visibility.Visible;
                _label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                var d = _label.DesiredSize;
                Canvas.SetLeft(_label, Math.Round(_barLeft + r.X + size / 2 - d.Width / 2));
                Canvas.SetTop(_label, Math.Round(iconTop - d.Height - 8));
            }
        }

        PlacePlate(barTop, barWidth);
    }

    private Rect _shadowFor = Rect.Empty;

    private void PlaceShadow(double barTop, double barWidth)
    {
        Canvas.SetLeft(_shadow, _barLeft);
        Canvas.SetTop(_shadow, barTop + ShadowDrop);
        _shadow.Width = barWidth;
        _shadow.Height = BarHeight;
        var bar = new Rect(_barLeft, barTop, barWidth, BarHeight);
        if (bar == _shadowFor) return;
        _shadowFor = bar;
        // Everything around the bar, minus the bar itself.
        double m = ShadowBlur * 2;
        var outside = new RectangleGeometry(new Rect(bar.X - m, bar.Y - m, bar.Width + 2 * m, bar.Height + 2 * m));
        var glass = new RectangleGeometry(bar, Radius, Radius);
        var clip = new CombinedGeometry(GeometryCombineMode.Exclude, outside, glass);
        clip.Freeze();
        _shadowHost.Clip = clip;
    }

    private void PlacePlate(double barTop, double barWidth)
    {
        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget is null) return;
        var m = source.CompositionTarget.TransformToDevice;
        Point tl = PointToScreen(new Point(_barLeft, barTop));
        // The blur's window region has hard, stair-stepped corners; inset it by a pixel so the anti-aliased
        // hairline drawn in this window forms the visible edge.
        const int inset = 1;
        _plate.Place((int)Math.Round(tl.X) + inset, (int)Math.Round(tl.Y) + inset,
            (int)Math.Round(barWidth * m.M11) - 2 * inset, (int)Math.Round(BarHeight * m.M22) - 2 * inset,
            (int)Math.Round(Radius * m.M11) - inset);
    }

#if DEBUG
    private Point? _previewCursor; // --preview-hover=N: pretend the pointer rests on slot N
#endif

    private Point CursorInWindow()
    {
#if DEBUG
        if (_previewCursor is { } fake) return fake;
#endif
        if (!Win32.GetCursorPos(out var pt) || PresentationSource.FromVisual(this) is null) return new Point(-1, -1);
        return PointFromScreen(new Point(pt.X, pt.Y));
    }

    // ---------------------------------------------------------------- input

    private int IndexAtMouse()
    {
        var p = Mouse.GetPosition(this);
        int i = DockLayout.HitTest(_layout, p.X - _barLeft, Spacing);
        return i >= 0 && i < _slots.Count && !_slots[i].IsSeparator ? i : -1;
    }

    private void OnLeftUp(object sender, MouseButtonEventArgs e)
    {
        int i = IndexAtMouse();
        if (i >= 0 && i == _pressedIndex)
        {
            if (_slots[i].Widget is { } widget) ClickWidget(widget, i);
            else Activate(_slots[i], newWindow: Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        }
        _pressedIndex = -1;
    }

    private void ClickWidget(DockWidget widget, int index)
    {
        if (GlassPopup.Current is not null) { GlassPopup.Current.CloseNow(); return; } // second click closes its panel
        try { widget.Click(SlotAnchor(index), PopupClosed); }
        catch (Exception ex) { Log.Error($"Widget {widget.Key} click failed", ex); }
        HookRender();
    }

    private void PopupClosed()
    {
        _revealUntil = Now + 0.8;
        HookRender();
    }

    /// <summary>Top centre of a slot's resting icon, in screen pixels: where panels and menus open from.</summary>
    private Point SlotAnchor(int i)
    {
        if (i < 0 || i >= _layout.Length || PresentationSource.FromVisual(this) is null)
            return Win32.GetCursorPos(out var pt) ? new Point(pt.X, pt.Y) : new Point(0, 0);
        var r = _layout[i];
        double barTop = (ActualHeight > 0 ? ActualHeight : Height) - BottomMargin - BarHeight + _hideOffset;
        return PointToScreen(new Point(_barLeft + r.X + r.Width / 2, barTop + Pad - 4));
    }

    // ---------------------------------------------------------------- drag & drop (files onto widgets, e.g. the Recycle Bin)

    private int SlotAt(DragEventArgs e) => DockLayout.HitTest(_layout, e.GetPosition(this).X - _barLeft, Spacing);

    private void OnDragOver(object sender, DragEventArgs e)
    {
        _dragging = true;
        _hovering = true;
        HookRender();
        int i = SlotAt(e);
        e.Effects = i >= 0 && i < _slots.Count && _slots[i].Widget is { } w && w.CanDrop(e.Data) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        _dragging = false;
        int i = SlotAt(e);
        if (i >= 0 && i < _slots.Count && _slots[i].Widget is { } w && w.CanDrop(e.Data))
        {
            try { w.Drop(e.Data); _slots[i].BounceStart = Now; }
            catch (Exception ex) { Log.Error($"Drop on {w.Key} failed", ex); }
        }
        e.Handled = true;
        HookRender();
    }

    private void Activate(Slot slot, bool newWindow)
    {
        var item = slot.Item!;
        if (!item.IsRunning || newWindow)
        {
            if (item.LaunchTarget is { } target && Launcher.Start(target)) slot.BounceStart = Now;
            HookRender();
            return;
        }

        IntPtr fg = Win32.GetForegroundWindow();
        var wins = item.Windows;
        bool frontmost = wins.Any(w => w.Handle == fg);
        if (!frontmost) Launcher.Activate(wins[0].Handle);          // bring the app forward
        else if (wins.Count == 1) Launcher.Minimize(fg);             // click again: minimise
        else Launcher.Activate(wins[^1].Handle);                     // several windows: cycle through them
    }

    private void OnRightUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Win32.GetCursorPos(out var pt);
        // Open from the bar's top edge, at the pointer's x, so the menu never covers the dock.
        double barTop = (ActualHeight > 0 ? ActualHeight : Height) - BottomMargin - BarHeight + _hideOffset;
        double top = PointToScreen(new Point(0, barTop)).Y;
        OpenMenu(IndexAtMouse(), new Point(pt.X, Math.Min(pt.Y, top)));
    }

#if DEBUG
    /// <summary>
    /// Debug builds only, for screenshots without touching the mouse: --preview-menu opens the menu over the first
    /// running app, --preview-widget=KEY opens that widget's panel.
    /// </summary>
    public void Preview(string what)
    {
        // Steps joined by '+' run one after another: "launcher+shots:C:\\out".
        int plus = what.IndexOf('+');
        if (plus > 0)
        {
            var rest = what[(plus + 1)..];
            Preview(what[..plus]);
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            t.Tick += (_, _) => { t.Stop(); Preview(rest); };
            t.Start();
            return;
        }
        if (what.StartsWith("shots:", StringComparison.Ordinal)) { SaveWindowImages(what[6..]); return; }
        if (what == "menu")
        {
            int i = _slots.FindIndex(s => s.Item is { IsRunning: true });
            if (i >= 0) OpenMenu(i, SlotAnchor(i));
            return;
        }
        if (what == "notch") { _notch?.PreviewExpand(); return; }
        if (what.StartsWith("desktop:", StringComparison.Ordinal))
        {
            // desktop:clock=small,weather=medium,system
            foreach (var item in what[8..].Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = item.Split('=');
                SetOnDesktop(parts[0], true);
                if (parts.Length > 1 && Enum.TryParse<CardSize>(parts[1], true, out var size) && _desktop.TryGetValue(parts[0], out var card))
                    card.SetSize(size);
            }
            return;
        }
        if (what.StartsWith("hover:", StringComparison.Ordinal) && int.TryParse(what[6..], out int n))
        {
            var slots = Enumerable.Range(0, _slots.Count).Where(k => !_slots[k].IsSeparator).ToList();
            int k = slots[Math.Clamp(n, 0, slots.Count - 1)];
            double barTop = ActualHeight - BottomMargin - BarHeight;
            _previewCursor = new Point(_barLeft + _layout[k].X + _layout[k].Width / 2, barTop + BarHeight / 2);
            _hovering = true;
            HookRender();
            return;
        }
        if (what == "settings") { OpenMenu(-1, SlotAnchor(_slots.FindLastIndex(s => !s.IsSeparator))); return; }
        int w = _slots.FindIndex(s => s.Widget?.Key == what);
        if (w >= 0) ClickWidget(_slots[w].Widget!, w);
    }
#endif

#if DEBUG
    /// <summary>
    /// README screenshots without capturing the screen (which would show the user's own windows): every Quay
    /// window draws itself into a PNG, and windows.txt lists where each one sits, bottom to top.
    /// </summary>
    private void SaveWindowImages(string dir)
    {
        Directory.CreateDirectory(dir);
        var lines = new List<string>();
        var windows = Application.Current.Windows.OfType<Window>().Where(w => w.IsVisible && w.Content is FrameworkElement)
            .OrderBy(w => w is PlateWindow ? 0 : w is DesktopWidgetWindow ? 1 : w is DockWindow ? 2 : 3).ToList();
        int n = 0;
        foreach (var w in windows)
        {
            var root = (FrameworkElement)w.Content;
            var dpi = VisualTreeHelper.GetDpi(w);
            int pw = (int)Math.Ceiling(root.ActualWidth * dpi.DpiScaleX), ph = (int)Math.Ceiling(root.ActualHeight * dpi.DpiScaleY);
            if (pw <= 0 || ph <= 0) continue;
            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(pw, ph, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
            bmp.Render(root);
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
            string file = $"{n++:00}.png";
            using (var fs = File.Create(Path.Combine(dir, file))) enc.Save(fs);
            var at = root.PointToScreen(new Point(0, 0));
            lines.Add($"{file}|{(int)at.X}|{(int)at.Y}|{pw}|{ph}|{w.GetType().Name}|{w.Title}");
        }
        File.WriteAllLines(Path.Combine(dir, "windows.txt"), lines);
        Log.Info($"Saved {lines.Count} window images to {dir}");
    }
#endif

    private void OpenMenu(int i, Point anchorPx)
    {
        if (_menuOpen) return;
        var slot = i >= 0 && i < _slots.Count ? _slots[i] : null;
        var entries = new List<MenuEntry>();

        if (slot?.Item is { } item)
        {
            entries.Add(MenuEntry.Header(item.Name));
            if (item.LaunchTarget is { } target)
                entries.Add(MenuEntry.Action(item.IsRunning ? "New window" : "Open",
                    () => { if (Launcher.Start(target)) slot.BounceStart = Now; HookRender(); }));
            if (item.IsPinned)
                entries.Add(MenuEntry.Action("Remove from Dock", () => { _settings.Pins.Remove(item.Pin!); Save(); RebuildItems(); }));
            else
                entries.Add(MenuEntry.Action("Keep in Dock", () => { _settings.Pins.Add(DockModel.PinFor(item)); Save(); RebuildItems(); }));
            if (item.IsRunning)
                entries.Add(MenuEntry.Action(item.Windows.Count > 1 ? $"Quit ({item.Windows.Count} windows)" : "Quit",
                    () => { foreach (var w in item.Windows) Launcher.Close(w.Handle); }));
            entries.Add(MenuEntry.Separator);
            entries.Add(MenuEntry.Action("Dock settings", () => Dispatcher.BeginInvoke(() => OpenMenu(-1, anchorPx))));
        }
        else if (slot?.Widget is { } widget)
        {
            entries.Add(MenuEntry.Header(widget.DisplayName));
            entries.AddRange(widget.MenuEntries());
            if (widget.CanSitOnDesktop)
                entries.Add(MenuEntry.Switch("Show on desktop", IsOnDesktop(widget.Key), v => SetOnDesktop(widget.Key, v)));
            entries.Add(MenuEntry.Action("Remove widget", () => SetWidgetVisible(widget, false)));
            entries.Add(MenuEntry.Separator);
            entries.Add(MenuEntry.Action("Dock settings", () => Dispatcher.BeginInvoke(() => OpenMenu(-1, anchorPx))));
        }
        else
        {
            entries.Add(MenuEntry.Header("Dock"));
            entries.Add(MenuEntry.Switch("Replace Windows taskbar", _settings.HideWindowsTaskbar, v => { _settings.HideWindowsTaskbar = v; Save(); ApplyTaskbarMode(); }));
            entries.Add(MenuEntry.Switch("Auto-hide dock", _settings.AutoHide, v => { _settings.AutoHide = v; Save(); ApplyTaskbarMode(); }));
            entries.Add(MenuEntry.Switch("Magnification", _settings.Magnification > 1.01, v => { _settings.Magnification = v ? 1.8 : 1.0; Save(); PositionWindow(); HookRender(); }));
            entries.Add(MenuEntry.Switch("Acrylic glass", _settings.AcrylicGlass, v => { _settings.AcrylicGlass = v; Save(); _plate.AcrylicGlass = v; _plate.ApplyGlass(); }));
            entries.Add(MenuEntry.Switch("Notch", _settings.ShowNotch, v => { _settings.ShowNotch = v; Save(); ApplyNotch(); }));
            entries.Add(MenuEntry.Separator);
            entries.Add(MenuEntry.Header("Widgets"));
            foreach (var w in _widgets)
                entries.Add(MenuEntry.Switch(w.DisplayName, InDock(w), v => SetWidgetVisible(w, v)));
            entries.Add(MenuEntry.Action("Widgets on the desktop…", () => Dispatcher.BeginInvoke(() => OpenDesktopMenu(anchorPx))));
            entries.Add(MenuEntry.Separator);
            // What the Windows taskbar's own right-click menu offered, since Quay can replace it.
            entries.Add(MenuEntry.Action("Task Manager", () => Launcher.Start("taskmgr.exe")));
            entries.Add(MenuEntry.Action("Taskbar settings", () => Launcher.Start("ms-settings:taskbar")));
            entries.Add(MenuEntry.Separator);
            entries.Add(MenuEntry.Action("Quit Quay", () => Application.Current.Shutdown()));
        }

        GlassMenu.Open(entries, _theme, anchorPx, PopupClosed);
        HookRender();
    }

    private void ApplyNotch()
    {
        if (_settings.ShowNotch && _notch is null)
        {
            _notch = new NotchWindow();
            _notch.ShowNotch();
        }
        else if (!_settings.ShowNotch && _notch is not null)
        {
            _notch.Close();
            _notch = null;
        }
    }

    // ---------------------------------------------------------------- IDockHost (used by widgets)

    public DockSettings Settings => _settings;

    public void SaveSettings() => Save();

    /// <summary>Apps with open windows, for the Running panel.</summary>
    private IReadOnlyList<RunningApp> RunningApps() =>
        DockModel.Build(_settings.Pins, _tracker.Windows, _runningOrder, NameFor)
            .Where(i => i.IsRunning)
            .Select(i => new RunningApp(i.Name, IconFor(i), i.Windows.Select(w => w.Handle).ToList()))
            .ToList();

    public void AppearanceChanged(bool layout)
    {
        ApplyTheme();
        if (layout)
        {
            foreach (var s in _slots) if (s.Item is not null || s.Widget is not null) s.RestWidth = IconSize;
            PositionWindow();
        }
        HookRender();
    }


    public bool IsPinned(string launch) => _settings.Pins.Any(p => string.Equals(p.Launch, launch, StringComparison.OrdinalIgnoreCase));

    public void Pin(PinnedApp app)
    {
        if (IsPinned(app.Launch)) return;
        _settings.Pins.Add(app);
        Save();
        RebuildItems();
    }

    public void Unpin(string launch)
    {
        _settings.Pins.RemoveAll(p => string.Equals(p.Launch, launch, StringComparison.OrdinalIgnoreCase));
        Save();
        RebuildItems();
    }

    /// <summary>Older widgets are in the dock unless switched off; desktop-first ones only once switched on.</summary>
    private bool InDock(DockWidget w) => w.DesktopFirst ? _settings.ShownWidgets.Contains(w.Key) : !_settings.HiddenWidgets.Contains(w.Key);

    private void SetWidgetVisible(DockWidget widget, bool visible)
    {
        _settings.HiddenWidgets.Remove(widget.Key);
        _settings.ShownWidgets.Remove(widget.Key);
        if (widget.DesktopFirst) { if (visible) _settings.ShownWidgets.Add(widget.Key); }
        else if (!visible) _settings.HiddenWidgets.Add(widget.Key);
        Save();
        RebuildItems();
    }

    private void Save()
    {
        try { _store.Save(_settings); }
        catch (Exception ex) { Log.Error("Saving settings failed", ex); }
    }

    private void ApplyTheme()
    {
        Theme.Configure(_settings.Theme, _settings.GlassOpacity, _settings.Gloss);
        _theme = Theme.Current();
        _bar.Background = _theme.BarFill;
        _bar.BorderBrush = _theme.BarStroke;
        _sheen.BorderBrush = _theme.BarHighlight;
        _sheen.Background = _theme.BarGloss;
        _shadow.Background = new SolidColorBrush(Color.FromArgb((byte)(_theme.ShadowOpacity * 255), _theme.ShadowColor.R, _theme.ShadowColor.G, _theme.ShadowColor.B));
        _label.Background = _theme.LabelFill;
        _label.BorderBrush = _theme.LabelStroke;
        _labelText.Foreground = _theme.LabelText;
        foreach (var s in _slots)
        {
            if (s.Dot is not null) s.Dot.Fill = _theme.Dot;
            if (s.Visual is Rectangle line) line.Fill = _theme.Separator;
        }
        foreach (var w in _widgets ?? new()) w.ApplyTheme(_theme);
        foreach (var card in _desktop?.Values ?? Enumerable.Empty<DesktopWidgetWindow>()) card.ApplyTheme(_theme);
        _notch?.ApplyTheme();
    }
}
