using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using FeuerwehrListen.Models;

namespace FeuerwehrListen.Services;

/// <summary>
/// Laedt den Dienstplan des Einsatzfuehrungsdienstes aus einer freigegebenen OneDrive-Datei und
/// haelt ihn im Speicher. Ist OneDrive nicht erreichbar, bleibt der letzte Stand gueltig - die
/// Oberflaeche zeigt dann, von wann er ist.
/// </summary>
public sealed class DutyRosterService
{
    private const long MaxFileBytes = 10 * 1024 * 1024;
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(10);
    /// <summary>Nach einem Fehler nicht bei jedem Aufruf erneut auf OneDrive warten.</summary>
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(1);
    /// <summary>Oeffnen mehrere gleichzeitig das Hauptmenue, reicht eine Abfrage fuer alle.</summary>
    private static readonly TimeSpan FreshTtl = TimeSpan.FromSeconds(10);
    private static readonly string[] AllowedHosts = { "1drv.ms", "onedrive.live.com" };

    private readonly SettingsService _settings;
    private readonly IHttpClientFactory _http;
    private readonly ILogger<DutyRosterService> _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private State? _state;

    public DutyRosterService(SettingsService settings, IHttpClientFactory http, ILogger<DutyRosterService> logger)
    {
        _settings = settings;
        _http = http;
        _logger = logger;
    }

    /// <param name="Roster">null = es konnte noch nie geladen werden.</param>
    /// <param name="Failed">Der letzte Abruf ist fehlgeschlagen, Roster ist ggf. veraltet.</param>
    public sealed record State(string Url, DutyRoster? Roster, DateTime? LoadedAt, DateTime CheckedAt, bool Failed);

    /// <summary>Ohne hinterlegten Link ist der Bereich ausgeschaltet.</summary>
    public static bool IsConfigured(SettingsService settings) => !string.IsNullOrWhiteSpace(settings.GetSetting(SettingKeys.DutyRosterUrl));

    /// <param name="fresh">true = bei OneDrive nachfragen, auch wenn der letzte Stand noch jung ist.</param>
    public async Task<State> GetAsync(bool fresh = false)
    {
        var url = (_settings.GetSetting(SettingKeys.DutyRosterUrl) ?? "").Trim();
        if (Current(url, fresh) is { } current) return current;

        await _lock.WaitAsync();
        try
        {
            if (Current(url, fresh) is { } loaded) return loaded;
            var last = _state?.Url == url ? _state : null;
            try
            {
                var roster = await LoadAsync(url);
                _state = new State(url, roster, DateTime.Now, DateTime.Now, false);
            }
            catch (Exception ex)
            {
                // Nur die Meldung: der Freigabe-Link gehoert nicht ins Log.
                _logger.LogWarning("Dienstplan nicht abrufbar: {Message}", ex.Message);
                _state = new State(url, last?.Roster, last?.LoadedAt, DateTime.Now, true);
            }
            return _state;
        }
        finally { _lock.Release(); }
    }

    /// <summary>Fuer "Dienstplan testen" in den Einstellungen: laedt den Link ohne Zwischenspeicher.</summary>
    public async Task<(bool Ok, string Message)> TestAsync(string? url)
    {
        try
        {
            var roster = await LoadAsync((url ?? "").Trim());
            var now = DateTime.Now;
            if (!roster.HasMonth(now)) return (false, $"Datei gelesen, aber es gibt kein Blatt für den laufenden Monat ({now:MM/yyyy}).");
            var shift = roster.ShiftAt(now);
            if (shift == null) return (false, "Datei gelesen, aber für jetzt wurde kein Zeitbereich gefunden.");
            return (true, $"Dienstplan gelesen. Jetzt im Dienst: {shift.Person ?? "niemand eingetragen"}.");
        }
        catch (InvalidDataException ex) { return (false, ex.Message); }
        catch (Exception) { return (false, "Der Dienstplan konnte nicht geladen werden."); }
    }

    private State? Current(string url, bool fresh)
    {
        var s = _state;
        return s != null && s.Url == url && DateTime.Now - s.CheckedAt < (fresh ? FreshTtl : s.Failed ? RetryDelay : CacheTtl) ? s : null;
    }

    private async Task<DutyRoster> LoadAsync(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || !AllowedHosts.Contains(uri.Host))
            throw new InvalidDataException("Bitte einen Freigabe-Link von OneDrive eintragen (https://1drv.ms/…).");
        return new DutyRoster(XlsxReader.Read(await DownloadAsync(url)));
    }

    /// <summary>
    /// Holt eine per Link freigegebene Datei ohne Anmeldung. OneDrive stellt Besuchern dafuer ein
    /// kurzlebiges "Badger"-Token aus, so wie es die OneDrive-Webseite selbst nutzt. Der Weg ist
    /// von Microsoft nicht dokumentiert und kann sich aendern - Fehler sind deshalb eingeplant.
    /// </summary>
    private async Task<byte[]> DownloadAsync(string shareUrl)
    {
        using var client = _http.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(20);
        client.MaxResponseContentBufferSize = MaxFileBytes;

        const string appId = "5cbed6ac-a083-4e14-b191-b4ba07653de2";
        using var tokenRequest = new HttpRequestMessage(HttpMethod.Post, "https://api-badgerp.svc.ms/v1.0/token") { Content = JsonContent.Create(new { appId }) };
        tokenRequest.Headers.Add("AppId", appId);
        var token = await ReadStringAsync(client, tokenRequest, "token");

        var shareId = "u!" + Convert.ToBase64String(Encoding.UTF8.GetBytes(shareUrl)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        using var itemRequest = new HttpRequestMessage(HttpMethod.Get, $"https://my.microsoftpersonalcontent.com/_api/v2.0/shares/{shareId}/driveitem");
        itemRequest.Headers.Authorization = new AuthenticationHeaderValue("Badger", token);
        itemRequest.Headers.Add("Prefer", "autoredeem");
        return await client.GetByteArrayAsync(await ReadStringAsync(client, itemRequest, "@content.downloadUrl"));
    }

    private static async Task<string> ReadStringAsync(HttpClient client, HttpRequestMessage request, string property)
    {
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.TryGetProperty(property, out var value) && value.GetString() is { Length: > 0 } text
            ? text : throw new HttpRequestException($"OneDrive-Antwort ohne \"{property}\"");
    }
}
