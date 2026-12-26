namespace FeuerwehrListen.Client.Services;

/// <summary>Welche Ortsarten in den Karten ausgeblendet sind. Gilt fuer alle Karten und bis zum naechsten Einsatz.</summary>
public sealed class MapKinds
{
    private const string Key = "karte/ausgeblendet";
    private readonly OperationNotes _notes;
    private readonly HashSet<string> _hidden;

    public MapKinds(OperationNotes notes)
    {
        _notes = notes;
        _hidden = notes[Key].Split('\n', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
    }

    public bool Shows(string? kind) => kind is null || !_hidden.Contains(kind);

    public Task ToggleAsync(string kind) => Shows(kind) ? HideAsync(new[] { kind }) : ShowAsync(new[] { kind });

    public Task HideAsync(IEnumerable<string> kinds)
    {
        _hidden.UnionWith(kinds);
        return SaveAsync();
    }

    public Task ShowAsync(IEnumerable<string> kinds)
    {
        _hidden.ExceptWith(kinds);
        return SaveAsync();
    }

    private Task SaveAsync() => _notes.SetAsync(Key, string.Join('\n', _hidden.Order()));
}
