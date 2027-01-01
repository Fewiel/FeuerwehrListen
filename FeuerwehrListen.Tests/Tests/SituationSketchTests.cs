using FeuerwehrListen.Client.Models;
using FeuerwehrListen.Client.Services;
using Microsoft.JSInterop;
using NUnit.Framework;

namespace FeuerwehrListen.UnitTests;

/// <summary>Lagedarstellung: Treffer, Masse, gespeicherte Lagen und Austauschdatei.</summary>
[TestFixture]
public class SituationSketchTests
{
    private static readonly CommandAidMap Map = new() { File = "karte.bin", Name = "Musterstadt", Source = "Test", Lat = 51.95, Lon = 7.35 };
    private static readonly HashSet<string> Signs = new() { "FW_LF20" };

    [Test]
    public void Lage_bleibt_beim_Hin_und_Herrechnen_gleich()
    {
        var (lat, lon) = MapGeometry.Position(Map, new MapPoint(1234, -567));
        Assert.That(MapGeometry.At(Map, lat, lon).DistanceTo(new MapPoint(1234, -567)), Is.LessThan(0.2));
    }

    [Test]
    public void Antippen_trifft_Zeichen_vor_Linie_vor_Flaeche()
    {
        var symbol = new SketchSymbol { Name = "FW_LF20", Lat = Map.Lat, Lon = Map.Lon };
        var line = Shape(SketchShape.Line, (0, 0), (200, 0));
        var area = Shape(SketchShape.Area, (-300, -300), (300, -300), (300, 300), (-300, 300));
        var circle = Shape(SketchShape.Circle, (1000, 0));
        circle.Radius = 100;
        var sketch = new SituationSketch { Symbols = { symbol }, Shapes = { line, area, circle } };

        Assert.That(SketchGeometry.Hit(Map, sketch, new MapPoint(10, 5), 1), Is.SameAs(symbol));
        Assert.That(SketchGeometry.Hit(Map, sketch, new MapPoint(30, 100), 5), Is.SameAs(symbol), "weit herausgezoomt zaehlt die Fingerbreite");
        Assert.That(SketchGeometry.Hit(Map, sketch, new MapPoint(150, 10), 1), Is.SameAs(line), "liegt in der Flaeche, die Linie geht vor");
        Assert.That(SketchGeometry.Hit(Map, sketch, new MapPoint(150, 150), 1), Is.SameAs(area));
        Assert.That(SketchGeometry.Hit(Map, sketch, new MapPoint(1050, 0), 1), Is.SameAs(circle));
        Assert.That(SketchGeometry.Hit(Map, sketch, new MapPoint(600, 0), 1), Is.Null);
    }

    [Test]
    public void Antippen_trifft_bei_Zeichen_an_Nachbarhaeusern_das_naechste()
    {
        SketchSymbol Sign(double x) => MapGeometry.Position(Map, new MapPoint(x, 0)) is var (lat, lon) ? new() { Name = "Vollbrand", Lat = lat, Lon = lon } : default!;
        var (left, right) = (Sign(0), Sign(15));
        var sketch = new SituationSketch { Symbols = { left, right } };
        Assert.That(SketchGeometry.Hit(Map, sketch, new MapPoint(5, 0), 1), Is.SameAs(left));
        Assert.That(SketchGeometry.Hit(Map, sketch, new MapPoint(10, 0), 1), Is.SameAs(right));
    }

    [Test]
    public void Einsatzabschnitt_gibt_nach_was_in_ihm_liegt()
    {
        var area = Shape(SketchShape.Area, (-100, -100), (100, -100), (100, 100), (-100, 100));
        var section = Shape(SketchShape.Section, (-500, -500), (500, -500), (500, 500), (-500, 500));
        var sketch = new SituationSketch { Shapes = { area, section } };
        Assert.That(SketchGeometry.Hit(Map, sketch, new MapPoint(0, 0), 1), Is.SameAs(area));
        Assert.That(SketchGeometry.Hit(Map, sketch, new MapPoint(300, 300), 1), Is.SameAs(section));
        Assert.That(SketchGeometry.Hit(Map, sketch, new MapPoint(-500, 0), 1), Is.SameAs(section), "auch der Rand zwischen letztem und erstem Punkt");
    }

    [Test]
    public async Task Nicht_speicherbare_Lage_uebersteht_erneutes_Laden()
    {
        var sketches = new SituationSketches(new FullBrowser());
        await sketches.LoadAsync();
        sketches.Current.Sketch.Keyword = "Brand";
        await sketches.SaveAsync();
        Assert.That(sketches.SaveFailed, Is.True);
        await sketches.LoadAsync();
        Assert.That(sketches.Current.Sketch.Keyword, Is.EqualTo("Brand"));
    }

