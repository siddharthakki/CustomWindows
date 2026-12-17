using System.Globalization;
using Quay.Core;
using Quay.UI;
using Quay.Widgets;

namespace Quay.Tests;

public class LauncherSearchTests
{
    private static readonly AppEntry[] Apps =
    {
        new("Visual Studio Code", "Microsoft.VisualStudioCode"),
        new("Calculator", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"),
        new("Paint", "Microsoft.Paint_8wekyb3d8bbwe!App"),
        new("Microsoft Paint 3D", "Microsoft.MSPaint_8wekyb3d8bbwe!Microsoft.MSPaint"),
        new("Notepad", @"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\notepad.exe"),
    };

    [Fact]
    public void Empty_query_returns_everything()
    {
        Assert.Equal(Apps.Length, AppCatalog.Search(Apps, "  ").Count);
    }

    [Fact]
    public void Prefix_matches_rank_before_word_matches_and_substrings()
    {
        var hits = AppCatalog.Search(Apps, "paint");
        Assert.Equal("Paint", hits[0].Name);              // starts with the query
        Assert.Equal("Microsoft Paint 3D", hits[1].Name); // a word starts with it
        Assert.Equal(2, hits.Count);
    }

    [Fact]
    public void Search_ignores_case_and_drops_non_matches()
    {
        var hits = AppCatalog.Search(Apps, "CODE");
        Assert.Single(hits);
        Assert.Equal("Visual Studio Code", hits[0].Name);
        Assert.Empty(AppCatalog.Search(Apps, "zzz"));
    }

    [Fact]
    public void Store_apps_pin_by_app_id_and_classic_apps_by_exe_path()
    {
        var calc = AppCatalog.ToPin(Apps[1]);
        Assert.Equal(@"shell:AppsFolder\Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", calc.Launch);
        Assert.Equal("Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", calc.AppId);
        Assert.Null(calc.ExePath);

        var notepad = AppCatalog.ToPin(Apps[4]);
        Assert.Null(notepad.AppId);
        Assert.EndsWith(@"\notepad.exe", notepad.ExePath, StringComparison.OrdinalIgnoreCase); // known folder resolved
        Assert.DoesNotContain("{", notepad.ExePath);
    }
}

public class WidgetFormatTests
{
    [Fact]
    public void Tile_time_follows_the_culture_clock_without_am_pm()
    {
        var t = new DateTime(2026, 12, 16, 14, 5, 0);
        Assert.Equal("2:05", ClockWidget.TileTime(t, CultureInfo.GetCultureInfo("en-US")));
        Assert.Equal("14:05", ClockWidget.TileTime(t, CultureInfo.GetCultureInfo("de-DE")));
    }

    [Fact]
    public void Timer_text_switches_to_hours_past_sixty_minutes()
    {
        Assert.Equal("25:00", NotchWindow.Format(TimeSpan.FromMinutes(25)));
        Assert.Equal("00:07", NotchWindow.Format(TimeSpan.FromSeconds(7)));
        Assert.Equal("1:30:00", NotchWindow.Format(TimeSpan.FromMinutes(90)));
    }

    [Fact]
    public void Battery_glyph_steps_by_tens_and_is_full_near_100()
    {
        Assert.Equal("", StatusWidget.BatteryGlyph(3));
        Assert.Equal("", StatusWidget.BatteryGlyph(57));
        Assert.Equal("", StatusWidget.BatteryGlyph(96));
    }

    [Fact]
    public void Time_left_reads_naturally()
    {
        Assert.Equal("2 h 14 min left", StatusWidget.TimeLeft(2 * 3600 + 14 * 60));
        Assert.Equal("40 min left", StatusWidget.TimeLeft(40 * 60));
        Assert.Equal("", StatusWidget.TimeLeft(-1));
    }

