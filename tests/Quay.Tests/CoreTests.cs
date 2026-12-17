using Quay.Core;

namespace Quay.Tests;

public class MagnifierTests
{
    [Fact]
    public void Full_scale_at_cursor_and_none_outside_the_spread()
    {
        Assert.Equal(1.8, Magnifier.Scale(0, 48, 1.8, 2.5), 6);
        Assert.Equal(1.0, Magnifier.Scale(48 * 2.5, 48, 1.8, 2.5), 6);
        Assert.Equal(1.0, Magnifier.Scale(-500, 48, 1.8, 2.5), 6);
    }

    [Fact]
    public void Scale_falls_off_smoothly_and_symmetrically()
    {
        double prev = double.MaxValue;
        for (double d = 0; d <= 120; d += 4)
        {
            double s = Magnifier.Scale(d, 48, 1.8, 2.5);
            Assert.True(s <= prev, $"not monotonic at {d}");
            Assert.Equal(s, Magnifier.Scale(-d, 48, 1.8, 2.5), 9);
            prev = s;
        }
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(0.5)]
    public void No_magnification_when_disabled(double max) => Assert.Equal(1, Magnifier.Scale(0, 48, max, 2.5));

    [Fact]
    public void Approach_converges_and_snaps_regardless_of_frame_rate()
    {
        double fast = 1, slow = 1;
        for (int i = 0; i < 120; i++) fast = Magnifier.Approach(fast, 1.8, 1 / 120.0, 16);
        for (int i = 0; i < 30; i++) slow = Magnifier.Approach(slow, 1.8, 1 / 30.0, 16);
        Assert.Equal(1.8, fast);
        Assert.Equal(1.8, slow);
    }

    [Fact]
    public void Bounce_ends_after_one_second() =>
        Assert.Equal(0, Magnifier.Bounce(1.0, 20));
}

public class DockLayoutTests
{
    [Fact]
    public void Rest_layout_has_padding_spacing_and_width()
    {
        var (slots, width) = DockLayout.Arrange(new double[] { 48, 48, 48 }, Array.Empty<double>(), 8, 4);
        Assert.Equal(8, slots[0].X);
        Assert.Equal(8 + 48 + 4, slots[1].X);
        Assert.Equal(8 + 48 * 3 + 4 * 2 + 8, width);
    }

    [Fact]
    public void Magnified_slot_pushes_neighbours_apart()
    {
        var (rest, restWidth) = DockLayout.Arrange(new double[] { 48, 48, 48 }, new double[] { 1, 1, 1 }, 8, 4);
        var (big, bigWidth) = DockLayout.Arrange(new double[] { 48, 48, 48 }, new double[] { 1, 2, 1 }, 8, 4);
        Assert.Equal(96, big[1].Width);
        Assert.Equal(rest[2].X + 48, big[2].X);
        Assert.Equal(restWidth + 48, bigWidth);
    }

    [Fact]
    public void Hit_test_finds_slot_and_misses_outside()
    {
        var (slots, _) = DockLayout.Arrange(new double[] { 48, 48 }, Array.Empty<double>(), 8, 4);
        Assert.Equal(0, DockLayout.HitTest(slots, 10, 4));
        Assert.Equal(1, DockLayout.HitTest(slots, 8 + 48 + 4 + 1, 4));
        Assert.Equal(-1, DockLayout.HitTest(slots, 500, 4));
    }
}

public class DockModelTests
{
    private static WindowInfo W(int h, string? exe, string? appId = null) => new(new IntPtr(h), "t" + h, exe, appId, false);

    [Fact]
    public void Running_windows_attach_to_their_pin_by_exe_case_insensitively()
    {
        var pins = new List<PinnedApp> { new() { Name = "Notepad", Launch = @"C:\x\notepad.lnk", ExePath = @"C:\Windows\notepad.exe" } };
        var items = DockModel.Build(pins, new[] { W(1, @"c:\windows\NOTEPAD.EXE") }, new List<string>(), _ => "?");
        Assert.Single(items);
        Assert.True(items[0].IsRunning);
    }

