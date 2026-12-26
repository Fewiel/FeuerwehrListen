using System.Globalization;
using System.Text.Json;
using FeuerwehrListen.Client.Models;

namespace FeuerwehrListen.Services;

/// <summary>
/// Wasserstaende aus dem Hochwasserportal NRW. Eine Datei enthaelt den letzten Wert aller Pegel; welche
/// gezeigt werden, steht im Inhaltspaket. Schlaegt der Abruf fehl, gibt es bewusst keine alten Werte.
/// </summary>
public sealed class GaugeService
{
    private const string Url = "https://www.hochwasserportal.nrw/data/internet/layers/10/index.json";
    private const int MaxBytes = 10 * 1024 * 1024;
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(1);

    private readonly IHttpClientFactory _http;
    private readonly ILogger<GaugeService> _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private GaugeReadings? _state;
    private DateTimeOffset _nextCheck;

    public GaugeService(IHttpClientFactory http, ILogger<GaugeService> logger)
    {
        _http = http;
        _logger = logger;
    }

    /// <summary>Letzte Werte der genannten Pegel; null, wenn das Portal gerade nicht erreichbar ist.</summary>
    public async Task<GaugeReadings?> GetAsync(IReadOnlySet<string> stations)
    {
        await _lock.WaitAsync();
        try
        {
            var now = DateTimeOffset.UtcNow;
            if (now >= _nextCheck)
            {
                try
                {
                    using var client = _http.CreateClient();
                    client.Timeout = TimeSpan.FromSeconds(15);
                    client.MaxResponseContentBufferSize = MaxBytes;
                    _state = new GaugeReadings(now, Parse(await client.GetStringAsync(Url)));
                    _nextCheck = now + CacheTtl;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning("Pegelstaende nicht abrufbar: {Message}", ex.Message);
                    _state = null;
                    _nextCheck = now + RetryDelay;
                }
            }
            return _state is null ? null : _state with { Gauges = _state.Gauges.Where(g => stations.Contains(g.Station)).ToList() };
        }
        finally { _lock.Release(); }
    }

    public static List<GaugeReading> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) throw new FormatException("Unerwarteter Aufbau der Pegeldatei.");
        var gauges = new List<GaugeReading>();
        foreach (var entry in doc.RootElement.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object))
        {
            var station = Text(entry, "station_no");
            var value = Text(entry, "ts_value");
            if (station.Length == 0 || !double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) continue;
            var unit = Text(entry, "ts_unitsymbol");
            gauges.Add(new GaugeReading(station, value.Replace('.', ','), unit.Length > 0 ? unit : Text(entry, "ts_unit"),
                DateTimeOffset.TryParse(Text(entry, "timestamp"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ? time : null));
        }
        return gauges;
    }

    private static string Text(JsonElement entry, string name) =>
        entry.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.String or JsonValueKind.Number ? value.ToString().Trim() : "";
}
