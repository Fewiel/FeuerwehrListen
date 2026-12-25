using FeuerwehrListen.Data;
using FeuerwehrListen.Models;
using LinqToDB;

namespace FeuerwehrListen.Repositories;

public class OperationEntryRepository
{
    private readonly AppDbConnection _db;

    public OperationEntryRepository(AppDbConnection db)
    {
        _db = db;
    }

    public async Task<List<OperationEntry>> GetByListIdAsync(int listId)
    {
        return await _db.OperationEntries
            .Where(x => x.OperationListId == listId)
            .OrderBy(x => x.EnteredAt)
            .ToListAsync();
    }

    public async Task<int> CountByListIdAsync(int listId)
    {
        return await _db.OperationEntries
            .Where(x => x.OperationListId == listId)
            .CountAsync();
    }

    public async Task<int> CreateAsync(OperationEntry entry)
    {
        return await _db.InsertWithInt32IdentityAsync(entry);
    }

    /// <summary>Loescht einen Eintrag nur, wenn er zu dieser Liste gehoert. Rueckgabe: geloeschte Zeilen.</summary>
    public Task<int> DeleteFromListAsync(int listId, int entryId) =>
        _db.OperationEntries.Where(x => x.Id == entryId && x.OperationListId == listId).DeleteAsync();

    public async Task DeleteAsync(int id)
    {
        await _db.OperationEntries
            .Where(x => x.Id == id)
            .DeleteAsync();
    }
}




