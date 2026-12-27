using FeuerwehrListen.Client.Models;
using FeuerwehrListen.Client.Services;
using FeuerwehrListen.Services;
using NUnit.Framework;

namespace FeuerwehrListen.UnitTests;

/// <summary>Karte der Fuehrungshilfen: Umkreis, Gefahrstoffkeule, Windvorhersage und Pruefung des Pakets.</summary>
[TestFixture]
public class CommandMapTests
{
    private static readonly CommandAidMap Map = new()
    {
        File = "karte.bin", Name = "Musterstadt", Lat = 52, Lon = 7, Source = "Quelle",
        Kinds = { new() { Id = "schule", Title = "Schulen", Letter = "S", Color = "#7A4B00" } },
        Places = { new() { Kind = "schule", Name = "Schule", Lat = 52, Lon = 7 } },
        Staging = { Area("fern", 400), Area("nah", 105), Area("zu weit", 600), Area("Schule", 0) }
    };

    private static readonly HashSet<string> Signs = new() { "FW_HLF20" };

    private static CommandAidPlace Area(string name, double metersNorth) => new() { Name = name, Lat = 52 + metersNorth / 111250, Lon = 7 };

    [Test]
    public void Kritische_Infrastruktur_sind_markierte_Arten_und_Zusatzorte()
    {
        var map = new CommandAidMap
        {
            Kinds = { new() { Id = "schule", Critical = true }, new() { Id = "laden" }, new() { Id = "wache", Critical = true } },
            Places = { new() { Kind = "schule", Name = "Schule" }, new() { Kind = "laden", Name = "Laden" } },
            CriticalPlaces = { new() { Kind = "wache", Name = "Wache" } }
        };
        Assert.That(map.Infrastructure().Select(p => p.Name), Is.EqualTo(new[] { "Schule", "Wache" }));
    }

    [Test]
    public async Task Ausgeblendete_Ortsarten_gelten_fuer_jede_Karte()
    {
        var (notes, map) = (new OperationNotes(new NoBrowser()), KindsMap());
        await new MapKinds(notes, map).SetAsync(new[] { "schule", "laden" }, false);
        await new MapKinds(notes, map).ToggleAsync("laden");
        var kinds = new MapKinds(notes, map);
        Assert.That((kinds.Shows("schule"), kinds.Shows("laden"), kinds.Shows(null)), Is.EqualTo((false, true, true)));
    }

    [Test]
    public async Task Kritische_Infrastruktur_hat_ihre_eigene_Auswahl()
    {
        var kinds = new MapKinds(new OperationNotes(new NoBrowser()), KindsMap());
        await kinds.SetAsync(new[] { "schule", "laden" }, false);
        await kinds.ShowCriticalAsync(true);
        Assert.That((kinds.Shows("schule"), kinds.Shows("laden")), Is.EqualTo((true, false)));
        await kinds.ToggleAsync("schule");
        await kinds.ShowCriticalAsync(false);
        await kinds.ShowCriticalAsync(true);
        Assert.That(kinds.Shows("schule"), Is.True, "alle kritischen Arten aus: beim Einschalten wieder da");
        await kinds.ShowCriticalAsync(false);
        Assert.That(kinds.Shows("schule"), Is.False);
    }

    private static CommandAidMap KindsMap() => new()
    {
        Kinds = { new() { Id = "schule", Critical = true }, new() { Id = "laden" } },
        Places = { new() { Kind = "schule", Name = "Schule" }, new() { Kind = "laden", Name = "Laden" } }
    };

    [Test]
    public void Zusatzort_mit_unbekannter_Art_wird_abgelehnt()
    {
        var content = new CommandAidContent { Map = new() { CriticalPlaces = { new() { Kind = "x", Name = "Wache", Lat = 52, Lon = 7 } } } };
        var errors = CommandAidValidator.Check(content, new HashSet<string>(), new HashSet<string>());
        Assert.That(errors, Has.Some.Contains("„x“ von „Wache“"));
    }

    [Test]
    public void Raeume_im_Umkreis_der_naechste_zuerst()
    {
        var found = MapGeometry.Nearby(Map, Map.Places[0], Map.Staging, 500);
        Assert.That(found.Select(a => a.Area.Name), Is.EqualTo(new[] { "nah", "fern" }));
        Assert.That((found[0].Meters, found[0].Direction, found[0].Number), Is.EqualTo((100, "N", 1)));
    }

    [TestCase(0, "N")]
    [TestCase(90, "O")]
    [TestCase(200, "S")]
    [TestCase(350, "N")]
    [TestCase(450, "O")]
    public void Himmelsrichtung_in_Worten(int degrees, string text) => Assert.That(MapGeometry.DirectionText(degrees), Is.EqualTo(text));