    [Fact]
    public void Settings_from_before_widgets_load_with_everything_on()
    {
        var dir = Path.Combine(Path.GetTempPath(), "quay-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "settings.json");
            File.WriteAllText(path, """{ "Version": 1, "Pins": [], "IconSize": 48 }""");
            var s = new SettingsStore(path).Load();
            Assert.Empty(s.HiddenWidgets);
            Assert.True(s.ShowNotch);
        }
        finally { Directory.Delete(dir, true); }
    }
}

public class NewWidgetTests
{
    private const string MetSample = """
    { "properties": { "timeseries": [
      { "time": "2026-12-16T10:00:00Z", "data": { "instant": { "details": { "air_temperature": 4.2, "relative_humidity": 81.0, "wind_speed": 3.0 } },
        "next_1_hours": { "summary": { "symbol_code": "lightrain" }, "details": { "precipitation_amount": 0.4 } },
        "next_6_hours": { "summary": { "symbol_code": "rain" } } } },
      { "time": "2026-12-16T11:00:00Z", "data": { "instant": { "details": { "air_temperature": 6.0 } },
        "next_1_hours": { "summary": { "symbol_code": "cloudy" } } } },
      { "time": "2026-12-16T12:00:00Z", "data": { "instant": { "details": { "air_temperature": 7.5 } },
        "next_1_hours": { "summary": { "symbol_code": "partlycloudy_day" } }, "next_6_hours": { "summary": { "symbol_code": "partlycloudy_day" } } } },
      { "time": "2026-12-17T12:00:00Z", "data": { "instant": { "details": { "air_temperature": -1.0 } },
        "next_6_hours": { "summary": { "symbol_code": "snow" } } } },
      { "time": "2026-12-17T18:00:00Z", "data": { "instant": { "details": { "air_temperature": -3.5 } },
        "next_6_hours": { "summary": { "symbol_code": "clearsky_night" } } } }
    ] } }
    """;

    [Fact]
    public void Met_forecast_parses_into_now_hours_and_days()
    {
        var r = Quay.Services.WeatherService.Parse(MetSample, new DateTimeOffset(2026, 12, 16, 10, 20, 0, TimeSpan.Zero), TimeZoneInfo.Utc);
        Assert.Equal(4.2, r.Now.TempC);
        Assert.Equal("lightrain", r.Now.Symbol);
        Assert.Equal(0.4, r.Now.RainNextHourMm);
        Assert.Equal(2, r.Hours.Count);
        Assert.Equal(2, r.Days.Count);
        Assert.Equal((4.2, 7.5), (r.Days[0].MinC, r.Days[0].MaxC));
        Assert.Equal("partlycloudy_day", r.Days[0].Symbol); // the midday symbol
        Assert.Equal((-3.5, -1.0), (r.Days[1].MinC, r.Days[1].MaxC));
        Assert.Equal("snow", r.Days[1].Symbol);
    }

    [Fact]
    public void Weather_text_and_units()
    {
        Assert.Equal("Light rain", Quay.Services.WeatherService.Describe("lightrain"));
        Assert.Equal("Partly cloudy", Quay.Services.WeatherService.Describe("partlycloudy_night"));
        Assert.Equal("Thunderstorms", Quay.Services.WeatherService.Describe("heavyrainshowersandthunder_day"));
        Assert.Equal("Snow showers", Quay.Services.WeatherService.Describe("snowshowers_day"));
        Assert.Equal("72°", Quay.Services.WeatherService.Temp(22.2, true));
        Assert.Equal("-4°", Quay.Services.WeatherService.Temp(-3.6, false));
        Assert.Equal("18 km/h", Quay.Services.WeatherService.Wind(5, false));
        Assert.True(Quay.Services.WeatherService.UseFahrenheit("f"));
        Assert.False(Quay.Services.WeatherService.UseFahrenheit("c"));
    }

    [Fact]
    public void Place_results_are_rounded_named_and_deduplicated()
    {
        const string json = """
        [ { "lat": "51.5073219", "lon": "-0.1276474", "name": "London", "display_name": "London, Greater London, England, United Kingdom",
            "address": { "city": "London", "state": "England", "country": "United Kingdom" } },
          { "lat": "51.5074", "lon": "-0.1278", "name": "London", "address": { "state": "England", "country": "United Kingdom" } },
          { "lat": "42.98", "lon": "-81.24", "name": "London", "address": { "state": "Ontario", "country": "Canada" } } ]
        """;
        var places = Quay.Services.WeatherService.ParsePlaces(json);
        Assert.Equal(2, places.Count);
        Assert.Equal("England, United Kingdom", places[0].Detail);
        Assert.Equal(51.51, places[0].Latitude);
        Assert.Equal(-0.13, places[0].Longitude);
        Assert.Equal("Ontario, Canada", places[1].Detail);
    }

