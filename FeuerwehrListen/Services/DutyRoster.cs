using System.Globalization;
using System.Text.RegularExpressions;

namespace FeuerwehrListen.Services;

/// <summary>Ein Dienst im Einsatzfuehrungsdienst. Person = null: im Plan ist niemand eingetragen.</summary>
public sealed record DutyShift(DateTime Start, DateTime End, string? Person);

/// <summary>
/// Dienstplan des Einsatzfuehrungsdienstes, gelesen aus einer Excel-Datei. Aufbau siehe
/// EINSATZFUEHRUNGSDIENST.md: Blatt "Ressourcen" (Name, Kuerzel) und je Monat ein Blatt
/// "Dezember 26" mit den Tagen in der Kopfzeile und einer Zeile je Zeitbereich.
/// </summary>
public sealed class DutyRoster
{
    private const int HeaderSearchRows = 6;
    private const int ShiftSearchRows = 6;
    private static readonly CultureInfo De = new("de-DE");
    private static readonly Regex TimeRange = new(@"(\d{1,2})[:.](\d{2}).*?(\d{1,2})[:.](\d{2})", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex SheetName = new(@"^(\p{L}+)\s+(\d{4}|\d{2})$", RegexOptions.Compiled);

    private readonly Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(int Year, int Month), XlsxReader.Sheet> _months = new();

    public DutyRoster(IEnumerable<XlsxReader.Sheet> sheets)
    {
        var all = sheets.ToList();
        var resources = all.FirstOrDefault(s => s.Name.Trim().Equals("Ressourcen", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException("Das Blatt „Ressourcen“ fehlt im Dienstplan.");
        foreach (var row in resources.Rows)
            if (resources.Get(row, 1) is string name && resources.Get(row, 2) is string code) _names[code] = name;
        foreach (var s in all)
            if (MonthOf(s.Name) is { } month) _months[month] = s;
    }

    public bool HasMonth(DateTime day) => _months.ContainsKey((day.Year, day.Month));

    /// <summary>Dienst zum Zeitpunkt; null, wenn der Plan dafuer keinen Zeitbereich kennt.</summary>
    public DutyShift? ShiftAt(DateTime time) =>
        // Nachts laeuft noch der Dienst vom Vortag (am Monatsersten also aus dem Vormonat).
        ShiftsOn(time.Date).Concat(ShiftsOn(time.Date.AddDays(-1))).FirstOrDefault(s => time >= s.Start && time < s.End);

    /// <summary>Dienste, die in den naechsten Tagen beginnen.</summary>
    public List<DutyShift> Upcoming(DateTime time, int days) =>
        Enumerable.Range(0, days + 1).SelectMany(i => ShiftsOn(time.Date.AddDays(i)))
            .Where(s => s.Start > time && s.Start <= time.AddDays(days)).ToList();

    private List<DutyShift> ShiftsOn(DateTime day)
    {
        if (!_months.TryGetValue((day.Year, day.Month), out var sheet)) return new();
        var header = Enumerable.Range(1, HeaderSearchRows).FirstOrDefault(r => DayAt(sheet, r, 2) == 1 && DayAt(sheet, r, 3) == 2);
        if (header == 0) return new();
        // Manche Blaetter wiederholen rechts eine zweite Tabelle - es zaehlt die erste.
        var col = Enumerable.Range(2, 31).FirstOrDefault(c => DayAt(sheet, header, c) == day.Day);
        if (col == 0) return new();

        var shifts = new List<DutyShift>();
        for (var row = header + 1; row <= header + ShiftSearchRows; row++)
        {
            var t = TimeRange.Match(sheet.Get(row, 1) ?? "");
            if (!t.Success) continue;
            var from = TimeOf(t.Groups[1].Value, t.Groups[2].Value);
            var to = TimeOf(t.Groups[3].Value, t.Groups[4].Value);
            var start = day + from;
            if (shifts.Any(s => s.Start == start)) continue;
            var code = sheet.Get(row, col);
            // Unbekanntes Kuerzel unveraendert zeigen statt den Dienst zu verschweigen.
            shifts.Add(new DutyShift(start, (to > from ? day : day.AddDays(1)) + to, code == null ? null : _names.GetValueOrDefault(code, code)));
        }
        return shifts.OrderBy(s => s.Start).ToList();
    }

    private static TimeSpan TimeOf(string hours, string minutes) => new(int.Parse(hours) % 24, int.Parse(minutes), 0);

    private static int? DayAt(XlsxReader.Sheet sheet, int row, int col) =>
        double.TryParse(sheet.Get(row, col), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? (int)d : null;

    /// <summary>Blaetter ohne Jahreszahl sind alte Staende und zaehlen bewusst nicht.</summary>
    private static (int Year, int Month)? MonthOf(string name)
    {
        var m = SheetName.Match(name.Trim());
        if (!m.Success) return null;
        var month = Array.FindIndex(De.DateTimeFormat.MonthNames, n => n.Equals(m.Groups[1].Value, StringComparison.OrdinalIgnoreCase));
        if (month < 0) return null;
        var year = int.Parse(m.Groups[2].Value);
        return (year < 100 ? 2000 + year : year, month + 1);
    }
}
