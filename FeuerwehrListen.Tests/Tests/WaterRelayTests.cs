using System.IO.Compression;
using System.Text;
using FeuerwehrListen.Client.Models;
using FeuerwehrListen.Client.Services;
using FeuerwehrListen.Services;
using Microsoft.JSInterop;
using NUnit.Framework;

namespace FeuerwehrListen.UnitTests;

/// <summary>Wasserfoerderung ueber lange Wegstrecke: Rechenweg an den Beispielen der Unterlagen, Wegesuche und Dateien.</summary>
[TestFixture]
public class WaterRelayTests
{
    private static Func<double, double> Profile(params (double Meters, double Height)[] points) => meters =>
    {
        var i = Math.Max(1, Array.FindIndex(points, p => p.Meters >= meters - 1e-9));
        var (a, b) = (points[i - 1], points[i]);
        return a.Height + (b.Height - a.Height) * (meters - a.Meters) / (b.Meters - a.Meters);
    };

    // Fachinformation 5.008, Tabelle 4: Pumpenabstaende in der Ebene, auf ganze Schlaeuche abgerundet.
    [TestCase(600, 10, 1200)]
    [TestCase(800, 10, 700)]
    [TestCase(1000, 10, 500)]
    [TestCase(1200, 10, 340)]
    [TestCase(600, 8, 920)]
    [TestCase(800, 8, 540)]
    [TestCase(1000, 8, 380)]
    [TestCase(1200, 8, 260)]
    public void Pumpenabstand_in_der_Ebene(int flow, int outlet, double meters) =>
        Assert.That(HoseLine.Plan(9000, new(flow, Outlet: outlet), _ => 80)!.Pumps[1].Meters, Is.EqualTo(meters));

    [Test]
    public void Beispiel_der_Fachinformation_1260_m_mit_43_m_Anstieg()
    {
        var line = HoseLine.Plan(1260, new(800), Profile((0, 0), (540, 0), (920, 19.2), (1260, 43.2)))!;
        Assert.That(line.Pumps.Select(p => p.Hoses), Is.EqualTo(new[] { 27, 19, 17, 0 }));
        Assert.That((line.Boosters, line.Hoses, line.SpareHoses, line.SparePumps), Is.EqualTo((2, 63, 8, 2)));
        Assert.That(line.Pumps.Skip(1).Select(p => p.InletPressure), Is.All.GreaterThanOrEqualTo(1.5));
    }

    [Test]
    public void Aufgabenblatt_des_IdF_2100_m_mit_70_m_Anstieg_sind_17_5_bar()
    {
        var line = HoseLine.Plan(2100, new(500, Outlet: 12, Open: true), Profile((0, 220), (2100, 290)))!;
        Assert.That(line.FrictionLoss + line.HeightLoss, Is.EqualTo(17.5).Within(1e-9));
        Assert.That((line.Pumps.Count, line.Boosters), Is.EqualTo((2, 1)));
    }

    [Test]
    public void Offenes_Ende_reicht_weiter_und_Gefaelle_bringt_Druck()
    {
        Assert.That(HoseLine.Plan(660, new(800, Open: true), _ => 0)!.Boosters, Is.EqualTo(0));
        Assert.That(HoseLine.Plan(660, new(800), _ => 0)!.Boosters, Is.EqualTo(1));
        var down = HoseLine.Plan(200, new(400), Profile((0, 100), (200, 60)))!;
        Assert.That(down.EndPressure, Is.EqualTo(8 - .6 + 4).Within(1e-9));
        Assert.That(down.Highest, Is.EqualTo(down.EndPressure).Within(1e-9));
    }

    [Test]
    public void Doppelte_Leitung_teilt_den_Foerderstrom_und_verdoppelt_die_Schlaeuche()
    {
        var line = HoseLine.Plan(1000, new(1600, Twin: true), _ => 0)!;
        Assert.That(line.FrictionLoss, Is.EqualTo(12).Within(1e-9));
        Assert.That(line.Hoses, Is.EqualTo(100));
        Assert.That(HoseLine.Plan(1000, new(700), _ => 0), Is.Null, "ohne Reibungswert keine Rechnung");
        Assert.That(HoseLine.Plan(100, new(800), Profile((0, 0), (100, 400))), Is.Null, "zu steil");
    }

