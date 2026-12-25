namespace FeuerwehrListen.Client.Models;

/// <summary>Abschnitt "supply" des Inhaltspakets: Richtwerte fuer den Versorgungsrechner.</summary>
public sealed class CommandAidSupply
{
    /// <summary>Liter je Person und angefangenem Zeitabschnitt.</summary>
    public double Liters { get; set; }
    /// <summary>Laenge eines Zeitabschnitts in Stunden.</summary>
    public int LitersHours { get; set; }
    /// <summary>Kalt- bzw. Warmverpflegung ab dieser Einsatzdauer in Stunden.</summary>
    public int ColdAfter { get; set; }
    public int WarmAfter { get; set; }
    /// <summary>Spaetestens nach so vielen Stunden wird abgeloest.</summary>
    public int ReliefAfter { get; set; }
    /// <summary>Quadratmeter je Fahrzeug im Bereitstellungsraum; 0 = nicht rechnen.</summary>
    public int AreaFrom { get; set; }
    public int AreaTo { get; set; }
    /// <summary>Einheiten zur Verpflegung, aufsteigend nach Personenzahl.</summary>
    public List<CommandAidSupplyUnit> Units { get; set; } = new();
}

public sealed class CommandAidSupplyUnit
{
    /// <summary>Versorgt hoechstens so viele Personen.</summary>
    public int People { get; set; }
    public string Name { get; set; } = "";
}

/// <summary>Eintrag des Bausteins "search": wird ueber Kuerzel oder Bezeichnung gefunden.</summary>
public sealed class CommandAidEntry
{
    public string Label { get; set; } = "";
    /// <summary>Kuerzel, die genau (sonst als Wortanfang) passen muessen.</summary>
    public List<string> Keys { get; set; } = new();
    public List<CommandAidRow> Rows { get; set; } = new();
}
