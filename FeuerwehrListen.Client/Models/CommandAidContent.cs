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

    public CommandAidPage? Page(string? id) => Pages.FirstOrDefault(p => p.Id == id);

    /// <summary>Alle Alarmstichworte in der Reihenfolge der Seiten.</summary>
    public List<CommandAidKeyword> AllKeywords() => Pages.SelectMany(p => p.Blocks).SelectMany(b => b.Keywords).ToList();
}

/// <summary>Eine Seite: Untermenue (Entries), Dokument (File bzw. Images) oder Uebersicht (Blocks).</summary>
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

    public static readonly string[] Types =
        { Heading, Paragraph, Bullets, Facts, Letters, Picture, Phones, Websites, KeywordList, KeywordSearch, Link };

    public string Type { get; set; } = "";
    public string? Text { get; set; }
    /// <summary>Bild (Dateiname) bzw. Zielseite (Id).</summary>
    public string? File { get; set; }
    public string? Page { get; set; }
    public List<string> Items { get; set; } = new();
    /// <summary>Paare aus Bezeichnung und Text: Fakten, Merkwoerter, Telefonnummern, Websites.</summary>
    public List<CommandAidRow> Rows { get; set; } = new();
    public List<CommandAidKeyword> Keywords { get; set; } = new();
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
