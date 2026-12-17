using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;
using Quay.Services;
using Quay.UI;

namespace Quay.Widgets;

/// <summary>
/// CPU and memory as two live rings on a tile; click for a system panel with CPU history, memory, network speed,
/// disks, uptime and the busiest apps.
/// </summary>
internal sealed class SystemWidget : DockWidget
{
    private static readonly Brush MemoryBrush = Frozen(Color.FromRgb(0x5B, 0x8D, 0xF6));
    private static readonly Brush DownBrush = Frozen(Color.FromRgb(0x22, 0xC5, 0x5E));
    private static readonly Brush UpBrush = Frozen(Color.FromRgb(0x5B, 0x8D, 0xF6));

    private const double PanelWidth = 300;
    private readonly SystemStats _stats = new();
    private Path? _cpuRing, _memRing;
    private TextBlock? _cpuText;
    private StackPanel? _panel;
    private List<(string Name, double Cpu, long Memory)> _top = new();
    private bool _topBusy;
    private DateTime _topAt;

    public override string Key => "system";
    public override string DisplayName => "CPU & memory";
    public override string Title => $"CPU {_stats.Cpu:P0} · Memory {_stats.Memory:P0}";

    public override void Start()
    {
        _stats.Updated += OnUpdated;
        _stats.Subscribe();
        Redraw();
    }

    public override void Dispose()
    {
        _stats.Updated -= OnUpdated;
        _stats.Unsubscribe();
    }

    /// <summary>Green when idle, amber when busy, red when maxed out.</summary>
    internal static Color LoadColor(double load) => load switch
    {
        < 0.5 => Color.FromRgb(0x30, 0xD1, 0x58),
        < 0.8 => Color.FromRgb(0xFF, 0xB0, 0x20),
        _ => Color.FromRgb(0xFF, 0x45, 0x3A),
    };

    private void OnUpdated()
    {
        // The tile updates in place: WPF repaints it without the dock rebuilding anything.
        if (_cpuRing is not null) { _cpuRing.Data = Arc(21, _stats.Cpu); _cpuRing.Stroke = Frozen(LoadColor(_stats.Cpu)); }
        if (_memRing is not null) _memRing.Data = Arc(14, _stats.Memory);
        if (_cpuText is not null) _cpuText.Text = $"{Math.Round(_stats.Cpu * 100)}";
        if (_panel is not null) FillPanel(_panel);
    }

