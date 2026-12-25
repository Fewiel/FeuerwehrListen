using System.IO.Compression;
using System.Text;
using FeuerwehrListen.Services;

// Eigener Namespace: die Tests brauchen weder Server noch Browser (GlobalSetup gilt nur fuer FeuerwehrListen.Tests).
namespace FeuerwehrListen.UnitTests;

/// <summary>Dienstplan des Einsatzfuehrungsdienstes: Regeln und Excel-Lesen. Alle Namen sind erfunden.</summary>
public class DutyRosterTests
{
    private static readonly DutyRoster Roster = new(new[]
    {
        Month("Dezember", 31, 2, _ => "XX", _ => "XX"),
        new XlsxReader.Sheet("Ressourcen", new()
        {
            [(1, 1)] = "Verfügbare Ressourcen",
            [(2, 1)] = "Anna Beispiel", [(2, 2)] = "AB",
            [(3, 1)] = "Max Mustermann", [(3, 2)] = "MM"
        }),
        Month("November 26", 30, 3, _ => "MM", d => d == 30 ? "AB" : "MM"),
        Month("Dezember 2026", 31, 2, d => d == 29 ? null : "ab", d => d == 27 ? "ZZ" : "MM")
    });

    private static XlsxReader.Sheet Month(string name, int days, int header, Func<int, string?> day, Func<int, string?> night)
    {
        var cells = new Dictionary<(int Row, int Col), string>
        {
            [(header + 2, 1)] = "06:00 Uhr - 18:00 Uhr",
            [(header + 3, 1)] = "18:00 Uhr - 6:00 Uhr am Folgetag"
        };
        for (var d = 1; d <= days; d++)
        {
            cells[(header, d + 1)] = d.ToString();
            if (day(d) is { } x) cells[(header + 2, d + 1)] = x;
            if (night(d) is { } y) cells[(header + 3, d + 1)] = y;
        }
        return new XlsxReader.Sheet(name, cells);
    }

    [TestCase("2026-12-25T06:00", "Anna Beispiel")]
    [TestCase("2026-12-25T17:59", "Anna Beispiel")]
    [TestCase("2026-12-25T18:00", "Max Mustermann")]
    [TestCase("2026-12-26T05:59", "Max Mustermann")]
    [TestCase("2026-12-01T03:00", "Anna Beispiel", Description = "Nachtdienst aus dem Vormonat")]
    [TestCase("2026-12-29T10:00", null, Description = "Leere Zelle")]
    [TestCase("2026-12-27T20:00", "ZZ", Description = "Unbekanntes Kürzel")]
    public void ShiftAt_FindsPerson(string time, string? person)
    {
        var shift = Roster.ShiftAt(DateTime.Parse(time));
        Assert.That(shift, Is.Not.Null);
        Assert.That(shift!.Person, Is.EqualTo(person));
    }

    [Test]
    public void NightShift_EndsNextDay()
    {
        var shift = Roster.ShiftAt(new DateTime(2026, 12, 26, 5, 59, 0))!;
        Assert.That(shift.Start, Is.EqualTo(new DateTime(2026, 12, 25, 18, 0, 0)));
        Assert.That(shift.End, Is.EqualTo(new DateTime(2026, 12, 26, 6, 0, 0)));
    }

    [Test]
    public void MissingMonth_HasNoShift()
    {
        Assert.That(Roster.HasMonth(new DateTime(2027, 1, 1)), Is.False);
        Assert.That(Roster.ShiftAt(new DateTime(2027, 1, 2, 10, 0, 0)), Is.Null);
    }

    [Test]
    public void Upcoming_ListsNextSevenDays() =>
        Assert.That(Roster.Upcoming(new DateTime(2026, 12, 25, 13, 0, 0), 7), Has.Count.EqualTo(13));

    [Test]
    public void MissingResources_IsReported() =>
        Assert.Throws<InvalidDataException>(() => new DutyRoster(Array.Empty<XlsxReader.Sheet>()));

    [Test]
    public void XlsxReader_ReadsSharedInlineAndMergedCells()
    {
        const string main = "xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"";
        const string rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            void Add(string path, string xml)
            {
                using var s = zip.CreateEntry(path).Open();
                s.Write(Encoding.UTF8.GetBytes(xml));
            }
            Add("xl/workbook.xml", $"<workbook {main} xmlns:r=\"{rel}\"><sheets><sheet name=\"Plan\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
            Add("xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Target=\"worksheets/sheet1.xml\"/></Relationships>");
            Add("xl/sharedStrings.xml", $"<sst {main}><si><r><t>Anna </t></r><r><t>Beispiel</t></r></si></sst>");
            Add("xl/worksheets/sheet1.xml", $"<worksheet {main}><sheetData><row r=\"1\"><c r=\"A1\" t=\"s\"><v>0</v></c><c r=\"AB1\"><v>12</v></c></row>"
                + "<row r=\"2\"><c r=\"B2\" t=\"inlineStr\"><is><t> AB </t></is></c><c r=\"C2\" t=\"e\"><v>#REF!</v></c></row></sheetData>"
                + "<mergeCells><mergeCell ref=\"A1:A3\"/></mergeCells></worksheet>");
        }

        var sheet = XlsxReader.Read(ms.ToArray()).Single();
        Assert.Multiple(() =>
        {
            Assert.That(sheet.Name, Is.EqualTo("Plan"));
            Assert.That(sheet.Get(1, 1), Is.EqualTo("Anna Beispiel"));
            Assert.That(sheet.Get(3, 1), Is.EqualTo("Anna Beispiel"));
            Assert.That(sheet.Get(1, 28), Is.EqualTo("12"));
            Assert.That(sheet.Get(2, 2), Is.EqualTo("AB"));
            Assert.That(sheet.Get(2, 3), Is.Null);
        });
    }
}
