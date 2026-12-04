using FeuerwehrListen.Data;
using FeuerwehrListen.Models;
using LinqToDB;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace FeuerwehrListen.Repositories
{
    public class FireSafetyWatchEntryRepository
    {
        private readonly AppDbConnection _db;

        public FireSafetyWatchEntryRepository(AppDbConnection db)
        {
            _db = db;
        }

        public async Task<List<FireSafetyWatchEntry>> GetByWatchIdAsync(int watchId)
        {
            return await _db.FireSafetyWatchEntries
                .LoadWith(e => e.Member)
                .Where(e => e.FireSafetyWatchId == watchId)
                .ToListAsync();
        }

        /// <summary>Anzahl eingetragener Personen je Anforderung - damit die Bearbeitung
        /// warnen kann, bevor eine besetzte Anforderung entfernt wird.</summary>
        public async Task<Dictionary<int, int>> GetEntryCountsByRequirementAsync(int watchId)
        {
            var rows = await _db.FireSafetyWatchEntries
                .Where(e => e.FireSafetyWatchId == watchId)
                .ToListAsync();
            return rows.GroupBy(e => e.RequirementId).ToDictionary(g => g.Key, g => g.Count());
        }

        public async Task<int> CountByWatchIdAsync(int watchId)
        {
            return await _db.FireSafetyWatchEntries
                .Where(e => e.FireSafetyWatchId == watchId)
                .CountAsync();
        }

        public async Task InsertAsync(FireSafetyWatchEntry entry)
        {
            await _db.InsertAsync(entry);
        }

        /// <summary>Loescht einen Eintrag nur, wenn er zu dieser Wache gehoert. Rueckgabe: geloeschte Zeilen.</summary>
        public Task<int> DeleteFromWatchAsync(int watchId, int entryId) =>
            _db.FireSafetyWatchEntries.Where(e => e.Id == entryId && e.FireSafetyWatchId == watchId).DeleteAsync();

        public async Task DeleteAsync(int entryId)
        {
            await _db.FireSafetyWatchEntries.Where(e => e.Id == entryId).DeleteAsync();
        }
    }
}
