namespace FeuerwehrListen.Client.Services;

/// <summary>Ein befahrener Abschnitt.</summary>
/// <param name="Ahead">In Richtung seiner Punkte.</param>
public sealed record ShuttleLeg(TruckRoad Road, bool Ahead)
{
    /// <summary>Verlauf in Fahrtrichtung.</summary>
    public IEnumerable<MapPoint> Points => Ahead ? Road.Points : Road.Points.Reverse();
}

/// <summary>Abschnitte derselben Strasse mit gleicher Einstufung, auf denen sich Fahrzeuge begegnen.</summary>
public sealed record MeetingStretch(string Name, double Meters, Passing Passing, double? Width, IReadOnlyList<int> Origins);

/// <summary>Fahrtroute des Pendelverkehrs: Out zur Uebergabestelle, Back zurueck zur Entnahmestelle.</summary>
public sealed class ShuttleRoute
{
    public IReadOnlyList<ShuttleLeg> Out { get; }
    public IReadOnlyList<ShuttleLeg> Back { get; }
    public double OutMeters { get; }
    public double BackMeters { get; }
    public double Meters => OutMeters + BackMeters;
    /// <summary>Abschnitte, die in beiden Richtungen befahren werden: Nur dort begegnen sich Fahrzeuge.</summary>
    public IReadOnlyList<TruckRoad> Meeting { get; }
    public double MeetingMeters { get; }
    /// <summary>Dieselben Abschnitte nach Strasse zusammengefasst, der laengste zuerst.</summary>
    public IReadOnlyList<MeetingStretch> Stretches { get; }
    /// <summary>Was auf der Strecke zu pruefen ist, nach den Angaben der Karte.</summary>
    public IReadOnlyList<string> Remarks { get; }

    /// <param name="weight">Gewicht des schwersten Fahrzeugs in Tonnen, wenn angegeben.</param>
    public ShuttleRoute(IReadOnlyList<ShuttleLeg> outward, IReadOnlyList<ShuttleLeg> back, IReadOnlySet<int> approved, double? weight)
    {
        (Out, Back) = (outward, back);
        OutMeters = outward.Sum(l => l.Road.Length);
        BackMeters = back.Sum(l => l.Road.Length);
        Meeting = outward.Where(l => back.Contains(l with { Ahead = !l.Ahead })).Select(l => l.Road).Distinct().ToList();
        MeetingMeters = Meeting.Sum(r => r.Length);
        Stretches = Meeting.GroupBy(r => (r.Label, Passing: r.PassingFor(approved), r.Width))
            .Select(g => new MeetingStretch(g.Key.Label, g.Sum(r => r.Length), g.Key.Passing, g.Key.Width, g.Select(r => r.Origin).Distinct().ToList()))
            .OrderByDescending(s => s.Meters).ToList();

        var all = outward.Concat(back).Select(l => l.Road).Distinct().ToList();
        AllMeters = all.Sum(r => r.Length);
        UnknownWidth = all.Where(r => r.Width is null && r.Lanes is null).Sum(r => r.Length);
        Bridges = all.Count(r => r.Bridge);
        Remarks = Describe(all, weight).ToList();
    }

    public bool IsLoop => MeetingMeters < 1;
    /// <summary>Schlechteste Einstufung; null ohne Begegnung.</summary>
    public Passing? Worst => IsLoop ? null : Stretches.Max(s => s.Passing);
    /// <summary>Faehrt ein Fahrzeug denselben Weg zurueck, den es gekommen ist, muss es dort wenden.</summary>
    public bool TurnsAtTarget => Out[^1].Road == Back[0].Road;
    public bool TurnsAtSource => Back[^1].Road == Out[0].Road;
    public double AllMeters { get; }
    /// <summary>Strecke, fuer die die Karte weder Fahrbahnbreite noch Spuren nennt.</summary>
    public double UnknownWidth { get; }
    public int Bridges { get; }

    private static IEnumerable<string> Describe(List<TruckRoad> roads, double? weight)
    {
        IEnumerable<string> Each<T>(Func<TruckRoad, T> what, Func<T, string> text) => roads.Where(r => what(r) is not null).GroupBy(what)
            .Select(g => $"{text(g.Key)}: {string.Join(", ", g.Select(r => r.Label).Distinct())} ({German.Distance(g.Sum(r => r.Length))})");
        return Each(r => r.MaxWeight, t => $"Beschränkt auf {German.Short(t!.Value)} t{(weight is null ? ", Fahrzeuggewicht nicht angegeben" : "")}")
            .Concat(Each(r => r.MaxHeight, m => $"Höhe beschränkt auf {German.Short(m!.Value)} m"))
            .Concat(Each(r => r.MaxWidth, m => $"Breite beschränkt auf {German.Short(m!.Value)} m"))
            .Concat(Each(r => r.Restriction, text => char.ToUpperInvariant(text![0]) + text[1..]))
            .Concat(Each(r => r.Unpaved ? "Unbefestigt" : null, text => text!))
            .Concat(Each(r => r.Kind == TruckRoadKind.Track ? "Wirtschaftsweg, Tragfähigkeit nicht erfasst" : null, text => text!));
    }
}

