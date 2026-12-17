using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Quay.Core;
using Quay.Interop;
using Quay.Widgets;

namespace Quay.UI;

/// <summary>
/// A widget floating on the desktop: a frosted glass card holding the widget's live panel.
/// It stays below every other window, like part of the wallpaper. Drag it anywhere (it snaps to a grid and to
/// the other cards; hold Alt to place it freely); right-click for its menu and its size.
/// The card has its own instance of the widget, so it never shares state with the dock's popups.
/// </summary>
internal sealed class DesktopWidgetWindow : Window
{
    private const double Radius = 18;
    private const double Grid = 20;      // DIPs between grid lines
    private const double Gap = 12;       // DIPs between cards that snap side by side
    private const double Edge = 16;      // DIPs from the screen edge
    private const double Reach = 14;     // DIPs within which an edge pulls the card

    private static readonly List<DesktopWidgetWindow> Cards = new();

    private readonly DockWidget _widget;
    private readonly DesktopWidgetSpot _spot;
    private readonly Action _moved;
    private readonly Func<IEnumerable<MenuEntry>> _menu;
    private readonly Border _card = new();
    private readonly Border _sheen = new();
    private readonly DispatcherTimer? _refresh;
    private Theme _theme;
    private IntPtr _hwnd;
    private Point? _pressAt;
    private Win32.POINT _pressCursor;
    private Win32.RECT _pressRect;
    private bool _dragging;
    private TextBlock? _glanceTitle;
    private bool _menuOpen;
    private int _rw = -1, _rh = -1;

    public DesktopWidgetWindow(DockWidget widget, Theme theme, DesktopWidgetSpot spot, Action moved, Func<IEnumerable<MenuEntry>> menu)
    {
        _widget = widget; _theme = theme; _spot = spot; _moved = moved; _menu = menu;
        if (_spot.Size == CardSize.Medium && !widget.HasMediumSize) _spot.Size = CardSize.Large;
        _widget.DesktopSize = _spot.Size;
        _widget.Changed += OnWidgetChanged;

        Title = "Quay " + widget.DisplayName;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        UseLayoutRounding = true;
        Left = -32000; Top = -32000;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        _card.CornerRadius = new CornerRadius(Radius);
        _card.BorderThickness = new Thickness(1);
        _card.Child = _sheen;
        _sheen.CornerRadius = new CornerRadius(Radius - 1);
        _sheen.BorderThickness = new Thickness(1);
        _sheen.MinWidth = 160;
        _sheen.MinHeight = 80;
        Content = _card;
        Restyle();

        _widget.PanelHost = (content, _) => _sheen.Child = content;
        _card.SizeChanged += (_, _) => ClipToCard();

        PreviewMouseLeftButtonDown += OnPress;
        PreviewMouseMove += OnDrag;
        PreviewMouseLeftButtonUp += OnRelease;
        LostMouseCapture += (_, _) => EndDrag();
        MouseRightButtonUp += OnRightUp;

        if (widget.DesktopRefresh is { } every)
        {
            _refresh = new DispatcherTimer(DispatcherPriority.Background) { Interval = every };
            // Not while the pointer is on the card: a rebuild would undo what the user is doing (paging a month).
            _refresh.Tick += (_, _) => { if (!IsMouseOver && !_menuOpen && _spot.Size != CardSize.Small) Build(); };
        }
    }

    public string Key => _widget.Key;

    /// <summary>Start the widget and show the card where it was left.</summary>
    public void Open()
    {
        try
        {
            _widget.ApplyTheme(_theme);
            _widget.Start();
        }
        catch (Exception ex) { Log.Error($"Desktop widget {Key} failed to start", ex); }
        Build();
        Show();
        Cards.Add(this);
        WatchDesktop();
        _refresh?.Start();
    }

    public void ApplyTheme(Theme theme)
    {
        _theme = theme;
        Restyle();
        _widget.ApplyTheme(theme);
        Build();
    }

    private void Restyle()
    {
        _card.Background = _theme.MenuFill;
        _card.BorderBrush = _theme.BarStroke;
        _sheen.BorderBrush = _theme.Rim;
        _sheen.Background = _theme.Gloss;
    }

    /// <summary>Ask the widget for its panel; it arrives through <see cref="DockWidget.PanelHost"/>.</summary>
    private void Build()
    {
        _sheen.MinWidth = _spot.Size == CardSize.Small ? 0 : 160;
        if (_spot.Size == CardSize.Small) { _sheen.Child = Glance(); return; }
        try
        {
            if (!_widget.Click(default, () => { }) && _sheen.Child is null)
                _sheen.Child = PopupParts.Label(_widget.DisplayName, _theme.MenuText, 14);
        }
        catch (Exception ex) { Log.Error($"Desktop widget {Key} failed to draw", ex); }
    }

