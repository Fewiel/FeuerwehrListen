using FeuerwehrListen.Data;
using FeuerwehrListen.Models;
using FeuerwehrListen.Repositories;
using FeuerwehrListen.Services;
using FluentMigrator.Runner;
using LinqToDB;
using Microsoft.Extensions.DependencyInjection;
using PdfSharp.Fonts;

// Eigener Namespace: die Tests brauchen weder Server noch Browser (GlobalSetup gilt nur fuer FeuerwehrListen.Tests).
namespace FeuerwehrListen.UnitTests;

/// <summary>Projekte im Fuehrungskreis: Anhaengen, Vertagen, festgehaltener Stand. Echte Migrationen, leere SQLite-Datei.</summary>
public class LeadershipProjectTests
{
    private string _file = null!;
    private AppDbConnection _db = null!;
    private LeadershipRepository _repo = null!;
    private CalendarRepository _calendar = null!;
    private LeadershipService _service = null!;

    /// <summary>Das PDF beim Abschluss braucht die Schriften aus wwwroot des Servers.</summary>
    [OneTimeSetUp]
    public void Fonts()
    {
        if (GlobalFontSettings.FontResolver != null) return;
        var previous = Environment.CurrentDirectory;
        Environment.CurrentDirectory = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "../../../../FeuerwehrListen"));
        GlobalFontSettings.FontResolver = new FontResolver();
        Environment.CurrentDirectory = previous;
    }

    [SetUp]
    public void SetUp()
    {
        _file = Path.Combine(Path.GetTempPath(), $"fw-test-{Guid.NewGuid():N}.db");
        var connection = $"Data Source={_file}";
        using (var services = new ServiceCollection().AddFluentMigratorCore()
                   .ConfigureRunner(r => r.AddSQLite().WithGlobalConnectionString(connection)
                       .ScanIn(typeof(LeadershipService).Assembly).For.Migrations())
                   .BuildServiceProvider())
        using (var scope = services.CreateScope())
            scope.ServiceProvider.GetRequiredService<IMigrationRunner>().MigrateUp();

        _db = new AppDbConnection(new DataOptions<AppDbConnection>(new DataOptions().UseSQLite(connection)));
        _repo = new LeadershipRepository(_db);
        _calendar = new CalendarRepository(_db);
        // Ohne anwesende Mitglieder wird keine Mail verschickt.
        _service = new LeadershipService(_repo, _calendar, new AttendanceListRepository(_db), new AttendanceEntryRepository(_db),
            new MemberRepository(_db), null!, null!);
    }

    [TearDown]
    public void TearDown()
    {
        _db.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Delete(_file);
    }

    private async Task<LeadershipProtocol> Meeting(int inDays)
    {
        var start = DateTime.Today.AddDays(inDays).AddHours(19);
        var e = new CalendarEvent
        {
            Type = CalendarEventType.Fuehrungskreis, Title = "Sitzung", StartTime = start, EndTime = start.AddHours(2),
            LeadershipCircle = LeadershipCircles.Large
        };
        e.Id = await _db.InsertWithInt32IdentityAsync(e);
        return await _service.EnsureProtocolAsync(e);
    }

    private async Task<LeadershipProject> Project(string title = "Umbau")
    {
        var x = new LeadershipProject { Circle = LeadershipCircles.Large, Title = title, CreatedAt = DateTime.Now };
        await _repo.InsertProjectAsync(x);
        return x;
    }

    private async Task<List<LeadershipItem>> ProjectItems(LeadershipProtocol p) =>
        (await _repo.GetItemsAsync(p.Id)).Where(i => i.ProjectId != null).ToList();

    [Test]
    public async Task RejectedItemDoesNotBlockAttachingAgain()
    {
        var p = await Meeting(7);
        var project = await Project();
        var first = await _service.AttachProjectAsync(p, project);
        first.Status = LeadershipItemStatus.Abgelehnt;
        await _repo.UpdateItemAsync(first);

        var second = await _service.AttachProjectAsync(p, project);

        Assert.That(second.Id, Is.Not.EqualTo(first.Id));
        Assert.That((await _service.AttachProjectAsync(p, project)).Id, Is.EqualTo(second.Id));
    }

    [Test]
    public async Task PostponedProjectIsNotDuplicatedAndKeepsNotes()
    {
        var first = await Meeting(7);
        var next = await Meeting(14);
        var project = await Project();
        var item = await _service.AttachProjectAsync(first, project);
        item.Notes = "Angebot fehlt";
        await _repo.UpdateItemAsync(item);
        await _service.AttachProjectAsync(next, project);

        await _service.CloseAsync(first, "Test");

        var carried = await ProjectItems(next);
        Assert.That(carried, Has.Count.EqualTo(1));
        Assert.That(carried[0].Notes, Does.Contain("Angebot fehlt"));
    }

    [Test]
    public async Task ClosedProtocolKeepsProjectState()
    {
        var p = await Meeting(7);
        var project = await Project();
        await _service.AttachProjectAsync(p, project);
        await _service.CloseAsync(p, "Test");

        project.Status = LeadershipProjectStatus.Abgeschlossen;
        await _repo.UpdateProjectAsync(project);
        await _repo.DeleteProjectAsync(project.Id);

        var item = (await _repo.GetItemsAsync(p.Id)).Single(i => i.ProjectSnapshot != null);
        Assert.That(item.ProjectSnapshot, Is.EqualTo("Projektstand: geplant"));
        Assert.That(item.ProjectId, Is.Null);
    }
}