/// <summary>Sucht die Fahrtroute zwischen Entnahme- und Uebergabestelle mit Einbahnregeln, Abbiegeverboten und Fahrzeugmassen.</summary>
public sealed class ShuttlePlanner
{
    /// <summary>Zulaessige Fahrzeugmasse nach § 32 StVZO und Mindestbreite eines Lkw-befahrbaren Waldwegs (IdF NRW), in Metern.</summary>
    private const double VehicleWidth = 2.55, VehicleHeight = 4, LeastRoad = 3;

    private readonly List<TruckRoad> _roads;
    private readonly IReadOnlySet<TurnBan> _bans;
    private readonly IReadOnlySet<int> _approved;
    private readonly double? _weight;
    /// <summary>Je Knoten die abgehenden Fahrten: Abschnitt mal 2, plus 1 gegen seine Richtung.</summary>
    private readonly List<int>[] _leaving;
    private readonly double[] _costs, _against;
    private readonly int _start, _end;
    private int _nodes;

    /// <summary>Abstand der angetippten Stellen zur naechsten befahrbaren Strasse in Metern.</summary>
    public double SourceOffset { get; }
    public double TargetOffset { get; }

    public ShuttlePlanner(TruckNetwork network, MapPoint source, MapPoint target, IReadOnlySet<int> approved, double? weight)
    {
        (_bans, _approved, _weight, _nodes) = (network.Bans, approved, weight, network.Nodes);
        _roads = Connected(network.Roads.Where(Usable).ToList(), network.Nodes);
        (_start, SourceOffset) = Snap(source);
        (_end, TargetOffset) = Snap(target);
        _leaving = Enumerable.Range(0, _nodes).Select(_ => new List<int>()).ToArray();
        for (var i = 0; i < _roads.Count; i++)
        {
            if (_roads[i].Forward) _leaving[_roads[i].From].Add(2 * i);
            if (_roads[i].Backward) _leaving[_roads[i].To].Add(2 * i + 1);
        }
        _costs = _roads.Select(Cost).ToArray();
        _against = _roads.Select(Against).ToArray();
    }

    /// <summary>Moeglichst ein Rundkurs: Strassen werden nur dann in beiden Richtungen befahren, wenn der Umweg sonst sehr lang wird.</summary>
    public ShuttleRoute? Loop()
    {
        if (_start == _end || Path(_start, _end) is not { } first || Path(_end, _start) is not { } other) return null;
        (List<int> Out, List<int> Back)? best = null;
        var bestCost = double.MaxValue;
        void Consider(List<int> outward, List<int> back)
        {
            var used = outward.ToHashSet();
            var cost = outward.Sum(m => _costs[m / 2]) + back.Sum(m => Price(m, used));
            if (cost < bestCost - .01) (bestCost, best) = (cost, (outward, back));
        }
        // Hin- und Rueckweg weichen einander abwechselnd aus, einmal vom kuerzesten Hinweg und einmal vom kuerzesten Rueckweg her.
        foreach (var outFirst in new[] { true, false })
        {
            var (outward, back) = (first, other);
            for (var i = 0; i < 8; i++)
            {
                var (oldOut, oldBack) = (outward, back);
                if (i % 2 == 0 == outFirst) back = Path(_end, _start, outward.ToHashSet())!;
                else outward = Path(_start, _end, back.ToHashSet())!;
                Consider(outward, back);
                // Aendert sich nichts mehr, bringt auch der naechste Durchgang nichts Neues.
                if (i > 0 && outward.SequenceEqual(oldOut) && back.SequenceEqual(oldBack)) break;
            }
        }
        return Route(best!.Value.Out, best.Value.Back);
    }

    /// <summary>Kuerzester Hinweg und kuerzester Rueckweg, auch wenn sich Fahrzeuge dabei begegnen.</summary>
    public ShuttleRoute? Direct() => _start != _end && Path(_start, _end) is { } outward && Path(_end, _start) is { } back ? Route(outward, back) : null;

    private ShuttleRoute Route(List<int> outward, List<int> back)
    {
        List<ShuttleLeg> Legs(List<int> moves) => moves.Select(m => new ShuttleLeg(_roads[m / 2], m % 2 == 0)).ToList();
        return new(Legs(outward), Legs(back), _approved, _weight);
    }

    private bool Usable(TruckRoad road) => !(road.Width < LeastRoad || road.MaxHeight < VehicleHeight || road.MaxWidth < VehicleWidth || road.MaxWeight < _weight);