    [Fact]
    public void Cpu_load_is_busy_share_of_kernel_plus_user_time()
    {
        // Kernel time includes idle: 100 total ticks, 75 idle → 25% busy.
        Assert.Equal(0.25, Quay.Services.SystemStats.CpuLoad(75, 60, 40), 6);
        Assert.Equal(0, Quay.Services.SystemStats.CpuLoad(0, 0, 0));
        Assert.Equal("1.5 GB", Quay.Services.SystemStats.Bytes(1.5 * 1024 * 1024 * 1024));
        Assert.Equal("512 B", Quay.Services.SystemStats.Bytes(512));
    }

    [Fact]
    public void Every_theme_preset_builds_in_light_and_dark_and_opacity_changes_the_tint()
    {
        foreach (var p in Theme.Presets)
            foreach (bool light in new[] { true, false })
                Assert.Equal(p.Key, Theme.Build(p, 0.5, light).Key);
        var auto = Theme.PresetFor("auto");
        var clear = (System.Windows.Media.LinearGradientBrush)Theme.Build(auto, 0, false).BarFill;
        var frosted = (System.Windows.Media.LinearGradientBrush)Theme.Build(auto, 1, false).BarFill;
        Assert.True(frosted.GradientStops[0].Color.A > clear.GradientStops[0].Color.A);
        Assert.Equal("auto", Theme.PresetFor("no-such-theme").Key);
    }

    [Fact]
    public void Load_colour_goes_green_amber_red()
    {
        Assert.Equal(0x30, SystemWidget.LoadColor(0.1).R);
        Assert.Equal(0xFF, SystemWidget.LoadColor(0.6).R);
        Assert.Equal(0x45, SystemWidget.LoadColor(0.95).G);
    }
}

public class BatchTwoTests
{
    [Fact]
    public void Progress_fractions_at_known_times()
    {
        var c = System.Globalization.CultureInfo.GetCultureInfo("de-DE"); // weeks start on Monday
        var (d, w, m, y) = ProgressWidget.Fractions(new DateTime(2026, 12, 16, 12, 0, 0), c); // Wednesday noon
        Assert.Equal(0.5, d, 6);
        Assert.Equal(2.5 / 7, w, 6);
        Assert.Equal(15.5 / 31, m, 6);
        Assert.Equal((349 + 0.5) / 365, y, 6);
    }

    [Fact]
    public void Week_strip_starts_on_the_culture_first_day_and_uses_iso_week_numbers()
    {
        var de = WeekWidget.Days(new DateTime(2026, 12, 16), System.Globalization.CultureInfo.GetCultureInfo("de-DE"));
        Assert.Equal(new DateTime(2026, 12, 14), de[0]); // Monday
        var us = WeekWidget.Days(new DateTime(2026, 12, 16), System.Globalization.CultureInfo.GetCultureInfo("en-US"));
        Assert.Equal(new DateTime(2026, 12, 13), us[0]); // Sunday
        Assert.Equal(51, WeekWidget.Week(new DateTime(2026, 12, 16)));
        Assert.Equal(53, WeekWidget.Week(new DateTime(2026, 12, 31)));
    }

    [Fact]
    public void World_clock_names_offsets_and_search()
    {
        var tokyo = TimeZoneInfo.FindSystemTimeZoneById("Tokyo Standard Time");
        Assert.Equal("Osaka", WorldClockWidget.Short(tokyo));
        Assert.Equal("Tokyo", WorldClockWidget.LabelFor(tokyo, "tok"));
        var utc = DateTime.UtcNow;
        Assert.Equal("Same time", WorldClockWidget.Offset(TimeZoneInfo.Local, utc));
        Assert.Contains(WorldClockWidget.Search("tokyo"), z => z.Id == "Tokyo Standard Time");
        Assert.Contains(WorldClockWidget.Search("eastern us"), z => z.Id == "Eastern Standard Time");
    }

    [Fact]
    public void Stopwatch_text()
    {
        Assert.Equal("01:05", StopwatchWidget.Format(TimeSpan.FromSeconds(65), false));
        Assert.Equal("01:05.3", StopwatchWidget.Format(TimeSpan.FromMilliseconds(65_300), true));
        Assert.Equal("1:00:00", StopwatchWidget.Format(TimeSpan.FromHours(1), false));
    }
}

public class BackgroundAppsTests
{
    private static readonly Guid ProgramFiles = Guid.Parse("6D809377-6AF0-444B-8957-A3773F02200E");