    /// <summary>The small card: the widget's live tile, large, with its one-line summary under it.</summary>
    private FrameworkElement Glance()
    {
        var tile = _widget.Visual;
        if (tile.Parent is Panel old) old.Children.Remove(tile);
        else if (tile.Parent is Decorator d) d.Child = null;
        tile.Width = tile.Height = 92;
        tile.HorizontalAlignment = HorizontalAlignment.Center;
        _glanceTitle = PopupParts.Label(_widget.Title, _theme.MenuText, 12.5, FontWeights.SemiBold);
        _glanceTitle.TextWrapping = TextWrapping.Wrap;
        _glanceTitle.TextAlignment = TextAlignment.Center;
        _glanceTitle.HorizontalAlignment = HorizontalAlignment.Center;
        _glanceTitle.Height = 34; // every small card the same height, so they line up
        _glanceTitle.Margin = new Thickness(0, 8, 0, 0);
        var stack = new StackPanel { Width = 124, Margin = new Thickness(14, 14, 14, 12) };
        stack.Children.Add(tile);
        stack.Children.Add(_glanceTitle);
        return stack;
    }

    private void OnWidgetChanged()
    {
        if (_spot.Size == CardSize.Small && _glanceTitle is not null) _glanceTitle.Text = _widget.Title;
    }

    internal void SetSize(CardSize size)
    {
        if (size == _spot.Size) return;
        _spot.Size = size;
        _widget.DesktopSize = size;
        _sheen.Child = null;
        _glanceTitle = null;
        Build();
        _moved();
    }