    /// <summary>Laenge, bei Wegen mit Vorbehalt vervielfacht, damit sie nur dran sind, wenn es kaum anders geht.</summary>
    private double Cost(TruckRoad road) => road.Length
        * road.Kind switch { TruckRoadKind.Road => 1, TruckRoadKind.Access => 1.5, _ => 3 }
        * road.Restriction switch { null => 1, TruckNetwork.Closed => 4, _ => 2 }
        * (road.MaxWeight is not null && _weight is null ? 4 : 1);

    /// <summary>Aufschlag, wenn der andere Weg denselben Abschnitt entgegen befaehrt.</summary>
    private double Against(TruckRoad road) => 2 * road.Length * road.PassingFor(_approved) switch
    {
        Passing.Wide or Passing.Checked or Passing.TwoLanes => .5,
        Passing.Tight => 1.5,
        Passing.Unknown => 4,
        _ => 10
    };

    private double Price(int move, HashSet<int>? opposite) => _costs[move / 2] + (opposite?.Contains(move ^ 1) == true ? _against[move / 2] : 0);

    /// <summary>
    /// Guenstigster Weg ueber Abschnitte statt ueber Knoten, damit Abbiegeverbote gelten und niemand unterwegs wendet.
    /// Die Luftlinie zum Ziel lenkt die Suche (A*); sie ist nie laenger als der Rest des Weges.
    /// </summary>
    private List<int>? Path(int from, int to, HashSet<int>? opposite = null)
    {
        var goal = _leaving[to].Select(m => m % 2 == 0 ? _roads[m / 2].Points[0] : _roads[m / 2].Points[^1]).Cast<MapPoint?>().FirstOrDefault();
        var costs = new double[_roads.Count * 2];
        Array.Fill(costs, double.MaxValue);
        var before = new int[costs.Length];
        var done = new bool[costs.Length];
        var open = new PriorityQueue<int, double>();
        void Reach(int move, double cost, int previous)
        {
            if (cost >= costs[move]) return;
            (costs[move], before[move]) = (cost, previous);
            var points = _roads[move / 2].Points;
            open.Enqueue(move, cost + (goal is { } g ? (move % 2 == 0 ? points[^1] : points[0]).DistanceTo(g) : 0));
        }
        foreach (var move in _leaving[from]) Reach(move, Price(move, opposite), -1);
        while (open.TryDequeue(out var move, out _))
        {
            if (done[move]) continue;
            done[move] = true;
            var road = _roads[move / 2];
            var node = move % 2 == 0 ? road.To : road.From;
            if (node == to)
            {
                var path = new List<int>();
                for (var m = move; m >= 0; m = before[m]) path.Add(m);
                path.Reverse();
                return path;
            }
            foreach (var next in _leaving[node])
                if (next != (move ^ 1) && !_bans.Contains(new(road.Origin, node, _roads[next / 2].Origin))) Reach(next, costs[move] + Price(next, opposite), move);
        }
        return null;
    }

    /// <summary>Nur das groesste zusammenhaengende Netz: von einem abgeschnittenen Stueck fuehrt kein Weg weiter.</summary>
    private static List<TruckRoad> Connected(List<TruckRoad> roads, int nodes)
    {
        var group = Enumerable.Range(0, nodes).ToArray();
        int Find(int node)
        {
            while (group[node] != node) node = group[node] = group[group[node]];
            return node;
        }
        foreach (var road in roads) group[Find(road.From)] = Find(road.To);
        return roads.GroupBy(r => Find(r.From)).MaxBy(g => g.Count())?.ToList() ?? new();
    }

    /// <summary>Teilt den naechstgelegenen Abschnitt an der angetippten Stelle; Ergebnis ist der neue Knoten und der Abstand.</summary>
    private (int Node, double Meters) Snap(MapPoint point)
    {
        var (best, index, segment, at) = (double.MaxValue, -1, 0, point);
        for (var i = 0; i < _roads.Count; i++)
            for (var k = 1; k < _roads[i].Points.Length; k++)
            {
                var foot = point.Nearest(_roads[i].Points[k - 1], _roads[i].Points[k]);
                var away = foot.DistanceTo(point);
                if (away < best) (best, index, segment, at) = (away, i, k, foot);
            }
        if (index < 0) return (_nodes++, best);
        var road = _roads[index];
        // Dicht an einer Kreuzung gilt die Kreuzung selbst, sonst blieben Reststuecke ohne Laenge.
        if (road.Points[0].DistanceTo(at) < 1) return (road.From, best);
        if (road.Points[^1].DistanceTo(at) < 1) return (road.To, best);
        var node = _nodes++;
        _roads[index] = road with { To = node, Points = road.Points[..segment].Append(at).ToArray() };
        _roads.Add(road with { From = node, Points = road.Points[segment..].Prepend(at).ToArray() });
        return (node, best);
    }
}