    /// <summary>Gegen eine einfache, langsame Rechnung ueber alle Knotenpaare.</summary>
    [Test]
    public void Weg_ist_immer_der_kuerzeste()
    {
        const int count = 14;
        var random = new Random(7);
        MapPoint Anywhere() => new(random.Next(1000), random.Next(1000));
        for (var round = 0; round < 20; round++)
        {
            var nodes = Enumerable.Range(0, count).Select(_ => Anywhere()).ToArray();
            var edges = Enumerable.Range(0, 40).Select(_ => (A: random.Next(count), B: random.Next(count)))
                .Select(e => new RoadEdge("track", "", e.A, e.B, new[] { nodes[e.A], Anywhere(), nodes[e.B] })).ToArray();
            var meters = new double[count, count];
            for (var i = 0; i < count; i++) for (var j = 0; j < count; j++) meters[i, j] = i == j ? 0 : 1e9;
            foreach (var e in edges) meters[e.From, e.To] = meters[e.To, e.From] = Math.Min(meters[e.From, e.To], e.Length);
            for (var k = 0; k < count; k++) for (var i = 0; i < count; i++) for (var j = 0; j < count; j++)
                meters[i, j] = Math.Min(meters[i, j], meters[i, k] + meters[k, j]);

            var router = new FootRouter(new RoadNetwork(nodes, edges), _ => true);
            for (var i = 0; i < 10; i++)
            {
                var (a, b) = (router.Nearest(Anywhere())!, router.Nearest(Anywhere())!);
                var best = a.Edge == b.Edge ? Math.Abs(a.Along - b.Along) : double.MaxValue;
                foreach (var (n, da) in new[] { (a.Edge.From, a.Along), (a.Edge.To, a.Edge.Length - a.Along) })
                    foreach (var (m, db) in new[] { (b.Edge.From, b.Along), (b.Edge.To, b.Edge.Length - b.Along) })
                        best = Math.Min(best, meters[n, m] + da + db);
                var route = router.Route(a, b)!;
                Assert.That(route.Length(), Is.EqualTo(best).Within(1e-6));
                Assert.That(route[0].DistanceTo(a.Point) + route[^1].DistanceTo(b.Point), Is.LessThan(1e-6));
            }
        }
    }

