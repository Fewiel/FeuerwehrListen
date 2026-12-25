using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using FeuerwehrListen.Client.Models;

namespace FeuerwehrListen.Services;

/// <summary>
/// Windvorhersage des Deutschen Wetterdienstes (MOSMIX_L, eine Datei je Station) fuer die Karte der
/// Fuehrungshilfen. Der Umweg ueber den Server ist noetig, weil der DWD Browserabrufe von fremden
/// Seiten nicht zulaesst. Ohne Verbindung gilt die letzte Vorhersage weiter, sie reicht 10 Tage.
/// </summary>
public sealed class WindForecastService
{
    private const string Url = "https://opendata.dwd.de/weather/local_forecasts/mos/MOSMIX_L/single_stations/{0}/kml/MOSMIX_L_LATEST_{0}.kmz";
    private const int MaxBytes = 5 * 1024 * 1024;
    /// <summary>So weit im Voraus bekommt der Browser Werte - er kommt damit auch durch ein Funkloch.</summary>
    private static readonly TimeSpan Ahead = TimeSpan.FromHours(12);
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(1);

    private readonly IHttpClientFactory _http;
    private readonly ILogger<WindForecastService> _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private (string Station, List<WindHour> Hours, DateTimeOffset NextCheck) _state = ("", new(), DateTimeOffset.MinValue);

    public WindForecastService(IHttpClientFactory http, ILogger<WindForecastService> logger)
    {
        _http = http;
        _logger = logger;
    }

    public async Task<List<WindHour>> GetAsync(string station)
    {
        await _lock.WaitAsync();
        try
        {
            var now = DateTimeOffset.UtcNow;
            if (_state.Station != station || now >= _state.NextCheck)
            {
                try { _state = (station, Parse(await DownloadAsync(station)), now + CacheTtl); }
                catch (Exception ex)
                {
                    _logger.LogWarning("Windvorhersage fuer {Station} nicht abrufbar: {Message}", station, ex.Message);
                    _state = (station, _state.Station == station ? _state.Hours : new(), now + RetryDelay);
                }
            }
            return _state.Hours.Where(h => h.Time > now.AddHours(-1) && h.Time < now + Ahead).ToList();
        }
        finally { _lock.Release(); }
    }

    private async Task<string> DownloadAsync(string station)
    {
        using var client = _http.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(10);
        client.MaxResponseContentBufferSize = MaxBytes;
        using var zip = new ZipArchive(new MemoryStream(await client.GetByteArrayAsync(string.Format(Url, station))));
        using var reader = new StreamReader(zip.Entries.First().Open(), Encoding.Latin1);
        return await reader.ReadToEndAsync();
    }

    /// <summary>DD = Windrichtung in Grad, FF = Wind und FX1 = Boeen in m/s; "-" = kein Wert.</summary>
    public static List<WindHour> Parse(string kml)
    {
        var times = Regex.Matches(kml, "<dwd:TimeStep>(.*?)</dwd:TimeStep>").Select(m => DateTimeOffset.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).ToList();
        var from = Values(kml, "DD");
        var speed = Values(kml, "FF");
        var gusts = Values(kml, "FX1");
        if (times.Count == 0 || from.Count != times.Count) throw new FormatException("Unerwarteter Aufbau der Vorhersage.");
        return times.Select((time, i) => (Time: time, Index: i)).Where(t => from[t.Index] != null)
            .Select(t => new WindHour(t.Time, (int)Math.Round(from[t.Index]!.Value) % 360, Kmh(speed, t.Index), Kmh(gusts, t.Index))).ToList();
    }

    private static int? Kmh(List<double?> values, int index) => index < values.Count && values[index] is { } v ? (int)Math.Round(v * 3.6) : null;

    private static List<double?> Values(string kml, string element)
    {
        var match = Regex.Match(kml, $"elementName=\"{element}\"[^>]*>\\s*<dwd:value>(.*?)</dwd:value>", RegexOptions.Singleline);
        return match.Groups[1].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(v => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : (double?)null).ToList();
    }
}
