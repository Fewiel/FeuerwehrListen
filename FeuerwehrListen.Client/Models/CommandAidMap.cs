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
    /// <summary>Moegliche Bereitstellungsraeume.</summary>
    public List<CommandAidPlace> Staging { get; set; } = new();
    /// <summary>Moegliche Betreuungsraeume.</summary>
    public List<CommandAidPlace> Care { get; set; } = new();
}

public sealed class CommandAidPlaceKind
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Letter { get; set; } = "";
    public string Color { get; set; } = "";
}

public sealed class CommandAidPlace
{
    /// <summary>Id der Ortsart; nur bei Orten, nicht bei Raeumen.</summary>
    public string? Kind { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Adresse bzw. was vor der Nutzung zu bedenken ist.</summary>
    public string? Info { get; set; }
    public double Lat { get; set; }
    public double Lon { get; set; }
}

/// <summary>Wind der DWD-Vorhersage fuer eine Stunde.</summary>
/// <param name="From">Richtung in Grad, aus der der Wind weht.</param>
/// <param name="Speed">km/h</param>
/// <param name="Gusts">km/h</param>
public sealed record WindHour(DateTimeOffset Time, int From, int? Speed, int? Gusts);
