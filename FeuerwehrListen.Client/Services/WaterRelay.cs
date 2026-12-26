using System.Globalization;

namespace FeuerwehrListen.Client.Services;

/// <summary>Eingaben des Planers fuer die Wasserfoerderung, gespeichert unter "foerderung/".</summary>
public sealed class WaterRelay
{
    private const string Prefix = "foerderung/", SourceKey = Prefix + "entnahme", TargetKey = Prefix + "einsatzstelle", BetweenKey = Prefix + "zwischen";

    private readonly OperationNotes _notes;

    public WaterRelay(OperationNotes notes) => _notes = notes;

    public MapPoint? Source => Points(SourceKey).Cast<MapPoint?>().FirstOrDefault();
    public MapPoint? Target => Points(TargetKey).Cast<MapPoint?>().FirstOrDefault();
    public List<MapPoint> Between => Points(BetweenKey);
    /// <summary>Alle gesetzten Punkte in der Reihenfolge des Wassers.</summary>
    public List<MapPoint> Stops => Points(SourceKey).Concat(Between).Concat(Points(TargetKey)).ToList();

    public Task SetSourceAsync(MapPoint point) => _notes.SetAsync(SourceKey, Text(point));
    public Task SetTargetAsync(MapPoint point) => _notes.SetAsync(TargetKey, Text(point));

    /// <summary>Fuegt den Zwischenpunkt dort ein, wo er den kleinsten Umweg macht.</summary>
    public Task AddBetweenAsync(MapPoint point)
    {
        if (Source is null || Target is null) return Task.CompletedTask;
        var stops = Stops;
        var place = Enumerable.Range(1, stops.Count - 1)
            .MinBy(i => stops[i - 1].DistanceTo(point) + point.DistanceTo(stops[i]) - stops[i - 1].DistanceTo(stops[i]));
        var between = Between;
        between.Insert(place - 1, point);
        return _notes.SetAsync(BetweenKey, Text(between.ToArray()));
    }

    public Task RemoveBetweenAsync(MapPoint point) => _notes.SetAsync(BetweenKey, Text(Between.Where(p => p != point).ToArray()));
    public Task ClearBetweenAsync() => _notes.SetAsync(BetweenKey, "");

    /// <summary>Loescht die Strecke; die Einstellungen bleiben.</summary>
    public Task ClearLineAsync() => _notes.SetAsync((SourceKey, ""), (TargetKey, ""), (BetweenKey, ""));

    /// <summary>Gerade Linien ueber freies Gelaende statt ueber Strassen und Wege.</summary>
    public bool Straight => Flag("gerade");
    public Task SetStraightAsync(bool value) => _notes.SetAsync(Prefix + "gerade", value ? "ja" : "");

    public HoseSettings Settings => new(Number("strom") ?? 800, Flag("doppelt"), Number("druck") ?? 8, Flag("behaelter"));

    /// <summary>Speichert die Einstellungen; ein Foerderstrom ohne Reibungswert wird auf den naechsten mit Wert gesetzt.</summary>
    public Task SetSettingsAsync(HoseSettings settings)
    {
        var flow = HoseSettings.Flows(settings.Twin).MinBy(f => Math.Abs(f - settings.Flow));
        return _notes.SetAsync((Prefix + "strom", flow.ToString()), (Prefix + "doppelt", settings.Twin ? "ja" : ""),
            (Prefix + "druck", settings.Outlet.ToString()), (Prefix + "behaelter", settings.Open ? "ja" : ""));
    }

    private int? Number(string key) => int.TryParse(_notes[Prefix + key], out var n) ? n : null;
    private bool Flag(string key) => _notes[Prefix + key] == "ja";

    private List<MapPoint> Points(string key) => _notes[key].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(pair => pair.Split(','))
        .Where(xy => xy.Length == 2).Select(xy => new MapPoint(double.Parse(xy[0], CultureInfo.InvariantCulture), double.Parse(xy[1], CultureInfo.InvariantCulture))).ToList();

    private static string Text(params MapPoint[] points) => string.Join(' ', points.Select(p => FormattableString.Invariant($"{p.X:0.0},{p.Y:0.0}")));
}

/// <summary>Verlauf und Rechnung oder der Grund, warum es keine gibt.</summary>
public sealed record RelayPlan(IReadOnlyList<MapPoint> Course, HoseLine? Line, string? Problem)
{
    /// <summary>Standorte der Pumpen in der Reihenfolge des Wassers.</summary>
    public IReadOnlyList<MapPoint> Pumps { get; } = Line?.Pumps.Select(p => Course.At(p.Meters)).ToList() ?? new();
    /// <summary>Strasse je Pumpe; leer, wenn der Weg keinen Namen hat oder die Leitung querfeldein liegt.</summary>
    public IReadOnlyList<string> Streets { get; private init; } = Array.Empty<string>();

    /// <param name="stops">Wasserentnahme, Zwischenpunkte und Einsatzstelle.</param>
    public static RelayPlan Create(Terrain terrain, IReadOnlyList<MapPoint> stops, bool straight, HoseSettings settings)
    {
        RelayPlan None(IReadOnlyList<MapPoint> line, string problem) => new(line, null, problem);
        if (terrain.Course(stops, straight) is not { } course) return None(Array.Empty<MapPoint>(), "Zwischen diesen Stellen gibt es keine Verbindung über Straßen und Wege.");
        var length = course.Length();
        if (length < 1) return None(course, "Wasserentnahme und Einsatzstelle liegen an derselben Stelle.");
        var outside = false;
        var line = HoseLine.Plan(length, settings, meters =>
        {
            var height = terrain.HeightAt(course.At(meters));
            outside |= height is null;
            return height ?? 0;
        });
        if (outside) return None(course, "Ein Teil der Strecke liegt außerhalb der hinterlegten Höhendaten.");
        if (line is null) return None(course, "Das Gelände ist für diese Einstellung zu steil.");
        var plan = new RelayPlan(course, line, null);
        return plan with { Streets = plan.Pumps.Select(p => straight ? "" : terrain.StreetAt(p)).ToList() };
    }
}
