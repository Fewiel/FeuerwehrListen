using FeuerwehrListen.Client.Models;
using FeuerwehrListen.Client.Services;
using NUnit.Framework;

namespace FeuerwehrListen.UnitTests;

/// <summary>Pendelverkehr: Rechenweg an den Beispielen der Unterlagen, Streckensuche und Angaben der Karte.</summary>
[TestFixture]
public class ShuttleTests
{
    private static readonly HashSet<int> None = new();
    private static readonly MapPoint W = new(0, 0), Ue = new(1000, 0);

    [Test]
    public void Beispiel_des_IdF_38_Minuten_und_rund_80_Liter_je_Minute()
    {
        var shuttle = new Shuttle(new[] { new Tanker("TLF 3000", 3000) }, 500, 1000, 1000, 2, 22, 11_000);
        Assert.That(shuttle.Round(3000), Is.EqualTo(38).Within(.01));
        Assert.That(shuttle.Total, Is.EqualTo(80).Within(2));
        Assert.That((shuttle.Enough, shuttle.PlacesAtSource, shuttle.PlacesAtTarget), Is.EqualTo((false, 1, 1)));
    }

    [Test]
    public void Beispiel_der_LFS_Baden_Wuerttemberg_33_Minuten_und_14_Fahrzeuge()
    {
        Shuttle Fleet(int count) => new(Enumerable.Repeat(new Tanker("TLF", 2000), count).ToList(), 800, 800, null, 8, 30, 10_000);
        Assert.That(Fleet(1).Round(2000), Is.EqualTo(33).Within(.01));
        Assert.That(Fleet(1).Needed(2000), Is.EqualTo(14));
        Assert.That((Fleet(13).Enough, Fleet(14).Enough), Is.EqualTo((false, true)));
        Assert.That(Fleet(14).Interval, Is.EqualTo(33 / 14.0).Within(.001));
    }

    // Zufahrt W - Gerade (1 km) - Zufahrt Ue, dazu ein Bogen neben der Geraden.
    private static TruckNetwork Net(double? width = null, int? lanes = null, bool arc = true, double? arcWeight = null, bool arcForward = true, params TurnBan[] bans)
    {
        var roads = new List<TruckRoad>
        {
            new() { From = 0, To = 1, Name = "Zufahrt W", Points = new[] { new MapPoint(-200, 0), W }, Origin = 0 },
            new() { From = 1, To = 2, Name = "Gerade", Points = new[] { W, Ue }, Width = width, Lanes = lanes, Origin = 1 },
            new() { From = 2, To = 3, Name = "Zufahrt Ue", Points = new[] { Ue, new MapPoint(1200, 0) }, Origin = 2 }
        };
        if (arc) roads.Add(new() { From = 1, To = 2, Name = "Bogen", Points = new[] { W, new MapPoint(500, -500), Ue }, Forward = arcForward, MaxWeight = arcWeight, Origin = 3 });
        return new() { Nodes = 4, Roads = roads, Bans = bans.ToHashSet() };
    }

    private static ShuttleRoute? Loop(TruckNetwork net, double? weight = null) => new ShuttlePlanner(net, W, Ue, None, weight).Loop();

    [Test]
    public void Rundkurs_geht_vor_und_der_kuerzeste_Weg_nennt_die_Begegnung()
    {
        var planner = new ShuttlePlanner(Net(), W, Ue, None, null);
        var loop = planner.Loop()!;
        Assert.That((loop.IsLoop, loop.Worst), Is.EqualTo((true, (Passing?)null)));
        Assert.That(loop.Meters, Is.EqualTo(1000 + 1414.2).Within(1));
        var direct = planner.Direct()!;
        Assert.That((direct.Meters, direct.MeetingMeters, direct.Worst), Is.EqualTo((2000.0, 1000.0, Passing.Unknown)));
        Assert.That(direct.UnknownWidth, Is.EqualTo(1000), "fehlende Breite bleibt sichtbar");
    }

    [Test]
    public void Gemeinsame_Abschnitte_werden_genannt_und_lassen_sich_abhaken()
    {
        MapPoint a = new(-100, 5), b = new(1100, 5);
        var planner = new ShuttlePlanner(Net(), a, b, None, null);
        var route = planner.Loop()!;
        Assert.That(route.Stretches.Select(s => s.Name), Is.EquivalentTo(new[] { "Zufahrt W", "Zufahrt Ue" }));
        Assert.That(route.MeetingMeters, Is.EqualTo(200).Within(.01));
        Assert.That(route.TurnsAtTarget && route.TurnsAtSource, Is.True);
        Assert.That(planner.SourceOffset, Is.EqualTo(5).Within(.01));
        Assert.That(new ShuttlePlanner(Net(), a, b, new HashSet<int> { 0, 2 }, null).Loop()!.Worst, Is.EqualTo(Passing.Checked));
    }

    [TestCase(6.35, null, Passing.Wide)]
    [TestCase(6, null, Passing.Tight)]
    [TestCase(4, null, Passing.Narrow)]
    [TestCase(null, null, Passing.Unknown)]
    [TestCase(null, 2, Passing.TwoLanes)]
    [TestCase(null, 1, Passing.Narrow)]
    [TestCase(5, 2, Passing.Narrow)]
    public void Breite_entscheidet_ueber_die_Begegnung(double? width, int? lanes, Passing expected) =>
        Assert.That(Loop(Net(width, lanes, arc: false))!.Worst, Is.EqualTo(expected));

