using System.Globalization;
using FeuerwehrListen.Client.Models;

namespace FeuerwehrListen.Client.Services;

/// <summary>Eingaben zur Gefahrstoffausbreitung, gespeichert unter "keule/".</summary>
public sealed class SpreadInput
{
    public const string Prefix = "keule/";
    /// <summary>Mindestgefahrenbereich nach FwDV 500.</summary>
    public const int DefaultDanger = 50;
    /// <summary>Vorschlag im Schrittzaehler, bis der Wert aus der Stofftabelle eingetragen ist.
    /// Gezeichnet wird die Keule erst mit einem eingetragenen Wert.</summary>
    public const int DefaultDownwind = 500;
    /// <summary>Windstaerken, nach denen das Emergency Response Guidebook unterscheidet (Tabelle 3).</summary>
    public static readonly string[] Strengths = { "schwacher Wind (unter 10 km/h)", "mäßiger Wind (10 bis 20 km/h)", "starker Wind (über 20 km/h)" };

    private readonly OperationNotes _notes;
    private readonly WindHour? _forecast;

    /// <param name="forecast">Vorgabe fuer Windrichtung und -staerke, solange nichts eingetragen ist.</param>
    public SpreadInput(OperationNotes notes, WindHour? forecast)
    {
        _notes = notes;
        _forecast = forecast;
    }

    public MapPoint? Source => Number("x") is { } x && Number("y") is { } y ? new MapPoint(x, y) : null;
    public Task SetSourceAsync(MapPoint p) => _notes.SetAsync((Prefix + "x", Text(p.X)), (Prefix + "y", Text(p.Y)));

    public int? Wind => (int?)Number("wind") ?? _forecast?.From;
    public bool WindIsManual => Number("wind") != null;
    public Task TurnWindAsync(int by) => Set("wind", (((Wind ?? 270) + by + 360) % 360).ToString());
    public Task ForecastWindAsync() => Set("wind", "");

    /// <summary>Stelle in <see cref="Strengths"/>; null, wenn unbekannt.</summary>
    public int? Strength => (int?)Number("staerke") ?? _forecast?.Speed switch { null => null, < 10 => 0, <= 20 => 1, _ => 2 };
    public Task SetStrengthAsync(int value) => Set("staerke", value.ToString());

    public bool Large => Flag("gross");
    public Task SetLargeAsync(bool value) => SetFlag("gross", value);

    public bool Night => _notes[Prefix + "nacht"].Length > 0 ? Flag("nacht") : _notes.Now.Hour is < 6 or > 17;
    public Task SetNightAsync(bool value) => SetFlag("nacht", value);

    /// <summary>Schlagartige Freisetzung: beide Abstaende gelten doppelt.</summary>
    public bool Burst => Flag("schlagartig");
    public Task SetBurstAsync(bool value) => SetFlag("schlagartig", value);

    public int Danger => (int?)Number("gefahr") ?? DefaultDanger;
    public Task ChangeDangerAsync(int by) => Set("gefahr", Math.Clamp(Danger + by, 10, 2000).ToString());

    /// <summary>Eingetragener Schutzabstand; null, solange niemand einen eingetragen hat.</summary>
    public int? EnteredDownwind => (int?)Number("abstand");
    public int Downwind => EnteredDownwind ?? DefaultDownwind;
    public Task ChangeDownwindAsync(int by) => Set("abstand", Math.Clamp(Downwind + by, 100, 11000).ToString());

    public int DrawnDanger => Danger * (Burst ? 2 : 1);

    /// <summary>null, solange Einsatzstelle, Windrichtung oder Schutzabstand fehlen. Der
    /// Schutzabstand kommt aus der Stofftabelle - ohne ihn gibt es keine Keule, sonst saehe ein
    /// Vorschlagswert wie eine Abschaetzung fuer diesen Stoff aus.</summary>
    public SpreadPlume? Plume => Source is { } source && Wind is { } wind && EnteredDownwind is { } downwind
        ? new SpreadPlume(source, wind, DrawnDanger, downwind * (Burst ? 2 : 1)) : null;

    /// <summary>Spalte, in der die Abstaende in der Stofftabelle stehen.</summary>
    public string TableColumn => $"{(Large ? "große Menge" : "kleine Menge")}, {(Night ? "Nacht" : "Tag")}" + (Large && Strength is { } s ? $", {Strengths[s]}" : "");

    public Task ResetAsync() => _notes.ClearAsync(Prefix);

    private double? Number(string key) => double.TryParse(_notes[Prefix + key], NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : null;
    private static string Text(double value) => value.ToString("0.#", CultureInfo.InvariantCulture);
    private bool Flag(string key) => _notes[Prefix + key] == "ja";
    private Task Set(string key, string value) => _notes.SetAsync(Prefix + key, value);
    private Task SetFlag(string key, bool value) => Set(key, value ? "ja" : "nein");
}
