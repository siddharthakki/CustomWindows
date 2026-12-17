using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Quay.Services;
using Quay.UI;

namespace Quay.Widgets;

/// <summary>An app with open windows, as the dock knows it.</summary>
internal sealed record RunningApp(string Name, ImageSource? Icon, IReadOnlyList<IntPtr> Windows);

/// <summary>
/// Open apps with a Quit button each, and the apps running in the background (the ones with a tray icon), read
/// safely from Windows' own tray records by <see cref="BackgroundApps"/>. Click a row to bring the app forward.
/// </summary>
internal sealed class RunningWidget : DockWidget
{
    private readonly Func<IReadOnlyList<RunningApp>> _running;
    private readonly DispatcherTimer _poll = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(5) };
    private IReadOnlyList<BackgroundApp> _background = Array.Empty<BackgroundApp>();
    private bool _reading;
    private string? _confirming; // the background app whose Quit is waiting for a second click
    private StackPanel? _panel;

    public RunningWidget(Func<IReadOnlyList<RunningApp>> running)
    {
        _running = running;
        _poll.Tick += (_, _) => Refresh();
    }

    public override string Key => "running";
    public override string DisplayName => "Running apps";
    public override string Title => _background.Count == 0 ? "Running apps" : $"Running apps · {_background.Count} in the background";

    public override void Start()
    {
        Redraw();
        Refresh();
        _poll.Start();
    }

    public override void Dispose() => _poll.Stop();

    /// <summary>Reads the background apps on a worker thread; the UI thread only swaps in the result.</summary>
    private void Refresh()
    {
        if (_reading) return;
        _reading = true;
        Task.Run(BackgroundApps.Read).ContinueWith(t => OnUi(() =>
        {
            _reading = false;
            var apps = t.IsCompletedSuccessfully ? t.Result : Array.Empty<BackgroundApp>();
            bool changed = !apps.Select(a => a.Path).SequenceEqual(_background.Select(a => a.Path), StringComparer.OrdinalIgnoreCase);
            _background = apps;
            if (!changed) return;
            Redraw();
            if (_panel is not null && _confirming is null) FillPanel();
        }));
    }

    protected override void Redraw()
    {
        var icons = _background.Where(a => a.Icon is not null).Take(4).ToList();
        UIElement content;
        if (icons.Count == 0) content = PopupParts.Glyph("\uE70E", Theme.TileText, 22); // chevron up
        else
        {
            var grid = new System.Windows.Controls.Primitives.UniformGrid { Rows = 2, Columns = 2, Width = 38, Height = 38 };
            foreach (var a in icons)
            {
                var img = new System.Windows.Controls.Image { Source = a.Icon, Width = 15, Height = 15, Margin = new Thickness(2) };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                grid.Children.Add(img);
            }
            content = grid;
        }
        Canvas.Children.Clear();
        Canvas.Children.Add(Tile(content));
        RaiseChanged();
    }
    public override bool Click(Point anchorPx, Action closed)
    {
        _panel = new StackPanel { Width = 320, Margin = new Thickness(16, 14, 16, 12) };
        FillPanel();
        OpenPanel(_panel, anchorPx, () => { _panel = null; _confirming = null; closed(); });
        Refresh();
        return true;
    }

    private void FillPanel()
    {
        if (_panel is null) return;
        var p = _panel;
        p.Children.Clear();
        p.Children.Add(PopupParts.Label("Running", Theme.MenuText, 16, FontWeights.SemiBold));

        // Open apps
        var apps = _running();
        p.Children.Add(Caption("OPEN APPS"));
        if (apps.Count == 0) p.Children.Add(PopupParts.Label("No open windows.", Theme.MenuMuted, 12.5));
        foreach (var app in apps)
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            if (app.Icon is not null)
                row.Children.Add(new System.Windows.Controls.Image { Source = app.Icon, Width = 22, Height = 22, HorizontalAlignment = HorizontalAlignment.Left });
            var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            names.Children.Add(PopupParts.Label(app.Name, Theme.MenuText, 13, FontWeights.SemiBold));
            if (app.Windows.Count > 1) names.Children.Add(PopupParts.Label($"{app.Windows.Count} windows", Theme.MenuMuted, 11));
            Grid.SetColumn(names, 1);
            row.Children.Add(names);

            var quit = PopupParts.Button(PopupParts.Label("Quit", Theme.MenuMuted, 12), Theme, () =>
            {
                foreach (var w in app.Windows) Launcher.Close(w); // asks politely: apps can still offer to save
                Dispatcher.CurrentDispatcher.BeginInvoke(FillPanel, DispatcherPriority.Background);
            }, 7, new Thickness(9, 3, 9, 3));
            quit.ToolTip = app.Windows.Count > 1 ? $"Close all {app.Windows.Count} windows" : "Close the window";
            Grid.SetColumn(quit, 2);
            row.Children.Add(quit);

            var item = PopupParts.Button(row, Theme, () =>
            {
                GlassPopup.Current?.CloseNow();
                if (app.Windows.Count > 0) Launcher.Activate(app.Windows[0]);
            }, 9, new Thickness(6, 4, 4, 4));
            p.Children.Add(item);
        }
        AddBackground(p);
    }

    private void AddBackground(StackPanel p)
    {
        if (_background.Count == 0) return;
        p.Children.Add(Caption("IN THE BACKGROUND"));
        var list = new StackPanel();
        p.Children.Add(new ScrollViewer { Content = list, MaxHeight = 330, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        foreach (var app in _background)
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            if (app.Icon is not null)
            {
                var img = new System.Windows.Controls.Image { Source = app.Icon, Width = 18, Height = 18, HorizontalAlignment = HorizontalAlignment.Left };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                row.Children.Add(img);
            }
            var name = PopupParts.Label(app.Name, Theme.MenuText, 13, FontWeights.SemiBold);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            name.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(name, 1);
            row.Children.Add(name);

            bool confirming = string.Equals(_confirming, app.Path, StringComparison.OrdinalIgnoreCase);
            var quit = PopupParts.Button(
                PopupParts.Label(confirming ? "Force quit?" : "Quit", confirming ? Brushes.OrangeRed : Theme.MenuMuted, 12,
                    confirming ? FontWeights.SemiBold : FontWeights.Normal),
                Theme, () =>
                {
                    if (!confirming) { _confirming = app.Path; FillPanel(); return; }
                    _confirming = null;
                    if (!BackgroundApps.ForceQuit(app))
                        System.Windows.MessageBox.Show($"Windows didn't let Quay end {app.Name}. It may be running as administrator: use Task Manager instead.", "Quay");
                    Refresh();
                    FillPanel();
                }, 7, new Thickness(9, 3, 9, 3));
            quit.ToolTip = confirming ? $"Click again to end {app.Name} now. Unsaved work in it is lost." : $"End {app.Name}";
            Grid.SetColumn(quit, 2);
            row.Children.Add(quit);

            var item = PopupParts.Button(row, Theme, () =>
            {
                GlassPopup.Current?.CloseNow();
                BackgroundApps.Open(app);
            }, 9, new Thickness(6, 3, 4, 3));
            item.ToolTip = $"Open {app.Name}";
            list.Children.Add(item);
        }
        var hint = PopupParts.Label("Click an app to open it. Quit ends it like Task Manager does, so save your work first.", Theme.MenuMuted, 11);
        hint.TextWrapping = TextWrapping.Wrap;
        hint.Margin = new Thickness(0, 6, 0, 0);
        p.Children.Add(hint);
    }

    private UIElement Caption(string text)
    {
        var c = PopupParts.Label(text, Theme.MenuMuted, 10.5, FontWeights.SemiBold);
        c.Margin = new Thickness(0, 12, 0, 4);
        return c;
    }
}
