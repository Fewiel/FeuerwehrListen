using System.Text.Json;
using System.Text.RegularExpressions;
using FeuerwehrListen.Client.Models;

namespace FeuerwehrListen.Services;

/// <summary>
/// Liest inhalt.json der Fuehrungshilfen und prueft alles, worauf sich die Oberflaeche verlaesst.
/// Jede Meldung nennt die Stelle, damit die Datei von Hand gepflegt werden kann.
/// </summary>
public static class CommandAidValidator
{
    private const int CurrentFormat = 1;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        // Tippfehler in Feldnamen sollen auffallen statt still zu verschwinden.
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };
    private static readonly Regex Id = new("^[a-z0-9][a-z0-9_.-]{0,59}$");
    private static readonly Regex Phone = new(@"^\+?[0-9][0-9 ()/\-]{1,29}$");

    public static CommandAidContent Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (HasNull(doc.RootElement)) throw new FormatException("inhalt.json enthält den Wert null. Felder ohne Inhalt bitte weglassen.");
            return JsonSerializer.Deserialize<CommandAidContent>(json, Json)!;
        }
        catch (JsonException ex)
        {
            throw new FormatException($"inhalt.json ist nicht lesbar (Zeile {ex.LineNumber + 1}, {ex.Path}): {ex.Message}");
        }
    }

    /// <summary>Alle Fehler im Klartext; leer = in Ordnung. <paramref name="files"/>: Dateien des Pakets.</summary>
    public static List<string> Check(CommandAidContent content, IReadOnlySet<string> files)
    {
        var errors = new List<string>();
        if (content.Format != CurrentFormat) errors.Add($"„format“ muss {CurrentFormat} sein.");
        if (string.IsNullOrWhiteSpace(content.Title)) errors.Add("„title“ fehlt.");
        if (content.Start.Count == 0) errors.Add("„start“ nennt keine Seite.");

        var ids = new HashSet<string>();
        foreach (var page in content.Pages)
        {
            if (!Id.IsMatch(page.Id)) errors.Add($"Seite „{page.Title}“: Die id „{page.Id}“ darf nur a-z, 0-9, Punkt, Binde- und Unterstrich enthalten.");
            else if (!ids.Add(page.Id)) errors.Add($"Die Seite „{page.Id}“ gibt es doppelt.");
        }
        void Target(string where, string? id) { if (id == null || !ids.Contains(id)) errors.Add($"{where}: Die Seite „{id}“ gibt es nicht."); }
        void File(string where, string name) { if (!files.Contains(name)) errors.Add($"{where}: Die Datei „{name}“ fehlt im Paket."); }

        var lists = new HashSet<string>();
        foreach (var id in content.Start) Target("start", id);
        foreach (var page in content.Pages)
        {
            var where = $"Seite „{page.Id}“";
            if (string.IsNullOrWhiteSpace(page.Title)) errors.Add($"{where}: „title“ fehlt.");
            foreach (var id in page.Entries) Target(where, id);
            if (page.File != null) File(where, page.File);
            foreach (var name in page.Images) File(where, name);
            if (page.Tool != null && !CommandAidPage.Tools.Contains(page.Tool))
                errors.Add($"{where}: Das Werkzeug „{page.Tool}“ gibt es nicht. Erlaubt: {string.Join(", ", CommandAidPage.Tools)}.");
            if (page.Tool == CommandAidPage.ToolReport) Target(where, page.Topic);
            foreach (var block in page.Blocks) CheckBlock(where, block, errors, lists, Target, File);
        }
        return errors;
    }

    private static void CheckBlock(string where, CommandAidBlock block, List<string> errors, HashSet<string> lists, Action<string, string?> target, Action<string, string> file)
    {
        void Required(bool ok, string field) { if (!ok) errors.Add($"{where}: Im Block „{block.Type}“ fehlt „{field}“."); }
        switch (block.Type)
        {
            case CommandAidBlock.Heading or CommandAidBlock.Paragraph:
                Required(!string.IsNullOrWhiteSpace(block.Text), "text");
                break;
            case CommandAidBlock.Bullets:
                Required(block.Items.Count > 0, "items");
                break;
            case CommandAidBlock.Facts or CommandAidBlock.Letters:
                Required(block.Rows.Count > 0 && block.Rows.All(r => r.Label.Length > 0), "rows/label");
                break;
            case CommandAidBlock.Phones:
                Required(block.Rows.Count > 0 && block.Rows.All(r => r.Label.Length > 0), "rows/label");
                foreach (var r in block.Rows.Where(r => !Phone.IsMatch(r.Text ?? ""))) errors.Add($"{where}: „{r.Text}“ ({r.Label}) ist keine Telefonnummer.");
                break;
            case CommandAidBlock.Websites:
                Required(block.Rows.Count > 0 && block.Rows.All(r => r.Label.Length > 0), "rows/label");
                // Nur Webadressen - ein "javascript:"-Link liefe sonst mit den Rechten des Betrachters.
                foreach (var r in block.Rows.Where(r => !Uri.TryCreate(r.Url, UriKind.Absolute, out var u) || u.Scheme is not ("https" or "http")))
                    errors.Add($"{where}: „{r.Url}“ ({r.Label}) ist keine Webadresse.");
                break;
            case CommandAidBlock.Picture:
                Required(!string.IsNullOrWhiteSpace(block.Text), "text (Bildbeschreibung)");
                file(where, block.File ?? "");
                break;
            case CommandAidBlock.KeywordList:
                Required(block.Keywords.Count > 0 && block.Keywords.All(k => k.Name.Length > 0), "keywords/name");
                break;
            case CommandAidBlock.KeywordSearch:
                break;
            case CommandAidBlock.Link:
                target(where, block.Page);
                break;
            case CommandAidBlock.Checklist:
                Required(block.List != null, "list");
                if (block.List != null) CheckList(where, block.List, errors, lists, target);
                break;
            case CommandAidBlock.Timer:
                Required(Id.IsMatch(block.Id ?? "") && !string.IsNullOrWhiteSpace(block.Text), "id/text");
                break;
            case CommandAidBlock.Deadline:
                Required(Id.IsMatch(block.Id ?? "") && !string.IsNullOrWhiteSpace(block.Text) && block.Minutes is > 0 and <= 720, "id/text/minutes");
                break;
            case CommandAidBlock.Number:
                Required(Id.IsMatch(block.Id ?? "") && !string.IsNullOrWhiteSpace(block.Text) && block.Max is > 0 and <= 20, "id/text/max");
                break;
            default:
                errors.Add($"{where}: Die Blockart „{block.Type}“ gibt es nicht. Erlaubt: {string.Join(", ", CommandAidBlock.Types)}.");
                break;
        }
    }

    private static void CheckList(string where, CommandAidChecklist list, List<string> errors, HashSet<string> lists, Action<string, string?> target)
    {
        where += $", Checkliste „{list.Id}“";
        if (!Id.IsMatch(list.Id)) errors.Add($"{where}: Die id fehlt oder enthält unerlaubte Zeichen.");
        else if (!lists.Add(list.Id)) errors.Add($"{where}: Die id gibt es doppelt.");
        if (list.Report is not (null or CommandAidChecklist.ReportChecked)) errors.Add($"{where}: „report“ kennt nur „{CommandAidChecklist.ReportChecked}“.");
        if (list.Points.Count == 0) errors.Add($"{where}: Es gibt keine Punkte.");
        foreach (var twice in list.Points.GroupBy(p => p.Text).Where(g => g.Key.Length == 0 || g.Count() > 1))
            errors.Add($"{where}: Der Punkt „{twice.Key}“ ist leer oder doppelt.");
        foreach (var point in list.Points)
        {
            if (point.Page != null) target(where, point.Page);
            if (point.Sub != null) CheckList(where, point.Sub, errors, lists, target);
        }
    }

    private static bool HasNull(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Null => true,
        JsonValueKind.Object => e.EnumerateObject().Any(p => HasNull(p.Value)),
        JsonValueKind.Array => e.EnumerateArray().Any(HasNull),
        _ => false
    };
}
