using FeuerwehrListen.Client.Models;
using FeuerwehrListen.Client.Services;
using Microsoft.JSInterop;
using NUnit.Framework;

namespace FeuerwehrListen.UnitTests;

/// <summary>Einsatzwerkzeuge und Lageuebersicht.</summary>
[TestFixture]
public class OperationToolsTests
{
    private OperationNotes _notes = default!;

    [SetUp]
    public void SetUp() => _notes = new OperationNotes(new NoBrowser());

    // ---------------------------------------------------------- Gebaeudekontrolle

    [Test]
    public async Task Antippen_geht_durchsucht_Brand_verraucht_offen_und_nur_durchsucht_zaehlt()
    {
        var b = new BuildingCheck(_notes);
        await b.SetUnitsAsync("EG", 2);
        await b.DrawAsync();
        var area = BuildingCheck.UnitArea("EG", 1);
        var seen = new List<AreaState>();
        for (var i = 0; i < 4; i++) { await b.AdvanceAsync(area); seen.Add(b.State(area)); }
        Assert.That(seen, Is.EqualTo(new[] { AreaState.Searched, AreaState.Fire, AreaState.Smoke, AreaState.Open }));
        await b.AdvanceAsync(area);
        await b.AdvanceAsync(BuildingCheck.UnitArea("EG", 2));
        await b.AdvanceAsync(BuildingCheck.UnitArea("EG", 2));
        Assert.That(b.Progress, Is.EqualTo("1 von 2 Bereichen durchsucht; Brand: EG NE 2"));
    }

    [Test]
    public async Task Mittiger_Treppenraum_teilt_die_Einheiten_und_reicht_nur_bei_gerader_Zahl_in_den_Keller()
    {
        var b = new BuildingCheck(_notes);
        await b.SetUnitsAsync("EG", 3);
        await b.SetUnitsAsync(BuildingCheck.Cellar, 1);
        await b.SetStairsAsync(Stairs.Middle);
        Assert.That(b.UnitsOf("EG", 0), Is.EqualTo(new[] { 1 }));
        Assert.That(b.UnitsOf("EG", 1), Is.EqualTo(new[] { 2, 3 }));
        Assert.That(b.StairsReachCellar, Is.False);
        await b.SetUnitsAsync(BuildingCheck.Cellar, 2);
        Assert.That(b.StairsReachCellar, Is.True);
    }

    [Test]
    public async Task Entfernte_Bereiche_verlieren_ihre_Markierung()
    {
        var b = new BuildingCheck(_notes);
        await b.SetUnitsAsync("EG", 2);
        await b.DrawAsync();
        await b.AdvanceAsync(BuildingCheck.UnitArea("EG", 2));
        await b.SetUnitsAsync("EG", 1);
        await b.DrawAsync();
        await b.SetUnitsAsync("EG", 2);
        await b.DrawAsync();
        Assert.That(b.State(BuildingCheck.UnitArea("EG", 2)), Is.EqualTo(AreaState.Open));
    }

    // ---------------------------------------------------------- Personen

    [Test]
    public async Task Summen_bleiben_leer_ohne_Eingabe_und_belegte_Zeilen_sichtbar()
    {
        var c = new PersonCount(_notes);
        Assert.That(c.Rows, Is.EqualTo(2));
        Assert.That(c.Total(PersonCount.Groups), Is.Null);
        await _notes.SetAsync(PersonCount.Key(0, "verletzte"), "3");
        await _notes.SetAsync(PersonCount.Key(3, "verletzte"), "4");
        await _notes.SetAsync(PersonCount.Key(3, "tote"), "0");
        Assert.That(c.Rows, Is.EqualTo(4));
        Assert.That(c.ColumnSum("verletzte"), Is.EqualTo(7));
        Assert.That(c.RowSum(3, PersonCount.Groups), Is.EqualTo(4));
        Assert.That(c.Summary, Is.EqualTo("verletzte 7, tote 0"));
    }

    // ---------------------------------------------------------- Lageuebersicht

    [Test]
    public async Task Lageuebersicht_zeigt_Unterpunkte_nur_bei_abgehaktem_Punkt_und_sonst_offen()
    {
        var sub = new CommandAidChecklist { Id = "s", Title = "Material", CanSkip = true, Points = { new() { Text = "A" }, new() { Text = "B" } } };
        var list = new CommandAidChecklist { Id = "l", CanSkip = true, Points = { new() { Text = "P", Sub = sub }, new() { Text = "Meldung", Page = "m" } } };
        var content = new CommandAidContent
        {
            Pages =
            {
                new() { Id = "a", Title = "Einsatz", Blocks = { new() { Type = "checklist", List = list }, new() { Type = "link", Page = "g" }, new() { Type = "link", Page = "r" } } },
                new() { Id = "m", Title = "Meldung", Blocks = { new() { Type = "deadline", Id = "f", Text = "Meldung", Minutes = 30 } } },
                new() { Id = "g", Title = "Gebäude", Tool = "building" },
                new() { Id = "r", Title = "Lage", Tool = "report", Topic = "a" }
            }
        };
        SituationReport Report() => new(content, content.Pages[0], _notes);
        Assert.That(Report().Sections.Select(s => s.Title), Is.EqualTo(new[] { "Checkpunkte", "Meldung", "Gebäude" }));
        Assert.That(Report().Sections[0].Lines.Select(l => l.Label), Is.EqualTo(new[] { "Erledigt", "Offen" }));
        Assert.That(Report().Sections[2].Lines[0].Items, Is.EqualTo(new[] { "offen" }));

        await ChecklistState.AdvanceAsync(_notes, list, list.Points[0]);
        await new OperationTimes(_notes, "f").SetStartAsync(_notes.Now);
        var lines = Report().Sections[0].Lines;
        Assert.That(lines[0].Items[0], Does.Match(@"^P \(\d\d:\d\d Uhr\)$"));
        Assert.That(lines.Select(l => l.Label), Does.Contain("Material: Offen"));
        Assert.That(Report().Sections[1].Lines[1].Items[0], Does.StartWith("von "));
    }