    // Quadrat aus Wegen, 1000 m Kantenlaenge, oben eine Autobahn; das Gelaende steigt nach Osten um 1 m je 100 m.
    private static Terrain Square(bool zipped)
    {
        var roads = new Packed("WEGE1").Text("", "track", "motorway", "Dorfweg").Numbers(4, 0, 0, 5000, 0, 0, 5000, -5000, 0);
        roads.Numbers(2, 2, 0, 0, 0, 1, 0, 1, 1000000, 10000, 0);                              // Autobahn 0-1
        roads.Numbers(1, 0, 3, 0, 3, 0, 3, 333333, 10000, 1, 0, 2500, 2, 666666, 10000, 0, 1, 1000000, 10000, 0); // Dorfweg 0-3-2-1
        var heights = new Packed("HOEHE1").Numbers(1000, -1000, -1000, 4, 4);
        for (var i = 0; i < 16; i++) heights.Numbers(i == 0 ? 900 : i % 4 == 0 ? -300 : 100);
        return new(RoadNetwork.Parse(roads.Bytes(zipped)), new Elevation(heights.Bytes(zipped)));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Planer_legt_die_Leitung_ueber_Wege_aber_nicht_an_der_Autobahn_entlang(bool zipped)
    {
        var terrain = Square(zipped);
        Assert.That(terrain.HeightAt(new(250, 700)), Is.EqualTo(102.5).Within(1e-9));
        Assert.That(terrain.HeightAt(new(-5000, 0)), Is.Null);
        MapPoint[] stops = { new(0, 0), new(1000, 0) };

        var plan = RelayPlan.Create(terrain, stops, false, new(400));
        Assert.That((plan.Line!.Length, plan.Line.Climb), Is.EqualTo((3000.0, 10.0)));
        Assert.That(plan.Pumps[^1], Is.EqualTo(new MapPoint(1000, 0)));
        Assert.That(plan.Streets, Is.All.EqualTo("Dorfweg"));
        Assert.That(RelayPlan.Create(terrain, stops, true, new(400)).Line!.Length, Is.EqualTo(1000));

        Assert.That(RelayPlan.Create(terrain, new[] { stops[0], new MapPoint(9000, 0) }, true, new()).Problem, Does.Contain("außerhalb"));
        Assert.That(RelayPlan.Create(terrain, new[] { stops[0], stops[0] }, false, new()).Problem, Does.Contain("derselben Stelle"));
    }

    [Test]
    public async Task Eingaben_Zwischenpunkte_am_kleinsten_Umweg_und_nur_Foerderstroeme_mit_Reibungswert()
    {
        var relay = new WaterRelay(new OperationNotes(new NoBrowser()));
        await relay.SetSourceAsync(new(0, 0));
        await relay.AddBetweenAsync(new(5, 5));
        Assert.That(relay.Between, Is.Empty, "ohne Ziel keine Zwischenpunkte");
        await relay.SetTargetAsync(new(1000.25, -3));
        await relay.AddBetweenAsync(new(700, 100));
        await relay.AddBetweenAsync(new(300, 100));
        Assert.That(relay.Stops.Select(p => p.X), Is.EqualTo(new[] { 0, 300, 700, 1000.25 }).Within(.06));

        await relay.SetSettingsAsync(relay.Settings with { Flow = 1200, Twin = true });
        await relay.SetSettingsAsync(relay.Settings with { Flow = 2400 });
        await relay.SetSettingsAsync(relay.Settings with { Twin = false, Open = true });
        Assert.That(relay.Settings, Is.EqualTo(new HoseSettings(1200, false, 8, true)));

        await relay.ClearLineAsync();
        Assert.That(relay.Stops, Is.Empty);
        Assert.That(relay.Settings.Flow, Is.EqualTo(1200), "die Einstellungen bleiben");
    }

    [Test]
    public void Pruefung_nennt_fehlende_Dateien_und_Quelle()
    {
        var content = new CommandAidContent { Format = 1, Title = "T", Start = { "wasser" }, Pages = { new() { Id = "wasser", Title = "Wasser", Tool = CommandAidPage.ToolWaterRelay } },
            Map = new() { File = "karte.bin", Name = "Musterstadt", Lat = 52, Lon = 7, Source = "Quelle" } };
        var files = new HashSet<string> { "karte.bin", "wege.bin" };
        Assert.That(CommandAidValidator.Check(content, files, new HashSet<string>()).Single(), Does.Contain("„terrain“"));
        content.Terrain = new() { Roads = "wege.bin", Heights = "hoehen.bin" };
        var errors = string.Join(" ", CommandAidValidator.Check(content, files, new HashSet<string>()));
        Assert.That(errors, Does.Contain("„hoehen.bin“ fehlt").And.Contain("Quellenangabe der Höhen"));
        Assert.Throws<FormatException>(() => new TerrainReader(new byte[20], "WEGE1"));
    }

    private sealed class NoBrowser : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) => ValueTask.FromResult(default(T)!);
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken token, object?[]? args) => InvokeAsync<T>(identifier, args);
    }

    /// <summary>Schreibt das Dateiformat: Kennung, Nullbyte, Zahlen als Zickzack-Varint.</summary>
    private sealed class Packed
    {
        private readonly List<byte> _bytes = new();

        public Packed(string magic) { _bytes.AddRange(Encoding.ASCII.GetBytes(magic)); _bytes.Add(0); }

        public Packed Numbers(params int[] values)
        {
            foreach (var value in values)
            {
                var rest = (uint)((value << 1) ^ (value >> 31));
                for (; rest > 127; rest >>= 7) _bytes.Add((byte)(rest & 127 | 128));
                _bytes.Add((byte)rest);
            }
            return this;
        }

        public Packed Text(params string[] texts)
        {
            Numbers(texts.Length);
            foreach (var text in texts) { var utf8 = Encoding.UTF8.GetBytes(text); Numbers(utf8.Length); _bytes.AddRange(utf8); }
            return this;
        }

        public byte[] Bytes(bool zipped)
        {
            if (!zipped) return _bytes.ToArray();
            using var target = new MemoryStream();
            using (var zip = new GZipStream(target, CompressionLevel.Fastest)) zip.Write(_bytes.ToArray());
            return target.ToArray();
        }
    }
}
