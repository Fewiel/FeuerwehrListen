namespace FeuerwehrListen.Client.Models;

/// <summary>Abschnitt "map" des Inhaltspakets: Kartendatei, Orte und moegliche Raeume.</summary>
public sealed class CommandAidMap
{
    /// <summary>Kartendatei, gebaut mit tools/karte.</summary>
    public string File { get; set; } = "";
    /// <summary>Eigene Gemeinde: ihre Grenze wird kraeftiger gezeichnet.</summary>
    public string Name { get; set; } = "";
    /// <summary>Nullpunkt der Kartendatei - muss zu den Werten beim Bauen passen.</summary>
    public double Lat { get; set; }
    public double Lon { get; set; }
    /// <summary>Station des DWD (MOSMIX) fuer die Windvorhersage.</summary>
    public string? WeatherStation { get; set; }
    /// <summary>Quellenangabe der Kartendaten, steht immer in der Karte.</summary>
    public string Source { get; set; } = "";
    public List<CommandAidPlaceKind> Kinds { get; set; } = new();
    public List<CommandAidPlace> Places { get; set; } = new();
    /// <summary>Weitere kritische Infrastruktur, die nur mit der Taste in der Karte steht.</summary>
    public List<CommandAidPlace> CriticalPlaces { get; set; } = new();
    /// <summary>Moegliche Bereitstellungsraeume.</summary>
    public List<CommandAidPlace> Staging { get; set; } = new();
    /// <summary>Moegliche Betreuungsraeume.</summary>
    public List<CommandAidPlace> Care { get; set; } = new();
    /// <summary>Oertliche Fahrzeuge fuer die Lagedarstellung.</summary>
    public List<CommandAidVehicle> Vehicles { get; set; } = new();

    /// <summary>
    /// Fahrzeuge fuer die Direktauswahl, in der Reihenfolge des Pakets. Ist keines dafuer bestimmt, sind es die der eigenen
    /// Gemeinde (Name oder Standort nennt sie); Reservefahrzeuge findet dann nur die Suche.
    /// </summary>
    public List<CommandAidVehicle> QuickVehicles()
    {
        var chosen = Vehicles.Where(v => v.Quick != null).ToList();
        return chosen.Count > 0 ? chosen
            : CommandAidVehicle.Search(Vehicles, Name).Where(v => !v.Name.Contains("Reserve", StringComparison.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>Der Name aus dem Paket, sonst ohne Ort: "Musterstadt HLF20 01" heisst in Musterstadt nur "HLF20 01".</summary>
    public string ShortName(CommandAidVehicle vehicle)
    {
        if (vehicle.Quick != null) return vehicle.Quick;
        var rest = string.Join(' ', vehicle.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(word => word != Name));
        return rest.Length > 0 ? rest : vehicle.Name;
    }

    /// <summary>Was die Taste "Kritische Infrastruktur" einblendet.</summary>
    public IEnumerable<CommandAidPlace> Infrastructure() => Places.Where(p => Kind(p) is { Critical: true }).Concat(CriticalPlaces);
    public CommandAidPlaceKind? Kind(CommandAidPlace place) => Kinds.Find(k => k.Id == place.Kind);
}

/// <summary>Abschnitt "terrain" des Inhaltspakets. Beide Dateien haben denselben Nullpunkt wie die Kartendatei.</summary>
public sealed class CommandAidTerrain
{
    /// <summary>Verknuepftes Strassen- und Wegenetz.</summary>
    public string Roads { get; set; } = "";
    /// <summary>Gelaendehoehen als Raster.</summary>
    public string Heights { get; set; } = "";
    /// <summary>Quellenangabe der Hoehen, steht zusaetzlich zu der der Karte in der Karte.</summary>
    public string Source { get; set; } = "";
}

public sealed class CommandAidVehicle
{
    /// <summary>Wird die Beschriftung unter dem Zeichen, so lang wie das Feld dort.</summary>
    public const int MaxName = 40;

    public string Name { get; set; } = "";
    /// <summary>Name aus taktische-zeichen.json.</summary>
    public string Sign { get; set; } = "";
    /// <summary>Standort oder Einheit, wird mit durchsucht.</summary>
    public string? Info { get; set; }
    /// <summary>Name in der Direktauswahl der Lagedarstellung und unter dem Zeichen; null = nur ueber die Suche.</summary>
    public string? Quick { get; set; }
    /// <summary>Loeschwasser in Litern, wenn bekannt - fuer den Pendelverkehr.</summary>
    public int? Tank { get; set; }

    // Lernunterlage "Loeschfahrzeuge" der Hessischen Landesfeuerwehrschule; die erste passende Bezeichnung gilt.
    private static readonly (string Type, int Liters)[] StandardTanks =
    {
        ("LF20KATS", 1000), ("TLF4000", 4000), ("TLF3000", 3000), ("TLF2000", 2000), ("HLF20", 1600), ("HLF10", 1000), ("LF20", 2000), ("LF10", 1200), ("MLF", 600)
    };

    /// <summary>Mindestinhalt nach Norm, der zur Bezeichnung im Namen gehoert.</summary>
    public int? StandardTank()
    {
        var name = Plain(Name).ToUpperInvariant();
        return StandardTanks.Where(t => name.Contains(t.Type)).Select(t => (int?)t.Liters).FirstOrDefault();
    }

    /// <summary>
    /// Alle Woerter muessen in Name oder Info vorkommen: "sued hlf20" findet "Süddorf 01 HLF 20".
    /// Fahrzeuge, deren Name so beginnt, stehen vorn.
    /// </summary>
    public static List<CommandAidVehicle> Search(IEnumerable<CommandAidVehicle> vehicles, string typed)
    {
        var words = typed.Split(new[] { ' ', '-', '/', ',' }, StringSplitOptions.RemoveEmptyEntries).Select(Plain).Where(w => w.Length > 0).ToArray();
        if (words.Length == 0) return new();
        return vehicles.Where(v => Plain(v.Name + v.Info) is var text && words.All(text.Contains))
            .OrderBy(v => Plain(v.Name).StartsWith(words[0], StringComparison.Ordinal) ? 0 : 1).ToList();
    }

    private static string Plain(string text) => new(text.ToLowerInvariant().Replace("ä", "ae").Replace("ö", "oe").Replace("ü", "ue").Replace("ß", "ss")
        .Where(char.IsLetterOrDigit).ToArray());
}

public sealed class CommandAidPlaceKind
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Letter { get; set; } = "";
    public string Color { get; set; } = "";
    /// <summary>Gehoert zur kritischen Infrastruktur.</summary>
    public bool Critical { get; set; }
}

public sealed class CommandAidPlace
{
    /// <summary>Id der Ortsart; nur bei Orten, nicht bei Raeumen.</summary>
    public string? Kind { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Adresse bzw. was vor der Nutzung zu bedenken ist.</summary>
    public string? Info { get; set; }
    /// <summary>Weitere Angaben, stehen nach dem Antippen als eigene Zeilen da.</summary>
    public List<string> Notes { get; set; } = new();
    public double Lat { get; set; }
    public double Lon { get; set; }
}

/// <summary>Wind der DWD-Vorhersage fuer eine Stunde.</summary>
/// <param name="From">Richtung in Grad, aus der der Wind weht.</param>
/// <param name="Speed">km/h</param>
/// <param name="Gusts">km/h</param>
public sealed record WindHour(DateTimeOffset Time, int From, int? Speed, int? Gusts);