    [Test]
    public async Task Zwei_Checklisten_ohne_Titel_stehen_beide_im_Bericht_samt_Textfeld()
    {
        var erste = new CommandAidChecklist { Id = "l1", FreeText = "Bemerkung", Points = { new() { Text = "eins" } } };
        var zweite = new CommandAidChecklist { Id = "l2", Points = { new() { Text = "zwei" } } };
        var page = new CommandAidPage
        {
            Id = "a", Title = "Einsatz",
            Blocks = { new() { Type = CommandAidBlock.Checklist, List = erste }, new() { Type = CommandAidBlock.Checklist, List = zweite } }
        };
        var content = new CommandAidContent { Pages = { page } };
        await ChecklistState.AdvanceAsync(_notes, zweite, zweite.Points[0]);
        await _notes.SetAsync(ChecklistState.FreeTextKey(erste), "Wasser aus Teich");

        var sections = new SituationReport(content, page, _notes).Sections;
        Assert.That(sections.Count, Is.EqualTo(2));
        Assert.That(sections[0].Lines.Single(l => l.Label == "Bemerkung").Items[0], Does.StartWith("Wasser aus Teich"));
        Assert.That(sections[0].Lines.Single(l => l.Label == "Erledigt").Items, Is.EqualTo(new[] { "nichts" }));
        Assert.That(sections[1].Lines.Single(l => l.Label == "Erledigt").Items[0], Does.StartWith("zwei"));
    }

    [Test]
    public async Task Kraefteansatz_steht_im_Bericht_bei_der_Uhr()
    {
        var page = new CommandAidPage
        {
            Id = "rettung", Title = "Menschenrettung",
            Blocks = { new() { Type = CommandAidBlock.Timer, Id = "rettung", Text = "Menschenrettung", Choice = new() { Id = "kraefte", Text = "Kräfteansatz", Max = 4 } } }
        };
        var content = new CommandAidContent { Pages = { page } };
        await _notes.SetAsync("zahl/kraefte", "3");
        ReportLine Line() => new SituationReport(content, page, _notes).Sections.Single().Lines.Single(l => l.Label == "Kräfteansatz");
        Assert.That(Line().Items.Single(), Does.StartWith("3"));
        await new OperationTimes(_notes, "rettung").SetStartAsync(_notes.Now);
        Assert.That(Line().Items.Single(), Does.StartWith("3"));
    }

    [TestCase(4, 1, 40, 80, 20, 20, 0)]
    [TestCase(6, 2, 80, 160, 20, 20, 0)]
    [TestCase(7, 2, 80, 160, 20, 20, 1)]
    [TestCase(13, 4, 160, 320, 20, 20, 2)]
    [TestCase(1, 1, 40, 80, 0, 0, 0)]
    public void Versorgungsrechner_zaehlt_angefangene_Abschnitte(int hours, int periods, double liters, int bottles, int cold, int warm, int reliefs)
    {
        var guide = new CommandAidSupply { Liters = 2, LitersHours = 4, ColdAfter = 2, WarmAfter = 4, ReliefAfter = 6, Units = { new() { People = 100, Name = "B" }, new() { People = 20, Name = "A" } } };
        var need = new SupplyNeed(guide, hours, 20, 0);
        Assert.That((need.Periods, need.Liters, need.Bottles, need.ColdMeals, need.WarmMeals, need.Reliefs), Is.EqualTo((periods, liters, bottles, cold, warm, reliefs)));
        Assert.That(need.Unit!.Name, Is.EqualTo("A"));
        Assert.That((need with { People = 101 }).Unit, Is.Null);
    }

    [TestCase("mu", "Musterkreis,Musterstadt")]
    [TestCase("st", "Neustadt,Musterkreis,Musterstadt")]
    [TestCase("19", "Musterstadt")]
    [TestCase("MS", "Musterstadt")]
    [TestCase("x", "")]
    [TestCase(" ", "")]
    public void Suche_findet_Kuerzel_und_Bezeichnung(string typed, string expected)
    {
        var entries = new List<CommandAidEntry> { new() { Label = "Musterkreis", Keys = { "MU" } }, new() { Label = "Musterstadt", Keys = { "MS", "19" } }, new() { Label = "Neustadt", Keys = { "ST" } } };
        var found = EntrySearch.Find(entries, typed).Select(e => e.Label);
        Assert.That(string.Join(",", found), Is.EqualTo(expected));
    }

    private sealed class NoBrowser : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) => new(default(T)!);
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken cancellationToken, object?[]? args) => new(default(T)!);
    }
}
