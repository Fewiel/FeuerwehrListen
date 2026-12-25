using FeuerwehrListen.Data;
using FeuerwehrListen.Models;
using LinqToDB;

namespace FeuerwehrListen.Repositories;

public class ApiKeyRepository
{
    private readonly AppDbConnection _db;

    public ApiKeyRepository(AppDbConnection db)
    {
        _db = db;
    }

    public async Task<List<ApiKey>> GetAllAsync()
    {
        return await _db.ApiKeys.OrderByDescending(x => x.CreatedAt).ToListAsync();
    }

    public async Task<ApiKey?> GetByIdAsync(int id)
    {
        return await _db.ApiKeys.FirstOrDefaultAsync(x => x.Id == id);
    }

    /// <summary>Gespeichert ist nur der Hash - verglichen wird Hash gegen Hash.</summary>
    public async Task<ApiKey?> GetByKeyAsync(string key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        var hash = FeuerwehrListen.Services.SecretCodes.Hash(key);
        return await _db.ApiKeys.FirstOrDefaultAsync(x => x.Key == hash && x.IsActive);
    }

    public async Task<bool> IsValidApiKeyAsync(string key) => await GetByKeyAsync(key) != null;

    public async Task<int> CreateAsync(ApiKey apiKey)
    {
        return await _db.InsertWithInt32IdentityAsync(apiKey);
    }

    public async Task UpdateAsync(ApiKey apiKey)
    {
        await _db.UpdateAsync(apiKey);
    }

    public async Task DeleteAsync(int id)
    {
        await _db.ApiKeys.Where(x => x.Id == id).DeleteAsync();
    }
}


