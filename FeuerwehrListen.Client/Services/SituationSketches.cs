using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using FeuerwehrListen.Client.Models;
using Microsoft.JSInterop;

namespace FeuerwehrListen.Client.Services;

/// <summary>
/// Gespeicherte Lagen. Wie die uebrigen Eingaben im Einsatz bleiben sie im Browser dieses Geraets;
/// auf ein anderes Geraet kommen sie als Datei (Export und Import).
/// </summary>
public sealed class SituationSketches
{
    private const string StorageKey = "fw-lagen";
    public const int MaxFile = 1024 * 1024;
    private const int MaxItems = 500, MaxText = 500;
    private static readonly string[] Months = { "jan", "feb", "mär", "apr", "mai", "jun", "jul", "aug", "sep", "okt", "nov", "dez" };
    private static readonly string[] SectionColors = { "#0057B8", "#1E7B34", "#B35C00", "#111111", "#C8102E" };
    private static readonly Regex Color = new("^#[0-9A-Fa-f]{6}$");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <param name="Changed">Unix-Zeit der letzten Aenderung in Millisekunden.</param>
    public sealed record Entry(string Id, long Changed, SituationSketch Sketch);
    private sealed record Stored(string Current, List<Entry> Sketches);

    private readonly IJSRuntime _js;
    private readonly TimeProvider _clock;
    private List<Entry> _entries = new();
    private string _current = "";

    public SituationSketches(IJSRuntime js) : this(js, TimeProvider.System) { }

    public SituationSketches(IJSRuntime js, TimeProvider clock)
    {
        _js = js;
        _clock = clock;
    }

    public bool Loaded { get; private set; }
    /// <summary>Der Browser hat das Speichern abgelehnt (Speicher voll oder gesperrt).</summary>
    public bool SaveFailed { get; private set; }
    /// <summary>Zuletzt bearbeitete zuerst.</summary>
    public IReadOnlyList<Entry> Entries => _entries.OrderByDescending(e => e.Changed).ToList();
    public Entry Current => _entries.First(e => e.Id == _current);

    public async Task LoadAsync()
    {
        // Was der Browser nicht speichern konnte, steht nur hier - der alte Stand darf es nicht ersetzen.
        if (Loaded && SaveFailed) return;
        try
        {
            var json = await _js.InvokeAsync<string?>("localStorage.getItem", StorageKey);
            if (!string.IsNullOrEmpty(json) && JsonSerializer.Deserialize<Stored>(json, Json) is { Sketches: { } sketches } stored)
                (_current, _entries) = (stored.Current, sketches);
        }
        catch (Exception ex) when (ex is JSException or JsonException) { _entries = new(); }
        if (_entries.All(e => e.Id != _current)) Add(new SituationSketch { Date = DateGroup(_clock.GetLocalNow()) });
        Loaded = true;
    }

    /// <summary>Legt eine leere Lage an; eine noch leere wird weiterbenutzt.</summary>
    public Task NewAsync()
    {
        _entries.RemoveAll(e => IsEmpty(e.Sketch));
        Add(new SituationSketch { Date = DateGroup(_clock.GetLocalNow()) });
        return WriteAsync();
    }

    public Task OpenAsync(string id)
    {
        if (_entries.Any(e => e.Id == id)) _current = id;
        _entries.RemoveAll(e => e.Id != _current && IsEmpty(e.Sketch));
        return WriteAsync();
    }

    public Task DeleteAsync()
    {
        _entries.RemoveAll(e => e.Id == _current);
        if (_entries.Count > 0) _current = Entries[0].Id;
        else Add(new SituationSketch { Date = DateGroup(_clock.GetLocalNow()) });
        return WriteAsync();
    }

    /// <summary>Nach jeder Aenderung an der offenen Lage aufrufen.</summary>
    public Task SaveAsync()
    {
        _entries[_entries.FindIndex(e => e.Id == _current)] = Current with { Changed = Now };
        return WriteAsync();
    }

    public string Export() => JsonSerializer.Serialize(Current.Sketch, Json);

