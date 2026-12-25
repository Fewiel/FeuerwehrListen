using System.Net.Http.Json;
using FeuerwehrListen.Client.Models;

namespace FeuerwehrListen.Client.Services;

/// <summary>
/// Laedt die Inhalte der Fuehrungshilfen einmal je Sitzung. Danach laeuft das Blaettern ohne weitere
/// Anfragen - an der Einsatzstelle ist das Netz oft schlecht.
/// </summary>
public sealed class CommandAidService
{
    private readonly HttpClient _http;
    private CommandAidContent? _content;

    public CommandAidService(HttpClient http) => _http = http;

    public async Task<CommandAidContent> GetAsync() =>
        _content ??= await _http.GetFromJsonAsync<CommandAidContent>("client-api/command-aid") ?? throw new InvalidOperationException();

    /// <summary>Wind der naechsten Stunden; leer, wenn es keine Vorhersage gibt.</summary>
    public async Task<List<WindHour>> GetWindAsync()
    {
        try { return await _http.GetFromJsonAsync<List<WindHour>>("client-api/command-aid/wind") ?? new(); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException) { return new(); }
    }

    // Weg durch die Seiten, damit "Zurueck" auch nach einem Sprung (Checkliste -> andere Seite) stimmt.
    private readonly List<string> _trail = new();

    /// <summary>Id der vorigen Seite; null, wenn davor das Hauptmenue oder nichts war.</summary>
    public string? Previous => _trail.Count > 1 ? _trail[^2] : null;

    /// <summary>Merkt sich die geoeffnete Seite; null = Hauptmenue.</summary>
    public void Visit(string? id)
    {
        if (id == null) { _trail.Clear(); return; }
        var known = _trail.IndexOf(id);
        if (known >= 0) _trail.RemoveRange(known + 1, _trail.Count - known - 1);
        else _trail.Add(id);
    }

    public static string FileUrl(string name) => "/client-api/command-aid/files/" + Uri.EscapeDataString(name);
}