    [Test]
    public void Keule_liegt_windabwaerts_und_ist_so_lang_und_breit_wie_der_Schutzabstand()
    {
        // Wind aus West weht nach Osten (X waechst).
        var plume = new SpreadPlume(new MapPoint(0, 0), 270, 50, 500);
        Assert.That(plume.InSpreadZone(new MapPoint(450, 0)), Is.True);
        Assert.That(plume.InSpreadZone(new MapPoint(510, 0)), Is.False);
        Assert.That(plume.Covers(new MapPoint(-60, 0)), Is.False);
        Assert.That(plume.InDangerZone(new MapPoint(-40, 0)), Is.True);
        Assert.That(plume.InSpreadZone(new MapPoint(250, 240)), Is.True);
        Assert.That(plume.InSpreadZone(new MapPoint(20, 100)), Is.False);

        var outline = plume.Outline();
        Assert.That(outline.Max(p => p.X), Is.EqualTo(500).Within(.1));
        Assert.That(outline.Max(p => p.Y) - outline.Min(p => p.Y), Is.EqualTo(500).Within(.1));
    }

    [Test]
    public async Task Eigene_Windrichtung_gilt_vor_der_Vorhersage_und_schlagartig_verdoppelt()
    {
        var notes = new OperationNotes(new NoBrowser());
        var forecast = new WindHour(DateTimeOffset.Now, 180, 25, null);
        var input = new SpreadInput(notes, forecast);
        await input.SetSourceAsync(new MapPoint(12.34, -5));
        // Ohne eingetragenen Schutzabstand wird nichts gezeichnet - der Vorschlag ist keine Abschaetzung.
        Assert.That(input.Plume, Is.Null);
        await input.ChangeDownwindAsync(0);
        Assert.That((input.Plume!.WindFrom, input.Plume.Danger, input.Plume.Downwind), Is.EqualTo((180, 50, 500)));
        Assert.That(input.Strength, Is.EqualTo(2));

        await input.TurnWindAsync(-190);
        await input.SetBurstAsync(true);
        await input.ChangeDownwindAsync(100);
        Assert.That((input.Plume!.WindFrom, input.Plume.Danger, input.Plume.Downwind), Is.EqualTo((350, 100, 1200)));

        await input.ResetAsync();
        Assert.That(input.Plume, Is.Null);
        Assert.That(input.EnteredDownwind, Is.Null);
        Assert.That(new SpreadInput(notes, null).Wind, Is.Null);
    }

    [Test]
    public void Vorhersage_wird_umgerechnet_und_Luecken_entfallen()
    {
        const string kml = """
            <dwd:TimeStep>2026-12-25T18:00:00.000Z</dwd:TimeStep><dwd:TimeStep>2026-12-25T19:00:00.000Z</dwd:TimeStep>
            <dwd:Forecast dwd:elementName="DD"><dwd:value>  247.00  -  </dwd:value></dwd:Forecast>
            <dwd:Forecast dwd:elementName="FF"><dwd:value>  5.00  6.00 </dwd:value></dwd:Forecast>
            <dwd:Forecast dwd:elementName="FX1"><dwd:value>  -  12.00 </dwd:value></dwd:Forecast>
            """;
        Assert.That(WindForecastService.Parse(kml), Is.EqualTo(new[] { new WindHour(DateTimeOffset.Parse("2026-12-25T18:00:00Z"), 247, 18, null) }));
        Assert.Throws<FormatException>(() => WindForecastService.Parse("<html/>"));
    }

    [Test]
    public void Pruefung_der_Karte_nennt_die_Fehler()
    {
        var content = new CommandAidContent { Format = 1, Title = "T", Start = { "karte" }, Pages = { new() { Id = "karte", Title = "Karte", Tool = CommandAidPage.ToolMap } } };
        var files = new HashSet<string> { "karte.bin" };
        Assert.That(CommandAidValidator.Check(content, files, Signs).Single(), Does.Contain("„map“"));

        content.Map = Map;
        Assert.That(CommandAidValidator.Check(content, files, Signs), Is.Empty);

        content.Map = new() { File = "karte.bin", Name = "M", Lat = 52, Lon = 7, WeatherStation = "../x", Places = { new() { Kind = "x", Name = "Y", Lat = 1, Lon = 1 } },
            Vehicles = { new() { Name = "Musterstadt 01 HLF20 01", Sign = "FW_HLF20" }, new() { Name = "Musterstadt 03 RW 01", Sign = "FW_HLF20", Picture = "foto.pdf" }, new() { Name = "Musterstadt 02 MTF 01", Sign = "MTF" }, new() { Name = new string('x', 41), Sign = "FW_HLF20" } } };
        var errors = string.Join(" ", CommandAidValidator.Check(content, files, Signs));
        Assert.That(errors, Does.Contain("source"));
        Assert.That(errors, Does.Contain("../x"));
        Assert.That(errors, Does.Contain("Ortsart „x“"));
        Assert.That(errors, Does.Contain("„MTF“ von „Musterstadt 02 MTF 01“"));
        Assert.That(errors, Does.Contain("höchstens 40 Zeichen"));
        Assert.That(errors, Does.Contain("„foto.pdf“ fehlt").And.Contain("„picture“ von „Musterstadt 03 RW 01“"));
        Assert.That(errors, Does.Not.Contain("„Musterstadt 01 HLF20 01“"));
    }

