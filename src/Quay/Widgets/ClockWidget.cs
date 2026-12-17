using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Quay.UI;

namespace Quay.Widgets;

/// <summary>Time and date on a tile; click for a month calendar.</summary>
internal sealed class ClockWidget : DockWidget
{
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    private string _shown = "";

    public override string Key => "clock";
    public override TimeSpan? DesktopRefresh => TimeSpan.FromSeconds(20);
    public override string DisplayName => "Clock";
    public override string Title => DateTime.Now.ToString("D", CultureInfo.CurrentCulture);

    private static CultureInfo Culture => CultureInfo.CurrentCulture;

    /// <summary>Hours and minutes in the user's 12/24-hour preference, without AM/PM (too wide for a tile).</summary>
    internal static string TileTime(DateTime t, CultureInfo culture) =>
        t.ToString(culture.DateTimeFormat.ShortTimePattern.Contains('H') ? "HH:mm" : "h:mm", culture);

    public override void Start()
    {
        _timer.Tick += (_, _) => { if (Stamp() != _shown) Redraw(); };
        _timer.Start();
        Redraw();
    }

    public override void Dispose() => _timer.Stop();

    private static string Stamp() => DateTime.Now.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture);

    protected override void Redraw()
    {
        var now = DateTime.Now;
        _shown = Stamp();
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 1) };
        string day = now.ToString("ddd", Culture).TrimEnd('.').ToUpper(Culture) + " " + now.Day;
        stack.Children.Add(Text(day, Theme.TileRed, 10, FontWeights.SemiBold));
        var time = Text(TileTime(now, Culture), Theme.TileText, 19, FontWeights.SemiBold);
        time.Margin = new Thickness(0, -1, 0, 0);
        stack.Children.Add(time);
        Canvas.Children.Clear();
        Canvas.Children.Add(Tile(stack));
        RaiseChanged();
    }

    public override bool HasMediumSize => true;

    public override bool Click(Point anchorPx, Action closed)
    {
        OpenPanel(new CalendarPanel(Theme, monthGrid: !Compact), anchorPx, closed);
        return true;
    }

    public override IEnumerable<MenuEntry> MenuEntries()
    {
        yield return MenuEntry.Action("Date & time settings", () => Quay.Services.Launcher.Start("ms-settings:dateandtime"));
    }

    /// <summary>Current time, the full date, and a month grid with today marked.</summary>
    private sealed class CalendarPanel : StackPanel
    {
        private readonly Theme _theme;
        private readonly Grid _days = new();
        private readonly TextBlock _month;
        private DateTime _page = new(DateTime.Today.Year, DateTime.Today.Month, 1);

        public CalendarPanel(Theme theme, bool monthGrid = true)
        {
            _theme = theme;
            Margin = new Thickness(16, 14, 16, 14);
            Width = 7 * 34;

            var now = DateTime.Now;
            var time = PopupParts.Label(now.ToString("t", Culture), theme.MenuText, 30, FontWeights.SemiBold);
            time.FontFamily = PopupParts.Display;
            Children.Add(time);
            Children.Add(PopupParts.Label(now.ToString("D", Culture), theme.MenuMuted, 13));
            if (!monthGrid)
            {
                // Medium desktop card: a large clock and the date, no month.
                time.FontSize = 44;
                time.FontWeight = FontWeights.Light;
                _month = new TextBlock();
                return;
            }

            var head = new Grid { Margin = new Thickness(0, 14, 0, 6) };
            head.ColumnDefinitions.Add(new ColumnDefinition());
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _month = PopupParts.Label("", theme.MenuText, 14, FontWeights.SemiBold);
            _month.VerticalAlignment = VerticalAlignment.Center;
            head.Children.Add(_month);
            var prev = PopupParts.Button(PopupParts.Glyph("", theme.MenuText, 11), theme, () => Turn(-1), 6, new Thickness(9, 6, 9, 6));
            var next = PopupParts.Button(PopupParts.Glyph("", theme.MenuText, 11), theme, () => Turn(1), 6, new Thickness(9, 6, 9, 6));
            Grid.SetColumn(prev, 1); Grid.SetColumn(next, 2);
            head.Children.Add(prev); head.Children.Add(next);
            Children.Add(head);

            for (int c = 0; c < 7; c++) _days.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
            for (int r = 0; r < 7; r++) _days.RowDefinitions.Add(new RowDefinition { Height = new GridLength(r == 0 ? 24 : 32) });
            Children.Add(_days);
            Fill();
        }

        private void Turn(int months)
        {
            _page = _page.AddMonths(months);
            Fill();
        }

        private void Fill()
        {
            _month.Text = _page.ToString("Y", Culture);
            _days.Children.Clear();
            var first = Culture.DateTimeFormat.FirstDayOfWeek;
            for (int c = 0; c < 7; c++)
            {
                var dow = (DayOfWeek)(((int)first + c) % 7);
                var t = PopupParts.Label(Culture.DateTimeFormat.GetShortestDayName(dow), _theme.MenuMuted, 11, FontWeights.SemiBold);
                t.HorizontalAlignment = HorizontalAlignment.Center;
                t.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(t, c);
                _days.Children.Add(t);
            }

            int offset = ((int)_page.DayOfWeek - (int)first + 7) % 7;
            var start = _page.AddDays(-offset);
            for (int i = 0; i < 42; i++)
            {
                var d = start.AddDays(i);
                bool inMonth = d.Month == _page.Month;
                bool today = d == DateTime.Today;
                var label = PopupParts.Label(d.Day.ToString(Culture), today ? Brushes.White : inMonth ? _theme.MenuText : _theme.MenuMuted, 13,
                    today ? FontWeights.SemiBold : FontWeights.Normal);
                label.HorizontalAlignment = HorizontalAlignment.Center;
                label.VerticalAlignment = VerticalAlignment.Center;
                if (!inMonth) label.Opacity = 0.55;
                var cell = new Border
                {
                    Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Child = label,
                    Background = today ? _theme.Accent : Brushes.Transparent,
                };
                Grid.SetRow(cell, 1 + i / 7);
                Grid.SetColumn(cell, i % 7);
                _days.Children.Add(cell);
            }
        }
    }
}
