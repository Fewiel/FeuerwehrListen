using FeuerwehrListen.Client.Models;

namespace FeuerwehrListen.Client.Services;

/// <summary>Angabe im Bericht; mehrere Items erscheinen als Aufzaehlung.</summary>
public sealed record ReportLine(string? Label, List<string> Items)
{
    public ReportLine(string? label, string text) : this(label, new List<string> { text }) { }
}

/// <param name="Tool">Werkzeug, dessen Zeichnung oder Tabelle zum Abschnitt gehoert (CommandAidPage.Tool).</param>
public sealed record ReportSection(string Title, List<ReportLine> Lines, string? Tool = null);

/// <summary>
/// Lageuebersicht zu einer Seite. Sie gibt nur wieder, was eingetragen ist, und nennt alles andere
/// "offen"; Schluesse zieht sie nicht.
/// </summary>
public sealed class SituationReport
{
    private const string OpenText = "offen";
    private readonly CommandAidContent _content;
    private readonly OperationNotes _notes;
    private readonly DateTimeOffset _now;

    public string Title { get; }
    public List<ReportSection> Sections { get; }
    public DateTimeOffset CreatedAt => _now;

    /// <summary>Nur die Einsatzplanung - eine breite Tabelle, die im Querformat gedruckt wird.</summary>
    public bool IsWide => Sections.All(s => s.Tool == CommandAidPage.ToolPlanning);

    /// <summary>Hat die Seite Eingaben, zu denen es einen Bericht gibt?</summary>
    public static bool Exists(CommandAidPage page) =>
        page.Tool is CommandAidPage.ToolPersons or CommandAidPage.ToolBuilding or CommandAidPage.ToolPlanning
        || page.Blocks.Any(b => b.Type is CommandAidBlock.Checklist or CommandAidBlock.Timer or CommandAidBlock.Deadline or CommandAidBlock.Number);

    public SituationReport(CommandAidContent content, CommandAidPage page, OperationNotes notes)
    {
        _content = content;
        _notes = notes;
        _now = notes.Now;
        Title = page.Title;
        // Nur WIRKLICH gleiche Abschnitte zusammenfassen (dasselbe Werkzeug ueber mehrere Wege).
        // Zwei Checklisten ohne eigenen Titel heissen beide "Checkpunkte", sind aber verschieden.
        Sections = ForPage(page).DistinctBy(s => (s.Title, string.Join("\u001e", s.Lines.Select(l => l.Label + "\u001f" + string.Join("\u001f", l.Items))))).ToList();
    }

    private IEnumerable<ReportSection> ForPage(CommandAidPage page)
    {
        switch (page.Tool)
        {
            case CommandAidPage.ToolPersons: return new[] { Persons(page) };
            case CommandAidPage.ToolBuilding: return new[] { Building(page) };
            case CommandAidPage.ToolPlanning: return new[] { Planning(page) };
        }
        var deadline = page.Blocks.FirstOrDefault(b => b.Type == CommandAidBlock.Deadline);
        // Gehoert zur Seite eine Frist, stehen ihre Checklisten bei der Meldung statt bei den Checkpunkten.
        return deadline != null ? new[] { Message(page, deadline) } : page.Blocks.SelectMany(ForBlock);
    }

    private IEnumerable<ReportSection> ForBlock(CommandAidBlock block)
    {
        switch (block.Type)
        {
            case CommandAidBlock.Checklist:
                yield return new(block.List!.Title ?? "Checkpunkte",
                    DoneAndOpen(block.List).Concat(SubLines(block.List)).Concat(FreeTextLine(block.List)).ToList());
                foreach (var target in block.List.Points.Select(p => _content.Page(p.Page)).OfType<CommandAidPage>())
                    if (target.Blocks.FirstOrDefault(b => b.Type == CommandAidBlock.Deadline) is { } d) yield return Message(target, d);
                break;
            case CommandAidBlock.Timer:
                yield return Timer(block);
                break;
            case CommandAidBlock.Number:
                yield return new(block.Text!, One(new ReportLine(null, Number(block.Id!))));
                break;
            case CommandAidBlock.Link when _content.Page(block.Page) is { Tool: not null and not CommandAidPage.ToolReport } tool:
                foreach (var s in ForPage(tool)) yield return s;
                break;
        }
    }

    // ------------------------------------------------------------ Checklisten

