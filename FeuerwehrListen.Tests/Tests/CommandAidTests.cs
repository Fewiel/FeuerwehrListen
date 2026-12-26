using System.IO.Compression;
using System.Text;
using FeuerwehrListen.Client.Models;
using FeuerwehrListen.Client.Services;
using FeuerwehrListen.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace FeuerwehrListen.UnitTests;

/// <summary>Fuehrungshilfen: Nachalarmierung, Pruefung der Inhalte und Import des Pakets.</summary>
[TestFixture]
public class CommandAidTests
{
    private const string Minimal = """
        { "format": 1, "title": "Test", "start": ["a"],
          "pages": [ { "id": "a", "title": "A", "blocks": [ { "type": "picture", "file": "bild.png", "text": "Bild" } ] } ] }
        """;

    private string _data = "";
    private CommandAidStore _store = default!;

    [SetUp]
    public void SetUp()
    {
        _data = Directory.CreateTempSubdirectory("ca-test").FullName;
        _store = NewStore();
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_data, true);

    // ---------------------------------------------------------- Nachalarmierung

    private static readonly List<CommandAidKeyword> Keywords = new()
    {
        new() { Name = "X1", Group = "A", Forces = { "LF" } },
        new() { Name = "X3_Mit", Group = "Alle", Forces = { "LF", "RTW", "PSU" } },
        new() { Name = "X3", Group = "A", Forces = { "LF", "RTW" }, Others = "THW, Ordnungsamt" },
        new() { Name = "Y4", Forces = { "DLK" } }
    };

    [Test]
    public void Suche_findet_nur_das_genaue_Stichwort()
    {
        Assert.That(KeywordEscalation.Find(Keywords, " x3 mit")?.Name, Is.EqualTo("X3_Mit"));
        Assert.That(KeywordEscalation.Find(Keywords, "X"), Is.Null);
        Assert.That(KeywordEscalation.Find(Keywords, ""), Is.Null);
    }

    [Test]
    public void Naechsthoeheres_Stichwort_ueberspringt_Luecken_und_bevorzugt_das_ohne_Zusatz()
    {
        var step = KeywordEscalation.For(Keywords, Keywords[0])!;
        Assert.That(step.Next.Name, Is.EqualTo("X3"));
        Assert.That(step.Group, Is.Null);
        Assert.That(step.Forces, Is.EqualTo(new[] { "RTW" }));
        Assert.That(step.Others, Is.EqualTo(new[] { "THW", "Ordnungsamt" }));
        Assert.That(KeywordEscalation.For(Keywords, Keywords[2]), Is.Null, "Y4 gehoert zu einer anderen Reihe");
    }

    [Test]
    public void Alte_Pegelwerte_werden_erkannt()
    {
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        Assert.That(new GaugeReading("1", "1", "cm", now.AddHours(-1)).IsOld(now), Is.False);
        Assert.That(new GaugeReading("1", "1", "cm", now.AddHours(-4)).IsOld(now), Is.True);
        Assert.That(new GaugeReading("1", "1", "cm", null).IsOld(now), Is.False);
    }

    // ---------------------------------------------------------- Pruefung

    [Test]
    public void Beispiel_ist_gueltig() =>
        Assert.That(CommandAidValidator.Check(CommandAidValidator.Parse(_store.ExampleJson()), new HashSet<string>(), new HashSet<string>()), Is.Empty);

