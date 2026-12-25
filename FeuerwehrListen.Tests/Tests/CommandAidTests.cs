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

    // ---------------------------------------------------------- Pruefung

    [Test]
    public void Beispiel_ist_gueltig() =>
        Assert.That(CommandAidValidator.Check(CommandAidValidator.Parse(_store.ExampleJson()), new HashSet<string>()), Is.Empty);

    [TestCase("""{ "format": 1, "title": "T", "start": ["fehlt"] }""", "fehlt")]
    [TestCase("""{ "format": 1, "title": "T", "start": ["a"], "pages": [ { "id": "a", "title": "A", "blocks": [ { "type": "websites", "rows": [ { "label": "x", "url": "javascript:alert(1)" } ] } ] } ] }""", "javascript")]
    [TestCase("""{ "format": 1, "title": "T", "start": ["a"], "pages": [ { "id": "a", "title": "A", "blocks": [ { "type": "phones", "rows": [ { "label": "x", "text": "abc" } ] } ] } ] }""", "abc")]
    [TestCase("""{ "format": 1, "title": "T", "start": ["a"], "pages": [ { "id": "a", "title": "A", "blocks": [ { "type": "tabelle" } ] } ] }""", "tabelle")]
    [TestCase("""{ "format": 1, "title": "T", "start": ["a"], "pages": [ { "id": "a", "title": "A", "blocks": [ { "type": "checklist", "list": { "id": "l", "points": [ { "text": "P" }, { "text": "P" } ] } } ] } ] }""", "doppelt")]
    public void Fehler_nennt_die_Stelle(string json, string expected) =>
        Assert.That(CommandAidValidator.Check(CommandAidValidator.Parse(json), new HashSet<string>()), Has.Some.Contains(expected));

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
