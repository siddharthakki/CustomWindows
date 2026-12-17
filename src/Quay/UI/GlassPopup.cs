using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Quay.Interop;

namespace Quay.UI;

/// <summary>
/// A frosted-glass panel that opens above a point on the dock: the menu, the calendar, the media and status panels.
/// Blurred plate underneath (same technique as the dock), hairline edge, top rim light, soft shadow.
/// It closes when it loses focus or on Esc.
/// </summary>
internal sealed class GlassPopup : Window
{
    private const double ShadowRoom = 28, Radius = 12, ShadowBlur = 22, ShadowDrop = 6;

    private readonly PlateWindow _plate = new() { AcrylicGlass = true };
    private readonly Border _card = new();
    private readonly Border _shadow = new();
    private readonly Canvas _shadowHost = new() { IsHitTestVisible = false };
    private readonly Point _anchor; // physical pixels: the popup opens above this point
    private readonly Action? _closed;
    private readonly bool _centered;
    private bool _isClosed;

    /// <summary>The popup currently open, if any: opening another closes it.</summary>
    public static GlassPopup? Current { get; private set; }

    private GlassPopup(FrameworkElement content, Theme theme, Point anchorPx, bool centered, Action? closed)
    {
        _anchor = anchorPx; _closed = closed; _centered = centered;

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        UseLayoutRounding = true;
        Title = "Quay";
        Left = -32000; Top = -32000;

        var sheen = new Border
        {
            CornerRadius = new CornerRadius(Radius - 1),
            BorderThickness = new Thickness(1),
            BorderBrush = theme.Rim,
            Background = theme.Gloss,
            Child = content,
        };
        _card.CornerRadius = new CornerRadius(Radius);
        _card.BorderThickness = new Thickness(1);
        _card.BorderBrush = theme.BarStroke;
        _card.Background = theme.MenuFill;
        _card.Child = sheen;
        _card.Margin = new Thickness(ShadowRoom);
        _card.RenderTransformOrigin = new Point(0.5, 1);
        _card.RenderTransform = new ScaleTransform(1, 1);

        _shadow.CornerRadius = new CornerRadius(Radius);
        _shadow.Background = new SolidColorBrush(Color.FromArgb((byte)Math.Min(255, theme.ShadowOpacity * 1.3 * 255), theme.ShadowColor.R, theme.ShadowColor.G, theme.ShadowColor.B));
        _shadow.Effect = new BlurEffect { Radius = ShadowBlur };
        _shadowHost.Children.Add(_shadow);

        var root = new Grid();
        root.Children.Add(_shadowHost);
        root.Children.Add(_card);
        Content = root;

        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        Deactivated += (_, _) => Dispatcher.BeginInvoke(CloseNow);
        KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) { CloseNow(); e.Handled = true; } };
    }

    /// <summary>
    /// Open <paramref name="content"/> above <paramref name="anchorPx"/> (screen pixels).
    /// <paramref name="centered"/> centres it on the anchor (widgets); otherwise it starts at the anchor (menus).
    /// </summary>
    public static GlassPopup Open(FrameworkElement content, Theme theme, Point anchorPx, Action? closed, bool centered = false)
    {
        Current?.CloseNow();
        var popup = new GlassPopup(content, theme, anchorPx, centered, closed);
        Current = popup;
        popup._plate.Show();
        popup.Owner = popup._plate; // owned windows stay above their owner: content above the blur
        popup.Opacity = 0;
        popup.Show();
        popup.Activate();
        return popup;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Win32.AddExStyle(new WindowInteropHelper(this).Handle, Win32.WS_EX_TOOLWINDOW);
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        Reposition();
        Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            PlacePlate();
            Opacity = 1;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var grow = new DoubleAnimation(0.96, 1, TimeSpan.FromMilliseconds(140)) { EasingFunction = ease };
            _card.RenderTransform.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            _card.RenderTransform.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
            _card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(110)));
        });
        // Content that changes size later (album art arriving, a month with six weeks) keeps the glass in step.
        _card.SizeChanged += (_, _) => { if (!_isClosed) { Reposition(); PlacePlate(); } };
    }

    private void Reposition()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var mon = Win32.GetPrimaryMonitorRect(workArea: false);
        double cardW = _card.ActualWidth, cardH = _card.ActualHeight;

        double ax = _anchor.X / dpi.DpiScaleX, ay = _anchor.Y / dpi.DpiScaleY;
        double x = _centered ? ax - cardW / 2 : ax - 14;
        double y = ay - 10 - cardH;
        x = Math.Clamp(x, mon.Left / dpi.DpiScaleX + 8, Math.Max(mon.Left / dpi.DpiScaleX + 8, mon.Right / dpi.DpiScaleX - cardW - 8));
        y = Math.Max(y, mon.Top / dpi.DpiScaleY + 8);
        Left = Math.Round(x - ShadowRoom);
        Top = Math.Round(y - ShadowRoom);

        Canvas.SetLeft(_shadow, ShadowRoom);
        Canvas.SetTop(_shadow, ShadowRoom + ShadowDrop);
        _shadow.Width = cardW;
        _shadow.Height = cardH;
        var card = new Rect(ShadowRoom, ShadowRoom, cardW, cardH);
        var all = new RectangleGeometry(new Rect(0, 0, cardW + 2 * ShadowRoom, cardH + 2 * ShadowRoom));
        _shadowHost.Clip = new CombinedGeometry(GeometryCombineMode.Exclude, all, new RectangleGeometry(card, Radius, Radius));
    }

    private void PlacePlate()
    {
        if (PresentationSource.FromVisual(_card) is not { CompositionTarget: { } target }) return;
        var m = target.TransformToDevice;
        Point tl = _card.PointToScreen(new Point(0, 0));
        const int inset = 1; // hard region corners hide under the anti-aliased hairline
        _plate.Place((int)Math.Round(tl.X) + inset, (int)Math.Round(tl.Y) + inset,
            (int)Math.Round(_card.ActualWidth * m.M11) - 2 * inset, (int)Math.Round(_card.ActualHeight * m.M22) - 2 * inset,
            (int)Math.Round(Radius * m.M11) - inset);
    }

    public void CloseNow()
    {
        if (_isClosed) return;
        _isClosed = true;
        if (Current == this) Current = null;
        Close();
        _plate.Close();
        _closed?.Invoke();
    }
}

