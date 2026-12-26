namespace FeuerwehrListen.Client.Services;

/// <summary>
/// Vorgaben fuer eine Foerderstrecke aus B-Schlaeuchen. Reibungswerte aus der Fachinformation 5.008 der Staatlichen
/// Feuerwehrschulen Bayern (600 bis 1200 l/min), einem Aufgabenblatt des IdF NRW (500 l/min) und der Hessischen
/// Landesfeuerwehrschule (400 l/min). Zwischen den Tabellenwerten wird nichts ausgerechnet.
/// </summary>
/// <param name="Flow">Foerderstrom der ganzen Strecke in l/min.</param>
/// <param name="Twin">Zwei Leitungen nebeneinander, jede mit dem halben Foerderstrom.</param>
/// <param name="Outlet">Ausgangsdruck jeder Pumpe in bar.</param>
/// <param name="Open">Die Strecke endet offen in einem Behaelter statt an der Einsatzstellenpumpe.</param>
public sealed record HoseSettings(int Flow = 800, bool Twin = false, int Outlet = 8, bool Open = false)
{
    /// <summary>Mindesteingangsdruck jeder Pumpe in bar.</summary>
    public const double Inlet = 1.5;
    public const double MetersPerBar = 10;
    /// <summary>Laenge eines B-Schlauchs in Metern.</summary>
    public const int Hose = 20;

    private static readonly (int Flow, double Loss)[] Losses = { (400, .3), (500, .5), (600, .7), (800, 1.2), (1000, 1.7), (1200, 2.4) };

    /// <summary>Foerderstroeme, fuer die es einen Reibungswert gibt.</summary>
    public static int[] Flows(bool twin) => Losses.Select(l => twin ? l.Flow * 2 : l.Flow).ToArray();

    /// <summary>Reibungsverlust in bar je 100 m; null, wenn die Unterlagen keinen Wert nennen.</summary>
    public double? Friction => Losses.Where(l => l.Flow == (Twin ? Flow / 2 : Flow)).Select(l => (double?)l.Loss).FirstOrDefault();
}

/// <param name="Meters">Entfernung von der Wasserentnahme.</param>
/// <param name="InletPressure">Ankommender Druck in bar; an der Wasserentnahme null.</param>
/// <param name="Hoses">Schlaeuche bis zur naechsten Pumpe bzw. zum Ende.</param>
public sealed record LinePump(double Meters, double Height, double? InletPressure, int Hoses);

/// <summary>Druck in der Leitung an einer Schlauchkupplung.</summary>
public readonly record struct LinePoint(double Meters, double Height, double Pressure);

/// <summary>Durchgerechnete Foerderstrecke.</summary>
public sealed class HoseLine
{
    private const double Rounding = 1e-6;

    public HoseSettings Settings { get; }
    public double Length { get; }
    /// <summary>Alle Pumpen vom Wasser zur Einsatzstelle, die Einsatzstellenpumpe eingeschlossen.</summary>
    public IReadOnlyList<LinePump> Pumps { get; }
    public IReadOnlyList<LinePoint> Points { get; }
    /// <summary>Druck am Ende der Strecke in bar.</summary>
    public double EndPressure { get; }

    private HoseLine(HoseSettings settings, double length, List<LinePump> pumps, List<LinePoint> points, double endPressure) =>
        (Settings, Length, Pumps, Points, EndPressure) = (settings, length, pumps, points, endPressure);

    public double Climb => Points[^1].Height - Points[0].Height;
    public double FrictionLoss => Length / 100 * Settings.Friction!.Value;
    public double HeightLoss => Climb / HoseSettings.MetersPerBar;
    /// <summary>Pumpen ohne die an der Wasserentnahme und ohne die Einsatzstellenpumpe.</summary>
    public int Boosters => Pumps.Count - (Settings.Open ? 1 : 2);
    public int Hoses => Pumps.Sum(p => p.Hoses);
    /// <summary>Zwei B-Schlaeuche je Pumpe.</summary>
    public int SpareHoses => Pumps.Count * 2;
    /// <summary>Eine Pumpe je angefangene drei.</summary>
    public int SparePumps => (Pumps.Count + 2) / 3;
    public double Highest => Points.Max(p => p.Pressure);

    /// <summary>
    /// Geht die Strecke Schlauch fuer Schlauch ab. Eine Verstaerkerpumpe steht an der letzten Kupplung, bis zu der ueberall
    /// der Mindesteingangsdruck ankommt. Null, wenn schon ein Schlauch zu viel Druck kostet oder der Reibungswert fehlt.
    /// </summary>
    /// <param name="heightAt">Gelaendehoehe in Metern an einer Entfernung vom Anfang.</param>
    public static HoseLine? Plan(double length, HoseSettings settings, Func<double, double> heightAt)
    {
        if (settings.Friction is not { } friction) return null;
        var count = Math.Max(1, (int)Math.Ceiling(length / HoseSettings.Hose - Rounding));
        var meters = Enumerable.Range(0, count + 1).Select(i => Math.Min((double)i * HoseSettings.Hose, length)).ToArray();
        var heights = meters.Select(heightAt).ToArray();
        double Pressure(int from, int to) => settings.Outlet - (meters[to] - meters[from]) / 100 * friction - (heights[to] - heights[from]) / HoseSettings.MetersPerBar;
        int Reach(int from, double least)
        {
            var to = from;
            while (to < count && Pressure(from, to + 1) >= least - Rounding) to++;
            return to;
        }

        var pumps = new List<LinePump>();
        var points = new List<LinePoint>();
        double? inlet = null;
        for (var at = 0; at < count;)
        {
            // Vor einem Behaelter ist kein Eingangsdruck noetig, das letzte Stueck darf den ganzen Druck verbrauchen.
            var next = Reach(at, settings.Open ? 0 : HoseSettings.Inlet) == count ? count : Reach(at, HoseSettings.Inlet);
            if (next == at) return null;
            pumps.Add(new(meters[at], heights[at], inlet, (next - at) * (settings.Twin ? 2 : 1)));
            for (var i = at; i <= next; i++) points.Add(new(meters[i], heights[i], Pressure(at, i)));
            inlet = Pressure(at, next);
            at = next;
        }
        if (!settings.Open) pumps.Add(new(meters[count], heights[count], inlet, 0));
        return new(settings, length, pumps, points, inlet!.Value);
    }
}