    [Test]
    public void Schmale_Wege_Gewicht_Einbahn_und_Abbiegeverbot_werden_beachtet()
    {
        Assert.That(Loop(Net(2.5, arc: false)), Is.Null, "unter 3 m faehrt dort kein Loeschfahrzeug");
        Assert.That(Loop(Net(arcWeight: 12), 10)!.IsLoop, Is.True);
        Assert.That(Loop(Net(arcWeight: 12), 14)!.IsLoop, Is.False);
        Assert.That(new ShuttlePlanner(Net(arcWeight: 12, bans: new TurnBan(0, 1, 1)), new(-100, 0), new(1100, 0), None, null).Direct()!.Remarks.Single(),
            Is.EqualTo("Beschränkt auf 12 t, Fahrzeuggewicht nicht angegeben: Bogen (1,4 km)"));

        var oneWay = Loop(Net(arcForward: false))!;
        Assert.That((oneWay.IsLoop, oneWay.Back.Single().Road.Name), Is.EqualTo((true, "Bogen")));
        var banned = new ShuttlePlanner(Net(bans: new TurnBan(0, 1, 1)), new(-100, 0), new(1100, 0), None, null).Direct()!;
        Assert.That(banned.Out.Select(l => l.Road.Name), Does.Contain("Bogen"));
    }

    [Test]
    public void Angaben_der_Karte_gelten_je_Abschnitt_und_nur_fuer_Lkw()
    {
        MapPoint[] at = { new(0, 0), new(100, 0), new(200, 0), new(200, 100) };
        var main = new Road
        {
            Kind = "secondary", Name = "Hauptstraße", Rules = """
            {"width_rules":[{"value":6.5,"between":[0,0.5]}],"lanes":[{"value":2}],"road_flags":[{"values":["is_bridge"],"between":[0.5,1]}],
             "access_restrictions":[{"access_type":"denied","when":{"mode":["bicycle"]}},{"access_type":"denied","when":{"heading":"backward"},"between":[0.5,1]},
               {"access_type":"denied","when":{"vehicle":[{"dimension":"weight","comparison":"greater_than","value":7500,"unit":"kg"}]}}],
             "prohibited_transitions":[{"sequence":[{"connector_id":2,"segment_id":1}],"final_heading":"forward","when":{"heading":"forward"}}]}
            """
        };
        var track = new Road { Kind = "track", Rules = """{"access_restrictions":[{"access_type":"denied"},{"access_type":"allowed","when":{"using":["to_farm"]}}],"road_surface":[{"value":"gravel"}]}""" };
        var net = TruckNetwork.From(new(at, new RoadEdge[]
        {
            new(main, 0, 1, new[] { at[0], at[1] }, 0, .5), new(main, 1, 2, new[] { at[1], at[2] }, .5, 1),
            new(track, 2, 3, new[] { at[2], at[3] }), new(new Road { Kind = "footway" }, 0, 3, new[] { at[0], at[3] })
        }));
        Assert.That(net.Roads, Has.Count.EqualTo(3), "ohne Fussweg");
        Assert.That(net.Roads.Select(r => (r.Width, r.Lanes, r.MaxWeight, r.Backward, r.Bridge)), Is.EqualTo(new (double?, int?, double?, bool, bool)[]
            { (6.5, 2, 7.5, true, false), (null, 2, 7.5, false, true), (null, null, null, true, false) }));
        Assert.That((net.Roads[2].Label, net.Roads[2].Restriction, net.Roads[2].Unpaved), Is.EqualTo(("Wirtschaftsweg ohne Namen", "nur Landwirtschaft", true)));
        Assert.That(net.Bans, Is.EqualTo(new[] { new TurnBan(1, 2, 2) }));
    }

    [Test]
    public async Task Eingaben_bleiben_und_gepruefte_Abschnitte_gelten_nur_fuer_dieselben_Kartendaten()
    {
        var input = new ShuttleInput(new OperationNotes(new NoBrowser()));
        await input.SetSourceAsync(new(12.34, -5));
        await input.SetFleetAsync(new[] { new Tanker("TLF\tNord", 3000), new Tanker("Güllewagen", 0) });
        Assert.That(input.Source, Is.EqualTo(new MapPoint(12.3, -5)));
        Assert.That(input.Fleet, Is.EqualTo(new[] { new Tanker("TLF Nord", 3000), new Tanker("Güllewagen", 0) }));
        Assert.That(input.Calculate(0).Tankers, Has.Count.EqualTo(1), "ohne Tankinhalt nicht mitgerechnet");

        TruckNetwork old = new() { Version = 1 }, updated = new() { Version = 2 };
        await input.ApproveAsync(old, new[] { 3, 4 }, true);
        await input.ApproveAsync(old, new[] { 4 }, false);
        Assert.That(input.Approved(old), Is.EquivalentTo(new[] { 3 }));
        Assert.That(input.Approved(updated), Is.Empty);
        await input.ResetAsync();
        Assert.That((input.Source, input.Fleet.Count), Is.EqualTo(((MapPoint?)null, 0)));
    }

    [TestCase("Aldorf LF 20 KatS", 1000)]
    [TestCase("Aldorf 03 HLF20 01", 1600)]
    [TestCase("Aldorf TLF3000", 3000)]
    [TestCase("Aldorf ELW", null)]
    public void Mindestinhalt_nach_Norm_aus_der_Bezeichnung(string name, int? liters) => Assert.That(new CommandAidVehicle { Name = name }.StandardTank(), Is.EqualTo(liters));
}
