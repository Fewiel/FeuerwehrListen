using System.Text.Json.Serialization;

namespace FeuerwehrListen.Client.Models;

/// <summary>
/// Lagedarstellung nach dem Vorbild von LAGEskizze. Der Aufbau ist zugleich die Austauschdatei
/// (Export/Import), auch mit der Android-App EFD Helfer - Feldnamen also nicht aendern.
/// </summary>
public sealed class SituationSketch
{
    public const string FormatName = "efd-lage";

    public string Format { get; set; } = FormatName;
    public int Version { get; set; } = 1;
    /// <summary>Einsatzstichwort</summary>
    public string Keyword { get; set; } = "";
    /// <summary>Einsatzort</summary>
    public string Location { get; set; } = "";
    /// <summary>Meldender</summary>
    public string Notify { get; set; } = "";
    /// <summary>Kuerzel dessen, der die Lage fuehrt.</summary>
    public string Acronym { get; set; } = "";
    /// <summary>Objektnummer</summary>
    public string Number { get; set; } = "";
    /// <summary>Datum-Uhrzeitgruppe, z. B. 252303dez26.</summary>
    public string Date { get; set; } = "";
    public List<SketchSymbol> Symbols { get; set; } = new();
    public List<SketchShape> Shapes { get; set; } = new();
}

/// <summary>Taktisches Zeichen auf der Karte.</summary>
public sealed class SketchSymbol
{
    /// <summary>Name aus taktische-zeichen.json.</summary>
    public string Name { get; set; } = "";
    public double Lat { get; set; }
    public double Lon { get; set; }
    /// <summary>Text ueber dem Zeichen.</summary>
    public string Top { get; set; } = "";
    public string Bottom { get; set; } = "";
    public string Comment { get; set; } = "";
}

/// <summary>Gezeichnete Linie, Flaeche, Kreis oder raeumlicher Einsatzabschnitt.</summary>
public sealed class SketchShape
{
    public const string Line = "line";
    public const string Area = "area";
    public const string Circle = "circle";
    /// <summary>Raeumlicher Einsatzabschnitt: Flaeche mit Bezeichnung (Label) und Leitung (Leader).</summary>
    public const string Section = "section";
    public static readonly string[] Kinds = { Line, Area, Circle, Section };

    public string Kind { get; set; } = Line;
    /// <summary>Punkte als [Breite, Laenge]; beim Kreis nur der Mittelpunkt.</summary>
    public List<double[]> Points { get; set; } = new();
    /// <summary>Meter, nur beim Kreis.</summary>
    public int Radius { get; set; }
    public string Color { get; set; } = "#C8102E";
    public bool Dashed { get; set; }
    public string Label { get; set; } = "";
    /// <summary>Abschnittsleiter, nur beim Einsatzabschnitt.</summary>
    public string Leader { get; set; } = "";
    public string Comment { get; set; } = "";

    /// <summary>Punkte bilden ein geschlossenes Vieleck.</summary>
    [JsonIgnore]
    public bool IsPolygon => Kind is Area or Section;
}

/// <summary>Gruppe aus taktische-zeichen.json (gebaut mit tools/taktische-zeichen).</summary>
public sealed record TacticalSignGroup(string Title, List<TacticalSign> Signs);

public sealed record TacticalSign(string Name, string Title, string Svg)
{
    /// <summary>Adresse fuer ein img-Element; als Bild eingebunden kann SVG nichts ausfuehren.</summary>
    public string Url => "data:image/svg+xml," + Uri.EscapeDataString(Svg);
}