    protected override void Redraw()
    {
        var canvas = new Grid { Width = 56, Height = 56 };
        canvas.Children.Add(Track(21, 4.5));
        canvas.Children.Add(Track(14, 4));
        _cpuRing = new Path { Data = Arc(21, _stats.Cpu), Stroke = Frozen(LoadColor(_stats.Cpu)), StrokeThickness = 4.5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        _memRing = new Path { Data = Arc(14, _stats.Memory), Stroke = MemoryBrush, StrokeThickness = 4, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        canvas.Children.Add(_cpuRing);
        canvas.Children.Add(_memRing);
        _cpuText = Text($"{Math.Round(_stats.Cpu * 100)}", Theme.TileText, 10, FontWeights.SemiBold);
        _cpuText.VerticalAlignment = VerticalAlignment.Center;
        canvas.Children.Add(_cpuText);
        Canvas.Children.Clear();
        Canvas.Children.Add(Tile(canvas));
        RaiseChanged();
    }

    private Path Track(double r, double thickness) => new()
    {
        Data = new EllipseGeometry(new Point(28, 28), r, r), Stroke = Theme.SwitchOff, StrokeThickness = thickness,
    };

    /// <summary>A clockwise arc from twelve o'clock covering <paramref name="fraction"/> of a circle centred in the 56 px tile.</summary>
    internal static Geometry Arc(double r, double fraction, double cx = 28, double cy = 28)
    {
        fraction = Math.Clamp(fraction, 0, 0.9999);
        if (fraction < 0.005) return Geometry.Empty;
        double angle = fraction * 2 * Math.PI;
        var start = new Point(cx, cy - r);
        var end = new Point(cx + r * Math.Sin(angle), cy - r * Math.Cos(angle));
        var fig = new PathFigure { StartPoint = start, IsClosed = false };
        fig.Segments.Add(new ArcSegment(end, new Size(r, r), 0, fraction > 0.5, SweepDirection.Clockwise, true));
        var g = new PathGeometry { Figures = { fig } };
        g.Freeze();
        return g;
    }

    // ---------------------------------------------------------------- panel

    public override bool HasMediumSize => true;

    public override bool Click(Point anchorPx, Action closed)
    {
        _panel = new StackPanel { Width = PanelWidth, Margin = new Thickness(16, 14, 16, 12) };
        FillPanel(_panel);
        OpenPanel(_panel, anchorPx, () => { _panel = null; closed(); });
        return true;
    }

    private void FillPanel(StackPanel panel)
    {
        RefreshTopProcesses();
        panel.Children.Clear();

        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(PopupParts.Label("System", Theme.MenuText, 16, FontWeights.SemiBold));
        var tm = PopupParts.Button(PopupParts.Label("Task Manager", Theme.MenuMuted, 12), Theme, () =>
        {
            GlassPopup.Current?.CloseNow();
            try { Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true }); }
            catch (Exception ex) { Quay.Core.Log.Error("Opening Task Manager failed", ex); }
        }, 7, new Thickness(8, 4, 8, 4));
        Grid.SetColumn(tm, 1);
        head.Children.Add(tm);
        panel.Children.Add(head);

        // CPU with a minute of history
        panel.Children.Add(Metric("CPU", $"{_stats.Cpu:P0}", Frozen(LoadColor(_stats.Cpu))));
        panel.Children.Add(Sparkline(_stats.CpuHistory, LoadColor(_stats.Cpu)));

        // Memory
        panel.Children.Add(Metric("Memory", $"{SystemStats.Bytes(_stats.MemoryUsed)} of {SystemStats.Bytes(_stats.MemoryTotal)}", MemoryBrush));
        panel.Children.Add(Bar(_stats.Memory, MemoryBrush));

        // Network
        var net = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        net.ColumnDefinitions.Add(new ColumnDefinition());
        net.ColumnDefinitions.Add(new ColumnDefinition());
        net.Children.Add(Speed("", "Down", _stats.DownBytesPerSec, DownBrush));
        var up = Speed("", "Up", _stats.UpBytesPerSec, UpBrush);
        Grid.SetColumn(up, 1);
        net.Children.Add(up);
        panel.Children.Add(net);
        if (Compact) return; // medium card: CPU, memory and network only

        // Disks
        foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
        {
            try
            {
                double used = d.TotalSize == 0 ? 0 : 1 - (double)d.TotalFreeSpace / d.TotalSize;
                string label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? d.Name.TrimEnd('\\') : $"{d.VolumeLabel} ({d.Name.TrimEnd('\\')})";
                panel.Children.Add(Metric(label, $"{SystemStats.Bytes(d.TotalFreeSpace)} free of {SystemStats.Bytes(d.TotalSize)}", Theme.MenuMuted, small: true));
                panel.Children.Add(Bar(used, used > 0.9 ? Frozen(LoadColor(1)) : Theme.MenuMuted, 4));
            }
            catch { /* drive went away */ }
        }

        // Busiest apps
        var caption = PopupParts.Label("BUSIEST APPS", Theme.MenuMuted, 10.5, FontWeights.SemiBold);
        caption.Margin = new Thickness(0, 14, 0, 4);
        panel.Children.Add(caption);
        if (_top.Count == 0) panel.Children.Add(PopupParts.Label("Measuring…", Theme.MenuMuted, 12));
        foreach (var (name, cpu, mem) in _top)
        {
            var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
            row.Children.Add(PopupParts.Label(name, Theme.MenuText, 12.5));
            var c = PopupParts.Label($"{cpu:P0}", Theme.MenuText, 12.5, FontWeights.SemiBold);
            c.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(c, 1);
            row.Children.Add(c);
            var m = PopupParts.Label(SystemStats.Bytes(mem), Theme.MenuMuted, 12);
            m.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(m, 2);
            row.Children.Add(m);
            panel.Children.Add(row);
        }

        var uptime = TimeSpan.FromMilliseconds(Environment.TickCount64);
        var up2 = PopupParts.Label($"Up {(int)uptime.TotalDays} d {uptime.Hours} h {uptime.Minutes} min · {Environment.ProcessorCount} logical processors", Theme.MenuMuted, 11.5);
        up2.Margin = new Thickness(0, 12, 0, 0);
        panel.Children.Add(up2);
    }

