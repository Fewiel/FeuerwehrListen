namespace FeuerwehrListen.Client.Services;

/// <summary>Sichtungskategorie. Tote (EX, schwarz) stehen in der Spalte "tote".</summary>
public sealed record TriageCategory(string Key, string Title, string ColorName, string Color, string TextColor, string Meaning);

/// <summary>Patienten- und Personenuebersicht: eine Zeile je Einsatzabschnitt (EA), ueberall dieselben Zahlen.</summary>
public sealed class PersonCount
{
    public const string Prefix = "personen/";
    public const int MaxRows = 10;
    public const int MaxNumber = 50;
    private const int StartRows = 2;

    /// <summary>Spalten der Personenuebersicht; der Schluessel ist auch die Beschriftung.</summary>
    public static readonly string[] Groups = { "verletzte", "transportierte", "vermisste", "tote", "betroffene" };

    /// <summary>Kategorien nach BBK, Triage - Sichtung.</summary>
    public static readonly TriageCategory[] Categories =
    {
        new("sk1", "SK I", "rot", "#D90700", "#fff", "Vital bedroht, Sofortbehandlung"),
        new("sk2", "SK II", "gelb", "#FFD500", "#000", "Schwer verletzt / erkrankt, dringliche Behandlung"),
        new("sk3", "SK III", "grün", "#1E7B34", "#fff", "Leicht verletzt / erkrankt, nicht-dringliche Behandlung"),
        new("sk4", "SK IV", "blau", "#1565C0", "#fff", "Ohne Überlebenschance, palliative Versorgung")
    };

    public static readonly string[] CategoryKeys = Categories.Select(c => c.Key).ToArray();

    private readonly OperationNotes _notes;

    public PersonCount(OperationNotes notes) => _notes = notes;

    public static string RowPrefix(int row) => $"{Prefix}{row}/";
    public static string Key(int row, string column) => RowPrefix(row) + column;
    public const string StampKey = Prefix + "stand";
    public const string Sector = "ea";

    public string Value(int row, string column) => _notes[Key(row, column)];

    /// <summary>Zeilen, in denen etwas steht.</summary>
    public List<int> UsedRows => Enumerable.Range(0, MaxRows).Where(r => _notes.HasAny(RowPrefix(r))).ToList();

    /// <summary>Angezeigte Zeilen; belegte verschwinden nie.</summary>
    public int Rows => Math.Min(MaxRows, new[] { StartRows, int.TryParse(_notes[Prefix + "zeilen"], out var n) ? n : 0, UsedRows.LastOrDefault(-1) + 1 }.Max());

    public Task AddRowAsync() => _notes.SetAsync(Prefix + "zeilen", Math.Min(Rows + 1, MaxRows).ToString());

    /// <summary>Summe einer Spalte; null, solange nichts eingetragen ist.</summary>
    public int? ColumnSum(string column) => Sum(Enumerable.Range(0, MaxRows).Select(r => Value(r, column)));
    public int? RowSum(int row, IEnumerable<string> columns) => Sum(columns.Select(c => Value(row, c)));
    public int? Total(IEnumerable<string> columns) => Sum(columns.SelectMany(c => Enumerable.Range(0, MaxRows).Select(r => Value(r, c))));

    /// <summary>Kurzfassung, z. B. "verletzte 17, tote 1"; leer ohne Zahlen.</summary>
    public string Summary => string.Join(", ", Groups.Where(g => ColumnSum(g) != null).Select(g => $"{g} {ColumnSum(g)}"));

    private static int? Sum(IEnumerable<string> values)
    {
        var numbers = values.Select(v => int.TryParse(v, out var n) ? n : (int?)null).Where(n => n != null).ToList();
        return numbers.Count == 0 ? null : numbers.Sum();
    }
}
