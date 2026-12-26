using System.Globalization;

namespace FeuerwehrListen.Client.Services;

/// <summary>Ein Fahrzeug im Pendelverkehr mit dem Wasser, das es je Fahrt bringt; 0 = noch nicht angegeben.</summary>
public sealed record Tanker(string Name, int Liters);

/// <summary>
/// Rechnung zum Pendelverkehr. Umlaufzeit = Fuellen + Entleeren + Hin- und Rueckfahrt + Ruesten (LFS Baden-Wuerttemberg,
/// F4 Loeschwasserversorgung, 2026); ein Fahrzeug liefert Tankinhalt / Umlaufzeit (IdF NRW, Aufgabenblatt
/// Loeschwasserfoerderung, 2024). So lassen sich auch verschieden grosse Fahrzeuge zusammenzaehlen.
/// </summary>
/// <param name="Demand">Loeschwasserbedarf in l/min.</param>
/// <param name="FillRate">Fuellstrom je Fahrzeug in l/min.</param>
/// <param name="EmptyRate">Entleeren in einen Behaelter in l/min; null = so schnell, wie das Wasser gebraucht wird.</param>
/// <param name="Setup">Ruesten und Rangieren je Umlauf in Minuten, beide Stellen zusammen.</param>
/// <param name="Speed">Durchschnittstempo in km/h.</param>
/// <param name="Meters">Fahrstrecke eines Umlaufs, hin und zurueck.</param>
public sealed record Shuttle(IReadOnlyList<Tanker> Tankers, int Demand, int FillRate, int? EmptyRate, int Setup, int Speed, double Meters)
{
    private const double Rounding = 1e-6;

    /// <summary>Fahrzeit je Umlauf in Minuten.</summary>
    public double Driving => Meters / 1000 / Speed * 60;
    private double Filling(int liters) => (double)liters / FillRate;
    private double Emptying(int liters) => (double)liters / (EmptyRate ?? Demand);
    /// <summary>Umlaufzeit in Minuten.</summary>
    public double Round(int liters) => Filling(liters) + Emptying(liters) + Driving + Setup;
    /// <summary>Was ein Fahrzeug im Mittel liefert, in l/min.</summary>
    public double Delivery(int liters) => liters / Round(liters);
    public double Total => Tankers.Sum(t => Delivery(t.Liters));
    public bool Enough => Total + Rounding >= Demand;

    /// <summary>So viele gleiche Fahrzeuge braucht es fuer den Bedarf.</summary>
    public int Needed(int liters) => (int)Math.Ceiling(Demand * Round(liters) / liters - Rounding);

    /// <summary>Im Mittel kommt alle so viele Minuten ein volles Fahrzeug an.</summary>
    public double Interval => 1 / Tankers.Sum(t => 1 / Round(t.Liters));

    /// <summary>Stellplaetze, damit sich die Fahrzeuge im Mittel nicht stauen (Fuellen bzw. Entleeren und halbe Ruestzeit).</summary>
    public int PlacesAtSource => Places(Filling);
    public int PlacesAtTarget => Places(Emptying);
    private int Places(Func<int, double> standing) => (int)Math.Ceiling(Tankers.Sum(t => (standing(t.Liters) + Setup / 2.0) / Round(t.Liters)) - Rounding);
}

/// <summary>Eingaben zum Pendelverkehr, gespeichert unter "pendelverkehr/".</summary>
public sealed class ShuttleInput
{
    public const string Prefix = "pendelverkehr/";
    /// <summary>Schluessel der Annahmen.</summary>
    public const string Demand = Prefix + "bedarf", Fill = Prefix + "fuellen", Empty = Prefix + "entleeren", Setup = Prefix + "ruesten", Speed = Prefix + "tempo", Weight = Prefix + "gewicht";
    /// <summary>Wert von <see cref="Empty"/>: ohne Behaelter, das Fahrzeug steht, solange sein Wasser gebraucht wird.</summary>
    public const string LikeDemand = "bedarf";

    private const string SourceKey = Prefix + "entnahme", TargetKey = Prefix + "uebergabe", DirectKey = Prefix + "strecke", ApprovedKey = Prefix + "geprueft", FleetKey = Prefix + "fahrzeuge";

    private readonly OperationNotes _notes;

    public ShuttleInput(OperationNotes notes) => _notes = notes;

    public MapPoint? Source => Point(SourceKey);
    public MapPoint? Target => Point(TargetKey);
    public Task SetSourceAsync(MapPoint point) => _notes.SetAsync(SourceKey, Text(point));
    public Task SetTargetAsync(MapPoint point) => _notes.SetAsync(TargetKey, Text(point));

    /// <summary>Kuerzester Weg statt Rundkurs.</summary>
    public bool Direct => _notes[DirectKey] == "direkt";
    public Task SetDirectAsync(bool value) => _notes.SetAsync(DirectKey, value ? "direkt" : "");

    /// <summary>Gewicht des schwersten Fahrzeugs in Tonnen.</summary>
    public double? HeaviestWeight => double.TryParse(_notes[Weight], NumberStyles.Float, CultureInfo.InvariantCulture, out var t) ? t : null;

    /// <summary>Vor Ort gepruefte Abschnitte; sie gelten nur fuer die Kartendaten, zu denen sie eingetragen wurden.</summary>
    public HashSet<int> Approved(TruckNetwork network)
    {
        var numbers = _notes[ApprovedKey].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToList();
        return numbers.Count > 0 && numbers[0] == network.Version ? numbers.Skip(1).ToHashSet() : new();
    }

    public Task ApproveAsync(TruckNetwork network, IEnumerable<int> origins, bool value)
    {
        var approved = Approved(network);
        if (value) approved.UnionWith(origins); else approved.ExceptWith(origins);
        return _notes.SetAsync(ApprovedKey, string.Join(' ', approved.Prepend(network.Version)));
    }

    public List<Tanker> Fleet => _notes[FleetKey].Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split('\t'))
        .Where(f => f.Length == 2).Select(f => new Tanker(f[0], int.TryParse(f[1], out var liters) ? liters : 0)).ToList();

    public Task SetFleetAsync(IEnumerable<Tanker> fleet) =>
        _notes.SetAsync(FleetKey, string.Join('\n', fleet.Select(t => $"{t.Name.Replace('\t', ' ').Replace('\n', ' ')}\t{t.Liters}")));

    /// <summary>Rechnung mit den Eingaben. Vorgaben: 3.000 l in 3 Minuten und 2 Minuten Rangieren (IdF NRW), 30 km/h (HLFS).
    /// Fahrzeuge ohne Tankinhalt zaehlen nicht mit.</summary>
    public Shuttle Calculate(double meters) => new(Fleet.Where(t => t.Liters > 0).ToList(), Number(Demand) ?? 400, Number(Fill) ?? 1000,
        _notes[Empty] == LikeDemand ? null : Number(Empty) ?? 1000, Number(Setup) ?? 2, Number(Speed) ?? 30, meters);

    public Task ResetAsync() => _notes.ClearAsync(Prefix);

    private int? Number(string key) => int.TryParse(_notes[key], out var n) ? n : null;

    private MapPoint? Point(string key) => _notes[key].Split(',') is [var x, var y]
        ? new(double.Parse(x, CultureInfo.InvariantCulture), double.Parse(y, CultureInfo.InvariantCulture)) : null;

    private static string Text(MapPoint point) => FormattableString.Invariant($"{point.X:0.0},{point.Y:0.0}");
}
