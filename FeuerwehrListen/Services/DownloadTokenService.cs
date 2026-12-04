using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace FeuerwehrListen.Services;

/// <summary>
/// Einmal-Token fuer den externen PDF-Export (/api/export/...?token=). Kryptografisch
/// zufaellig, 1 Minute gueltig, an genau einen Pfad gebunden und atomar einloesbar
/// (zwei parallele Aufrufe koennen dasselbe Token nicht beide verwenden).
/// </summary>
public class DownloadTokenService
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(1);
    private readonly ConcurrentDictionary<string, (string Path, DateTime ExpiresUtc)> _tokens = new(StringComparer.Ordinal);

    public string CreateToken(string path)
    {
        // Abgelaufene Eintraege nebenbei aufraeumen.
        var now = DateTime.UtcNow;
        foreach (var kv in _tokens)
            if (kv.Value.ExpiresUtc < now) _tokens.TryRemove(kv.Key, out _);

        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        _tokens[token] = (path, now.Add(Lifetime));
        return token;
    }

    public bool ValidateAndConsume(string token, string path)
    {
        if (string.IsNullOrEmpty(token) || !_tokens.TryGetValue(token, out var entry)) return false;
        if (!string.Equals(entry.Path, path, StringComparison.Ordinal)) return false;
        // Erst das erfolgreiche Entfernen zaehlt - damit ist die Einloesung atomar.
        if (!_tokens.TryRemove(new KeyValuePair<string, (string, DateTime)>(token, entry))) return false;
        return entry.ExpiresUtc >= DateTime.UtcNow;
    }
}