    /// <summary>Unterpunkte erscheinen nur, solange ihr Punkt abgehakt ist - genau wie in der Checkliste.</summary>
    private IEnumerable<ReportLine> SubLines(CommandAidChecklist list)
    {
        foreach (var point in list.Points.Where(p => p.Sub != null && Is(list, p, PointState.Done)))
        {
            var sub = point.Sub!;
            var title = sub.Title ?? point.Text;
            if (sub.OneOf)
            {
                var chosen = sub.Points.FirstOrDefault(p => Is(sub, p, PointState.Done));
                yield return new(title, chosen == null ? OpenText : chosen.Text + At(sub, chosen));
            }
            else if (sub.Points.Count == 1)
            {
                var only = sub.Points[0];
                yield return new(only.Text, ChecklistState.Get(_notes, sub, only) switch
                {
                    PointState.Done => "erledigt" + At(sub, only),
                    PointState.NotNeeded => "nicht erforderlich" + At(sub, only),
                    _ => OpenText
                });
            }
            else
            {
                foreach (var line in DoneAndOpen(sub, title + ": ")) yield return line;
            }
            foreach (var line in FreeTextLine(sub)) yield return line with { Label = $"{title}: {line.Label}" };
            foreach (var line in SubLines(sub)) yield return line;
        }
    }

    /// <summary>Das Textfeld unter den Punkten, wenn etwas darin steht.</summary>
    private IEnumerable<ReportLine> FreeTextLine(CommandAidChecklist list)
    {
        var text = _notes[ChecklistState.FreeTextKey(list)].Trim();
        if (list.FreeText != null && text.Length > 0)
            yield return new(list.FreeText, text + Stamp(ChecklistState.FreeTextKey(list)));
    }

    private List<ReportLine> DoneAndOpen(CommandAidChecklist list, string prefix = "")
    {
        List<string> Points(PointState state) => list.Points.Where(p => Is(list, p, state)).Select(p => p.Text + At(list, p)).ToList();
        static List<string> OrNothing(List<string> l) => l.Count > 0 ? l : new() { "nichts" };
        var lines = new List<ReportLine> { new(prefix + "Erledigt", OrNothing(Points(PointState.Done))) };
        if (Points(PointState.NotNeeded) is { Count: > 0 } skipped) lines.Add(new(prefix + "Nicht erforderlich", skipped));
        lines.Add(new(prefix + "Offen", OrNothing(Points(PointState.Open))));
        return lines;
    }

    private bool Is(CommandAidChecklist list, CommandAidPoint point, PointState state) => ChecklistState.Get(_notes, list, point) == state;
    private string At(CommandAidChecklist list, CommandAidPoint point) => Stamp(ChecklistState.Key(list, point));

    // ------------------------------------------------------------ Zeiten

    private ReportSection Message(CommandAidPage page, CommandAidBlock deadline)
    {
        var times = new OperationTimes(_notes, deadline.Id!);
        var lines = new List<ReportLine>
        {
            new("Abgesetzt", times.End is { } sent ? $"um {Clock(sent)} Uhr" : OpenText),
            new("Frist", times.Start is { } start ? $"von {Clock(start)} Uhr bis {Clock(times.Until(deadline.Minutes)!.Value)} Uhr{AddedLater(start, times.StartKey)}" : "nicht gestartet")
        };
        var lists = page.Blocks.Where(b => b.Type == CommandAidBlock.Checklist).Select(b => b.List!).ToList();
        foreach (var group in lists.Where(l => l.Report == CommandAidChecklist.ReportChecked).GroupBy(l => l.Title ?? "Angekreuzt"))
        {
            var ticked = group.SelectMany(l => l.Points.Where(p => Is(l, p, PointState.Done)).Select(p => p.Text + At(l, p))).ToList();
            lines.Add(new(group.Key, ticked.Count > 0 ? ticked : new() { "keine" }));
        }
        foreach (var list in lists.Where(l => l.Report != CommandAidChecklist.ReportChecked))
        {
            var title = list.Title ?? "Angaben";
            // Solange nichts abgehakt ist, genuegt ein "offen" statt der ganzen Liste.
            if (list.Points.All(p => Is(list, p, PointState.Open))) lines.Add(new(title, OpenText));
            else lines.AddRange(DoneAndOpen(list, title + ": "));
        }
        return new(page.Title, lines);
    }

