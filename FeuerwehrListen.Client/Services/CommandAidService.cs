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

    /// <summary>Zuletzt gelesener Dienstplan fuer das Hauptmenue.</summary>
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

    private List<TacticalSignGroup>? _signs;

    /// <summary>Taktische Zeichen der Lagedarstellung, einmal je Sitzung geladen.</summary>
    public async Task<List<TacticalSignGroup>> GetSignsAsync() =>
        _signs ??= await _http.GetFromJsonAsync<List<TacticalSignGroup>>(SignsUrl) ?? throw new InvalidOperationException();

    /// <summary>Dieselbe Adresse benutzt command-map.js.</summary>
    public const string SignsUrl = "taktische-zeichen.json?v=1";

    private Task<RoadNetwork>? _roads;
    private Task<Terrain>? _terrain;
    private TruckNetwork? _truckRoads;

    private async Task<RoadNetwork> GetRoadsAsync(CommandAidTerrain terrain)
    {
        try { return await (_roads ??= LoadAsync()); }
        catch { _roads = null; throw; }

        async Task<RoadNetwork> LoadAsync() 
        {
            var file = await _http.GetByteArrayAsync(FileUrl(terrain.Roads).TrimStart('/'));
            return TerrainReader.Read(() => RoadNetwork.Parse(file));
        }
    }

    /// <summary>Strassen, die ein Loeschfahrzeug befahren kann, einmal je Sitzung geladen.</summary>
    public async Task<TruckNetwork> GetTruckRoadsAsync(CommandAidTerrain terrain)
    {
        var roads = await GetRoadsAsync(terrain);
        return _truckRoads ??= TerrainReader.Read(() => TruckNetwork.From(roads));
    }

    /// <summary>Wegenetz und Hoehen, einmal je Sitzung geladen.</summary>
    public async Task<Terrain> GetTerrainAsync(CommandAidTerrain terrain)
    {
        try { return await (_terrain ??= LoadTerrainAsync(terrain)); }
        catch { _terrain = null; throw; }
    }

    private async Task<Terrain> LoadTerrainAsync(CommandAidTerrain terrain)
    {
        var roads = GetRoadsAsync(terrain);
        var heights = _http.GetByteArrayAsync(FileUrl(terrain.Heights).TrimStart('/'));
        var network = await roads;
        var file = await heights;
        return new(network, TerrainReader.Read(() => new Elevation(file)));
    }

    /// <summary>Stand der Karten zum Graslandfeuerindex; null, wenn gerade keine abrufbar sind.</summary>
    public async Task<FireIndexInfo?> GetFireIndexAsync()
    {
        try { return await _http.GetFromJsonAsync<FireIndexInfo?>("client-api/command-aid/fire-index"); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException) { return null; }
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

    /// <summary>Pegelstaende; null, wenn sie gerade nicht abrufbar sind.</summary>
    public async Task<GaugeReadings?> GetGaugesAsync()
    {
        try { return await _http.GetFromJsonAsync<GaugeReadings?>("client-api/command-aid/gauges"); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException) { return null; }
    }

    /// <summary>Karte eines Tages; der Stand in der Adresse holt eine neue Fassung am Browser-Speicher vorbei.</summary>
    public static string FireIndexUrl(FireIndexInfo info, int day) => $"/client-api/command-aid/fire-index/{day}?v={info.Issued.ToUnixTimeSeconds()}";

    public static string FileUrl(string name) => "/client-api/command-aid/files/" + Uri.EscapeDataString(name);
}
