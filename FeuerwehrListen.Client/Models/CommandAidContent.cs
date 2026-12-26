using System.Text.Json.Serialization;

namespace FeuerwehrListen.Client.Models;

/// <summary>
/// Inhalte der Fuehrungshilfen, so wie sie in inhalt.json des Inhaltspakets stehen. Die Texte pflegt
/// jede Feuerwehr selbst (Import in den Einstellungen) - im Quellcode steht nur das Beispiel.
/// Aufbau und alle Blockarten: FUEHRUNGSHILFEN.md.
/// </summary>
public sealed class CommandAidContent
{
    /// <summary>Version des Dateiformats, zurzeit 1.</summary>
    public int Format { get; set; }
    public string Title { get; set; } = "";
    /// <summary>Stand der Inhalte als freier Text, steht unter der Startseite.</summary>
    public string? Status { get; set; }
    /// <summary>Ids der Seiten im Hauptmenue.</summary>
    public List<string> Start { get; set; } = new();
    public List<CommandAidPage> Pages { get; set; } = new();
    /// <summary>Angaben fuer das Werkzeug "map".</summary>
    public CommandAidMap? Map { get; set; }
    /// <summary>Richtwerte fuer das Werkzeug "supply".</summary>
    public CommandAidSupply? Supply { get; set; }
    /// <summary>Angaben fuer das Werkzeug "heavyRain".</summary>
    public CommandAidHeavyRain? HeavyRain { get; set; }
    /// <summary>Wegenetz und Hoehen zur Karte, fuer die Werkzeuge "waterRelay" und "shuttle".</summary>
    public CommandAidTerrain? Terrain { get; set; }

    public CommandAidPage? Page(string? id) => Pages.FirstOrDefault(p => p.Id == id);

    /// <summary>Alle Alarmstichworte in der Reihenfolge der Seiten.</summary>
    public List<CommandAidKeyword> AllKeywords() => Pages.SelectMany(p => p.Blocks).SelectMany(b => b.Keywords).ToList();
}

/// <summary>Eine Seite: Untermenue (Entries), Dokument (File bzw. Images), Werkzeug (Tool) oder Uebersicht (Blocks).</summary>
public sealed class CommandAidPage
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>Zusatz unter dem Titel im Menue, z. B. Herausgeber und Stand eines Merkblatts.</summary>
    public string? Info { get; set; }
    /// <summary>Quellenangabe am Ende der Seite.</summary>
    public string? Source { get; set; }
    public List<string> Entries { get; set; } = new();
    /// <summary>PDF-Datei aus dem Paket.</summary>
    public string? File { get; set; }
    /// <summary>Seiten des Dokuments als Bilder - Handys zeigen PDF in installierten Apps unzuverlaessig.</summary>
    public List<string> Images { get; set; } = new();
    public List<CommandAidBlock> Blocks { get; set; } = new();

    /// <summary>Eingebautes Einsatzwerkzeug, siehe <see cref="Tools"/>.</summary>
    public string? Tool { get; set; }
    /// <summary>Nur bei Tool = "report": Seite, deren Eingaben die Lageuebersicht zeigt.</summary>
    public string? Topic { get; set; }

    public const string ToolPersons = "persons";
    public const string ToolBuilding = "building";
    public const string ToolPlanning = "planning";
    public const string ToolReport = "report";
    public const string ToolMap = "map";
    public const string ToolSupply = "supply";
    public const string ToolHeavyRain = "heavyRain";
    public const string ToolWaterRelay = "waterRelay";
    public const string ToolShuttle = "shuttle";
    public static readonly string[] Tools = { ToolPersons, ToolBuilding, ToolPlanning, ToolReport, ToolMap, ToolSupply, ToolHeavyRain, ToolWaterRelay, ToolShuttle };

    public bool IsMenu => Entries.Count > 0;
    public bool IsDocument => File != null || Images.Count > 0;
}

/// <summary>Baustein einer Seite. Welche Felder gelten, bestimmt <see cref="Type"/>.</summary>
public sealed class CommandAidBlock
{
    public const string Heading = "heading";
    public const string Paragraph = "paragraph";
    public const string Bullets = "bullets";
    public const string Facts = "facts";
    public const string Letters = "letters";
    public const string Picture = "picture";
    public const string Phones = "phones";
    public const string Websites = "websites";
    public const string KeywordList = "keywords";
    public const string KeywordSearch = "keywordSearch";
    public const string Link = "link";
    public const string Checklist = "checklist";
    /// <summary>Uhr mit Start und Ende, z. B. Menschenrettung.</summary>
    public const string Timer = "timer";
    /// <summary>Frist in Minuten ab einem Zeitpunkt, z. B. eine Meldefrist.</summary>
    public const string Deadline = "deadline";
    /// <summary>Auswahl einer Zahl von 1 bis Max.</summary>
    public const string Number = "number";
    /// <summary>Suchfeld ueber viele gleich aufgebaute Eintraege, z. B. Kurzwahlen je Kreis.</summary>
    public const string Search = "search";
    /// <summary>Karten des Graslandfeuerindex vom Deutschen Wetterdienst.</summary>
    public const string FireIndex = "fireIndex";
    /// <summary>Pegelstaende aus dem Hochwasserportal NRW.</summary>
    public const string Gauges = "gauges";

