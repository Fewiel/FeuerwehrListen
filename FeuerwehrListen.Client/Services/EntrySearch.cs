using FeuerwehrListen.Client.Models;

namespace FeuerwehrListen.Client.Services;

public static class EntrySearch
{
    /// <summary>Eintraege mit genau diesem Kuerzel (zuerst) oder mit dem Text in der Bezeichnung; sonst Kuerzel, die so beginnen.</summary>
    public static List<CommandAidEntry> Find(IReadOnlyCollection<CommandAidEntry> entries, string? typed)
    {
        var wanted = (typed ?? "").Trim();
        if (wanted.Length == 0) return new();
        bool IsKey(CommandAidEntry e) => e.Keys.Contains(wanted, StringComparer.CurrentCultureIgnoreCase);
        var found = entries.Where(e => IsKey(e) || e.Label.Contains(wanted, StringComparison.CurrentCultureIgnoreCase)).OrderByDescending(IsKey).ToList();
        return found.Count > 0 ? found : entries.Where(e => e.Keys.Any(k => k.StartsWith(wanted, StringComparison.CurrentCultureIgnoreCase))).ToList();
    }
}