    /// <summary>Uebernimmt eine Austauschdatei als neue Lage und oeffnet sie. Liefert sonst den Fehler im Klartext.</summary>
    public async Task<string?> ImportAsync(string json, IReadOnlySet<string> signs)
    {
        SituationSketch? sketch;
        try { sketch = JsonSerializer.Deserialize<SituationSketch>(json, Json); }
        catch (JsonException) { return "Die Datei ist nicht lesbar."; }
        if (sketch?.Format != SituationSketch.FormatName || sketch.Version != 1) return "Das ist keine Lage aus dieser App.";
        if (Check(sketch, signs) is { } error) return error;
        _entries.RemoveAll(e => IsEmpty(e.Sketch));
        Add(sketch);
        await WriteAsync();
        return null;
    }

    private static string? Check(SituationSketch sketch, IReadOnlySet<string> signs)
    {
        static bool Position(double lat, double lon) => Math.Abs(lat) < 85 && Math.Abs(lon) <= 180;
        static bool Text(params string?[] texts) => texts.All(t => t is { Length: <= MaxText });
        if (!Text(sketch.Keyword, sketch.Location, sketch.Notify, sketch.Acronym, sketch.Number, sketch.Date)) return "Die Angaben zum Einsatz sind unvollständig oder zu lang.";
        if (sketch.Symbols is not { Count: <= MaxItems } || sketch.Shapes is not { Count: <= MaxItems }) return "Die Lage enthält zu viel oder keine Liste von Zeichen.";
        foreach (var s in sketch.Symbols)
        {
            if (s is null || !Text(s.Name, s.Top, s.Bottom, s.Comment) || !Position(s.Lat, s.Lon)) return "Ein Zeichen in der Datei ist unvollständig.";
            if (!signs.Contains(s.Name)) return $"Das Zeichen „{s.Name}“ gibt es hier nicht.";
        }
        foreach (var s in sketch.Shapes)
        {
            if (s is null || !Text(s.Kind, s.Color, s.Label, s.Leader, s.Comment) || !SketchShape.Kinds.Contains(s.Kind) || !Color.IsMatch(s.Color)
                || s.Points is not { Count: <= MaxItems } || s.Points.Any(p => p is not { Length: 2 } || !Position(p[0], p[1]))
                || s.Points.Count < MinPoints(s.Kind) || s.Kind == SketchShape.Circle && s.Radius is < 1 or > 20000)
                return "Eine Zeichnung in der Datei ist unvollständig.";
        }
        return null;
    }

    public static int MinPoints(string kind) => kind switch { SketchShape.Area or SketchShape.Section => 3, SketchShape.Line => 2, _ => 1 };

    /// <summary>Neuer Einsatzabschnitt mit der naechsten freien Nummer; nebeneinanderliegende bekommen verschiedene Farben.</summary>
    public static SketchShape NewSection(SituationSketch sketch)
    {
        var sections = sketch.Shapes.Where(s => s.Kind == SketchShape.Section).ToList();
        var number = 1;
        while (sections.Any(s => s.Label == $"EA {number}")) number++;
        return new SketchShape { Kind = SketchShape.Section, Label = $"EA {number}", Color = SectionColors[(number - 1) % SectionColors.Length] };
    }

    /// <summary>Datum-Uhrzeitgruppe: Tag, Uhrzeit, Monat, Jahr, z. B. 252303dez26.</summary>
    public static string DateGroup(DateTimeOffset time) => $"{time:ddHHmm}{Months[time.Month - 1]}{time:yy}";

    private static bool IsEmpty(SituationSketch s) => s.Symbols.Count == 0 && s.Shapes.Count == 0
        && (s.Keyword + s.Location + s.Notify + s.Acronym + s.Number).Length == 0;

    private long Now => _clock.GetUtcNow().ToUnixTimeMilliseconds();

    private void Add(SituationSketch sketch)
    {
        _current = Guid.NewGuid().ToString("N");
        _entries.Add(new Entry(_current, Now, sketch));
    }

    private async Task WriteAsync()
    {
        try
        {
            await _js.InvokeVoidAsync("localStorage.setItem", StorageKey, JsonSerializer.Serialize(new Stored(_current, _entries), Json));
            SaveFailed = false;
        }
        catch (JSException) { SaveFailed = true; }
    }
}