    private ReportSection Timer(CommandAidBlock block)
    {
        var times = new OperationTimes(_notes, block.Id!);
        var number = block.Choice is { } c ? new List<ReportLine> { new(c.Text, Number(c.Id)) } : new();
        if (times.Start is not { } start) return new(block.Text!, One(new ReportLine(number.Count > 0 ? "Uhr" : null, OpenText)).Concat(number).ToList());
        var length = (times.End ?? _now) - start;
        var minutes = (int)Math.Max(0, length.TotalMinutes);
        return new(block.Text!, new List<ReportLine>
        {
            new("Gestartet", $"um {Clock(start)} Uhr{AddedLater(start, times.StartKey)}"),
            new("Beendet", times.End is { } end ? $"um {Clock(end)} Uhr" : OpenText),
            new(times.End == null ? "Dauer bisher" : "Dauer", minutes < 60 ? $"{minutes} Min." : $"{minutes / 60} Std. {minutes % 60} Min.")
        }.Concat(number).ToList());
    }

    private string Number(string id) => _notes[$"zahl/{id}"].Length == 0 ? OpenText : _notes[$"zahl/{id}"] + Stamp($"zahl/{id}");

    // ------------------------------------------------------------ Werkzeuge

    private ReportSection Building(CommandAidPage page)
    {
        var building = new BuildingCheck(_notes);
        if (!building.IsDrawn) return new(page.Title, One(new ReportLine(null, OpenText)));
        string State(string area)
        {
            var name = building.State(area) switch { AreaState.Searched => "durchsucht", AreaState.Fire => "Brand", AreaState.Smoke => "verraucht", _ => null };
            return name == null ? OpenText : name + (building.ChangedAt(area) is { } t ? $" ({Clock(t)} Uhr)" : "");
        }
        var lines = One(new ReportLine("Stand", building.Progress));
        foreach (var floor in building.Floors)
            lines.Add(new(floor, string.Join(", ", Enumerable.Range(1, building.Units(floor)).Select(n => $"NE {n} {State(BuildingCheck.UnitArea(floor, n))}"))));
        foreach (var stairs in building.Columns.Where(c => c.Area != null)) lines.Add(new(stairs.Title, State(stairs.Area!)));
        return new(page.Title, lines, CommandAidPage.ToolBuilding);
    }

    private ReportSection Persons(CommandAidPage page)
    {
        var count = new PersonCount(_notes);
        var lines = new List<ReportLine>();
        if (_notes[PersonCount.StampKey].Trim() is { Length: > 0 } stamp) lines.Add(new("Datum - Uhrzeit - Gruppe", stamp));
        if (count.UsedRows.Count == 0) return new(page.Title, lines.Append(new ReportLine(null, OpenText)).ToList());
        var changes = count.UsedRows.Select(r => (Row: r, Time: _notes.LastChange(PersonCount.RowPrefix(r))!.Value));
        lines.Add(new("Zuletzt geändert", string.Join(", ", changes.Select(c =>
            $"{(count.Value(c.Row, PersonCount.Sector) is { Length: > 0 } ea ? "EA " + ea : $"Zeile {c.Row + 1}")} um {Clock(c.Time)} Uhr"))));
        return new(page.Title, lines, CommandAidPage.ToolPersons);
    }

    private ReportSection Planning(CommandAidPage page)
    {
        var rows = new OperationPlan(_notes).UsedRows;
        if (rows.Count == 0) return new(page.Title, One(new ReportLine(null, OpenText)), CommandAidPage.ToolPlanning);
        var changes = rows.Select((r, i) => $"Zeile {i + 1} um {Clock(_notes.LastChange(OperationPlan.RowPrefix(r))!.Value)} Uhr");
        return new(page.Title, One(new ReportLine("Zuletzt geändert", string.Join(", ", changes))), CommandAidPage.ToolPlanning);
    }

    // ------------------------------------------------------------ Helfer

    private static List<ReportLine> One(ReportLine line) => new() { line };

    /// <summary>Zeitpunkt des Eintragens in Klammern; leer, wenn nichts eingetragen ist.</summary>
    private string Stamp(string key) => _notes.EnteredAt(key) is { } t ? $" ({Clock(t)} Uhr)" : "";

    /// <summary>Hinweis, wenn eine Uhrzeit spaeter nachgetragen wurde.</summary>
    private string AddedLater(DateTimeOffset time, string key) =>
        _notes.EnteredAt(key) is { } entered && entered - time >= TimeSpan.FromMinutes(1) ? $" (eingetragen {Clock(entered)} Uhr)" : "";

    /// <summary>Uhrzeit, bei einem anderen Tag als heute mit Datum.</summary>
    private string Clock(DateTimeOffset t) => t.ToString(t.Date == _now.Date ? "HH:mm" : "dd.MM. HH:mm");
}
