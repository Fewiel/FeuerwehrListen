namespace FeuerwehrListen.Client.Services;

/// <summary>Einsatzplanung: Tabelle mit einer Zeile je Gefahr oder Problem, ueberall dieselben Eingaben.</summary>
public sealed class OperationPlan
{
    public const string Prefix = "plan/";
    private const int FirstRows = 3;

    /// <param name="Width">Breite in Prozent der Tabelle.</param>
    public sealed record Field(string Key, string Title, int Width);

    public static readonly Field[] Fields =
    {
        new("prio", "Prio.", 8), new("gefahr", "Gefahr / Problem", 28), new("taktik", "Taktik", 15),
        new("umsetzung", "Umsetzung", 29), new("nach", "Nachforderung", 20)
    };

    private readonly OperationNotes _notes;

    public OperationPlan(OperationNotes notes) => _notes = notes;

    public static string RowPrefix(int row) => $"{Prefix}{row}/";
    public static string Key(int row, Field field) => RowPrefix(row) + field.Key;
    public string Value(int row, Field field) => _notes[Key(row, field)].Trim();

    /// <summary>Angezeigte Zeilen, auch leere.</summary>
    public int Count => Math.Max(FirstRows, int.TryParse(_notes[Prefix + "anzahl"], out var n) ? n : 0);
    public Task AddRowAsync() => _notes.SetAsync(Prefix + "anzahl", (Count + 1).ToString());

    public List<int> UsedRows => Enumerable.Range(0, Count).Where(r => Fields.Any(f => Value(r, f).Length > 0)).ToList();

    public string Summary => UsedRows.Count switch { 0 => "", 1 => "1 Punkt", var n => $"{n} Punkte" };
}
