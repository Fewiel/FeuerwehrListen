namespace FeuerwehrListen.Client.Services;

/// <summary>
/// Grobe Abschaetzung der Ausbreitung eines Gefahrstoffs nach der Darstellung des Emergency Response
/// Guidebook 2024 (US-Verkehrsministerium): ein Kreis um die Einsatzstelle (Gefahrenbereich, nach
/// FwDV 500 mindestens 50 m) und windabwaerts ein Bereich, so lang und an der breitesten Stelle so
/// breit wie der Schutzabstand. Die Abstaende kommen aus der Stofftabelle, hier wird nichts gerechnet.
/// </summary>
/// <param name="WindFrom">Richtung in Grad, aus der der Wind weht.</param>
/// <param name="Danger">Radius des Gefahrenbereichs in Metern.</param>
/// <param name="Downwind">Schutzabstand in Metern.</param>
public sealed record SpreadPlume(MapPoint Source, int WindFrom, int Danger, int Downwind)
{
    private const int Steps = 16;

    // Bis zur Mitte wird die Keule breiter, danach folgt der runde Kopf.
    private double Widest => Downwind / 2.0;
    private double Start => Math.Min(Math.Max(Danger, Downwind / 10.0), Widest);
    private double AlongX => Math.Sin((WindFrom + 180) * Math.PI / 180);
    private double AlongY => -Math.Cos((WindFrom + 180) * Math.PI / 180);

    private double HalfWidth(double along) => Start + (Widest - Start) * Math.Pow(along / Widest, 0.7);

    /// <summary>Umriss der Keule in Kartenmetern.</summary>
    public List<MapPoint> Outline()
    {
        var side = Enumerable.Range(0, Steps + 1).Select(i => Widest * i / Steps).Select(along => (Side: HalfWidth(along), Along: along)).ToList();
        var head = Enumerable.Range(1, Steps - 1).Select(i => Math.PI / 2 - Math.PI * i / Steps)
            .Select(angle => (Side: Widest * Math.Sin(angle), Along: Widest + Widest * Math.Cos(angle)));
        return side.Concat(head).Concat(side.AsEnumerable().Reverse().Select(p => (Side: -p.Side, p.Along)))
            .Select(p => new MapPoint(Source.X - AlongY * p.Side + AlongX * p.Along, Source.Y + AlongX * p.Side + AlongY * p.Along)).ToList();
    }

    public bool InDangerZone(MapPoint at) => Source.DistanceTo(at) <= Danger;

    /// <summary>Liegt der Punkt in der Keule windabwaerts?</summary>
    public bool InSpreadZone(MapPoint at)
    {
        double dx = at.X - Source.X, dy = at.Y - Source.Y;
        var along = dx * AlongX + dy * AlongY;
        var side = dy * AlongX - dx * AlongY;
        if (along >= 0 && along <= Widest) return Math.Abs(side) <= HalfWidth(along);
        return along > Widest && Math.Sqrt(side * side + (along - Widest) * (along - Widest)) <= Widest;
    }

    public bool Covers(MapPoint at) => InDangerZone(at) || InSpreadZone(at);

    /// <summary>Entfernung zur Einsatzstelle, auf 10 m gerundet.</summary>
    public int Meters(MapPoint at) => (int)Math.Round(Source.DistanceTo(at) / 10) * 10;
}
