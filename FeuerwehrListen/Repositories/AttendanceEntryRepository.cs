using FeuerwehrListen.Data;
using FeuerwehrListen.Models;
using LinqToDB;

namespace FeuerwehrListen.Repositories;

public class AttendanceEntryRepository
{
    private readonly AppDbConnection _db;

    public AttendanceEntryRepository(AppDbConnection db)
    {
        _db = db;
    }

    public async Task<List<AttendanceEntry>> GetByListIdAsync(int listId)
    {
        return await _db.AttendanceEntries
            .Where(x => x.AttendanceListId == listId)
            .OrderBy(x => x.EnteredAt)
            .ToListAsync();
    }

    public async Task<int> CountByListIdAsync(int listId)
    {
        return await _db.AttendanceEntries
            .Where(x => x.AttendanceListId == listId)
            .CountAsync();
    }

    public async Task<int> CreateAsync(AttendanceEntry entry)
    {
        return await _db.InsertWithInt32IdentityAsync(entry);
    }

    /// <summary>Loescht einen Eintrag nur, wenn er zu dieser Liste gehoert. Rueckgabe: geloeschte Zeilen.</summary>
    public Task<int> DeleteFromListAsync(int listId, int entryId) =>
        _db.AttendanceEntries.Where(x => x.Id == entryId && x.AttendanceListId == listId).DeleteAsync();

    public async Task DeleteAsync(int id)
    {
        await _db.AttendanceEntries
            .Where(x => x.Id == id)
            .DeleteAsync();
    }
}