    /// <summary>Browser, dessen Speicher voll ist.</summary>
    private sealed class FullBrowser : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) =>
            identifier == "localStorage.setItem" ? throw new JSException("voll") : ValueTask.FromResult(default(T)!);
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken token, object?[]? args) => InvokeAsync<T>(identifier, args);
    }

    [Test]
    public void Einsatzabschnitte_werden_durchgezaehlt()
    {
        var sketch = new SituationSketch();
        for (var i = 0; i < 3; i++) sketch.Shapes.Add(SituationSketches.NewSection(sketch));
        sketch.Shapes.RemoveAt(1);
        sketch.Shapes.Add(SituationSketches.NewSection(sketch));
        Assert.That(sketch.Shapes.Select(s => s.Label), Is.EqualTo(new[] { "EA 1", "EA 3", "EA 2" }));
        Assert.That(sketch.Shapes.Select(s => s.Color).Distinct().Count(), Is.EqualTo(3));
    }

    [Test]
    public void Masse_stehen_in_lesbaren_Einheiten()
    {
        Assert.That(SketchGeometry.Measure(Map, Shape(SketchShape.Line, (0, 0), (300, 400), (300, 1400))), Is.EqualTo("Länge 1,5 km"));
        Assert.That(SketchGeometry.Measure(Map, Shape(SketchShape.Area, (0, 0), (200, 0), (200, 100), (0, 100))), Is.EqualTo("Umfang 600 m, Fläche 2,0 ha"));
        var circle = Shape(SketchShape.Circle, (0, 0));
        circle.Radius = 50;
        Assert.That(SketchGeometry.Measure(Map, circle), Is.EqualTo("Radius 50 m, Fläche 7854 m²"));
    }

    [Test]
    public async Task Lagen_werden_gespeichert_gewechselt_und_geloescht()
    {
        var browser = new Browser();
        var sketches = new SituationSketches(browser);
        await sketches.LoadAsync();
        sketches.Current.Sketch.Keyword = "Brand 3";
        await sketches.SaveAsync();
        var first = sketches.Current.Id;
        await sketches.NewAsync();
        await sketches.NewAsync();
        Assert.That(sketches.Entries, Has.Count.EqualTo(2), "leere Lagen sammeln sich nicht an");

        await sketches.OpenAsync(first);
        var again = new SituationSketches(browser);
        await again.LoadAsync();
        Assert.That(again.Current.Sketch.Keyword, Is.EqualTo("Brand 3"));
        await again.DeleteAsync();
        Assert.That(again.Current.Sketch.Keyword, Is.Empty);
    }

    [Test]
    public async Task Austauschdatei_kommt_unveraendert_wieder_an()
    {
        var sketches = new SituationSketches(new Browser());
        await sketches.LoadAsync();
        var sketch = sketches.Current.Sketch;
        sketch.Location = "Hauptstraße 1";
        sketch.Symbols.Add(new SketchSymbol { Name = "FW_LF20", Lat = 51.95, Lon = 7.35, Top = "1. LF" });
        sketch.Shapes.Add(Shape(SketchShape.Line, (0, 0), (100, 0)));
        var section = Shape(SketchShape.Section, (0, 0), (100, 0), (100, 100));
        (section.Label, section.Leader) = ("EA 1", "Muster");
        sketch.Shapes.Add(section);
        var file = sketches.Export();
        Assert.That(file, Does.Contain("\"kind\":\"section\"").And.Contain("\"leader\":\"Muster\"").And.Not.Contain("olygon"));
        Assert.That(file, Does.StartWith("{\"format\":\"efd-lage\",\"version\":1,").And.Contain("Hauptstraße"));

        var other = new SituationSketches(new Browser());
        await other.LoadAsync();
        Assert.That(await other.ImportAsync(file, Signs), Is.Null);
        Assert.That(other.Export(), Is.EqualTo(file));
    }

    [TestCase("kein json", "nicht lesbar")]
    [TestCase("""{"format":"anders"}""", "keine Lage")]
    [TestCase("""{"format":"efd-lage","version":2}""", "keine Lage")]
    [TestCase("""{"format":"efd-lage","version":1,"symbols":null}""", "Liste")]
    [TestCase("""{"format":"efd-lage","version":1,"symbols":[{"name":"X","lat":1,"lon":1}]}""", "„X“ gibt es hier nicht")]
    [TestCase("""{"format":"efd-lage","version":1,"symbols":[{"name":"FW_LF20","lat":99,"lon":1}]}""", "unvollständig")]
    [TestCase("""{"format":"efd-lage","version":1,"shapes":[{"kind":"area","points":[[1,1],[2,2]]}]}""", "unvollständig")]
    [TestCase("""{"format":"efd-lage","version":1,"shapes":[{"kind":"section","points":[[1,1],[2,2]]}]}""", "unvollständig")]
    [TestCase("""{"format":"efd-lage","version":1,"shapes":[{"kind":"section","leader":null,"points":[[1,1],[2,2],[1,2]]}]}""", "unvollständig")]
    [TestCase("""{"format":"efd-lage","version":1,"shapes":[{"kind":"line","points":[[1,1],[2]]}]}""", "unvollständig")]
    [TestCase("""{"format":"efd-lage","version":1,"shapes":[{"kind":"line","color":"red;x","points":[[1,1],[2,2]]}]}""", "unvollständig")]
    public async Task Import_lehnt_fehlerhafte_Dateien_ab(string json, string message)
    {
        var sketches = new SituationSketches(new Browser());
        await sketches.LoadAsync();
        var before = sketches.Current.Id;
        Assert.That(await sketches.ImportAsync(json, Signs), Does.Contain(message));
        Assert.That(sketches.Current.Id, Is.EqualTo(before));
    }

    [Test]
    public void Datum_Uhrzeitgruppe() =>
        Assert.That(SituationSketches.DateGroup(new DateTimeOffset(2026, 3, 5, 7, 9, 0, TimeSpan.Zero)), Is.EqualTo("050709mär26"));

    private static SketchShape Shape(string kind, params (double X, double Y)[] points) => new()
    {
        Kind = kind,
        Points = points.Select(p => MapGeometry.Position(Map, new MapPoint(p.X, p.Y))).Select(p => new[] { p.Lat, p.Lon }).ToList()
    };

    private sealed class Browser : IJSRuntime
    {
        private string? _value;

        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args)
        {
            if (identifier == "localStorage.setItem") _value = (string)args![1]!;
            return ValueTask.FromResult((T)(object?)(identifier == "localStorage.getItem" ? _value : null)!);
        }

        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken token, object?[]? args) => InvokeAsync<T>(identifier, args);
    }
}
