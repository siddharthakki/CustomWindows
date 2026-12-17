using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Quay.UI;

namespace Quay.Widgets;

/// <summary>
/// A live tile in the dock, after the apps. It draws on a fixed 64×64 design canvas that the dock scales
/// (so magnification stays crisp), and can open its own glass panel, add menu rows, and accept dropped files.
/// </summary>
internal abstract class DockWidget : IDisposable
{
    public const double Design = 64;

    protected DockWidget()
    {
        Canvas = new Grid { Width = Design, Height = Design };
        Visual = new Viewbox { Child = Canvas, Stretch = Stretch.Uniform };
    }

    /// <summary>Stable id, also used in settings.</summary>
    public abstract string Key { get; }
    /// <summary>Name in the dock settings menu.</summary>
    public abstract string DisplayName { get; }
    /// <summary>Hover label; can change (song title, full date).</summary>
    public abstract string Title { get; }

    public FrameworkElement Visual { get; }
    protected Grid Canvas { get; }
    protected Theme Theme { get; private set; } = Theme.Current();

    /// <summary>False hides the tile (nothing playing, for example).</summary>
    public bool IsAvailable { get; protected set; } = true;

    /// <summary>Raised on the UI thread when the tile's look or availability changed.</summary>
    public event Action? Changed;
    protected void RaiseChanged() => Changed?.Invoke();

    public abstract void Start();
    public virtual void Dispose() { }

    public void ApplyTheme(Theme theme)
    {
        Theme = theme;
        Redraw();
    }

    /// <summary>Rebuild the tile from current state and <see cref="Theme"/>.</summary>
    protected abstract void Redraw();

    /// <summary>
    /// Clicked. <paramref name="anchorPx"/> is the top centre of the tile in screen pixels.
    /// Returns true when it opened a panel; <paramref name="closed"/> then runs once that panel is gone.
    /// </summary>
    public abstract bool Click(Point anchorPx, Action closed);

    public virtual IEnumerable<MenuEntry> MenuEntries() => Array.Empty<MenuEntry>();

    // ---------------------------------------------------------------- desktop

    /// <summary>True for widgets made mainly for the desktop: they start off the dock until switched on there.</summary>
    public virtual bool DesktopFirst => false;

    /// <summary>True when the widget's panel can live on the desktop as a floating card.</summary>
    public virtual bool CanSitOnDesktop => true;

    /// <summary>
    /// For panels that are drawn once and don't update themselves: how often a desktop card rebuilds them.
    /// Null when the panel keeps itself current.
    /// </summary>
    public virtual TimeSpan? DesktopRefresh => null;

    /// <summary>True when the widget draws a shorter panel for a medium desktop card.</summary>
    public virtual bool HasMediumSize => false;

    /// <summary>The size of the desktop card this instance lives in; Large everywhere else.</summary>
    internal Quay.Core.CardSize DesktopSize { get; set; } = Quay.Core.CardSize.Large;

    /// <summary>True when the panel should leave out its longer sections.</summary>
    protected bool Compact => OnDesktop && DesktopSize == Quay.Core.CardSize.Medium;

    /// <summary>Set on a desktop card's own instance: panels go into the card instead of a popup.</summary>
    internal Action<FrameworkElement, Action>? PanelHost { get; set; }

    /// <summary>True on an instance that lives on the desktop rather than in the dock.</summary>
    protected bool OnDesktop => PanelHost is not null;

    /// <summary>Show a panel: above the tile in the dock, or inside the card on the desktop.</summary>
    protected void OpenPanel(FrameworkElement content, Point anchorPx, Action closed)
    {
        if (PanelHost is { } host) host(content, closed);
        else GlassPopup.Open(content, Theme, anchorPx, closed, centered: true);
    }

    public virtual bool CanDrop(IDataObject data) => false;
    public virtual void Drop(IDataObject data) { }

    // ---------------------------------------------------------------- drawing helpers

    /// <summary>The rounded tile background most widgets sit on.</summary>
    protected Border Tile(UIElement? child = null) => new()
    {
        Width = 56, Height = 56,
        CornerRadius = new CornerRadius(13),
        Background = Theme.TileFill,
        BorderBrush = Theme.TileStroke,
        BorderThickness = new Thickness(0.75),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Child = child,
        ClipToBounds = true,
    };

    protected static TextBlock Text(string text, Brush brush, double size, FontWeight weight, FontFamily? family = null) => new()
    {
        Text = text, Foreground = brush, FontSize = size, FontWeight = weight,
        FontFamily = family ?? PopupParts.Display,
        HorizontalAlignment = HorizontalAlignment.Center,
        TextAlignment = TextAlignment.Center,
    };

    /// <summary>Runs <paramref name="action"/> on the UI thread; for events raised on background threads.</summary>
    protected void OnUi(Action action) =>
        Visual.Dispatcher.BeginInvoke(() =>
        {
            try { action(); }
            catch (Exception ex) { Quay.Core.Log.Error($"{Key} widget update failed", ex); }
        });
}