    [TestCase("""{ "format": 1, "title": "T", "start": ["fehlt"] }""", "fehlt")]
    [TestCase("""{ "format": 1, "title": "T", "start": ["a"], "pages": [ { "id": "a", "title": "A", "blocks": [ { "type": "websites", "rows": [ { "label": "x", "url": "javascript:alert(1)" } ] } ] } ] }""", "javascript")]
    [TestCase("""{ "format": 1, "title": "T", "start": ["a"], "pages": [ { "id": "a", "title": "A", "blocks": [ { "type": "phones", "rows": [ { "label": "x", "text": "abc" } ] } ] } ] }""", "abc")]
    [TestCase("""{ "format": 1, "title": "T", "start": ["a"], "pages": [ { "id": "a", "title": "A", "blocks": [ { "type": "tabelle" } ] } ] }""", "tabelle")]
    [TestCase("""{ "format": 1, "title": "T", "start": ["a"], "pages": [ { "id": "a", "title": "A", "blocks": [ { "type": "checklist", "list": { "id": "l", "points": [ { "text": "P" }, { "text": "P" } ] } } ] } ] }""", "doppelt")]
    public void Fehler_nennt_die_Stelle(string json, string expected) =>
        Assert.That(CommandAidValidator.Check(CommandAidValidator.Parse(json), new HashSet<string>(), new HashSet<string>()), Has.Some.Contains(expected));

    [TestCase("{ kaputt")]
    [TestCase("""{ "titel": "Tippfehler" }""")]
    [TestCase("""{ "format": 1, "pages": [ null ] }""")]
    public void Unlesbare_Datei_wird_abgelehnt(string json) =>
        Assert.Throws<FormatException>(() => CommandAidValidator.Parse(json));

    // ---------------------------------------------------------- Import

    [Test]
    public async Task Import_liefert_Dateien_aus_und_uebersteht_den_Neustart()
    {
        var (ok, message) = await _store.ImportAsync(Zip(("ordner/inhalt.json", Minimal), ("ordner/bild.png", "x")), "paket.zip");
        Assert.That(ok, Is.True, message);
        Assert.That(_store.Find("bild.png")?.Type, Is.EqualTo("image/png"));
        Assert.That(_store.Find("inhalt.json"), Is.Null);
        Assert.That(_store.Find("../x.png"), Is.Null);
        Assert.That(NewStore().HasContent, Is.True);
    }

    [Test]
    public async Task Fehlerhafter_Import_laesst_die_alten_Inhalte_stehen()
    {
        await _store.ImportAsync(Zip(("inhalt.json", Minimal), ("bild.png", "x")), "paket.zip");
        var before = _store.Json;
        Assert.That((await _store.ImportAsync(Zip(("inhalt.json", Minimal)), "paket.zip")).Message, Does.Contain("bild.png"));
        Assert.That((await _store.ImportAsync(Zip(("inhalt.json", Minimal), ("seite.html", "x")), "paket.zip")).Ok, Is.False);
        Assert.That((await _store.ImportAsync(new MemoryStream(new byte[] { 1, 2, 3 }), "paket.zip")).Ok, Is.False);
        Assert.That(_store.Json, Is.EqualTo(before));
        Assert.That(_store.Find("bild.png"), Is.Not.Null);
    }

    [Test]
    public async Task Export_laesst_sich_wieder_einspielen_und_Entfernen_schaltet_aus()
    {
        await _store.ImportAsync(Zip(("inhalt.json", Minimal), ("bild.png", "x")), "paket.zip");
        var export = await _store.ExportAsync();
        await _store.RemoveAsync();
        Assert.That(_store.HasContent, Is.False);
        Assert.That(NewStore().HasContent, Is.False);
        Assert.That((await _store.ImportAsync(new MemoryStream(export!), "paket.zip")).Ok, Is.True);
    }

    // ---------------------------------------------------------- Graslandfeuerindex

    [Test]
    public async Task Graslandfeuerindex_liefert_heute_und_die_Folgetage()
    {
        var web = new Web(url => new byte[] { 0x89, 0x50, 0x4E, 0x47, (byte)url.Length });
        var service = new FireIndexService(web, NullLogger<FireIndexService>.Instance);
        Assert.That(await service.GetAsync(), Is.EqualTo(new FireIndexInfo(Web.Issued, 5)));
        Assert.That(await service.MapAsync(4), Is.Not.Null);
        Assert.That(await service.MapAsync(5), Is.Null);
        Assert.That(web.Urls.Select(u => u.Split('/')[^1]), Is.EquivalentTo(new[]
            { "glfi_stationen.png", "glfi_stationen1kl.png", "glfi_stationen2kl.png", "glfi_stationen3kl.png", "glfi_stationen4kl.png" }), "nur ein Abruf je Karte");
    }