/// <summary>Small shared building blocks for popup content.</summary>
internal static class PopupParts
{
    public static readonly FontFamily Text = new("Segoe UI Variable Text, Segoe UI");
    public static readonly FontFamily Display = new("Segoe UI Variable Display, Segoe UI");
    public static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    public static TextBlock Label(string text, Brush brush, double size = 13, FontWeight? weight = null) => new()
    {
        Text = text, Foreground = brush, FontSize = size, FontFamily = Text,
        FontWeight = weight ?? FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis,
    };

    public static TextBlock Glyph(string glyph, Brush brush, double size) => new()
    {
        Text = glyph, Foreground = brush, FontSize = size, FontFamily = Icons,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>A rounded hover-highlight button around <paramref name="child"/>.</summary>
    public static Border Button(UIElement child, Theme theme, Action click, double radius = 8, Thickness? padding = null)
    {
        var b = new Border
        {
            Child = child, CornerRadius = new CornerRadius(radius), Background = Brushes.Transparent,
            Padding = padding ?? new Thickness(8, 5, 8, 5), Cursor = System.Windows.Input.Cursors.Hand,
        };
        b.MouseEnter += (_, _) => b.Background = theme.MenuHover;
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        b.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            try { click(); } catch (Exception ex) { Quay.Core.Log.Error("Popup action failed", ex); }
        };
        return b;
    }
}
