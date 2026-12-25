namespace FeuerwehrListen.Client.Services;

/// <summary>Zustand eines Bereichs in der Reihenfolge des Antippens.</summary>
public enum AreaState { Open, Searched, Fire, Smoke }

/// <summary>Lage des Treppenraums im Haus.</summary>
public enum Stairs { None, Left, Middle, Right, Two }

/// <summary>Spalte des gezeichneten Hauses: ein Treppenraum (Area) oder die Nutzungseinheiten einer Seite.</summary>
public sealed record BuildingColumn(string? Area, string Title, int Side);

/// <summary>
/// Gebaeudekontrolle: welche Geschosse und Nutzungseinheiten (NE) es gibt und welche durchsucht sind.
/// Alle Seiten der Fuehrungshilfen zeigen dasselbe Gebaeude.
/// </summary>
public sealed class BuildingCheck
{
    public const string Prefix = "gebaeude/";
    public const int MaxUnits = 6;
    private const string StairsLeft = "treppenraum", StairsRight = "treppenraum2", Drawn = Prefix + "gezeichnet";

    /// <summary>Geschosse von oben nach unten, wie sie im Haus liegen.</summary>
    public static readonly string[] AllFloors = { "3. OG", "2. OG", "1. OG", "EG", Cellar };
    public const string Cellar = "Keller";

    private static readonly string[] StateCodes = { "", "x", "b", "r" };
    private readonly OperationNotes _notes;

    public BuildingCheck(OperationNotes notes) => _notes = notes;

    /// <summary>Anzahl der Nutzungseinheiten; 0 heisst, das Geschoss gibt es nicht.</summary>
    public int Units(string floor) => int.TryParse(_notes[UnitsKey(floor)], out var n) ? Math.Clamp(n, 0, MaxUnits) : 0;

    public Task SetUnitsAsync(string floor, int count) => _notes.SetAsync(UnitsKey(floor), count <= 0 ? "" : Math.Min(count, MaxUnits).ToString());

    public Stairs Stairs => Enum.TryParse<Stairs>(_notes[Prefix + "lage"], out var s) ? s : Stairs.None;

    public Task SetStairsAsync(Stairs value) => _notes.SetAsync(Prefix + "lage", value.ToString());

    public List<string> Floors => AllFloors.Where(f => Units(f) > 0).ToList();
    public List<string> FloorsAboveGround => Floors.Where(f => f != Cellar).ToList();

    /// <summary>Mittig geht der Treppenraum nur durch den Keller, wenn sich dessen Einheiten auf beide Seiten verteilen lassen.</summary>
    public bool StairsReachCellar => Units(Cellar) > 0 && (Stairs != Stairs.Middle || Units(Cellar) % 2 == 0);

    /// <summary>Spalten des Hauses von links nach rechts.</summary>
    public List<BuildingColumn> Columns
    {
        get
        {
            var units = new BuildingColumn(null, "", 0);
            var only = new BuildingColumn(StairsLeft, "Treppenraum", -1);
            return Stairs switch
            {
                Stairs.Left => new() { only, units },
                Stairs.Right => new() { units, only },
                Stairs.Middle => new() { units, only, new(null, "", 1) },
                Stairs.Two => new() { new(StairsLeft, "Treppenraum links", -1), units, new(StairsRight, "Treppenraum rechts", -1) },
                _ => new() { units }
            };
        }
    }

    /// <summary>Einheiten einer Spalte; bei mittigem Treppenraum verteilen sie sich auf links (0) und rechts (1).</summary>
    public IEnumerable<int> UnitsOf(string floor, int side)
    {
        var all = Units(floor);
        var left = Stairs == Stairs.Middle ? all / 2 : all;
        return side == 0 ? Enumerable.Range(1, left) : Enumerable.Range(left + 1, all - left);
    }

    public bool IsDrawn => _notes[Drawn].Length > 0;

    /// <summary>Schliesst die Auswahl ab. Markierungen bleiben, ausser fuer Bereiche, die es nicht mehr gibt.</summary>
    public Task DrawAsync()
    {
        var existing = Areas().ToHashSet();
        var gone = AllFloors.SelectMany(f => Enumerable.Range(1, MaxUnits).Select(n => UnitArea(f, n))).Append(StairsLeft).Append(StairsRight)
            .Where(a => !existing.Contains(a)).Select(a => (StateKey(a), ""));
        return _notes.SetAsync(gone.Append((Drawn, "x")).ToArray());
    }

    public Task EditAsync() => _notes.SetAsync(Drawn, "");

    public AreaState State(string area) => (AreaState)Math.Max(0, Array.IndexOf(StateCodes, _notes[StateKey(area)]));

    public Task AdvanceAsync(string area) => _notes.SetAsync(StateKey(area), StateCodes[((int)State(area) + 1) % StateCodes.Length]);

    public DateTimeOffset? ChangedAt(string area) => _notes.EnteredAt(StateKey(area));

    /// <summary>Brand und Rauch zaehlen nicht als durchsucht, denn das sagt die Markierung nicht aus.</summary>
    public string Progress
    {
        get
        {
            var areas = Areas().ToList();
            var done = areas.Count(a => State(a) == AreaState.Searched);
            var parts = new List<string> { done == areas.Count ? $"Alles durchsucht ({done} von {done})" : $"{done} von {areas.Count} Bereichen durchsucht" };
            void Marked(string name, AreaState state)
            {
                var hit = areas.Where(a => State(a) == state).Select(Name).ToList();
                if (hit.Count > 0) parts.Add($"{name}: {string.Join(", ", hit)}");
            }
            Marked("Brand", AreaState.Fire);
            Marked("verraucht", AreaState.Smoke);
            return string.Join("; ", parts);
        }
    }

    public static string UnitArea(string floor, int unit) => $"{floor}/{unit}";

    private IEnumerable<string> Areas() =>
        Floors.SelectMany(f => Enumerable.Range(1, Units(f)).Select(n => UnitArea(f, n))).Concat(Columns.Select(c => c.Area).OfType<string>());

    private string Name(string area) =>
        area.Split('/') is [var floor, var unit] ? $"{floor} NE {unit}" : Columns.FirstOrDefault(c => c.Area == area)?.Title ?? "Treppenraum";

    private static string UnitsKey(string floor) => $"{Prefix}einheiten/{floor}";
    private static string StateKey(string area) => $"{Prefix}bereich/{area}";
}