    [Fact]
    public void AppId_beats_exe_so_web_apps_stay_separate_from_the_browser()
    {
        var pins = new List<PinnedApp>
        {
            new() { Name = "Edge", Launch = "edge.lnk", ExePath = @"C:\edge\msedge.exe", AppId = "MSEdge" },
            new() { Name = "Mail PWA", Launch = "pwa.lnk", ExePath = @"C:\edge\msedge.exe", AppId = "Edge.Pwa.Mail" },
        };
        var items = DockModel.Build(pins, new[] { W(1, @"C:\edge\msedge.exe", "Edge.Pwa.Mail") }, new List<string>(), _ => "?");
        Assert.False(items[0].IsRunning);
        Assert.True(items[1].IsRunning);
    }

    [Fact]
    public void Pin_with_appid_still_matches_a_window_that_reports_none()
    {
        // File Explorer: the pin has an AppId, Explorer's windows don't.
        var pins = new List<PinnedApp> { new() { Name = "File Explorer", Launch = "fe.lnk", ExePath = @"C:\WINDOWS\explorer.exe", AppId = "Microsoft.Windows.Explorer" } };
        var items = DockModel.Build(pins, new[] { W(1, @"C:\Windows\explorer.exe") }, new List<string>(), _ => "?");
        Assert.Single(items);
        Assert.True(items[0].IsRunning);
    }

    [Fact]
    public void Unpinned_apps_group_by_app_and_keep_first_seen_order()
    {
        var order = new List<string>();
        var first = DockModel.Build(new List<PinnedApp>(), new[] { W(1, @"C:\b.exe"), W(2, @"C:\a.exe"), W(3, @"C:\b.exe") }, order, w => w.ExePath!);
        Assert.Equal(2, first.Count);
        Assert.Equal(2, first[0].Windows.Count);

        // Z-order changes must not reshuffle the dock.
        var second = DockModel.Build(new List<PinnedApp>(), new[] { W(2, @"C:\a.exe"), W(1, @"C:\b.exe") }, order, w => w.ExePath!);
        Assert.Equal(@"C:\b.exe", second[0].ExePath);

        // Closed apps leave; new ones go last.
        var third = DockModel.Build(new List<PinnedApp>(), new[] { W(4, @"C:\c.exe"), W(2, @"C:\a.exe") }, order, w => w.ExePath!);
        Assert.Equal(new[] { @"C:\a.exe", @"C:\c.exe" }, third.Select(i => i.ExePath));
    }

    [Fact]
    public void Keep_in_dock_uses_apps_folder_for_packaged_apps()
    {
        var item = new DockItem { Key = "k", Name = "Calc", AppId = "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", ExePath = @"C:\x\ApplicationFrameHost.exe" };
        Assert.Equal(@"shell:AppsFolder\Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", DockModel.PinFor(item).Launch);
    }
}

public class SettingsStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "quay-tests-" + Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(_dir, "settings.json");

    [Fact]
    public void Round_trips_and_clamps()
    {
        var store = new SettingsStore(FilePath);
        var s = new DockSettings { IconSize = 500, Magnification = 9, AutoHide = true };
        s.Pins.Add(new PinnedApp { Name = "A", Launch = @"C:\a.exe" });
        store.Save(s);
        var loaded = store.Load();
        Assert.Equal(96, loaded.IconSize);
        Assert.Equal(2.5, loaded.Magnification);
        Assert.True(loaded.AutoHide);
        Assert.Single(loaded.Pins);
    }

    [Fact]
    public void Corrupt_file_is_set_aside_not_lost()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FilePath, "{ not json");
        var loaded = new SettingsStore(FilePath).Load();
        Assert.Empty(loaded.Pins);
        Assert.False(File.Exists(FilePath));
        Assert.Single(Directory.GetFiles(_dir, "settings.json.corrupt-*"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }
}
