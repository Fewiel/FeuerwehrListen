using System.Text.RegularExpressions;
using FeuerwehrListen.Client.Models;

namespace FeuerwehrListen.Client.Services;

/// <summary>
/// Nachalarmierung: was beim naechsthoeheren Stichwort zusaetzlich kommt. Reiner Vergleich zweier
/// Zeilen der hinterlegten Tabelle - es wird nichts ergaenzt.
/// </summary>
public sealed record KeywordEscalation(CommandAidKeyword Next, string? Group, List<string> Forces, List<string> Others)
{
    private static readonly Regex Level = new(@"^(\p{L}+)(\d+)$");

    public bool Nothing => Group == null && Forces.Count == 0 && Others.Count == 0;

    /// <summary>Das Stichwort mit genau diesem Namen; Gross-/Kleinschreibung, Leerzeichen und "_" sind egal.</summary>
    public static CommandAidKeyword? Find(IEnumerable<CommandAidKeyword> all, string? typed)
    {
        var wanted = Plain(typed);
        return wanted.Length == 0 ? null : all.FirstOrDefault(k => Plain(k.Name) == wanted);
    }

    /// <summary>Unterschied zum naechsthoeheren Stichwort derselben Reihe; null, wenn die Tabelle keines nennt.</summary>
    public static KeywordEscalation? For(IReadOnlyCollection<CommandAidKeyword> all, CommandAidKeyword from)
    {
        if (Parse(from.Name) is not { } own) return null;
        var higher = all.Select(k => (Keyword: k, At: Parse(k.Name)))
            .Where(x => x.At is { } at && at.Letters == own.Letters && at.Number > own.Number).ToList();
        if (higher.Count == 0) return null;
        var number = higher.Min(x => x.At!.Value.Number);
        var sameLevel = higher.Where(x => x.At!.Value.Number == number).Select(x => x.Keyword).ToList();
        // Das Stichwort ohne Zusatz geht vor (F4 vor F4_MiG).
        var next = sameLevel.FirstOrDefault(k => k.Name == own.Letters + number) ?? sameLevel[0];
        return new KeywordEscalation(next,
            next.Group == from.Group ? null : next.Group,
            next.Forces.Except(from.Forces).ToList(),
            Split(next.Others).Except(Split(from.Others)).ToList());
    }

    private static (string Letters, int Number)? Parse(string name)
    {
        var m = Level.Match(name.Split('_')[0]);
        return m.Success && int.TryParse(m.Groups[2].Value, out var number) ? (m.Groups[1].Value, number) : null;
    }

    private static string Plain(string? s) => (s ?? "").Replace("_", "").Replace(" ", "").ToLowerInvariant();

    private static IEnumerable<string> Split(string? s) =>
        (s ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
}