    [Fact]
    public void Known_folder_paths_resolve_and_plain_paths_pass_through()
    {
        string? Folder(Guid g) => g == ProgramFiles ? @"C:\Program Files" : null;
        Assert.Equal(@"C:\Program Files\Tailscale\tailscale-ipn.exe",
            Quay.Services.BackgroundApps.ResolveKnownFolder(@"{6D809377-6AF0-444B-8957-A3773F02200E}\Tailscale\tailscale-ipn.exe", Folder));
        Assert.Equal(@"C:\Tools\app.exe", Quay.Services.BackgroundApps.ResolveKnownFolder(@"C:\Tools\app.exe", Folder));
        Assert.Null(Quay.Services.BackgroundApps.ResolveKnownFolder(@"{00000000-0000-0000-0000-000000000001}\x.exe", Folder));
    }

    [Fact]
    public void Only_running_apps_are_listed_once_each()
    {
        var records = new[]
        {
            new Quay.Services.BackgroundApps.Record(@"C:\A\a.exe", "A", null),
            new Quay.Services.BackgroundApps.Record(@"c:\a\A.EXE", "A again", null), // same app, second icon
            new Quay.Services.BackgroundApps.Record(@"C:\B\b.exe", "B (not running)", null),
        };
        var running = new Dictionary<string, List<uint>>(StringComparer.OrdinalIgnoreCase) { [@"C:\A\a.exe"] = new() { 10, 11 } };
        var m = Quay.Services.BackgroundApps.Match(records, running, p => p);
        Assert.Single(m);
        Assert.Equal("A", m[0].Record.Tip);
        Assert.Equal(new uint[] { 10, 11 }, m[0].Pids);
    }
}

public class BackgroundAppNameTests
{
    [Fact]
    public void Shared_names_use_the_app_folder()
    {
        Assert.Equal("Discord", Quay.Services.BackgroundApps.FolderName(@"C:\Users\u\AppData\Local\Discord\app-1.0.9200\Discord.exe"));
        Assert.Equal("Pandesh", Quay.Services.BackgroundApps.FolderName(@"C:\Program Files\Pandesh\Pandesh.exe"));
        var apps = new List<Quay.Services.BackgroundApp>
        {
            new("Electron", @"C:\Apps\Pandesh\Pandesh.exe", null, new uint[] { 1 }),
            new("Electron", @"C:\Apps\Notes\bin\notes.exe", null, new uint[] { 2 }),
            new("Claude", @"C:\Apps\Claude\claude.exe", null, new uint[] { 3 }),
        };
        var names = Quay.Services.BackgroundApps.Disambiguate(apps).Select(a => a.Name).ToArray();
        Assert.Equal(new[] { "Pandesh", "Notes", "Claude" }, names);
    }
}

public class DesktopWidgetSettingsTests
{
    [Fact]
    public void Desktop_widget_spots_drop_blanks_and_keep_one_card_per_widget()
    {
        var s = new DockSettings
        {
            DesktopWidgets = new()
            {
                new DesktopWidgetSpot { Key = "weather", X = 10, Y = 20 },
                new DesktopWidgetSpot { Key = "" },
                null!,
                new DesktopWidgetSpot { Key = "weather", X = 99, Y = 99 },
                new DesktopWidgetSpot { Key = "clock", X = -5, Y = 3 },
            },
        };
        s.Clamp();
        Assert.Equal(new[] { "weather", "clock" }, s.DesktopWidgets.Select(d => d.Key));
        Assert.Equal(10, s.DesktopWidgets[0].X);
    }

    [Fact]
    public void Old_settings_without_desktop_widgets_load_empty()
    {
        var s = new DockSettings { DesktopWidgets = null! };
        s.Clamp();
        Assert.Empty(s.DesktopWidgets);
    }
}

public class DesktopCardTests
{
    [Fact]
    public void Old_and_unknown_card_sizes_become_large()
    {
        var s = new DockSettings { DesktopWidgets = new() { new() { Key = "clock" }, new() { Key = "weather", Size = (CardSize)42 }, new() { Key = "todo", Size = CardSize.Small } } };
        s.Clamp();
        Assert.Equal(new[] { CardSize.Large, CardSize.Large, CardSize.Small }, s.DesktopWidgets.Select(d => d.Size));
    }