    [Test]
    public async Task Graslandfeuerindex_nimmt_keine_Fehlerseite_als_Karte()
    {
        var service = new FireIndexService(new Web(_ => Encoding.UTF8.GetBytes("<html/>")), NullLogger<FireIndexService>.Instance);
        Assert.That(await service.GetAsync(), Is.Null);
        Assert.That(await service.MapAsync(0), Is.Null);
    }

    // ---------------------------------------------------------- Pegelstaende

    [Test]
    public async Task Pegelstaende_nennen_nur_die_gewuenschten_Pegel()
    {
        const string json = """
            [ { "station_no": "10001", "ts_value": "0.42", "ts_unitsymbol": "m", "timestamp": "2026-12-25T14:00:00+01:00" },
              { "station_no": "10002", "ts_value": 112, "ts_unitsymbol": "", "ts_unit": "cm", "timestamp": "unbekannt" },
              { "station_no": "10003", "ts_value": null, "ts_unitsymbol": "m" },
              { "station_no": "10004", "ts_value": "3.33", "ts_unitsymbol": "m" } ]
            """;
        var service = new GaugeService(new Web(_ => Encoding.UTF8.GetBytes(json)), NullLogger<GaugeService>.Instance);
        var readings = await service.GetAsync(new HashSet<string> { "10001", "10002", "10003" });
        Assert.That(readings!.Gauges, Is.EqualTo(new[]
        {
            new GaugeReading("10001", "0,42", "m", new DateTimeOffset(2026, 12, 25, 14, 0, 0, TimeSpan.FromHours(1))),
            new GaugeReading("10002", "112", "cm", null)
        }));
    }

    [TestCase("<html/>")]
    [TestCase("{}")]
    public async Task Ohne_lesbare_Pegeldatei_gibt_es_keine_Werte(string answer) =>
        Assert.That(await new GaugeService(new Web(_ => Encoding.UTF8.GetBytes(answer)), NullLogger<GaugeService>.Instance).GetAsync(new HashSet<string> { "10001" }), Is.Null);

    private sealed class Web(Func<string, byte[]> answer) : HttpMessageHandler, IHttpClientFactory
    {
        public static readonly DateTimeOffset Issued = new(2026, 7, 1, 4, 0, 0, TimeSpan.Zero);
        public System.Collections.Concurrent.ConcurrentBag<string> Urls { get; } = new();

        public HttpClient CreateClient(string name) => new(this, false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var url = request.RequestUri!.ToString();
            Urls.Add(url);
            var content = new ByteArrayContent(answer(url));
            content.Headers.LastModified = Issued;
            return Task.FromResult(new HttpResponseMessage { Content = content });
        }
    }

    private static MemoryStream Zip(params (string Name, string Text)[] files)
    {
        var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
            foreach (var (name, text) in files)
            {
                using var s = zip.CreateEntry(name).Open();
                s.Write(Encoding.UTF8.GetBytes(text));
            }
        ms.Position = 0;
        return ms;
    }

    private CommandAidStore NewStore()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["AppSettings:DataPath"] = _data }).Build();
        var env = new Env();
        return new CommandAidStore(new DataPathService(config, env), env, NullLogger<CommandAidStore>.Instance);
    }

    private sealed class Env : IWebHostEnvironment
    {
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public string WebRootPath { get; set; } = "";
        public string ApplicationName { get; set; } = "";
        public string EnvironmentName { get; set; } = "Test";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }

    [TestCase("+49 (0) 2543 1234", "+4925431234")]
    [TestCase("+49 2543 1234", "+4925431234")]
    [TestCase("(02543) 1234", "025431234")]
    [TestCase("112", "112")]
    [TestCase("0 25 43 / 12-34", "025431234")]
    public void Telefonnummer_wird_waehlbar(string text, string dialled) =>
        Assert.That(PhoneNumber.Dial(text), Is.EqualTo(dialled));
}
