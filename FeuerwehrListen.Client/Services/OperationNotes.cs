using System.Text.Json;
using Microsoft.JSInterop;

namespace FeuerwehrListen.Client.Services;

/// <summary>
/// Eingaben zum laufenden Einsatz (Haken, Zeiten, Zahlen). Sie bleiben im Browser dieses Geraets und
/// gehen nicht an den Server; so funktionieren sie auch bei schlechtem Netz weiter. Zu jeder Eingabe
/// gehoert der Zeitpunkt der letzten Aenderung.
/// </summary>
public sealed class OperationNotes
{
    private const string StorageKey = "fw-einsatznotizen";

    /// <param name="V">Wert; leer = geloescht (der Zeitpunkt bleibt erhalten).</param>
    /// <param name="T">Unix-Zeit in Millisekunden.</param>
    public sealed record Note(string V, long T);

    private readonly IJSRuntime _js;
    private readonly TimeProvider _clock;
    private Dictionary<string, Note> _notes = new();

    public OperationNotes(IJSRuntime js) : this(js, TimeProvider.System) { }

    public OperationNotes(IJSRuntime js, TimeProvider clock)
    {
        _js = js;
        _clock = clock;
    }

    /// <summary>Erst nach dem ersten Rendern wahr - vorher gibt es keinen Zugriff auf den Browser.</summary>
    public bool Loaded { get; private set; }

    /// <summary>Der Browser hat das Speichern abgelehnt (Speicher voll oder gesperrt).</summary>
    public bool SaveFailed { get; private set; }

    public event Action? Changed;

    public DateTimeOffset Now => _clock.GetLocalNow();

    public string this[string key] => _notes.TryGetValue(key, out var n) ? n.V : "";

    public bool HasAny(string prefix = "") => _notes.Any(n => n.Value.V.Length > 0 && n.Key.StartsWith(prefix, StringComparison.Ordinal));

    /// <summary>Wann der jetzige Wert eingetragen wurde; null ohne Wert.</summary>
    public DateTimeOffset? EnteredAt(string key) => _notes.TryGetValue(key, out var n) && n.V.Length > 0 ? FromUnix(n.T) : null;

    /// <summary>Letzte Aenderung unter dem Praefix, auch wenn dabei etwas geloescht wurde.</summary>
    public DateTimeOffset? LastChange(string prefix)
    {
        var times = _notes.Where(n => n.Key.StartsWith(prefix, StringComparison.Ordinal)).Select(n => n.Value.T).ToList();
        return times.Count == 0 ? null : FromUnix(times.Max());
    }

    public async Task LoadAsync()
    {
        try
        {
            var json = await _js.InvokeAsync<string?>("localStorage.getItem", StorageKey);
            _notes = string.IsNullOrEmpty(json) ? new() : JsonSerializer.Deserialize<Dictionary<string, Note>>(json) ?? new();
        }
        catch (Exception ex) when (ex is JSException or JsonException) { _notes = new(); }
        Loaded = true;
        Changed?.Invoke();
    }

    public Task SetAsync(string key, string value) => SetAsync((key, value));

    public async Task SetAsync(params (string Key, string Value)[] values)
    {
        var now = _clock.GetUtcNow().ToUnixTimeMilliseconds();
        foreach (var (key, value) in values)
            if (this[key] != value) _notes[key] = new Note(value, now);
        await SaveAsync();
    }

    /// <summary>Vergisst alles unter den Praefixen samt Zeitpunkten; "" loescht alle Eingaben.</summary>
    public async Task ClearAsync(params string[] prefixes)
    {
        foreach (var key in _notes.Keys.Where(k => prefixes.Any(p => k.StartsWith(p, StringComparison.Ordinal))).ToList()) _notes.Remove(key);
        await SaveAsync();
    }

    private async Task SaveAsync()
    {
        Changed?.Invoke();
        var before = SaveFailed;
        try
        {
            if (_notes.Count == 0) await _js.InvokeVoidAsync("localStorage.removeItem", StorageKey);
            else await _js.InvokeVoidAsync("localStorage.setItem", StorageKey, JsonSerializer.Serialize(_notes));
            SaveFailed = false;
        }
        catch (JSException) { SaveFailed = true; }
        if (before != SaveFailed) Changed?.Invoke();
    }

    public DateTimeOffset FromUnix(long ms) => Local(DateTimeOffset.FromUnixTimeMilliseconds(ms));

    /// <summary>Ortszeit - auch wenn seit dem Zeitpunkt die Uhr umgestellt wurde.</summary>
    public DateTimeOffset Local(DateTimeOffset time) => TimeZoneInfo.ConvertTime(time, _clock.LocalTimeZone);
}