    public static readonly string[] Types =
        { Heading, Paragraph, Bullets, Facts, Letters, Picture, Phones, Websites, KeywordList, KeywordSearch, Link,
            Checklist, Timer, Deadline, Number, Search, FireIndex, Gauges };

    public string Type { get; set; } = "";
    public string? Text { get; set; }
    /// <summary>Bild (Dateiname) bzw. Zielseite (Id).</summary>
    public string? File { get; set; }
    public string? Page { get; set; }
    public List<string> Items { get; set; } = new();
    /// <summary>Paare aus Bezeichnung und Text: Fakten, Merkwoerter, Telefonnummern, Websites.</summary>
    public List<CommandAidRow> Rows { get; set; } = new();
    public List<CommandAidKeyword> Keywords { get; set; } = new();
    /// <summary>Speicherschluessel von Uhr, Frist und Zahl. Gleiche Id auf mehreren Seiten = dieselbe Eingabe.</summary>
    public string? Id { get; set; }
    public int Max { get; set; }
    public int Minutes { get; set; }
    /// <summary>Nur bei Type = "timer": Auswahl einer Zahl in der Uhr, z. B. der Kraefteansatz in Gruppen.</summary>
    [JsonPropertyName("number")]
    public CommandAidNumber? Choice { get; set; }
    /// <summary>Nur bei Type = "search".</summary>
    public List<CommandAidEntry> Entries { get; set; } = new();
    /// <summary>Nur bei Type = "checklist".</summary>
    public CommandAidChecklist? List { get; set; }
}

/// <summary>Stand und Anzahl der Karten zum Graslandfeuerindex, die erste gilt fuer heute.</summary>
public sealed record FireIndexInfo(DateTimeOffset Issued, int Maps);

/// <summary>Letzte Wasserstaende und wann sie abgerufen wurden.</summary>
public sealed record GaugeReadings(DateTimeOffset CheckedAt, List<GaugeReading> Gauges);

/// <param name="Time">Zeitpunkt der Messung.</param>
public sealed record GaugeReading(string Station, string Value, string Unit, DateTimeOffset? Time)
{
    /// <summary>Das Portal nennt auch Pegel, die seit Stunden oder Monaten nichts mehr melden.</summary>
    public bool IsOld(DateTimeOffset now) => now - Time > TimeSpan.FromHours(3);
}

public sealed class CommandAidNumber
{
    /// <summary>Speicherschluessel wie bei Type = "number".</summary>
    public string Id { get; set; } = "";
    public string Text { get; set; } = "";
    public int Max { get; set; }
}

public sealed class CommandAidChecklist
{
    /// <summary>Speicherschluessel der Haken - nicht aendern, solange ein Einsatz laeuft.</summary>
    public string Id { get; set; } = "";
    public string? Title { get; set; }
    /// <summary>Hinweis ueber den Punkten, z. B. die Quelle.</summary>
    public string? Note { get; set; }
    public bool Numbered { get; set; }
    /// <summary>Zweites Antippen setzt "nicht erforderlich".</summary>
    public bool CanSkip { get; set; }
    /// <summary>Von den Punkten gilt immer nur einer.</summary>
    public bool OneOf { get; set; }
    /// <summary>Beschriftung eines Textfelds unter den Punkten.</summary>
    public string? FreeText { get; set; }
    /// <summary>"checked": In der Lageuebersicht stehen nur die angekreuzten Punkte, z. B. Meldegruende.</summary>
    public string? Report { get; set; }
    public const string ReportChecked = "checked";
    public List<CommandAidPoint> Points { get; set; } = new();
}

public sealed class CommandAidPoint
{
    public string Text { get; set; } = "";
    public string? Detail { get; set; }
    /// <summary>Zwischenueberschrift ueber diesem Punkt.</summary>
    public string? Heading { get; set; }
    /// <summary>Seite, die der Punkt oeffnet; abgehakt wird dann nur ueber das Kaestchen.</summary>
    public string? Page { get; set; }
    /// <summary>Weitere Punkte, sichtbar, solange dieser abgehakt ist.</summary>
    public CommandAidChecklist? Sub { get; set; }
}

public sealed class CommandAidRow
{
    public string Label { get; set; } = "";
    public string? Text { get; set; }
    /// <summary>Nur bei Websites.</summary>
    public string? Url { get; set; }
}

/// <summary>Zeile der Alarm- und Ausrueckeordnung.</summary>
public sealed class CommandAidKeyword
{
    public string Name { get; set; } = "";
    public string? Group { get; set; }
    public List<string> Forces { get; set; } = new();
    public string? Others { get; set; }
}
