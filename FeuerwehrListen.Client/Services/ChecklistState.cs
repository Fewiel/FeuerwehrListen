using FeuerwehrListen.Client.Models;

namespace FeuerwehrListen.Client.Services;

/// <summary>Zustand eines Checkpunkts.</summary>
public enum PointState { Open, Done, NotNeeded }

/// <summary>Haken einer Checkliste in den Einsatznotizen.</summary>
public static class ChecklistState
{
    private const string Done = "x", NotNeeded = "-";

    // Der Text statt der Nummer: neue Punkte im Inhaltspaket duerfen Haken nicht verschieben.
    public static string Key(CommandAidChecklist list, CommandAidPoint point) => $"check/{list.Id}/{point.Text}";
    public static string FreeTextKey(CommandAidChecklist list) => $"text/{list.Id}";

    public static PointState Get(OperationNotes notes, CommandAidChecklist list, CommandAidPoint point) =>
        notes[Key(list, point)] switch { "" => PointState.Open, NotNeeded => PointState.NotNeeded, _ => PointState.Done };

    /// <summary>Naechster Zustand beim Antippen: erledigt, dann (wenn erlaubt) nicht erforderlich, dann offen.</summary>
    public static async Task AdvanceAsync(OperationNotes notes, CommandAidChecklist list, CommandAidPoint point)
    {
        var next = Get(notes, list, point) switch
        {
            PointState.Open => Done,
            PointState.Done when list.CanSkip => NotNeeded,
            _ => ""
        };
        if (list.OneOf) await notes.ClearAsync($"check/{list.Id}/");
        await notes.SetAsync(Key(list, point), next);
    }

    /// <summary>Speicherbereiche der Liste und aller Unterlisten.</summary>
    public static IEnumerable<string> Prefixes(CommandAidChecklist list) =>
        list.Points.Where(p => p.Sub != null).SelectMany(p => Prefixes(p.Sub!)).Prepend($"check/{list.Id}/");
}