    [Test]
    public void Pruefung_der_Starkregenkarte_nennt_fehlende_Kacheln_und_Angaben()
    {
        var content = new CommandAidContent { Format = 1, Title = "T", Start = { "regen" }, Map = Map, Pages = { new() { Id = "regen", Title = "Regen", Tool = CommandAidPage.ToolHeavyRain } } };
        var files = new HashSet<string> { "karte.bin", "nah-t50_0_-1.webp", "weit-t50_0_0.webp" };
        Assert.That(CommandAidValidator.Check(content, files, Signs).Single(), Does.Contain("heavyRain"));

        content.HeavyRain = new()
        {
            Steps = { new() { Label = "0 mm", Title = "Trocken" }, new() { Id = "t50", Label = "50 mm", Title = "Selten" } },
            Depths = { new() { Color = "#CCECFF", Text = "ab 10 cm" } }, Note = "Ohne Kanalnetz",
            Detail = new() { Prefix = "nah", Edge = 2048, Tiles = { new[] { 0, -1 } } }, Overview = new() { Prefix = "weit", Edge = 8192, Tiles = { new[] { 0, 0 } } }
        };
        Assert.That(CommandAidValidator.Check(content, files, Signs), Is.Empty);

        content.HeavyRain.Detail.Tiles.Add(new[] { 1, 0 });
        content.HeavyRain.Note = "";
        content.HeavyRain.Area.Add(new double[] { 0, 0 });
        content.HeavyRain.Links.Add(new() { Label = "Böse", Url = "javascript:alert(1)" });
        var errors = string.Join(" ", CommandAidValidator.Check(content, files, Signs));
        Assert.That(errors, Does.Contain("„nah-t50_1_0.webp“ fehlt").And.Contain("„note“").And.Contain("„area“").And.Contain("javascript"));
    }

    [Test]
    public void Direktauswahl_zeigt_Fahrzeuge_der_eigenen_Gemeinde_ohne_Ortsnamen()
    {
        var map = new CommandAidMap { Name = "Aldorf", Vehicles = { new() { Name = "Süddorf HLF20 01" }, new() { Name = "Rettung RTW 1", Info = "Wache Aldorf" }, new() { Name = "Aldorf HLF20 01" }, new() { Name = "Rettung Aldorf NEF Reserve" } } };
        Assert.That(map.QuickVehicles().Select(map.ShortName), Is.EqualTo(new[] { "HLF20 01", "Rettung RTW 1" }));
        map.Name = "";
        Assert.That(map.QuickVehicles(), Is.Empty);
        map.Vehicles[1].Picture = "rtw.webp";
        Assert.That(map.QuickVehicles().Select(v => v.Name), Is.EqualTo(new[] { "Rettung RTW 1" }), "Fahrzeuge mit Foto gehen vor");
    }

    [TestCase("hlf 20", new[] { "Aldorf 01 HLF20 01", "Süddorf 02 HLF20 01" })]
    [TestCase("sued hlf20", new[] { "Süddorf 02 HLF20 01" })]
    [TestCase("SÜDDORF", new[] { "Süddorf 02 HLF20 01", "Aldorf 01 MTF 01" })]
    [TestCase("02-HLF20-01", new[] { "Süddorf 02 HLF20 01" })]
    [TestCase("drehleiter", new string[0])]
    [TestCase(" - ", new string[0])]
    public void Oertliche_Fahrzeuge_werden_ueber_Name_und_Standort_gefunden(string typed, string[] names)
    {
        var vehicles = new CommandAidVehicle[] { new() { Name = "Aldorf 01 HLF20 01" }, new() { Name = "Aldorf 01 MTF 01", Info = "steht in Süddorf" }, new() { Name = "Süddorf 02 HLF20 01" } };
        Assert.That(CommandAidVehicle.Search(vehicles, typed).Select(v => v.Name), Is.EqualTo(names));
    }
}
