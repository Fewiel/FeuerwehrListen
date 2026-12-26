using System.Text.Json;

namespace FeuerwehrListen.Client.Services;

/// <summary>Ob zwei Loeschfahrzeuge aneinander vorbeikommen, vom guenstigsten zum schlechtesten Fall.</summary>
public enum Passing
{
    /// <summary>Mindestens 6,35 m Fahrbahn.</summary>
    Wide,
    /// <summary>Von der Fuehrungskraft geprueft.</summary>
    Checked,
    /// <summary>Zwei markierte Fahrspuren, die Karte nennt aber keine Breite.</summary>
    TwoLanes,
    /// <summary>Mindestens 5,90 m Fahrbahn: nur langsam.</summary>
    Tight,
    /// <summary>Die Karte nennt keine Breite.</summary>
    Unknown,
    /// <summary>Unter 5,90 m Fahrbahn oder nur eine Spur.</summary>
    Narrow
}

public enum TruckRoadKind { Road, Access, Track }

/// <summary>Strassenabschnitt zwischen zwei Knoten. Was die Karte nicht nennt, bleibt null.</summary>
public sealed record TruckRoad
{
    /// <summary>Begegnung zweier Lkw nach RASt 06 der FGSV: 6,35 m, mit eingeschraenktem Bewegungsspielraum 5,90 m.</summary>
    public const double Wide = 6.35, Tight = 5.9;

    private readonly MapPoint[] _points = Array.Empty<MapPoint>();

    public int From { get; init; }
    public int To { get; init; }
    public MapPoint[] Points { get => _points; init { _points = value; Length = value.Length(); } }
    public double Length { get; private init; }
    public string Name { get; init; } = "";
    public TruckRoadKind Kind { get; init; }
    public bool Forward { get; init; } = true;
    public bool Backward { get; init; } = true;
    public double? Width { get; init; }
    /// <summary>Fahrspuren beider Richtungen zusammen.</summary>
    public int? Lanes { get; init; }
    public double? MaxWeight { get; init; }
    public double? MaxHeight { get; init; }
    public double? MaxWidth { get; init; }
    /// <summary>Sperrung oder Beschraenkung im Wortlaut der Anzeige, z. B. "nur Anlieger".</summary>
    public string? Restriction { get; init; }
    public bool Bridge { get; init; }
    public bool Unpaved { get; init; }
    /// <summary>Nummer in der Datei; Teilstuecke behalten sie.</summary>
    public int Origin { get; init; } = -1;

    public string Label => Name.Length > 0 ? Name : Kind switch { TruckRoadKind.Road => "Straße", TruckRoadKind.Access => "Zufahrt", _ => "Wirtschaftsweg" } + " ohne Namen";

    /// <param name="approved">Nummern der Abschnitte, die die Fuehrungskraft geprueft hat.</param>
    public Passing PassingFor(IReadOnlySet<int> approved) =>
        Width >= Wide ? Passing.Wide
        : approved.Contains(Origin) ? Passing.Checked
        : Width is null ? Lanes switch { null => Passing.Unknown, >= 2 => Passing.TwoLanes, _ => Passing.Narrow }
        : Width >= Tight ? Passing.Tight : Passing.Narrow;
}

/// <summary>Verbotenes Abbiegen ueber einen Knoten; From und To sind Nummern der Abschnitte.</summary>
public readonly record struct TurnBan(int From, int Via, int To);

/// <summary>Strassennetz fuer Loeschfahrzeuge: ohne Fuss-, Rad- und Reitwege, mit den Angaben der Karte je Abschnitt.</summary>
public sealed class TruckNetwork
{
    /// <summary>Fuer Kraftfahrzeuge ohne Ausnahme gesperrt.</summary>
    public const string Closed = "für Kraftfahrzeuge gesperrt";