    [Fact]
    public void A_card_near_another_lines_up_with_it()
    {
        var work = new Quay.Interop.Win32.RECT(0, 0, 2000, 1000);
        var other = new Quay.Interop.Win32.RECT(100, 100, 400, 300);
        var (xs, ys) = DesktopWidgetWindow.SnapLines(200, 150, work, new[] { other }, 12, 16);
        Assert.Equal(412, DesktopWidgetWindow.Pick(405, xs, 14, 16, 20)); // right of it, with the gap
        Assert.Equal(100, DesktopWidgetWindow.Pick(108, ys, 14, 16, 20)); // tops lined up
    }

    [Fact]
    public void A_card_far_from_everything_lands_on_the_grid()
    {
        Assert.Equal(816, DesktopWidgetWindow.Pick(823, new[] { 0, 2000 }, 14, 16, 20));
    }
}

public class ThemePresetTests
{
    [Fact]
    public void Every_theme_has_a_unique_key_and_builds_at_any_gloss()
    {
        Assert.Equal(Theme.Presets.Length, Theme.Presets.Select(p => p.Key).Distinct().Count());
        foreach (var p in Theme.Presets)
            foreach (var gloss in new[] { 0.0, 0.6, 1.0 })
            {
                var t = Theme.Build(p, 0.5, true, gloss);
                Assert.NotNull(t.Gloss);
                Assert.NotNull(t.Rim);
            }
    }

    [Fact]
    public void A_theme_with_its_own_accent_uses_it()
    {
        var neon = Theme.Build(Theme.PresetFor("neon"), 0.5, false);
        Assert.Equal(System.Windows.Media.Color.FromRgb(0x22, 0xD3, 0xEE), ((System.Windows.Media.SolidColorBrush)neon.Accent).Color);
    }

    [Fact]
    public void Old_settings_get_the_default_gloss_and_bad_values_are_clamped()
    {
        var s = new DockSettings { Gloss = double.NaN };
        s.Clamp();
        Assert.Equal(0.6, s.Gloss);
        s.Gloss = 7; s.Clamp();
        Assert.Equal(1, s.Gloss);
    }
}

public class DesktopFirstWidgetTests
{
    [Fact]
    public void A_countdown_date_without_a_year_means_its_next_occurrence()
    {
        var today = new DateTime(2026, 12, 17);
        Assert.Equal(new DateTime(2026, 12, 24), CountdownWidget.ParseDate("2026-12-24", today));
        Assert.Equal(new DateTime(2027, 3, 1), CountdownWidget.ParseDate("2027-03-01", today));
        var past = CountdownWidget.ParseDate("March 3", today);
        Assert.NotNull(past);
        Assert.Equal(2027, past!.Value.Year);
        Assert.Null(CountdownWidget.ParseDate("not a date", today));
        Assert.Null(CountdownWidget.ParseDate("  ", today));
    }

    [Fact]
    public void Countdown_says_today_tomorrow_or_days()
    {
        Assert.Equal("today", CountdownWidget.DaysText(0));
        Assert.Equal("tomorrow", CountdownWidget.DaysText(1));
        Assert.Equal("in 12 days", CountdownWidget.DaysText(12));
    }

    [Fact]
    public void Focus_timer_formats_minutes_and_seconds()
    {
        Assert.Equal("25:00", FocusTimerWidget.Format(TimeSpan.FromMinutes(25)));
        Assert.Equal("90:05", FocusTimerWidget.Format(TimeSpan.FromSeconds(90 * 60 + 5)));
        Assert.Equal("00:09", FocusTimerWidget.Format(TimeSpan.FromSeconds(9.7)));
    }

    [Fact]
    public void New_widget_settings_are_clamped()
    {
        var s = new DockSettings
        {
            AnalogStyle = "weird", FocusMinutes = 0, BreakMinutes = 999, NoteColor = "orange", NoteText = null!,
            PhotoFolder = "  ", PhotoSeconds = 1, ShownWidgets = null!, Countdowns = new() { null!, new CountdownItem { Name = " " } },
        };
        s.Clamp();
        Assert.Equal("classic", s.AnalogStyle);
        Assert.Equal(1, s.FocusMinutes);
        Assert.Equal(60, s.BreakMinutes);
        Assert.Equal("yellow", s.NoteColor);
        Assert.Equal("", s.NoteText);
        Assert.Null(s.PhotoFolder);
        Assert.Equal(5, s.PhotoSeconds);
        Assert.Empty(s.ShownWidgets);
        Assert.Empty(s.Countdowns);
    }