    private IEnumerable<MenuEntry> SizeEntries()
    {
        yield return MenuEntry.Header("Size");
        foreach (var size in new[] { CardSize.Small, CardSize.Medium, CardSize.Large })
        {
            if (size == CardSize.Medium && !_widget.HasMediumSize) continue;
            var s = size;
            yield return MenuEntry.Action((s == _spot.Size ? "✓  " : "     ") + s, () => SetSize(s));
        }
        yield return MenuEntry.Separator;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        Win32.AddExStyle(_hwnd, Win32.WS_EX_TOOLWINDOW); // not in Alt+Tab or the taskbar
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        if (!Glass.Enable(_hwnd, acrylic: false))
            _card.Background = _theme.MenuFill; // no blur: the fill alone still reads as a card
        var (x, y) = OnScreen(_spot.X, _spot.Y);
        Win32.SetWindowPos(_hwnd, Raised ? Win32.HWND_TOP : Win32.HWND_BOTTOM, x, y, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
    }

    /// <summary>Keep the card under every other window, even when it is clicked.</summary>
    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32.WM_WINDOWPOSCHANGING && lParam != IntPtr.Zero)
        {
            var pos = Marshal.PtrToStructure<Win32.WINDOWPOS>(lParam);
            if (!Raised && (pos.flags & Win32.SWP_NOZORDER) == 0 && pos.hwndInsertAfter != Win32.HWND_BOTTOM)
            {
                pos.hwndInsertAfter = Win32.HWND_BOTTOM;
                Marshal.StructureToPtr(pos, lParam, false);
            }
        }
        return IntPtr.Zero;
    }

    /// <summary>A saved spot that is now off every screen (a monitor was unplugged) moves back near the top left.</summary>
    private static (int X, int Y) OnScreen(int x, int y)
    {
        int vx = Win32.GetSystemMetrics(Win32.SM_XVIRTUALSCREEN), vy = Win32.GetSystemMetrics(Win32.SM_YVIRTUALSCREEN);
        int vw = Win32.GetSystemMetrics(Win32.SM_CXVIRTUALSCREEN), vh = Win32.GetSystemMetrics(Win32.SM_CYVIRTUALSCREEN);
        if (vw <= 0 || vh <= 0) return (x, y);
        if (x < vx - 100 || y < vy - 20 || x > vx + vw - 120 || y > vy + vh - 80)
        {
            var work = Win32.GetPrimaryMonitorRect(workArea: true);
            return (work.Left + 40, work.Top + 60);
        }
        return (x, y);
    }

    /// <summary>The window is exactly the card; a rounded region trims the blur to its corners.</summary>
    private void ClipToCard()
    {
        if (_hwnd == IntPtr.Zero || PresentationSource.FromVisual(_card) is not { CompositionTarget: { } target }) return;
        var m = target.TransformToDevice;
        int w = (int)Math.Round(_card.ActualWidth * m.M11), h = (int)Math.Round(_card.ActualHeight * m.M22);
        if (w <= 0 || h <= 0 || (w == _rw && h == _rh)) return;
        int r = (int)Math.Round(Radius * m.M11);
        IntPtr rgn = Win32.CreateRoundRectRgn(0, 0, w + 1, h + 1, r * 2, r * 2);
        if (Win32.SetWindowRgn(_hwnd, rgn, true) == 0) Win32.DeleteObject(rgn); // on success the system owns the region
        _rw = w; _rh = h;
    }

    // ---------------------------------------------------------------- show desktop (Win+D)

    // Win+D minimizes windows or lifts the desktop above them, and the cards went with the windows. While the
    // desktop is showing, the cards sit on top of it and come back if they were minimized; once any app is in
    // front again they drop back under every window. Explorer is never made the cards' parent or owner: that
    // would tie the two programs' input together, so a stall in one could freeze the other.

    private static IntPtr _hook;
    private static Win32.WinEventProc? _onForeground; // kept alive while the hook exists
    private static DispatcherTimer? _recheck;
    private static int _rechecks;
    private static bool Raised;

    private static void WatchDesktop()
    {
        if (_hook != IntPtr.Zero) return;
        _onForeground = (_, _, _, _, _, _, _) =>
        {
            CheckDesktop();
            _rechecks = 3; // Win+D finishes its work a moment after the focus moves
            _recheck ??= MakeRecheck();
            _recheck.Start();
        };
        // Out of context: the system posts events to this thread's queue, so no app ever waits on Quay.
        _hook = Win32.SetWinEventHook(Win32.EVENT_SYSTEM_FOREGROUND, Win32.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _onForeground,
            0, 0, Win32.WINEVENT_OUTOFCONTEXT | Win32.WINEVENT_SKIPOWNPROCESS);
    }

    private static DispatcherTimer MakeRecheck()
    {
        var t = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
        t.Tick += (_, _) =>
        {
            CheckDesktop();
            if (--_rechecks <= 0) t.Stop();
        };
        return t;
    }

    private static void StopWatchingDesktop()
    {
        _recheck?.Stop();
        if (_hook != IntPtr.Zero) Win32.UnhookWinEvent(_hook);
        _hook = IntPtr.Zero;
        _onForeground = null;
        Raised = false;
    }

    private static void CheckDesktop()
    {
        try
        {
            bool shown = DesktopIsShowing();
            if (shown != Raised) Log.Info(shown ? "Desktop shown: desktop cards on top of it" : "Desktop covered: desktop cards back under windows");
            Raised = shown;
            foreach (var card in Cards)
            {
                if (card._hwnd == IntPtr.Zero) continue;
                if (Win32.IsIconic(card._hwnd) || !Win32.IsWindowVisible(card._hwnd))
                    Win32.ShowWindowAsync(card._hwnd, Win32.SW_SHOWNOACTIVATE);
                Win32.SetWindowPos(card._hwnd, shown ? Win32.HWND_TOP : Win32.HWND_BOTTOM, 0, 0, 0, 0,
                    Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
            }
        }
        catch (Exception ex) { Log.Error("Checking for the shown desktop failed", ex); }
    }

    /// <summary>
    /// True when the desktop has the focus and nothing of another app's is above it: the first visible,
    /// non-minimized, non-topmost window of another process from the top of the z-order is the desktop.
    /// Only reads window state; sends no messages, so it never waits on another app.
    /// </summary>
    private static bool DesktopIsShowing()
    {
        if (!IsDesktopClass(Win32.GetClass(Win32.GetForegroundWindow()))) return false;
        uint me = (uint)Environment.ProcessId;
        int guard = 0;
        for (IntPtr h = Win32.GetTopWindow(IntPtr.Zero); h != IntPtr.Zero && guard++ < 2000; h = Win32.GetWindow(h, Win32.GW_HWNDNEXT))
        {
            if (!Win32.IsWindowVisible(h) || Win32.IsIconic(h)) continue;
            if ((Win32.GetExStyle(h) & Win32.WS_EX_TOPMOST) != 0) continue;
            Win32.GetWindowThreadProcessId(h, out uint pid);
            if (pid == me || Win32.IsCloaked(h)) continue;
            if (!Win32.GetWindowRect(h, out var r) || r.Width <= 0 || r.Height <= 0) continue;
            return IsDesktopClass(Win32.GetClass(h));
        }
        return false;
    }


    private static bool IsDesktopClass(string cls) => cls is "Progman" or "WorkerW";

    // ---------------------------------------------------------------- moving

    private void OnPress(object sender, MouseButtonEventArgs e)
    {
        _pressAt = IsInteractive(e.OriginalSource as DependencyObject) ? null : e.GetPosition(this);
        if (_pressAt is not null)
        {
            Win32.GetCursorPos(out _pressCursor);
            Win32.GetWindowRect(_hwnd, out _pressRect);
        }
    }

    /// <summary>Text fields and scroll bars keep their own dragging; anywhere else a drag moves the card.</summary>
    private static bool IsInteractive(DependencyObject? d)
    {
        for (; d is not null; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is TextBoxBase or ScrollBar or PasswordBox) return true;
        return false;
    }

    private void OnDrag(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) { EndDrag(); return; }
        if (!_dragging)
        {
            if (_pressAt is not { } start) return;
            var now = e.GetPosition(this);
            if (Math.Abs(now.X - start.X) < 5 && Math.Abs(now.Y - start.Y) < 5) return;
            _dragging = true;
            CaptureMouse();
        }
        Win32.GetCursorPos(out var c);
        int x = _pressRect.Left + c.X - _pressCursor.X, y = _pressRect.Top + c.Y - _pressCursor.Y;
        if ((Keyboard.Modifiers & ModifierKeys.Alt) == 0) (x, y) = Snap(x, y, c);
        Win32.SetWindowPos(_hwnd, Raised ? Win32.HWND_TOP : Win32.HWND_BOTTOM, x, y, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
        e.Handled = true;
    }

    private void OnRelease(object sender, MouseButtonEventArgs e)
    {
        _pressAt = null;
        if (!_dragging) return;
        e.Handled = true; // a drag that ends on a button is not a click
        EndDrag();
    }

    private void EndDrag()
    {
        _pressAt = null;
        if (!_dragging) return;
        _dragging = false;
        if (IsMouseCaptured) ReleaseMouseCapture();
        if (Win32.GetWindowRect(_hwnd, out var r) && (r.Left != _spot.X || r.Top != _spot.Y))
        {
            _spot.X = r.Left; _spot.Y = r.Top;
            _moved();
        }
    }

    /// <summary>
    /// Where a dragged card lands: lined up with a nearby card edge, a card's width plus a small gap away,
    /// or the screen edge, when one is close; otherwise on the grid.
    /// </summary>
    private (int X, int Y) Snap(int x, int y, Win32.POINT cursor)
    {
        double s = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int w = _pressRect.Width, h = _pressRect.Height;
        var work = Win32.GetWorkAreaAt(cursor);
        var others = new List<Win32.RECT>();
        foreach (var card in Cards)
            if (card != this && card._hwnd != IntPtr.Zero && Win32.GetWindowRect(card._hwnd, out var r)) others.Add(r);
        var (xs, ys) = SnapLines(w, h, work, others, Px(Gap, s), Px(Edge, s));
        return (Pick(x, xs, Px(Reach, s), work.Left + Px(Edge, s), Px(Grid, s)),
                Pick(y, ys, Px(Reach, s), work.Top + Px(Edge, s), Px(Grid, s)));
    }

    private static int Px(double dips, double scale) => (int)Math.Round(dips * scale);

    /// <summary>Every left (top) position that lines the card up with something; pure, for tests.</summary>
    internal static (List<int> Xs, List<int> Ys) SnapLines(int w, int h, Win32.RECT work, IEnumerable<Win32.RECT> others, int gap, int edge)
    {
        var xs = new List<int> { work.Left + edge, work.Right - edge - w };
        var ys = new List<int> { work.Top + edge, work.Bottom - edge - h };
        foreach (var o in others)
        {
            xs.AddRange(new[] { o.Left, o.Right - w, o.Right + gap, o.Left - gap - w });
            ys.AddRange(new[] { o.Top, o.Bottom - h, o.Bottom + gap, o.Top - gap - h });
        }
        return (xs, ys);
    }

    /// <summary>The nearest line within reach, or else the nearest grid step from the grid's origin.</summary>
    internal static int Pick(int value, IEnumerable<int> lines, int reach, int origin, int grid)
    {
        int best = value, bestDist = reach + 1;
        foreach (var l in lines)
        {
            int d = Math.Abs(l - value);
            if (d < bestDist) { best = l; bestDist = d; }
        }
        if (bestDist <= reach) return best;
        return grid <= 0 ? value : origin + (int)Math.Round((value - origin) / (double)grid) * grid;
    }

    private void OnRightUp(object sender, MouseButtonEventArgs e)
    {
        if (IsInteractive(e.OriginalSource as DependencyObject) || _menuOpen) return;
        e.Handled = true;
        var p = PointToScreen(e.GetPosition(this));
        _menuOpen = true;
        var entries = _menu().ToList();
        int after = entries.Count > 0 && entries[0].Kind == MenuEntryKind.Header ? 1 : 0;
        entries.InsertRange(after, SizeEntries());
        GlassMenu.Open(entries, _theme, p, () => _menuOpen = false);
    }

    protected override void OnClosed(EventArgs e)
    {
        _refresh?.Stop();
        Cards.Remove(this);
        if (Cards.Count == 0) StopWatchingDesktop();
        _widget.Changed -= OnWidgetChanged;
        try { _widget.Dispose(); } catch (Exception ex) { Log.Error($"Desktop widget {Key} failed to stop", ex); }
        base.OnClosed(e);
    }
}
