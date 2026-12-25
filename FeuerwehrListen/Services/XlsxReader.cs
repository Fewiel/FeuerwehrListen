using System.IO.Compression;
using System.Xml.Linq;

namespace FeuerwehrListen.Services;

/// <summary>
/// Liest Zellwerte aus einer Excel-Datei (.xlsx). Bewusst ohne Zusatzpaket: gebraucht werden nur
/// Text und Zahlen, keine Formate oder Formeln (bei Formeln zaehlt der gespeicherte Wert).
/// </summary>
public static class XlsxReader
{
    /// <summary>Entpackte Groesse eines Teils der Datei - Schutz vor praeparierten Archiven.</summary>
    private const long MaxPartBytes = 50 * 1024 * 1024;

    /// <summary>Ein Tabellenblatt. Zeilen und Spalten ab 1 gezaehlt.</summary>
    public sealed class Sheet
    {
        private readonly Dictionary<(int Row, int Col), string> _cells;
        private readonly List<((int Row, int Col) From, (int Row, int Col) To)> _merged;

        public Sheet(string name, Dictionary<(int Row, int Col), string> cells, List<((int Row, int Col) From, (int Row, int Col) To)>? merged = null)
        {
            Name = name;
            _cells = cells;
            _merged = merged ?? new();
        }

        public string Name { get; }

        public IEnumerable<int> Rows => _cells.Keys.Select(k => k.Row).Distinct().OrderBy(r => r);

        /// <summary>Zellwert oder null (leer). In verbundenen Zellen gilt der Wert oben links.</summary>
        public string? Get(int row, int col)
        {
            foreach (var (from, to) in _merged)
                if (row >= from.Row && row <= to.Row && col >= from.Col && col <= to.Col)
                    return _cells.GetValueOrDefault(from);
            return _cells.GetValueOrDefault((row, col));
        }
    }

    public static List<Sheet> Read(byte[] file)
    {
        using var zip = new ZipArchive(new MemoryStream(file), ZipArchiveMode.Read);

        var shared = zip.GetEntry("xl/sharedStrings.xml") == null
            ? new List<string>()
            : Elements(Load(zip, "xl/sharedStrings.xml"), "si").Select(TextOf).ToList();
        var targets = Elements(Load(zip, "xl/_rels/workbook.xml.rels"), "Relationship")
            .ToDictionary(r => (string?)r.Attribute("Id") ?? "", r => (string?)r.Attribute("Target") ?? "");

        var sheets = new List<Sheet>();
        foreach (var s in Elements(Load(zip, "xl/workbook.xml"), "sheet"))
        {
            var relId = s.Attributes().FirstOrDefault(a => a.Name.LocalName == "id" && a.Name.NamespaceName.Length > 0)?.Value;
            if (relId == null || !targets.TryGetValue(relId, out var target)) continue;
            var path = target.StartsWith('/') ? target[1..] : "xl/" + target;
            if (zip.GetEntry(path) == null) continue;

            var root = Load(zip, path);
            var cells = new Dictionary<(int, int), string>();
            foreach (var c in Elements(root, "c"))
            {
                var raw = Elements(c, "v").FirstOrDefault()?.Value;
                var value = (string?)c.Attribute("t") switch
                {
                    "s" => int.TryParse(raw, out var i) && i >= 0 && i < shared.Count ? shared[i] : null,
                    "inlineStr" => TextOf(c),
                    "e" => null,
                    _ => raw
                };
                if (!string.IsNullOrWhiteSpace(value) && TryParseRef((string?)c.Attribute("r"), out var pos)) cells[pos] = value.Trim();
            }

            var merged = new List<((int, int), (int, int))>();
            foreach (var m in Elements(root, "mergeCell"))
            {
                var ends = ((string?)m.Attribute("ref") ?? "").Split(':');
                if (TryParseRef(ends[0], out var from) && TryParseRef(ends[^1], out var to)) merged.Add((from, to));
            }
            sheets.Add(new Sheet((string?)s.Attribute("name") ?? "", cells, merged));
        }
        return sheets;
    }

    private static XElement Load(ZipArchive zip, string path)
    {
        var entry = zip.GetEntry(path) ?? throw new InvalidDataException($"{path} fehlt in der Excel-Datei.");
        if (entry.Length > MaxPartBytes) throw new InvalidDataException("Die Excel-Datei ist zu groß.");
        using var stream = entry.Open();
        return XDocument.Load(stream).Root!;
    }

    private static IEnumerable<XElement> Elements(XElement parent, string name) =>
        parent.Descendants().Where(e => e.Name.LocalName == name);

    /// <summary>Text einer Zelle, auch wenn er in mehrere Formatierungen zerlegt ist (ohne Lautschrift "rPh").</summary>
    private static string TextOf(XElement e) =>
        string.Concat(Elements(e, "t").Where(t => t.Parent?.Name.LocalName != "rPh").Select(t => t.Value));

    /// <summary>"C12" -> Zeile 12, Spalte 3.</summary>
    private static bool TryParseRef(string? reference, out (int Row, int Col) pos)
    {
        pos = default;
        var letters = (reference ?? "").TakeWhile(char.IsAsciiLetterUpper).ToArray();
        if (letters.Length is 0 or > 3 || !int.TryParse(reference![letters.Length..], out var row)) return false;
        pos = (row, letters.Aggregate(0, (n, ch) => n * 26 + ch - 'A' + 1));
        return true;
    }
}
