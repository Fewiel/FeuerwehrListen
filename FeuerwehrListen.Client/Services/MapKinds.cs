using FeuerwehrListen.Client.Models;

namespace FeuerwehrListen.Client.Services;

/// <summary>
/// Welche Ortsarten die Karten zeigen. Gilt fuer alle Karten und bis zum naechsten Einsatz. Die Taste
/// "Kritische Infrastruktur" hat fuer ihre Arten eine eigene Auswahl; ist sie aus, gilt wieder die alte.
/// </summary>
public sealed class MapKinds
{
    private const string HiddenKey = "karte/ausgeblendet";
    private const string CriticalHiddenKey = "karte/ausgeblendet-kritisch";
    private const string CriticalKey = "karte/kritisch";

    private readonly OperationNotes _notes;
    private readonly HashSet<string> _critical;
    private readonly HashSet<string> _hidden;
    private readonly HashSet<string> _hiddenCritical;

    public MapKinds(OperationNotes notes, CommandAidMap map)
    {
        _notes = notes;
        _critical = map.Infrastructure().Select(p => p.Kind!).ToHashSet();
        _hidden = Read(HiddenKey);
        _hiddenCritical = Read(CriticalHiddenKey);
    }

    /// <summary>Ist die Taste "Kritische Infrastruktur" eingeschaltet?</summary>
    public bool ShowsCritical => _notes[CriticalKey].Length > 0;

    public bool Shows(string? kind) => kind is null || !Selection(kind).Contains(kind);

    public Task ToggleAsync(string kind) => SetAsync(new[] { kind }, !Shows(kind));

    public Task SetAsync(IEnumerable<string> kinds, bool show)
    {
        foreach (var kind in kinds)
        {
            if (show) Selection(kind).Remove(kind);
            else Selection(kind).Add(kind);
        }
        return _notes.SetAsync((HiddenKey, Text(_hidden)), (CriticalHiddenKey, Text(_hiddenCritical)));
    }

    public Task ShowCriticalAsync(bool show)
    {
        // Eine Taste, die nichts zeigt, saehe aus wie kaputt.
        if (show && _critical.IsSubsetOf(_hiddenCritical)) _hiddenCritical.Clear();
        return _notes.SetAsync((CriticalKey, show ? "1" : ""), (CriticalHiddenKey, Text(_hiddenCritical)));
    }

    private HashSet<string> Selection(string kind) => ShowsCritical && _critical.Contains(kind) ? _hiddenCritical : _hidden;
    private HashSet<string> Read(string key) => _notes[key].Split('\n', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
    private static string Text(IEnumerable<string> kinds) => string.Join('\n', kinds.Order());
}
