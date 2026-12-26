using FeuerwehrListen.Client.Models;

namespace FeuerwehrListen.Services;

/// <summary>
/// Karten des Graslandfeuerindex (Deutscher Wetterdienst): heute und die vier Folgetage. Den Index gibt es
/// nur als Karte, nicht als Zahl je Ort. Der Server haelt sie vor, damit nicht jeder Browser beim DWD abruft
/// und die letzte Fassung auch bei einer Stoerung dort sichtbar bleibt.
/// </summary>
public sealed class FireIndexService
{
    public const int Days = 4;
    private const string Url = "https://www.wettergefahren.de/DWD/warnungen/agrar/glfi/";
    private const int MaxBytes = 2 * 1024 * 1024;
    private static readonly TimeSpan CacheTtl = TimeSpan.FromHours(1);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(1);

    private readonly IHttpClientFactory _http;
    private readonly ILogger<FireIndexService> _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private (List<byte[]> Maps, DateTimeOffset Issued) _state = (new(), default);
    private DateTimeOffset _nextCheck;

    public FireIndexService(IHttpClientFactory http, ILogger<FireIndexService> logger)
    {
        _http = http;
        _logger = logger;
    }

    /// <summary>Stand und Anzahl der Karten; null, wenn noch nie eine abrufbar war.</summary>
    public async Task<FireIndexInfo?> GetAsync()
    {
        var (maps, issued) = await LoadAsync();
        return maps.Count == 0 ? null : new FireIndexInfo(issued, maps.Count);
    }

    /// <summary>Karte als PNG, 0 = heute.</summary>
    public async Task<byte[]?> MapAsync(int day) => (await LoadAsync()).Maps.ElementAtOrDefault(day);

    private async Task<(List<byte[]> Maps, DateTimeOffset Issued)> LoadAsync()
    {
        await _lock.WaitAsync();
        try
        {
            if (DateTimeOffset.UtcNow < _nextCheck) return _state;
            try
            {
                using var client = _http.CreateClient();
                client.Timeout = TimeSpan.FromSeconds(10);
                client.MaxResponseContentBufferSize = MaxBytes;
                var maps = await Task.WhenAll(Enumerable.Range(0, Days + 1).Select(day => DownloadAsync(client, day)));
                _state = (maps.Select(m => m.Png).ToList(), maps[0].Issued);
                _nextCheck = DateTimeOffset.UtcNow + CacheTtl;
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Graslandfeuerindex nicht abrufbar: {Message}", ex.Message);
                _nextCheck = DateTimeOffset.UtcNow + RetryDelay;
            }
            return _state;
        }
        finally { _lock.Release(); }
    }

    private static async Task<(byte[] Png, DateTimeOffset Issued)> DownloadAsync(HttpClient client, int day)
    {
        using var response = await client.GetAsync(Url + FileName(day));
        response.EnsureSuccessStatusCode();
        var png = await response.Content.ReadAsByteArrayAsync();
        // Eine Fehlerseite mit Status 200 soll die letzte gute Karte nicht ersetzen.
        if (!IsPng(png)) throw new FormatException("Die Antwort ist kein PNG-Bild.");
        return (png, response.Content.Headers.LastModified ?? DateTimeOffset.UtcNow);
    }

    public static string FileName(int day) => day == 0 ? "glfi_stationen.png" : $"glfi_stationen{day}kl.png";

    public static bool IsPng(ReadOnlySpan<byte> data) => data.StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47 });
}
