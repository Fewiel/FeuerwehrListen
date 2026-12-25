namespace FeuerwehrListen.Client.Services;

/// <summary>
/// Beginn und Ende eines Vorgangs (Menschenrettung, Meldefrist). Gespeichert werden Zeitpunkte statt
/// einer laufenden Uhr - so stimmt die Dauer auch, wenn die App zwischendurch geschlossen war.
/// </summary>
public sealed class OperationTimes
{
    /// <summary>Weiter zurueck liegt keine Startzeit - dann ist eher eine Zeit in der Zukunft gemeint.</summary>
    private static readonly TimeSpan Longest = TimeSpan.FromHours(12);

    private readonly OperationNotes _notes;
    private readonly string _prefix;

    public OperationTimes(OperationNotes notes, string id)
    {
        _notes = notes;
        _prefix = $"zeit/{id}/";
    }

    public string StartKey => _prefix + "start";
    public DateTimeOffset? Start => Read(StartKey);
    public DateTimeOffset? End => Read(_prefix + "ende");

    public Task SetStartAsync(DateTimeOffset value) => _notes.SetAsync(StartKey, Write(value));
    public Task SetEndAsync(DateTimeOffset? value) => _notes.SetAsync(_prefix + "ende", value is { } v ? Write(v) : "");
    public Task ClearAsync() => _notes.ClearAsync(_prefix);

    /// <summary>Ende der Frist, die mit <see cref="Start"/> beginnt.</summary>
    public DateTimeOffset? Until(int minutes) => Start is { } s ? _notes.Local(s.AddMinutes(minutes)) : null;

    /// <summary>Der letzte Zeitpunkt mit dieser Uhrzeit vor <paramref name="latest"/>, ueber Mitternacht also am Vortag.</summary>
    public static DateTimeOffset? StartFor(TimeOnly time, DateTimeOffset latest)
    {
        var start = new DateTimeOffset(latest.Date + time.ToTimeSpan(), latest.Offset);
        if (start > latest) start = start.AddDays(-1);
        return latest - start <= Longest ? start : null;
    }

    public static string Format(TimeSpan d)
    {
        if (d < TimeSpan.Zero) d = TimeSpan.Zero;
        return $"{(int)d.TotalHours}:{d.Minutes:00}:{d.Seconds:00}";
    }

    private DateTimeOffset? Read(string key) => long.TryParse(_notes[key], out var ms) ? _notes.FromUnix(ms) : null;

    private static string Write(DateTimeOffset d) => d.ToUnixTimeMilliseconds().ToString();
}
