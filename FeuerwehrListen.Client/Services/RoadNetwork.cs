namespace FeuerwehrListen.Client.Services;

/// <summary>Eine Strasse oder ein Weg aus Overture Maps.</summary>
public sealed class Road
{
    /// <summary>Art, z. B. "motorway" oder "track".</summary>
    public string Kind { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>Leer oder JSON mit Breite, Spuren, Belag und Sperrungen. Was fehlt, ist in den Daten nicht bekannt.</summary>
    public string Rules { get; init; } = "";
}

/// <summary>Stueck einer Strasse zwischen zwei Knoten; <see cref="Points"/> enthaelt beide Enden.</summary>
/// <param name="ShareFrom">Anfang als Anteil an der ganzen Strasse; NaN, wenn unbekannt.</param>
public sealed record RoadEdge(Road Road, int From, int To, MapPoint[] Points, double ShareFrom = double.NaN, double ShareTo = 1)
{
    public double Length { get; } = Points.Length();
    // Umriss, damit die Suche nach der naechsten Strasse die meisten ueberspringen kann.
    private readonly double _left = Points.Min(p => p.X), _right = Points.Max(p => p.X), _top = Points.Min(p => p.Y), _bottom = Points.Max(p => p.Y);

    /// <summary>So weit ist die Strasse mindestens entfernt.</summary>
    public double LeastDistance(MapPoint p) => p.DistanceTo(new(Math.Clamp(p.X, _left, _right), Math.Clamp(p.Y, _top, _bottom)));

    // Kanten werden nur als Gegenstand verglichen, nicht nach Inhalt.
    public bool Equals(RoadEdge? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
}

/// <summary>Verknuepftes Strassen- und Wegenetz zur Karte. Aufbau der Datei: FUEHRUNGSHILFEN.md.</summary>
public sealed class RoadNetwork
{
    private const double UnitsPerMeter = 5;

    public IReadOnlyList<MapPoint> Nodes { get; }
    public IReadOnlyList<RoadEdge> Edges { get; }

    public RoadNetwork(IReadOnlyList<MapPoint> nodes, IReadOnlyList<RoadEdge> edges) => (Nodes, Edges) = (nodes, edges);

    public static RoadNetwork Parse(byte[] file)
    {
        var data = new TerrainReader(file, "WEGE1");
        var texts = new string[data.Number()];
        for (var i = 0; i < texts.Length; i++) texts[i] = data.Text();

        var (x, y) = (0, 0);
        (int X, int Y) Next() => (x += data.Number(), y += data.Number());
        static MapPoint Meters((int X, int Y) units) => new(units.X / UnitsPerMeter, units.Y / UnitsPerMeter);

        var units = new (int X, int Y)[data.Number()];
        for (var i = 0; i < units.Length; i++) units[i] = Next();
        var nodes = units.Select(Meters).ToArray();

        var edges = new List<RoadEdge>();
        for (var roads = data.Number(); roads > 0; roads--)
        {
            var kind = texts[data.Number()];
            data.Number(); // Unterart
            var road = new Road { Kind = kind, Name = texts[data.Number()], Rules = texts[data.Number()] };
            var count = data.Number();
            var from = data.Number();
            var share = double.NaN; // der Anfang kann ausserhalb des Ausschnitts liegen
            for (; count > 0; count--)
            {
                var to = data.Number();
                var shareTo = data.Number() / 1e6;
                data.Number(); // Laenge vor dem Vereinfachen
                (x, y) = units[from];
                var points = new MapPoint[data.Number() + 2];
                points[0] = nodes[from];
                for (var i = 1; i < points.Length - 1; i++) points[i] = Meters(Next());
                points[^1] = nodes[to];
                edges.Add(new(road, from, to, points, share, shareTo));
                (from, share) = (to, shareTo);
            }
        }
        return new(nodes, edges);
    }
}

/// <summary>Stelle auf einer Kante, <paramref name="Along"/> Meter von ihrem Anfang entfernt.</summary>
public sealed record Foothold(RoadEdge Edge, double Along, MapPoint Point);

/// <summary>Kuerzester Weg ueber die erlaubten Kanten. Einbahnregeln gelten nicht: Schlaeuche liegen in beide Richtungen.</summary>
public sealed class FootRouter
{
    /// <summary>Kanten je Knoten; nur das groesste zusammenhaengende Netz, von einem abgeschnittenen Stueck fuehrt kein Weg weiter.</summary>
    private readonly List<RoadEdge>[] _leaving;
    private readonly List<RoadEdge> _edges;

    /// <param name="usable">Sind Strassen dieser Art erlaubt?</param>
    public FootRouter(RoadNetwork network, Func<string, bool> usable)
    {
        _leaving = network.Nodes.Select(_ => new List<RoadEdge>()).ToArray();
        foreach (var edge in network.Edges.Where(e => usable(e.Road.Kind)))
        {
            _leaving[edge.From].Add(edge);
            if (edge.To != edge.From) _leaving[edge.To].Add(edge);
        }

        var group = new int[_leaving.Length];
        var sizes = new List<int> { 0 };
        for (var start = 0; start < group.Length; start++)
        {
            if (group[start] > 0) continue;
            group[start] = sizes.Count;
            var open = new Stack<int>(new[] { start });
            var size = 0;
            while (open.TryPop(out var node))
            {
                size++;
                foreach (var edge in _leaving[node])
                {
                    var next = edge.From == node ? edge.To : edge.From;
                    if (group[next] > 0) continue;
                    group[next] = sizes.Count;
                    open.Push(next);
                }
            }
            sizes.Add(size);
        }
        var main = sizes.IndexOf(sizes.Max());
        _edges = network.Edges.Where(e => usable(e.Road.Kind) && group[e.From] == main).ToList();
    }

