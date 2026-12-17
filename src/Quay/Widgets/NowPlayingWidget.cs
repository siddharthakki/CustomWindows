using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Quay.Services;
using Quay.UI;

namespace Quay.Widgets;

/// <summary>
/// Artwork of whatever is playing on a dock tile, with a panel for track details and previous / play-pause / next.
/// Hidden when nothing is playing. State comes from <see cref="MediaService"/>, shared with the notch.
/// </summary>
internal sealed class NowPlayingWidget : DockWidget
{
    private static MediaService Media => MediaService.Instance;
    private Action? _panelRefresh;

    public override string Key => "now-playing";
    public override string DisplayName => "Now playing";
    public override string Title => string.IsNullOrEmpty(Media.Artist) ? Media.Title : $"{Media.Title} — {Media.Artist}";

    public override void Start()
    {
        Media.Changed += OnMedia;
        Media.Start(Visual.Dispatcher);
        OnMedia();
    }

    public override void Dispose() => Media.Changed -= OnMedia;

    private void OnMedia()
    {
        IsAvailable = Media.HasMedia;
        Redraw();
        _panelRefresh?.Invoke();
    }

    protected override void Redraw()
    {
        Canvas.Children.Clear();
        Border tile;
        if (Media.Art is { } art)
        {
            tile = Tile();
            tile.Background = new ImageBrush(art) { Stretch = Stretch.UniformToFill };
        }
        else tile = Tile(PopupParts.Glyph("", Theme.Accent, 26));
        Canvas.Children.Add(tile);

        if (!Media.IsPlaying && Media.Art is not null)
        {
            Canvas.Children.Add(new Border
            {
                Width = 20, Height = 20, CornerRadius = new CornerRadius(10),
                Background = new SolidColorBrush(Color.FromArgb(0xB0, 0x10, 0x10, 0x14)),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 8, 8),
                Child = PopupParts.Glyph("", Brushes.White, 9),
            });
        }
        RaiseChanged();
    }

    public override bool Click(Point anchorPx, Action closed)
    {
        var panel = new StackPanel { Width = 248, Margin = new Thickness(14) };
        _panelRefresh = () => FillPanel(panel, Theme);
        FillPanel(panel, Theme);
        OpenPanel(panel, anchorPx, () => { _panelRefresh = null; closed(); });
        return true;
    }

    /// <summary>Large artwork, app, title, artist and transport buttons.</summary>
    internal static void FillPanel(StackPanel panel, Theme theme, double artSize = 248)
    {
        panel.Children.Clear();
        panel.Children.Add(new Border
        {
            Height = artSize, CornerRadius = new CornerRadius(10), ClipToBounds = true,
            Background = Media.Art is { } art ? new ImageBrush(art) { Stretch = Stretch.UniformToFill } : theme.TileFill,
            Child = Media.Art is null ? PopupParts.Glyph("", theme.Accent, artSize * 0.22) : null,
        });

        if (Media.App.Length > 0)
        {
            var app = PopupParts.Label(Media.App.ToUpperInvariant(), theme.MenuMuted, 10.5, FontWeights.SemiBold);
            app.Margin = new Thickness(2, 12, 2, 0);
            panel.Children.Add(app);
        }
        var title = PopupParts.Label(Media.Title.Length > 0 ? Media.Title : "Nothing playing", theme.MenuText, 15, FontWeights.SemiBold);
        title.Margin = new Thickness(2, Media.App.Length > 0 ? 2 : 12, 2, 0);
        panel.Children.Add(title);
        if (Media.Artist.Length > 0)
        {
            var artist = PopupParts.Label(Media.Artist, theme.MenuMuted, 13);
            artist.Margin = new Thickness(2, 1, 2, 0);
            panel.Children.Add(artist);
        }
        panel.Children.Add(Transport(theme, theme.MenuText, theme.MenuHover));
    }

    /// <summary>Previous / play-pause / next.</summary>
    internal static StackPanel Transport(Theme theme, Brush ink, Brush hover, double scale = 1)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10 * scale, 0, 0) };
        Border Button(string glyph, double size, Action click)
        {
            var b = PopupParts.Button(PopupParts.Glyph(glyph, ink, size * scale), theme, click, 20, new Thickness(14 * scale, 9 * scale, 14 * scale, 9 * scale));
            b.MouseEnter += (_, _) => b.Background = hover;
            return b;
        }
        row.Children.Add(Button("", 15, Media.Previous));
        row.Children.Add(Button(Media.IsPlaying ? "" : "", 22, Media.PlayPause));
        row.Children.Add(Button("", 15, Media.Next));
        return row;
    }

    public override IEnumerable<MenuEntry> MenuEntries()
    {
        if (!Media.HasMedia) yield break;
        yield return MenuEntry.Action(Media.IsPlaying ? "Pause" : "Play", Media.PlayPause);
        yield return MenuEntry.Action("Next track", Media.Next);
        yield return MenuEntry.Action("Previous track", Media.Previous);
    }
}
