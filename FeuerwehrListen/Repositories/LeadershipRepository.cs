using FeuerwehrListen.Data;
using FeuerwehrListen.Models;
using LinqToDB;

namespace FeuerwehrListen.Repositories;

/// <summary>Datenzugriff Fuehrungskreis: Protokolle, Tagesordnungspunkte, Aufgaben.</summary>
public class LeadershipRepository
{
    private readonly AppDbConnection _db;

    public LeadershipRepository(AppDbConnection db) => _db = db;

    // --- Protokolle ---
    public Task<LeadershipProtocol?> GetProtocolAsync(int id) =>
        _db.LeadershipProtocols.FirstOrDefaultAsync(x => x.Id == id);

    public Task<LeadershipProtocol?> GetProtocolByEventAsync(int eventId) =>
        _db.LeadershipProtocols.FirstOrDefaultAsync(x => x.CalendarEventId == eventId);

    public Task<List<LeadershipProtocol>> GetProtocolsAsync() => _db.LeadershipProtocols.ToListAsync();

    public async Task<int> InsertProtocolAsync(LeadershipProtocol p) => p.Id = await _db.InsertWithInt32IdentityAsync(p);
    public Task UpdateProtocolAsync(LeadershipProtocol p) => _db.UpdateAsync(p);

    // --- Tagesordnungspunkte ---
    public async Task<List<LeadershipItem>> GetItemsAsync(int protocolId) =>
        (await _db.LeadershipItems.Where(x => x.ProtocolId == protocolId).ToListAsync())
            .OrderBy(x => x.SectionOrder).ThenBy(x => x.SortOrder).ThenBy(x => x.Id).ToList();

    /// <summary>Protokoll endgueltig loeschen (Punkte, Anwesenheit). Aufgaben bleiben bestehen.</summary>
    public async Task DeleteProtocolAsync(LeadershipProtocol p)
    {
        await _db.LeadershipItems.Where(x => x.ProtocolId == p.Id).DeleteAsync();
        if (p.AttendanceListId is int lid)
        {
            await _db.AttendanceEntries.Where(x => x.AttendanceListId == lid).DeleteAsync();
            await _db.AttendanceLists.Where(x => x.Id == lid).DeleteAsync();
        }
        await _db.LeadershipProtocols.Where(x => x.Id == p.Id).DeleteAsync();
    }

    /// <summary>Punkte, die auf die naechste Sitzung dieses Kreises warten.</summary>
    public Task<List<LeadershipItem>> GetBacklogAsync(int circle) =>
        _db.LeadershipItems.Where(x => x.ProtocolId == null && x.Circle == circle).OrderBy(x => x.CreatedAt).ToListAsync();

    public Task<LeadershipItem?> GetItemAsync(int id) => _db.LeadershipItems.FirstOrDefaultAsync(x => x.Id == id);

    public Task<List<LeadershipItem>> GetItemsBySourceTaskAsync(int taskId) =>
        _db.LeadershipItems.Where(x => x.SourceTaskId == taskId).ToListAsync();

    public Task<List<LeadershipItem>> GetItemsByIdsAsync(ICollection<int> ids) =>
        ids.Count == 0 ? Task.FromResult(new List<LeadershipItem>()) : _db.LeadershipItems.Where(x => ids.Contains(x.Id)).ToListAsync();

    public async Task<int> InsertItemAsync(LeadershipItem i) => i.Id = await _db.InsertWithInt32IdentityAsync(i);
    public Task UpdateItemAsync(LeadershipItem i) => _db.UpdateAsync(i);
    public Task DeleteItemAsync(int id) => _db.LeadershipItems.Where(x => x.Id == id).DeleteAsync();

    public async Task<int> NextSortOrderAsync(int protocolId)
    {
        var max = await _db.LeadershipItems.Where(x => x.ProtocolId == protocolId).Select(x => (int?)x.SortOrder).MaxAsync();
        return (max ?? 0) + 10;
    }

