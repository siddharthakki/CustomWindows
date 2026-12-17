using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using Quay.Services;
using Quay.UI;
using Windows.Networking.Connectivity;

namespace Quay.Widgets;

/// <summary>
/// Network and battery, which disappear with the system tray when Quay replaces the taskbar.
/// The tile shows the connection (and battery level on laptops); click for details and settings shortcuts.
/// </summary>
internal sealed class StatusWidget : DockWidget
{
    private readonly DispatcherTimer _poll = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(10) };
    private NetState _net = new(NetKind.Offline, "", 0, false);
    private PowerState _power = new(false, 0, false, false, -1);

    internal enum NetKind { Offline, Wifi, Ethernet, Other }
    internal sealed record NetState(NetKind Kind, string Name, int Bars, bool Internet);
    internal sealed record PowerState(bool HasBattery, int Percent, bool Charging, bool PluggedIn, int SecondsLeft);

    public override string Key => "status";
    public override TimeSpan? DesktopRefresh => TimeSpan.FromSeconds(10);
    public override string DisplayName => "Network & battery";
    public override string Title
    {
        get
        {
            string net = NetDescription(_net);
            return _power.HasBattery ? $"{net} · Battery {_power.Percent}%{(_power.Charging ? ", charging" : "")}" : net;
        }
    }

    public override void Start()
    {
        NetworkInformation.NetworkStatusChanged += OnNetworkChanged;
        SystemEvents.PowerModeChanged += OnPowerChanged;
        _poll.Tick += (_, _) => Refresh();
        _poll.Start();
        Refresh();
    }

    public override void Dispose()
    {
        _poll.Stop();
        NetworkInformation.NetworkStatusChanged -= OnNetworkChanged;
        SystemEvents.PowerModeChanged -= OnPowerChanged;
    }

    private void OnNetworkChanged(object? sender) => OnUi(Refresh);
    private void OnPowerChanged(object? sender, PowerModeChangedEventArgs e) => OnUi(Refresh);

    private void Refresh()
    {
        var net = ReadNetwork();
        var power = ReadPower();
        if (net == _net && power == _power && Canvas.Children.Count > 0) return;
        _net = net; _power = power;
        Redraw();
    }

    // ---------------------------------------------------------------- reading state

    private static NetState ReadNetwork()
    {
        try
        {
            var profile = NetworkInformation.GetInternetConnectionProfile();
            if (profile is null) return new(NetKind.Offline, "", 0, false);
            bool internet = profile.GetNetworkConnectivityLevel() == NetworkConnectivityLevel.InternetAccess;
            if (profile.IsWlanConnectionProfile)
            {
                string ssid = profile.WlanConnectionProfileDetails?.GetConnectedSsid() ?? profile.ProfileName;
                return new(NetKind.Wifi, ssid, profile.GetSignalBars() ?? 0, internet);
            }
            var type = profile.NetworkAdapter?.IanaInterfaceType;
            return new(type == 6 ? NetKind.Ethernet : NetKind.Other, profile.ProfileName, 0, internet);
        }
        catch (Exception ex)
        {
            Quay.Core.Log.Error("Reading network state failed", ex);
            return new(NetKind.Offline, "", 0, false);
        }
    }

    private static PowerState ReadPower()
    {
        if (!GetSystemPowerStatus(out var s)) return new(false, 0, false, false, -1);
        bool hasBattery = s.BatteryFlag != 128 && s.BatteryFlag != 255 && s.BatteryLifePercent <= 100;
        return new(hasBattery, Math.Min((int)s.BatteryLifePercent, 100), (s.BatteryFlag & 8) != 0, s.ACLineStatus == 1, s.BatteryLifeTime);
    }

    internal static string NetDescription(NetState n) => n.Kind switch
    {
        NetKind.Offline => "Not connected",
        NetKind.Wifi => n.Internet ? $"Wi-Fi · {n.Name}" : $"Wi-Fi · {n.Name} (no internet)",
        NetKind.Ethernet => n.Internet ? "Ethernet" : "Ethernet (no internet)",
        _ => n.Internet ? n.Name : $"{n.Name} (no internet)",
    };

    internal static string NetGlyph(NetState n) => n.Kind switch
    {
        NetKind.Wifi => n.Bars switch { >= 4 => "", 3 => "", 2 => "", _ => "" },
        NetKind.Ethernet => "",
        NetKind.Other => "",
        _ => "",
    };

    /// <summary>Battery outline glyphs: ten fill levels, plus a full one.</summary>
    internal static string BatteryGlyph(int percent) =>
        percent >= 95 ? "" : ((char)(0xE850 + Math.Clamp(percent / 10, 0, 9))).ToString();

    internal static string TimeLeft(int seconds)
    {
        if (seconds <= 0) return "";
        var t = TimeSpan.FromSeconds(seconds);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes} min left" : $"{t.Minutes} min left";
    }

    // ---------------------------------------------------------------- drawing

    protected override void Redraw()
    {
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        bool offline = _net.Kind == NetKind.Offline || !_net.Internet;
        var net = PopupParts.Glyph(NetGlyph(_net), offline ? Theme.TileMuted : Theme.TileText, _power.HasBattery ? 19 : 24);
        stack.Children.Add(net);

        if (_power.HasBattery)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
            var glyph = PopupParts.Glyph(BatteryGlyph(_power.Percent), _power.Percent <= 15 && !_power.Charging ? Theme.TileRed : Theme.TileText, 13);
            glyph.Margin = new Thickness(0, 0, 3, 0);
            row.Children.Add(glyph);
            row.Children.Add(Text($"{_power.Percent}%", Theme.TileText, 10.5, FontWeights.SemiBold));
            stack.Children.Add(row);
        }
        else
        {
            var label = Text(_net.Kind switch { NetKind.Wifi => "Wi-Fi", NetKind.Ethernet => "Ethernet", NetKind.Offline => "Offline", _ => "Online" },
                Theme.TileMuted, 9.5, FontWeights.SemiBold);
            label.Margin = new Thickness(0, 4, 0, 0);
            stack.Children.Add(label);
        }

        Canvas.Children.Clear();
        Canvas.Children.Add(Tile(stack));
        RaiseChanged();
    }

    public override bool Click(Point anchorPx, Action closed)
    {
        Refresh();
        var panel = new StackPanel { Width = 270, Margin = new Thickness(8, 10, 8, 8) };

        panel.Children.Add(InfoRow(NetGlyph(_net),
            _net.Kind switch { NetKind.Wifi => _net.Name, NetKind.Ethernet => "Ethernet", NetKind.Offline => "Not connected", _ => _net.Name },
            _net.Kind == NetKind.Offline ? "No network" : _net.Internet ? "Connected" : "Connected, no internet"));

        if (_power.HasBattery)
        {
            string detail = _power.Charging ? "Charging" : _power.PluggedIn ? "Plugged in" : TimeLeft(_power.SecondsLeft);
            panel.Children.Add(InfoRow(BatteryGlyph(_power.Percent), $"Battery {_power.Percent}%", detail.Length > 0 ? detail : "On battery"));
        }

        panel.Children.Add(new System.Windows.Shapes.Rectangle { Height = 1, Fill = Theme.MenuSeparator, Margin = new Thickness(8, 8, 8, 6) });
        panel.Children.Add(LinkRow("", "Network & internet settings", "ms-settings:network-status"));
        panel.Children.Add(LinkRow("", "Sound settings", "ms-settings:sound"));
        if (_power.HasBattery) panel.Children.Add(LinkRow("", "Power & battery settings", "ms-settings:batterysaver"));

        OpenPanel(panel, anchorPx, closed);
        return true;
    }

    private FrameworkElement InfoRow(string glyph, string title, string detail)
    {
        var grid = new Grid { Margin = new Thickness(8, 4, 8, 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var icon = new Border
        {
            Width = 32, Height = 32, CornerRadius = new CornerRadius(16), Background = Theme.Accent,
            Child = PopupParts.Glyph(glyph, System.Windows.Media.Brushes.White, 15), HorizontalAlignment = HorizontalAlignment.Left,
        };
        grid.Children.Add(icon);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(PopupParts.Label(title, Theme.MenuText, 13.5, FontWeights.SemiBold));
        text.Children.Add(PopupParts.Label(detail, Theme.MenuMuted, 12));
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        return grid;
    }

    private FrameworkElement LinkRow(string glyph, string text, string uri)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var g = PopupParts.Glyph(glyph, Theme.MenuMuted, 13);
        g.Width = 22;
        g.Margin = new Thickness(0, 0, 8, 0);
        row.Children.Add(g);
        row.Children.Add(PopupParts.Label(text, Theme.MenuText, 13));
        return PopupParts.Button(row, Theme, () => { GlassPopup.Current?.CloseNow(); Launcher.Start(uri); }, 7, new Thickness(10, 7, 10, 7));
    }

    public override IEnumerable<MenuEntry> MenuEntries()
    {
        yield return MenuEntry.Action("Network & internet settings", () => Launcher.Start("ms-settings:network-status"));
        yield return MenuEntry.Action("Sound settings", () => Launcher.Start("ms-settings:sound"));
        if (_power.HasBattery) yield return MenuEntry.Action("Power & battery settings", () => Launcher.Start("ms-settings:batterysaver"));
    }

    // ---------------------------------------------------------------- interop

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public int BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);
}
