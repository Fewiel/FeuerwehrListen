using FeuerwehrListen.Client.Models;
using FeuerwehrListen.Client.Services;
using Microsoft.JSInterop;
using NUnit.Framework;

namespace FeuerwehrListen.UnitTests;

/// <summary>Einsatznotizen: Haken, Zeitpunkte und Startzeiten der Uhren.</summary>
[TestFixture]
public class OperationNotesTests
{
    private readonly Browser _browser = new();
    private Clock _clock = default!;
    private OperationNotes _notes = default!;

    [SetUp]
    public async Task SetUp()
    {
        _browser.Stored = null;
        _clock = new Clock { Now = new DateTimeOffset(2026, 12, 25, 0, 10, 0, TimeSpan.Zero) };
        _notes = new OperationNotes(_browser, _clock);
        await _notes.LoadAsync();
    }

    [Test]
    public async Task Eingaben_ueberstehen_das_Neuladen_samt_Zeitpunkt()
    {
        await _notes.SetAsync("a/1", "x");
        _clock.Now = _clock.Now.AddMinutes(5);
        await _notes.SetAsync("a/2", "y");
        var again = new OperationNotes(_browser, _clock);
        await again.LoadAsync();
        Assert.That(again["a/1"], Is.EqualTo("x"));
        Assert.That(again.EnteredAt("a/1"), Is.EqualTo(_clock.Now.AddMinutes(-5)));
        await again.SetAsync("a/2", "");
        Assert.That(again.EnteredAt("a/2"), Is.Null);
        Assert.That(again.LastChange("a/"), Is.EqualTo(_clock.Now));
        await again.ClearAsync("");
        Assert.That(_browser.Stored, Is.Null);
    }

    [Test]
    public async Task Haken_wechselt_ueber_nicht_erforderlich_zurueck()
    {
        var point = new CommandAidPoint { Text = "P" };
        var list = new CommandAidChecklist { Id = "l", CanSkip = true, Points = { point } };
        var seen = new List<PointState>();
        for (var i = 0; i < 3; i++)
        {
            await ChecklistState.AdvanceAsync(_notes, list, point);
            seen.Add(ChecklistState.Get(_notes, list, point));
        }
        Assert.That(seen, Is.EqualTo(new[] { PointState.Done, PointState.NotNeeded, PointState.Open }));
    }

    [Test]
    public async Task Bei_oneOf_gilt_nur_der_letzte_Punkt()
    {
        var list = new CommandAidChecklist { Id = "l", OneOf = true, Points = { new() { Text = "A" }, new() { Text = "B" } } };
        await ChecklistState.AdvanceAsync(_notes, list, list.Points[0]);
        await ChecklistState.AdvanceAsync(_notes, list, list.Points[1]);
        Assert.That(ChecklistState.Get(_notes, list, list.Points[0]), Is.EqualTo(PointState.Open));
        Assert.That(ChecklistState.Get(_notes, list, list.Points[1]), Is.EqualTo(PointState.Done));
    }

    [Test]
    public void Startzeit_vor_Mitternacht_gilt_am_Vortag_und_eine_Zeit_in_der_Zukunft_gar_nicht()
    {
        Assert.That(OperationTimes.StartFor(new TimeOnly(23, 50), _notes.Now), Is.EqualTo(_notes.Now.AddMinutes(-20)));
        Assert.That(OperationTimes.StartFor(new TimeOnly(0, 30), _notes.Now), Is.Null);
    }

    [Test]
    public async Task Frist_rechnet_ab_Start_und_Ende_laesst_sich_zuruecknehmen()
    {
        var times = new OperationTimes(_notes, "m");
        await times.SetStartAsync(_notes.Now);
        Assert.That(times.Until(30), Is.EqualTo(_notes.Now.AddMinutes(30)));
        await times.SetEndAsync(_notes.Now);
        await times.SetEndAsync(null);
        Assert.That(times.End, Is.Null);
        Assert.That(OperationTimes.Format(TimeSpan.FromSeconds(3725)), Is.EqualTo("1:02:05"));
    }

    [Test]
    public async Task Voller_Speicher_wird_gemeldet()
    {
        _browser.Full = true;
        await _notes.SetAsync("a", "x");
        Assert.That(_notes.SaveFailed, Is.True);
        Assert.That(_notes["a"], Is.EqualTo("x"));
        _browser.Full = false;
        await _notes.SetAsync("a", "y");
        Assert.That(_notes.SaveFailed, Is.False);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now;
        public override DateTimeOffset GetUtcNow() => Now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    /// <summary>localStorage im Speicher.</summary>
    private sealed class Browser : IJSRuntime
    {
        public string? Stored;
        public bool Full;

        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args)
        {
            if (identifier == "localStorage.getItem") return new((T)(object)Stored!);
            if (Full) throw new JSException("QuotaExceededError");
            Stored = identifier == "localStorage.setItem" ? (string)args![1]! : null;
            return new(default(T)!);
        }

        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken cancellationToken, object?[]? args) => InvokeAsync<T>(identifier, args);
    }
}
