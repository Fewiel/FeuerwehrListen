using System.Text.Json;
using System.Text.RegularExpressions;
using FeuerwehrListen.Client.Models;

namespace FeuerwehrListen.Services;

/// <summary>
/// Liest inhalt.json der Fuehrungshilfen und prueft alles, worauf sich die Oberflaeche verlaesst.
/// Jede Meldung nennt die Stelle, damit die Datei von Hand gepflegt werden kann.
/// </summary>
public static class CommandAidValidator
{
    private const int CurrentFormat = 1;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        // Tippfehler in Feldnamen sollen auffallen statt still zu verschwinden.
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };
    private static readonly Regex Id = new("^[a-z0-9][a-z0-9_.-]{0,59}$");
    private static readonly Regex Station = new("^[A-Z0-9]{3,6}$");
    private static readonly Regex Gauge = new("^[0-9]{5,20}$");
    private static readonly Regex Color = new("^#[0-9A-Fa-f]{6}$");
    private static readonly Regex Phone = new(@"^\+?[0-9][0-9 ()/\-]{1,29}$");

    public static CommandAidContent Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (HasNull(doc.RootElement)) throw new FormatException("inhalt.json enthält den Wert null. Felder ohne Inhalt bitte weglassen.");
            return JsonSerializer.Deserialize<CommandAidContent>(json, Json)!;
        }
        catch (JsonException ex)
        {
            throw new FormatException($"inhalt.json ist nicht lesbar (Zeile {ex.LineNumber + 1}, {ex.Path}): {ex.Message}");
        }
    }

    private static bool IsPicture(string name) => new[] { ".webp", ".jpg", ".png" }.Any(end => name.EndsWith(end, StringComparison.OrdinalIgnoreCase));

    /// <summary>Alle Fehler im Klartext; leer = in Ordnung. <paramref name="files"/>: Dateien des Pakets, <paramref name="signs"/>: Namen der taktischen Zeichen.</summary>
    public static List<string> Check(CommandAidContent content, IReadOnlySet<string> files, IReadOnlySet<string> signs)
    {
        var errors = new List<string>();
        if (content.Format != CurrentFormat) errors.Add($"„format“ muss {CurrentFormat} sein.");
        if (string.IsNullOrWhiteSpace(content.Title)) errors.Add("„title“ fehlt.");
        if (content.Start.Count == 0) errors.Add("„start“ nennt keine Seite.");

        var ids = new HashSet<string>();
        foreach (var page in content.Pages)
        {
            if (!Id.IsMatch(page.Id)) errors.Add($"Seite „{page.Title}“: Die id „{page.Id}“ darf nur a-z, 0-9, Punkt, Binde- und Unterstrich enthalten.");
            else if (!ids.Add(page.Id)) errors.Add($"Die Seite „{page.Id}“ gibt es doppelt.");
        }
        void Target(string where, string? id) { if (id == null || !ids.Contains(id)) errors.Add($"{where}: Die Seite „{id}“ gibt es nicht."); }
        void File(string where, string name) { if (!files.Contains(name)) errors.Add($"{where}: Die Datei „{name}“ fehlt im Paket."); }

        var lists = new HashSet<string>();
        foreach (var id in content.Start) Target("start", id);
        foreach (var page in content.Pages)
        {
            var where = $"Seite „{page.Id}“";
            if (string.IsNullOrWhiteSpace(page.Title)) errors.Add($"{where}: „title“ fehlt.");
            foreach (var id in page.Entries) Target(where, id);
            if (page.File != null) File(where, page.File);
            foreach (var name in page.Images) File(where, name);
            if (page.Tool != null && !CommandAidPage.Tools.Contains(page.Tool))
                errors.Add($"{where}: Das Werkzeug „{page.Tool}“ gibt es nicht. Erlaubt: {string.Join(", ", CommandAidPage.Tools)}.");
            if (page.Tool == CommandAidPage.ToolReport) Target(where, page.Topic);
            if (page.Tool == CommandAidPage.ToolMap && content.Map == null) errors.Add($"{where}: Für die Karte fehlt der Abschnitt „map“.");
            if (page.Tool == CommandAidPage.ToolHeavyRain && (content.Map == null || content.HeavyRain == null)) errors.Add($"{where}: Für die Starkregenkarte fehlt der Abschnitt „map“ oder „heavyRain“.");
            if (page.Tool is CommandAidPage.ToolWaterRelay or CommandAidPage.ToolShuttle && (content.Map == null || content.Terrain == null)) errors.Add($"{where}: Für die Streckenplanung fehlt der Abschnitt „map“ oder „terrain“.");
            if (page.Tool == CommandAidPage.ToolSupply && content.Supply == null) errors.Add($"{where}: Für den Rechner fehlt der Abschnitt „supply“.");
            foreach (var block in page.Blocks) CheckBlock(where, block, errors, lists, Target, File);
        }
        if (content.Supply is { } s && (s.Liters <= 0 || s.LitersHours < 1 || s.ColdAfter < 1 || s.WarmAfter < 1 || s.ReliefAfter < 1 || s.AreaFrom < 0 || s.AreaTo < s.AreaFrom))
            errors.Add("supply: „liters“, „litersHours“, „coldAfter“, „warmAfter“ und „reliefAfter“ müssen größer als 0 sein, „areaTo“ mindestens „areaFrom“.");
        if (content.Supply != null && content.Supply.Units.Any(u => u.People < 1 || string.IsNullOrWhiteSpace(u.Name))) errors.Add("supply: Jede Einheit braucht „people“ und „name“.");
        if (content.Map != null) CheckMap(content.Map, errors, File, signs);
        if (content.HeavyRain != null) CheckHeavyRain(content.HeavyRain, errors, File);
        if (content.Terrain is { } t)
        {
            foreach (var name in new[] { t.Roads, t.Heights }) File("terrain", name);
            if (string.IsNullOrWhiteSpace(t.Source)) errors.Add("terrain: „source“ (Quellenangabe der Höhen) fehlt.");
        }
        return errors;
    }

    private static void CheckMap(CommandAidMap map, List<string> errors, Action<string, string> file, IReadOnlySet<string> signs)
    {
        const string where = "Karte";
        file(where, map.File);
        if (!map.File.EndsWith(".bin", StringComparison.Ordinal)) errors.Add($"{where}: „file“ muss die Kartendatei (.bin) nennen.");
        if (string.IsNullOrWhiteSpace(map.Name)) errors.Add($"{where}: „name“ fehlt.");
        // Kartendaten (z. B. OpenStreetMap) duerfen nur mit Quellenangabe gezeigt werden.
        if (string.IsNullOrWhiteSpace(map.Source)) errors.Add($"{where}: „source“ (Quellenangabe) fehlt.");
        if (!IsPosition(map.Lat, map.Lon)) errors.Add($"{where}: „lat“/„lon“ sind keine gültige Lage.");
        if (map.WeatherStation != null && !Station.IsMatch(map.WeatherStation)) errors.Add($"{where}: „{map.WeatherStation}“ ist keine Stationskennung des DWD.");
        var kinds = new HashSet<string>();
        foreach (var kind in map.Kinds)
        {
            if (!Id.IsMatch(kind.Id) || !kinds.Add(kind.Id)) errors.Add($"{where}: Die Ortsart „{kind.Id}“ ist doppelt oder enthält unerlaubte Zeichen.");
            if (string.IsNullOrWhiteSpace(kind.Title) || kind.Letter.Length is 0 or > 2 || !Color.IsMatch(kind.Color))
                errors.Add($"{where}: Ortsart „{kind.Id}“ braucht „title“, „letter“ (höchstens 2 Zeichen) und „color“ (#RRGGBB).");
        }
        foreach (var place in map.Places.Concat(map.CriticalPlaces).Where(p => !kinds.Contains(p.Kind ?? ""))) errors.Add($"{where}: Die Ortsart „{place.Kind}“ von „{place.Name}“ gibt es nicht.");
        foreach (var place in map.Places.Concat(map.CriticalPlaces).Concat(map.Staging).Concat(map.Care).Where(p => string.IsNullOrWhiteSpace(p.Name) || !IsPosition(p.Lat, p.Lon)))
            errors.Add($"{where}: Der Ort „{place.Name}“ hat keinen Namen oder keine gültige Lage.");
        foreach (var vehicle in map.Vehicles)
        {
            if (vehicle.Picture != null)
            {
                file($"{where}, Fahrzeug „{vehicle.Name}“", vehicle.Picture);
                if (!IsPicture(vehicle.Picture)) errors.Add($"{where}: „picture“ von „{vehicle.Name}“ muss ein Bild (.webp, .jpg, .png) nennen.");
            }
            if (string.IsNullOrWhiteSpace(vehicle.Name) || vehicle.Name.Length > CommandAidVehicle.MaxName) errors.Add($"{where}: Das Fahrzeug „{vehicle.Name}“ braucht einen Namen mit höchstens {CommandAidVehicle.MaxName} Zeichen.");
            if (vehicle.Tank is < 1 or > 100000) errors.Add($"{where}: „tank“ von „{vehicle.Name}“ muss die Wassermenge in Litern sein.");
            if (!signs.Contains(vehicle.Sign)) errors.Add($"{where}: Das Zeichen „{vehicle.Sign}“ von „{vehicle.Name}“ gibt es nicht (siehe taktische-zeichen.json).");
        }
    }

    private static void CheckHeavyRain(CommandAidHeavyRain rain, List<string> errors, Action<string, string> file)
    {
        const string where = "heavyRain";
        if (rain.Steps.Count < 2 || rain.Steps.Any(s => string.IsNullOrWhiteSpace(s.Label) || string.IsNullOrWhiteSpace(s.Title) || s.Id != null && !Id.IsMatch(s.Id)))
            errors.Add($"{where}: „steps“ braucht mindestens zwei Stufen mit „label“ und „title“; „id“ nur aus a-z, 0-9, Punkt, Binde- und Unterstrich.");
        if (rain.Depths.Count == 0 || rain.Depths.Any(d => string.IsNullOrWhiteSpace(d.Text) || !Color.IsMatch(d.Color))) errors.Add($"{where}: „depths“ braucht je Stufe „color“ (#RRGGBB) und „text“.");
        foreach (var tiles in new[] { rain.Detail, rain.Overview }.Where(t => t.Edge < 1 || t.Tiles.Count == 0 || t.Tiles.Any(k => k.Length != 2)))
            errors.Add($"{where}: Die Kacheln „{tiles.Prefix}“ brauchen „edge“ und „tiles“ mit Paaren [i, j].");
        if (rain.Area.Count is 1 or 2 || rain.Area.Any(p => p.Length != 2)) errors.Add($"{where}: „area“ braucht mindestens drei Ecken [x, y].");
        // Ohne Einschraenkungen gelesen, wirkt eine Berechnung wie eine Vorhersage.
        if (string.IsNullOrWhiteSpace(rain.Note)) errors.Add($"{where}: „note“ (Grenzen der Berechnung) fehlt.");
        foreach (var link in rain.Links.Where(l => string.IsNullOrWhiteSpace(l.Label) || !IsWebsite(l.Url))) errors.Add($"{where}: „{link.Url}“ ({link.Label}) ist keine Webadresse.");
        foreach (var name in rain.Files()) file(where, name);
    }

    private static bool IsWebsite(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "https" or "http";

    private static bool IsPosition(double lat, double lon) => lat is > -85 and < 85 and not 0 && lon is >= -180 and <= 180;

    private static void CheckBlock(string where, CommandAidBlock block, List<string> errors, HashSet<string> lists, Action<string, string?> target, Action<string, string> file)
    {
        void Required(bool ok, string field) { if (!ok) errors.Add($"{where}: Im Block „{block.Type}“ fehlt „{field}“."); }
        switch (block.Type)
        {
            case CommandAidBlock.Heading or CommandAidBlock.Paragraph:
                Required(!string.IsNullOrWhiteSpace(block.Text), "text");
                break;
            case CommandAidBlock.Bullets:
                Required(block.Items.Count > 0, "items");
                break;
            case CommandAidBlock.Facts or CommandAidBlock.Letters:
                Required(block.Rows.Count > 0 && block.Rows.All(r => r.Label.Length > 0), "rows/label");
                break;
            case CommandAidBlock.Phones:
                Required(block.Rows.Count > 0 && block.Rows.All(r => r.Label.Length > 0), "rows/label");
                foreach (var r in block.Rows.Where(r => !Phone.IsMatch(r.Text ?? ""))) errors.Add($"{where}: „{r.Text}“ ({r.Label}) ist keine Telefonnummer.");
                break;
            case CommandAidBlock.Websites:
                Required(block.Rows.Count > 0 && block.Rows.All(r => r.Label.Length > 0), "rows/label");
                // Nur Webadressen - ein "javascript:"-Link liefe sonst mit den Rechten des Betrachters.
                foreach (var r in block.Rows.Where(r => !IsWebsite(r.Url)))
                    errors.Add($"{where}: „{r.Url}“ ({r.Label}) ist keine Webadresse.");
                break;
            case CommandAidBlock.Picture:
                Required(!string.IsNullOrWhiteSpace(block.Text), "text (Bildbeschreibung)");
                file(where, block.File ?? "");
                break;
            case CommandAidBlock.KeywordList:
                Required(block.Keywords.Count > 0 && block.Keywords.All(k => k.Name.Length > 0), "keywords/name");
                break;
            case CommandAidBlock.Gauges:
                Required(block.Rows.Count > 0 && block.Rows.All(r => r.Label.Length > 0), "rows/label");
                foreach (var r in block.Rows.Where(r => !Gauge.IsMatch(r.Text ?? ""))) errors.Add($"{where}: „{r.Text}“ ({r.Label}) ist keine Stationsnummer.");
                break;
            case CommandAidBlock.KeywordSearch or CommandAidBlock.FireIndex:
                break;
            case CommandAidBlock.Link:
                target(where, block.Page);
                break;
            case CommandAidBlock.Checklist:
                Required(block.List != null, "list");
                if (block.List != null) CheckList(where, block.List, errors, lists, target);
                break;
            case CommandAidBlock.Timer:
                Required(Id.IsMatch(block.Id ?? "") && !string.IsNullOrWhiteSpace(block.Text), "id/text");
                if (block.Choice is { } n) Required(Id.IsMatch(n.Id) && !string.IsNullOrWhiteSpace(n.Text) && n.Max is > 0 and <= 20, "number: id/text/max");
                break;
            case CommandAidBlock.Deadline:
                Required(Id.IsMatch(block.Id ?? "") && !string.IsNullOrWhiteSpace(block.Text) && block.Minutes is > 0 and <= 720, "id/text/minutes");
                break;
            case CommandAidBlock.Number:
                Required(Id.IsMatch(block.Id ?? "") && !string.IsNullOrWhiteSpace(block.Text) && block.Max is > 0 and <= 20, "id/text/max");
                break;
            case CommandAidBlock.Search:
                Required(!string.IsNullOrWhiteSpace(block.Text), "text (Beschriftung)");
                Required(block.Entries.Count > 0 && block.Entries.All(e => e.Label.Length > 0 && e.Rows.Count > 0), "entries/label/rows");
                break;
            default:
                errors.Add($"{where}: Die Blockart „{block.Type}“ gibt es nicht. Erlaubt: {string.Join(", ", CommandAidBlock.Types)}.");
                break;
        }
    }

    private static void CheckList(string where, CommandAidChecklist list, List<string> errors, HashSet<string> lists, Action<string, string?> target)
    {
        where += $", Checkliste „{list.Id}“";
        if (!Id.IsMatch(list.Id)) errors.Add($"{where}: Die id fehlt oder enthält unerlaubte Zeichen.");
        else if (!lists.Add(list.Id)) errors.Add($"{where}: Die id gibt es doppelt.");
        if (list.Report is not (null or CommandAidChecklist.ReportChecked)) errors.Add($"{where}: „report“ kennt nur „{CommandAidChecklist.ReportChecked}“.");
        if (list.Points.Count == 0) errors.Add($"{where}: Es gibt keine Punkte.");
        foreach (var twice in list.Points.GroupBy(p => p.Text).Where(g => g.Key.Length == 0 || g.Count() > 1))
            errors.Add($"{where}: Der Punkt „{twice.Key}“ ist leer oder doppelt.");
        foreach (var point in list.Points)
        {
            if (point.Page != null) target(where, point.Page);
            if (point.Sub != null) CheckList(where, point.Sub, errors, lists, target);
        }
    }

    private static bool HasNull(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Null => true,
        JsonValueKind.Object => e.EnumerateObject().Any(p => HasNull(p.Value)),
        JsonValueKind.Array => e.EnumerateArray().Any(HasNull),
        _ => false
    };
}