    // --- Themenbereiche / Bereiche ---
    public Task<List<LeadershipTopic>> GetTopicsAsync() => _db.LeadershipTopics.OrderBy(x => x.Title).ToListAsync();
    public Task<LeadershipTopic?> GetTopicAsync(int id) => _db.LeadershipTopics.FirstOrDefaultAsync(x => x.Id == id);
    public async Task<int> InsertTopicAsync(LeadershipTopic t) => t.Id = await _db.InsertWithInt32IdentityAsync(t);
    public Task UpdateTopicAsync(LeadershipTopic t) => _db.UpdateAsync(t);
    public Task<List<LeadershipItem>> GetItemsForTopicAsync(int topicId) =>
        _db.LeadershipItems.Where(x => x.TopicId == topicId || x.AreaId == topicId).OrderByDescending(x => x.CreatedAt).ToListAsync();

    // --- Projekte ---
    public Task<List<LeadershipProject>> GetProjectsAsync() => _db.LeadershipProjects.OrderBy(x => x.Title).ToListAsync();
    public Task<LeadershipProject?> GetProjectAsync(int id) => _db.LeadershipProjects.FirstOrDefaultAsync(x => x.Id == id);
    public async Task<int> InsertProjectAsync(LeadershipProject p) => p.Id = await _db.InsertWithInt32IdentityAsync(p);
    public Task UpdateProjectAsync(LeadershipProject p) => _db.UpdateAsync(p);
    public Task<List<LeadershipItem>> GetProjectItemsAsync() =>
        _db.LeadershipItems.Where(x => x.ProjectId != null).OrderByDescending(x => x.CreatedAt).ToListAsync();
    public Task<List<LeadershipTask>> GetProjectTasksAsync() =>
        _db.LeadershipTasks.Where(x => x.ProjectId != null).OrderBy(x => x.DueDate == null ? 1 : 0).ThenBy(x => x.DueDate).ThenBy(x => x.Id).ToListAsync();

    /// <summary>Vorgemerkte Punkte ziehen mit, wenn ein Projekt in den engeren Kreis wechselt.</summary>
    public Task RaiseBacklogCircleAsync(int projectId, int circle) =>
        _db.LeadershipItems.Where(x => x.ProjectId == projectId && x.ProtocolId == null && x.Circle < circle)
            .Set(x => x.Circle, circle).UpdateAsync();

    /// <summary>Projekt loeschen; Punkte und Aufgaben bleiben, verlieren nur die Zuordnung.</summary>
    public async Task DeleteProjectAsync(int id)
    {
        await using var transaction = await _db.BeginTransactionAsync();
        await _db.LeadershipItems.Where(x => x.ProjectId == id).Set(x => x.ProjectId, (int?)null).UpdateAsync();
        await _db.LeadershipTasks.Where(x => x.ProjectId == id).Set(x => x.ProjectId, (int?)null).UpdateAsync();
        await _db.LeadershipProjects.Where(x => x.Id == id).DeleteAsync();
        await transaction.CommitAsync();
    }

    // --- Aufgaben ---
    public Task<List<LeadershipTask>> GetTasksAsync(LeadershipTaskStatus? status = null) =>
        (status is LeadershipTaskStatus st ? _db.LeadershipTasks.Where(x => x.Status == st) : _db.LeadershipTasks)
            .OrderBy(x => x.DueDate == null ? 1 : 0).ThenBy(x => x.DueDate).ThenBy(x => x.Id).ToListAsync();

    public Task<List<LeadershipTask>> GetTasksForItemsAsync(ICollection<int> itemIds) =>
        itemIds.Count == 0 ? Task.FromResult(new List<LeadershipTask>())
            : _db.LeadershipTasks.Where(x => x.SourceItemId != null && itemIds.Contains(x.SourceItemId.Value)).ToListAsync();

    public Task<LeadershipTask?> GetTaskAsync(int id) => _db.LeadershipTasks.FirstOrDefaultAsync(x => x.Id == id);
    public async Task<int> InsertTaskAsync(LeadershipTask t) => t.Id = await _db.InsertWithInt32IdentityAsync(t);
    public Task UpdateTaskAsync(LeadershipTask t) => _db.UpdateAsync(t);
    public Task DeleteTaskAsync(int id) => _db.LeadershipTasks.Where(x => x.Id == id).DeleteAsync();
}
