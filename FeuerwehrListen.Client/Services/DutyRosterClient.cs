using System.Net.Http.Json;
using FeuerwehrListen.Client.Models;

namespace FeuerwehrListen.Client.Services;

/// <summary>Haelt den zuletzt gelesenen Dienstplan fuer den EFD-Kasten der Startseiten.</summary>
public sealed class DutyRosterClient
{
    private readonly HttpClient _http;

    public DutyRosterClient(HttpClient http) => _http = http;

    /// <summary>Zuletzt gelesener Dienstplan.</summary>
    public DutyRosterDto? Duty { get; private set; }

    /// <summary>Liest den Dienstplan neu; false, wenn das nicht gelang (dann bleibt der letzte Stand).</summary>
    /// <param name="fresh">Direkt bei OneDrive nachfragen statt den Zwischenstand des Servers zu nehmen.</param>
    public async Task<bool> LoadDutyAsync(bool fresh)
    {
        try
        {
            Duty = await _http.GetFromJsonAsync<DutyRosterDto>("client-api/duty-roster" + (fresh ? "?fresh=true" : ""));
            return Duty is { Available: true, Failed: false };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException) { return false; }
    }
}