    /// <summary>Die naechste Stelle im Wegenetz.</summary>
    public Foothold? Nearest(MapPoint point)
    {
        Foothold? best = null;
        var distance = double.MaxValue;
        foreach (var edge in _edges)
        {
            if (edge.LeastDistance(point) >= distance) continue;
            var along = 0.0;
            for (var i = 1; i < edge.Points.Length; i++)
            {
                var (a, b) = (edge.Points[i - 1], edge.Points[i]);
                var length = a.DistanceTo(b);
                var foot = point.Nearest(a, b);
                if (foot.DistanceTo(point) < distance)
                {
                    distance = foot.DistanceTo(point);
                    best = new(edge, along + a.DistanceTo(foot), foot);
                }
                along += length;
            }
        }
        return best;
    }

    /// <summary>Punkte des kuerzesten Weges, beide Stellen eingeschlossen; null ohne Verbindung.</summary>
    public List<MapPoint>? Route(Foothold start, Foothold goal)
    {
        var direct = start.Edge == goal.Edge ? Math.Abs(start.Along - goal.Along) : double.MaxValue;
        var distance = new double[_leaving.Length];
        Array.Fill(distance, double.MaxValue);
        var arrivedBy = new RoadEdge?[_leaving.Length];
        var open = new PriorityQueue<int, double>();
        void Reach(int node, double meters, RoadEdge? by)
        {
            if (meters >= distance[node]) return;
            distance[node] = meters;
            arrivedBy[node] = by;
            open.Enqueue(node, meters);
        }
        Reach(start.Edge.From, start.Along, null);
        Reach(start.Edge.To, start.Edge.Length - start.Along, null);
        double ViaFrom() => distance[goal.Edge.From] + goal.Along;
        double ViaTo() => distance[goal.Edge.To] + goal.Edge.Length - goal.Along;
        while (open.TryDequeue(out var node, out var meters))
        {
            if (meters > distance[node]) continue;
            if (meters >= Math.Min(Math.Min(ViaFrom(), ViaTo()), direct)) break;
            foreach (var edge in _leaving[node]) Reach(edge.From == node ? edge.To : edge.From, meters + edge.Length, edge);
        }
        if (direct <= Math.Min(ViaFrom(), ViaTo())) return direct == double.MaxValue ? null : Part(start.Edge, start.Along, goal.Along);

        // Vom Ziel zurueck bis zu dem Ende der ersten Kante, ueber das der Weg fuehrt.
        // Ist eine Kante eine Schleife, sind beide Enden derselbe Knoten - die Richtung entscheidet dann die Laenge.
        var viaFrom = ViaFrom() <= ViaTo();
        var at = viaFrom ? goal.Edge.From : goal.Edge.To;
        var back = Part(goal.Edge, goal.Along, viaFrom ? 0 : goal.Edge.Length);
        while (arrivedBy[at] is { } edge)
        {
            back.AddRange(edge.To == at ? edge.Points.Reverse() : edge.Points);
            at = edge.To == at ? edge.From : edge.To;
        }
        var viaStart = at == start.Edge.From && (start.Edge.From != start.Edge.To || start.Along <= start.Edge.Length / 2);
        back.AddRange(Part(start.Edge, viaStart ? 0 : start.Edge.Length, start.Along));
        back.Reverse();
        return back.WithoutRepeats();
    }

    /// <summary>Stueck der Kante zwischen zwei Entfernungen von ihrem Anfang, auch rueckwaerts.</summary>
    private static List<MapPoint> Part(RoadEdge edge, double from, double to)
    {
        var (low, high) = (Math.Min(from, to), Math.Max(from, to));
        var part = new List<MapPoint> { edge.Points.At(low) };
        var along = 0.0;
        for (var i = 1; i < edge.Points.Length; i++)
        {
            along += edge.Points[i - 1].DistanceTo(edge.Points[i]);
            if (along > low && along < high) part.Add(edge.Points[i]);
        }
        part.Add(edge.Points.At(high));
        if (from > to) part.Reverse();
        return part.WithoutRepeats();
    }
}

/// <summary>Rechnen mit Linienzuegen auf der Karte.</summary>
public static class MapPath
{
    public static MapPoint Towards(this MapPoint from, MapPoint to, double share) => new(from.X + (to.X - from.X) * share, from.Y + (to.Y - from.Y) * share);

    /// <summary>Die Stelle der Strecke von a nach b, die dem Punkt am naechsten liegt.</summary>
    public static MapPoint Nearest(this MapPoint point, MapPoint a, MapPoint b)
    {
        var (dx, dy) = (b.X - a.X, b.Y - a.Y);
        var square = dx * dx + dy * dy;
        return square == 0 ? a : a.Towards(b, Math.Clamp(((point.X - a.X) * dx + (point.Y - a.Y) * dy) / square, 0, 1));
    }

    public static double Length(this IReadOnlyList<MapPoint> line)
    {
        var length = 0.0;
        for (var i = 1; i < line.Count; i++) length += line[i - 1].DistanceTo(line[i]);
        return length;
    }

    /// <summary>Der Punkt so viele Meter nach dem Anfang des Linienzugs.</summary>
    public static MapPoint At(this IReadOnlyList<MapPoint> line, double meters)
    {
        for (var i = 1; i < line.Count; i++)
        {
            var length = line[i - 1].DistanceTo(line[i]);
            if (meters <= length && length > 0) return line[i - 1].Towards(line[i], Math.Max(0, meters / length));
            meters -= length;
        }
        return line[^1];
    }

    public static List<MapPoint> WithoutRepeats(this IReadOnlyList<MapPoint> line) => line.Where((p, i) => i == 0 || p != line[i - 1]).ToList();
}
