using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using Quay.Core;

namespace Quay.Services;

internal sealed record WeatherNow(double TempC, string Symbol, double Humidity, double WindMs, double? RainNextHourMm);
internal sealed record HourForecast(DateTimeOffset Time, double TempC, string Symbol);
internal sealed record DayForecast(DateOnly Day, double MinC, double MaxC, string Symbol);
internal sealed record WeatherReport(WeatherNow Now, IReadOnlyList<HourForecast> Hours, IReadOnlyList<DayForecast> Days, DateTimeOffset Fetched);
internal sealed record PlaceResult(string Name, string Detail, double Latitude, double Longitude);

/// <summary>
/// Forecasts from MET Norway (api.met.no: free, commercial use allowed, CC BY 4.0, credit shown in the panel) and
/// place search from OpenStreetMap Nominatim (one request per explicit search, as its usage policy asks).
/// Coordinates are rounded to two decimals (about 1 km) before they leave the PC.
/// </summary>
internal static class WeatherService
{
    // Both services ask for an identifying User-Agent. Before a Store release, add the publisher's site or
    // contact address here (for example "Quay/1.0 +https://example.com/quay"), as their terms require.
    private const string UserAgent = "Quay/0.1 (Windows dock; weather widget)";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return http;
    }

    public static double Round(double coordinate) => Math.Round(coordinate, 2);

    public static async Task<(WeatherReport Report, DateTimeOffset NextAllowed)> FetchAsync(double lat, double lon, CancellationToken ct = default)
    {
        string url = string.Create(CultureInfo.InvariantCulture,
            $"https://api.met.no/weatherapi/locationforecast/2.0/compact?lat={Round(lat):0.##}&lon={Round(lon):0.##}");
        using var response = await Http.GetAsync(url, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        string json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        // MET asks clients not to fetch again before the Expires time it sends.
        var expires = response.Content.Headers.Expires ?? DateTimeOffset.UtcNow.AddMinutes(30);
        return (Parse(json, DateTimeOffset.UtcNow, TimeZoneInfo.Local), expires);
    }

    /// <summary>Turns MET's compact time series into now, the next hours, and per-day highs and lows.</summary>
    internal static WeatherReport Parse(string json, DateTimeOffset now, TimeZoneInfo zone)
    {
        using var doc = JsonDocument.Parse(json);
        var series = doc.RootElement.GetProperty("properties").GetProperty("timeseries");
        var points = new List<(DateTimeOffset Time, double Temp, double Humidity, double Wind, string? Sym1, string? Sym6, string? Sym12, double? Rain1)>();
        foreach (var e in series.EnumerateArray())
        {
            var time = DateTimeOffset.Parse(e.GetProperty("time").GetString()!, CultureInfo.InvariantCulture);
            var data = e.GetProperty("data");
            var d = data.GetProperty("instant").GetProperty("details");
            points.Add((time,
                d.GetProperty("air_temperature").GetDouble(),
                d.TryGetProperty("relative_humidity", out var h) ? h.GetDouble() : double.NaN,
                d.TryGetProperty("wind_speed", out var w) ? w.GetDouble() : double.NaN,
                Symbol(data, "next_1_hours"), Symbol(data, "next_6_hours"), Symbol(data, "next_12_hours"),
                data.TryGetProperty("next_1_hours", out var n1) && n1.TryGetProperty("details", out var nd) && nd.TryGetProperty("precipitation_amount", out var pa) ? pa.GetDouble() : null));
        }
        if (points.Count == 0) throw new InvalidDataException("The forecast had no data points.");

        // "Now" is the latest point that is not in the future (the series starts at the current hour).
        var current = points.LastOrDefault(p => p.Time <= now);
        if (current.Time == default) current = points[0];
        var nowReport = new WeatherNow(current.Temp, current.Sym1 ?? current.Sym6 ?? current.Sym12 ?? "cloudy",
            current.Humidity, current.Wind, current.Rain1);

        var hours = points.Where(p => p.Time > current.Time && p.Sym1 is not null && p.Time - current.Time <= TimeSpan.FromHours(24))
            .Take(12).Select(p => new HourForecast(p.Time, p.Temp, p.Sym1!)).ToList();

        var days = points
            .GroupBy(p => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(p.Time, zone).DateTime))
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                // The day's symbol: the one covering midday if there is one, else the most common.
                var noon = g.OrderBy(p => Math.Abs(TimeZoneInfo.ConvertTime(p.Time, zone).Hour - 12)).First();
                string sym = noon.Sym6 ?? noon.Sym1 ?? noon.Sym12
                    ?? g.Select(p => p.Sym6 ?? p.Sym1 ?? p.Sym12).Where(s => s is not null).GroupBy(s => s).OrderByDescending(s => s.Count()).Select(s => s.Key).FirstOrDefault()
                    ?? "cloudy";
                return new DayForecast(g.Key, g.Min(p => p.Temp), g.Max(p => p.Temp), sym);
            })
            .Take(7).ToList();

        return new WeatherReport(nowReport, hours, days, now);
    }

    private static string? Symbol(JsonElement data, string period) =>
        data.TryGetProperty(period, out var p) && p.TryGetProperty("summary", out var s) && s.TryGetProperty("symbol_code", out var c) ? c.GetString() : null;

    // ---------------------------------------------------------------- places

    public static async Task<List<PlaceResult>> SearchAsync(string query, CancellationToken ct = default)
    {
        string lang = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        string url = $"https://nominatim.openstreetmap.org/search?format=jsonv2&addressdetails=1&limit=6&accept-language={lang}&q={Uri.EscapeDataString(query.Trim())}";
        string json = await Http.GetStringAsync(url, ct).ConfigureAwait(false);
        return ParsePlaces(json);
    }

    internal static List<PlaceResult> ParsePlaces(string json)
    {
        var results = new List<PlaceResult>();
        using var doc = JsonDocument.Parse(json);
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            if (!double.TryParse(e.GetProperty("lat").GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double lat)
                || !double.TryParse(e.GetProperty("lon").GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double lon)) continue;
            string name = e.TryGetProperty("name", out var n) && !string.IsNullOrWhiteSpace(n.GetString()) ? n.GetString()! : "";
            string region = "", country = "";
            if (e.TryGetProperty("address", out var a))
            {
                region = Get(a, "state") ?? Get(a, "county") ?? Get(a, "region") ?? "";
                country = Get(a, "country") ?? "";
                if (name.Length == 0) name = Get(a, "city") ?? Get(a, "town") ?? Get(a, "village") ?? "";
            }
            if (name.Length == 0) name = (e.TryGetProperty("display_name", out var dn) ? dn.GetString() : null)?.Split(',')[0] ?? "Unknown place";
            string detail = string.Join(", ", new[] { region, country }.Where(s => s.Length > 0 && s != name));
            if (results.Any(r => r.Name == name && r.Detail == detail)) continue; // the same town as a city and a boundary
            results.Add(new PlaceResult(name, detail, Round(lat), Round(lon)));
        }
        return results;
    }

    /// <summary>A short name for a coordinate, for "Use my location".</summary>
    public static async Task<string?> NameForAsync(double lat, double lon, CancellationToken ct = default)
    {
        string lang = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        string url = string.Create(CultureInfo.InvariantCulture,
            $"https://nominatim.openstreetmap.org/reverse?format=jsonv2&zoom=10&accept-language={lang}&lat={Round(lat):0.##}&lon={Round(lon):0.##}");
        try
        {
            using var doc = JsonDocument.Parse(await Http.GetStringAsync(url, ct).ConfigureAwait(false));
            if (doc.RootElement.TryGetProperty("address", out var a))
                return Get(a, "city") ?? Get(a, "town") ?? Get(a, "village") ?? Get(a, "municipality") ?? Get(a, "county");
        }
        catch (Exception ex) { Log.Error("Reverse geocoding failed", ex); }
        return null;
    }

    private static string? Get(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString() : null;

    /// <summary>Asks Windows for the position (Windows shows its own location prompt). Null when denied or off.</summary>
    public static async Task<(double Lat, double Lon)?> LocateAsync()
    {
        try
        {
            var access = await Windows.Devices.Geolocation.Geolocator.RequestAccessAsync();
            if (access != Windows.Devices.Geolocation.GeolocationAccessStatus.Allowed) return null;
            var locator = new Windows.Devices.Geolocation.Geolocator { DesiredAccuracy = Windows.Devices.Geolocation.PositionAccuracy.Default };
            var pos = await locator.GetGeopositionAsync(TimeSpan.FromMinutes(30), TimeSpan.FromSeconds(10));
            return (pos.Coordinate.Point.Position.Latitude, pos.Coordinate.Point.Position.Longitude);
        }
        catch (Exception ex)
        {
            Log.Error("Location lookup failed", ex);
            return null;
        }
    }

    // ---------------------------------------------------------------- presentation

    /// <summary>MET symbol code to a short description, ignoring the _day / _night / _polartwilight suffix.</summary>
    public static string Describe(string symbol)
    {
        string s = Base(symbol);
        return s switch
        {
            "clearsky" => "Clear",
            "fair" => "Mostly clear",
            "partlycloudy" => "Partly cloudy",
            "cloudy" => "Cloudy",
            "fog" => "Fog",
            _ when s.Contains("thunder") => "Thunderstorms",
            _ when s.Contains("sleet") => s.Contains("showers") ? "Sleet showers" : "Sleet",
            _ when s.Contains("snow") => s.StartsWith("light") ? "Light snow" : s.StartsWith("heavy") ? "Heavy snow" : s.Contains("showers") ? "Snow showers" : "Snow",
            _ when s.Contains("rain") => s.StartsWith("light") ? "Light rain" : s.StartsWith("heavy") ? "Heavy rain" : s.Contains("showers") ? "Showers" : "Rain",
            _ => "Cloudy",
        };
    }

    public static string Base(string symbol)
    {
        int i = symbol.IndexOf('_');
        return i < 0 ? symbol : symbol[..i];
    }

    public static bool IsNight(string symbol) => symbol.EndsWith("_night", StringComparison.Ordinal);

    /// <summary>Fahrenheit for "f", or for "auto" in regions that use it (the US and a few others).</summary>
    public static bool UseFahrenheit(string unit) => unit == "f" || (unit == "auto" && !RegionInfo.CurrentRegion.IsMetric);

    public static string Temp(double celsius, bool fahrenheit) =>
        $"{Math.Round(fahrenheit ? celsius * 9 / 5 + 32 : celsius):0}°";

    public static string Wind(double ms, bool imperial) =>
        double.IsNaN(ms) ? "–" : imperial ? $"{Math.Round(ms * 2.23694):0} mph" : $"{Math.Round(ms * 3.6):0} km/h";
}