    /// <summary>Measured on a background thread every few seconds while the panel is open.</summary>
    private void RefreshTopProcesses()
    {
        if (_topBusy || DateTime.UtcNow - _topAt < TimeSpan.FromSeconds(4)) return;
        _topBusy = true;
        Task.Run(() => SystemStats.TopProcesses(5, TimeSpan.FromMilliseconds(800))).ContinueWith(t =>
        {
            _topBusy = false;
            _topAt = DateTime.UtcNow;
            if (t.IsCompletedSuccessfully) OnUi(() => { _top = t.Result; if (_panel is not null) FillPanel(_panel); });
        });
    }

    private UIElement Metric(string name, string value, Brush accent, bool small = false)
    {
        var g = new Grid { Margin = new Thickness(0, small ? 8 : 12, 0, 4) };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(PopupParts.Label(name, Theme.MenuText, small ? 12 : 13, FontWeights.SemiBold));
        var v = PopupParts.Label(value, small ? Theme.MenuMuted : accent, small ? 11.5 : 13, small ? FontWeights.Normal : FontWeights.SemiBold);
        Grid.SetColumn(v, 1);
        g.Children.Add(v);
        return g;
    }

    private UIElement Bar(double fraction, Brush fill, double height = 6) => new Grid
    {
        Height = height,
        Children =
        {
            new Border { CornerRadius = new CornerRadius(height / 2), Background = Theme.SwitchOff },
            new Border
            {
                CornerRadius = new CornerRadius(height / 2), Background = fill, HorizontalAlignment = HorizontalAlignment.Left,
                Width = Math.Max(height, PanelWidth * Math.Clamp(fraction, 0, 1)),
            },
        },
    };

    /// <summary>A minute of samples as a line with a soft fill under it.</summary>
    private UIElement Sparkline(IEnumerable<double> values, Color color)
    {
        const double w = PanelWidth, h = 44;
        var v = values.ToList();
        var canvas = new Canvas { Width = w, Height = h, ClipToBounds = true };
        canvas.Children.Add(new Border { Width = w, Height = h, CornerRadius = new CornerRadius(6), Background = Theme.MenuHover });
        if (v.Count >= 2)
        {
            double step = w / (SystemStats.HistoryLength - 1);
            double x0 = w - step * (v.Count - 1);
            var line = new PointCollection(v.Select((y, i) => new Point(x0 + i * step, h - 3 - y * (h - 6))));
            var area = new PointCollection(line) { new Point(w, h), new Point(x0, h) };
            canvas.Children.Add(new Polygon
            {
                Points = area,
                Fill = new LinearGradientBrush(Color.FromArgb(0x66, color.R, color.G, color.B), Color.FromArgb(0x00, color.R, color.G, color.B), 90),
            });
            canvas.Children.Add(new Polyline { Points = line, Stroke = Frozen(color), StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round });
        }
        return canvas;
    }

    private UIElement Speed(string glyph, string label, double bytesPerSec, Brush brush)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var g = PopupParts.Glyph(glyph, brush, 13);
        g.Margin = new Thickness(0, 0, 8, 0);
        row.Children.Add(g);
        var text = new StackPanel();
        text.Children.Add(PopupParts.Label(label, Theme.MenuMuted, 11));
        text.Children.Add(PopupParts.Label(SystemStats.Speed(bytesPerSec), Theme.MenuText, 13, FontWeights.SemiBold));
        row.Children.Add(text);
        return row;
    }

    public override IEnumerable<MenuEntry> MenuEntries()
    {
        yield return MenuEntry.Action("Task Manager", () =>
        {
            try { Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true }); }
            catch (Exception ex) { Quay.Core.Log.Error("Opening Task Manager failed", ex); }
        });
        yield return MenuEntry.Action("Storage settings", () => Launcher.Start("ms-settings:storagesense"));
    }

    private static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
