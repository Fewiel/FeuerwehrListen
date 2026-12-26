namespace FeuerwehrListen.Client.Models;

/// <summary>Angaben fuer das Werkzeug "heavyRain": Wassertiefen bei Starkregen als Bildkacheln ueber der Karte.</summary>
public sealed class CommandAidHeavyRain
{
    /// <summary>Berechnete Regenmengen, aufsteigend. Nur sie sind waehlbar, dazwischen wird nichts geschaetzt.</summary>
    public List<CommandAidRainStep> Steps { get; set; } = new();
    /// <summary>Tiefenstufen: Farbe in den Kacheln und ihre Bedeutung.</summary>
    public List<CommandAidRainDepth> Depths { get; set; } = new();
    /// <summary>Kacheln zum Vergroessern; ihre Farben muessen genau denen in <see cref="Depths"/> entsprechen.</summary>
    public CommandAidRainTiles Detail { get; set; } = new();
    /// <summary>Groebere Kacheln fuer die herausgezoomte Karte.</summary>
    public CommandAidRainTiles Overview { get; set; } = new();
    /// <summary>Berechnetes Gebiet als Vieleck [x, y] in Metern vom Nullpunkt; ohne Angabe gelten die Kacheln.</summary>
    public List<double[]> Area { get; set; } = new();
    /// <summary>Was die Berechnung nicht beruecksichtigt.</summary>
    public string Note { get; set; } = "";
    /// <summary>Quellen und weitere Karten.</summary>
    public List<CommandAidRow> Links { get; set; } = new();

    /// <summary>Alle Kacheln, die das Paket enthalten muss.</summary>
    public IEnumerable<string> Files() => from tiles in new[] { Detail, Overview }
                                          from step in Steps
                                          where step.Id != null
                                          from tile in tiles.Tiles
                                          where tile.Length == 2
                                          select $"{tiles.Prefix}-{step.Id}_{tile[0]}_{tile[1]}.webp";
}

public sealed class CommandAidRainStep
{
    /// <summary>Teil des Dateinamens der Kacheln; fehlt bei der Stufe ohne Regen.</summary>
    public string? Id { get; set; }
    /// <summary>Beschriftung am Regler, z. B. "50 mm".</summary>
    public string Label { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Info { get; set; }
}

public sealed class CommandAidRainDepth
{
    public string Color { get; set; } = "";
    public string Text { get; set; } = "";
}

/// <summary>Quadratische Kacheln; Kachel [i, j] beginnt i * Edge Meter oestlich und j * Edge Meter suedlich vom Nullpunkt der Karte.</summary>
public sealed class CommandAidRainTiles
{
    /// <summary>Datei: Prefix-Stufe_i_j.webp</summary>
    public string Prefix { get; set; } = "";
    /// <summary>Kantenlaenge in Metern.</summary>
    public int Edge { get; set; }
    public List<int[]> Tiles { get; set; } = new();
}