    private static readonly HashSet<string> RoadKinds = new() { "motorway", "trunk", "primary", "secondary", "tertiary", "unclassified", "residential", "living_street", "unknown" };
    private static readonly HashSet<string> TruckModes = new() { "motor_vehicle", "vehicle", "hgv" };
    private static readonly HashSet<string> Loose = new() { "unpaved", "gravel", "dirt" };
    private static readonly Dictionary<string, string> Purposes = new()
    {
        ["at_destination"] = "nur Anlieger", ["as_customer"] = "nur Kunden", ["to_deliver"] = "nur Lieferverkehr",
        ["to_farm"] = "nur Landwirtschaft", ["for_forestry"] = "nur Land- und Forstwirtschaft"
    };
    /// <summary>Umrechnung in Tonnen bzw. Meter.</summary>
    private static readonly Dictionary<string, double> Units = new()
        { ["t"] = 1, ["kg"] = .001, ["st"] = .907, ["lb"] = .000454, ["m"] = 1, ["cm"] = .01, ["ft"] = .3048, ["in"] = .0254 };

    public int Nodes { get; init; }
    public IReadOnlyList<TruckRoad> Roads { get; init; } = Array.Empty<TruckRoad>();
    public IReadOnlySet<TurnBan> Bans { get; init; } = new HashSet<TurnBan>();
    /// <summary>Aendert sich mit den Kartendaten; dann gelten gespeicherte Nummern von Abschnitten nicht mehr.</summary>
    public int Version { get; init; }

    public static TruckNetwork From(RoadNetwork network)
    {
        // Die Nummer eines Abschnitts ist sein Platz in der Datei, die der Strasse ebenso.
        var origins = new Dictionary<RoadEdge, int>();
        foreach (var edge in network.Edges) origins.Add(edge, origins.Count);
        var parsed = new Dictionary<string, JsonElement>();
        JsonElement Rules(Road road)
        {
            var text = road.Rules.Length > 0 ? road.Rules : "{}";
            if (!parsed.TryGetValue(text, out var json)) parsed[text] = json = JsonSerializer.Deserialize<JsonElement>(text);
            return json;
        }

        var roads = network.Edges.GroupBy(e => e.Road).Select(g => (Rules: Rules(g.Key), Edges: g.ToList())).ToList();
        var bans = new HashSet<TurnBan>();
        foreach (var (rules, edges) in roads)
            foreach (var ban in Items(rules, "prohibited_transitions"))
            {
                // Verbote ueber mehrere Abschnitte hinweg und mit Ausnahmen kann die Suche nicht abbilden.
                var steps = Items(ban, "sequence").ToList();
                var condition = Field(ban, "when");
                if (steps.Count != 1 || !ConcernsTrucks(condition) || new[] { "during", "using", "recognized" }.Any(f => Has(condition, f))) continue;
                var node = steps[0].GetProperty("connector_id").GetInt32();
                var segment = steps[0].GetProperty("segment_id").GetInt32();
                if (segment < 0 || segment >= roads.Count) continue;
                var heading = Text(condition, "heading");
                var forward = Text(ban, "final_heading") == "forward";
                foreach (var a in edges.Where(e => e.To == node && heading != "backward" || e.From == node && heading != "forward"))
                    foreach (var b in roads[segment].Edges.Where(e => (forward ? e.From : e.To) == node)) bans.Add(new(origins[a], node, origins[b]));
            }
        return new()
        {
            Nodes = network.Nodes.Count,
            Roads = roads.SelectMany(r => r.Edges.Select(e => For(e, r.Rules, origins[e]))).OfType<TruckRoad>().ToList(),
            Bans = bans,
            Version = 31 * network.Nodes.Count + network.Edges.Count
        };
    }