    [Fact]
    public void Photo_frame_finds_only_pictures_and_survives_a_missing_folder()
    {
        var dir = Directory.CreateTempSubdirectory("quay-photos").FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(dir, "a.JPG"), new byte[1]);
            Directory.CreateDirectory(Path.Combine(dir, "sub"));
            File.WriteAllBytes(Path.Combine(dir, "sub", "b.png"), new byte[1]);
            File.WriteAllText(Path.Combine(dir, "notes.txt"), "x");
            var found = PhotoFrameWidget.FindPhotos(dir).Select(Path.GetFileName).OrderBy(n => n).ToList();
            Assert.Equal(new[] { "a.JPG", "b.png" }, found);
            Assert.Empty(PhotoFrameWidget.FindPhotos(Path.Combine(dir, "missing")));
            Assert.Null(PhotoFrameWidget.Load(Path.Combine(dir, "a.JPG"), 100)); // not a real image: no crash
        }
        finally { Directory.Delete(dir, true); }
    }
}

public class StorePinTests
{
    private const string WhatsAppExe = @"C:\Program Files\WindowsApps\5319275A.WhatsAppDesktop_2.2647.101.0_x64__cv1g1gvanyjgm\WhatsApp.Root.exe";

    [Fact]
    public void The_package_family_comes_from_the_install_folder()
    {
        Assert.Equal("5319275A.WhatsAppDesktop_cv1g1gvanyjgm", DockModel.PackageFamilyFromPath(WhatsAppExe));
        Assert.Equal("Microsoft.ScreenSketch_8wekyb3d8bbwe",
            DockModel.PackageFamilyFromPath(@"C:\Program Files\WindowsApps\Microsoft.ScreenSketch_11.2610.23.0_x64__8wekyb3d8bbwe\SnippingTool\SnippingTool.exe"));
        Assert.Null(DockModel.PackageFamilyFromPath(@"C:\Program Files\Google\Chrome\Application\chrome.exe"));
        Assert.Null(DockModel.PackageFamilyFromPath(null));
    }

    [Fact]
    public void A_store_app_pinned_as_its_exe_becomes_its_start_entry()
    {
        var pins = new List<PinnedApp>
        {
            new() { Name = "WhatsApp.Root", Launch = WhatsAppExe, ExePath = WhatsAppExe },
            new() { Name = "Chrome", Launch = @"C:\x\chrome.lnk", ExePath = @"C:\Program Files\Google\Chrome\Application\chrome.exe" },
        };
        var apps = new List<(string, string)> { ("WhatsApp", "5319275A.WhatsAppDesktop_cv1g1gvanyjgm!App"), ("Other", "Some.App_123!App") };
        Assert.True(DockModel.RepairStorePins(pins, apps));
        Assert.Equal("WhatsApp", pins[0].Name);
        Assert.Equal("5319275A.WhatsAppDesktop_cv1g1gvanyjgm!App", pins[0].AppId);
        Assert.Equal(@"shell:AppsFolder\5319275A.WhatsAppDesktop_cv1g1gvanyjgm!App", pins[0].Launch);
        Assert.Equal("Chrome", pins[1].Name); // classic apps untouched
        Assert.False(DockModel.RepairStorePins(pins, apps)); // already repaired
    }

    [Fact]
    public void A_package_with_several_apps_picks_the_one_named_like_the_exe()
    {
        const string exe = @"C:\Program Files\WindowsApps\Microsoft.WindowsTerminal_1.25.3131.0_x64__8wekyb3d8bbwe\WindowsTerminal.exe";
        var pins = new List<PinnedApp> { new() { Name = "Windows Terminal Host", Launch = exe, ExePath = exe } };
        var apps = new List<(string, string)> { ("Terminal Preview", "Microsoft.WindowsTerminal_8wekyb3d8bbwe!Preview"), ("Terminal", "Microsoft.WindowsTerminal_8wekyb3d8bbwe!WindowsTerminal") };
        DockModel.RepairStorePins(pins, apps);
        Assert.Equal("Terminal", pins[0].Name);
    }

    [Fact]
    public void Icons_come_from_the_shortcut_then_the_start_entry_then_the_exe()
    {
        var item = new DockItem { Key = "k", Name = "Gmail", AppId = "Chrome._crx_abc", ExePath = @"C:\chrome.exe" };
        Assert.Equal(new[] { @"shell:AppsFolder\Chrome._crx_abc", @"C:\chrome.exe" }, item.IconSources());
    }
}