    private static TruckRoad? For(RoadEdge edge, JsonElement rules, int origin)
    {
        TruckRoadKind kind;
        if (RoadKinds.Contains(edge.Road.Kind)) kind = TruckRoadKind.Road;
        else if (edge.Road.Kind == "service") kind = TruckRoadKind.Access;
        else if (edge.Road.Kind == "track") kind = TruckRoadKind.Track;
        else return null;
        IEnumerable<JsonElement> Valid(string field) => Items(rules, field).Where(r => AppliesTo(r, edge));

        var road = new TruckRoad
        {
            From = edge.From, To = edge.To, Points = edge.Points, Name = edge.Road.Name, Kind = kind, Origin = origin,
            Width = Valid("width_rules").Min(r => (double?)r.GetProperty("value").GetDouble()),
            Lanes = Valid("lanes").Min(r => (int?)r.GetProperty("value").GetInt32()),
            Bridge = Valid("road_flags").Any(r => Texts(r, "values").Contains("is_bridge")),
            Unpaved = Valid("road_surface").Any(r => Loose.Contains(Text(r, "value")))
        };
        foreach (var rule in Valid("access_restrictions")) road = Restrict(road, rule);
        return road;
    }

    // Spaetere Regeln gelten vor frueheren.
    private static TruckRoad Restrict(TruckRoad road, JsonElement rule)
    {
        var condition = Field(rule, "when");
        if (!ConcernsTrucks(condition)) return road;
        var denied = Text(rule, "access_type") == "denied";
        var vehicles = Items(condition, "vehicle").ToList();
        var heading = Text(condition, "heading");
        var purposes = Texts(condition, "using");
        var recognized = Texts(condition, "recognized");
        if (denied && vehicles.Count > 0)
        {
            foreach (var vehicle in vehicles.Where(v => Text(v, "comparison").StartsWith("greater_than", StringComparison.Ordinal)))
            {
                var limit = vehicle.GetProperty("value").GetDouble() * Units.GetValueOrDefault(Text(vehicle, "unit"), 1);
                double Least(double? known) => Math.Min(known ?? limit, limit);
                road = Text(vehicle, "dimension") switch
                {
                    "weight" => road with { MaxWeight = Least(road.MaxWeight) },
                    "height" => road with { MaxHeight = Least(road.MaxHeight) },
                    "width" => road with { MaxWidth = Least(road.MaxWidth) },
                    _ => road
                };
            }
            return road;
        }
        if (denied && heading == "backward") return road with { Backward = false };
        if (denied && heading == "forward") return road with { Forward = false };
        if (heading.Length > 0) return road;
        return road with
        {
            Restriction = Has(condition, "during") ? "zeitweise beschränkt"
                : denied ? Texts(condition, "mode") is ["hgv"] ? "für Lkw gesperrt" : Closed
                : purposes.Count > 0 ? Purposes.GetValueOrDefault(purposes[0], "beschränkt")
                : recognized.Count > 0 ? recognized.Contains("as_private") ? "privat" : "nur mit Erlaubnis"
                : null
        };
    }

    /// <summary>Regeln nur fuer Fuss, Rad oder Pkw gehen Loeschfahrzeuge nichts an.</summary>
    private static bool ConcernsTrucks(JsonElement condition) => Texts(condition, "mode") is var modes && (modes.Count == 0 || modes.Any(TruckModes.Contains));

    /// <summary>"between" nennt Anteile an der ganzen Strasse; ein unbekannter Anfang zaehlt vorsichtshalber ab null.</summary>
    private static bool AppliesTo(JsonElement rule, RoadEdge edge)
    {
        var range = Field(rule, "between");
        if (range.ValueKind != JsonValueKind.Array) return true;
        var start = double.IsNaN(edge.ShareFrom) ? 0 : edge.ShareFrom;
        return range[0].GetDouble() < edge.ShareTo - 1e-6 && range[1].GetDouble() > start + 1e-6;
    }

    private static JsonElement Field(JsonElement json, string name) => json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value) ? value : default;
    private static bool Has(JsonElement json, string name) => Field(json, name).ValueKind != JsonValueKind.Undefined;
    private static string Text(JsonElement json, string name) => Field(json, name) is { ValueKind: JsonValueKind.String } value ? value.GetString()! : "";
    private static IEnumerable<JsonElement> Items(JsonElement json, string name) => Field(json, name) is { ValueKind: JsonValueKind.Array } value ? value.EnumerateArray() : Enumerable.Empty<JsonElement>();
    private static List<string> Texts(JsonElement json, string name) => Items(json, name).Select(v => v.GetString() ?? "").ToList();
}
