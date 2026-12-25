using FeuerwehrListen.Models;
using FeuerwehrListen.Repositories;
using Microsoft.Extensions.Caching.Memory;

namespace FeuerwehrListen.Services;

/// <summary>
/// Modulrechte angemeldeter Benutzer.
///
/// Bewusst NICHT als Claim im Cookie: das Cookie lebt 30 Tage, Rechte-Aenderungen in der
/// Verwaltung wuerden sonst erst nach einem Neu-Login greifen. Stattdessen wird der
/// Benutzer per Name nachgeschlagen (kurz gecacht, beim Speichern invalidiert). Das wirkt
/// gleichermassen fuer echte Cookie-Sessions und die interne Server-Modus-Identity.
/// </summary>
public sealed class UserAccessService
{
    /// <summary>Gespeicherter Wert fuer Vollzugang (alle Module, Listen &amp; Daten).</summary>
    public const string FullAccess = "*";

    /// <summary>Brandsicherheitswachen nur ueber den Direktlink /wache/{guid} - keine Liste,
    /// keine Uebersicht, keine Wachen per Id.</summary>
    public const string ModuleFireSafetyLink = "firesafety-link";

    /// <summary>Module, die einem eingeschraenkten Benutzer einzeln gegeben werden koennen.</summary>
    public static readonly string[] SelectableModules =
    {
        NetworkAccessService.ModuleAttendance,
        NetworkAccessService.ModuleOperations,
        NetworkAccessService.ModuleFireSafety,
        ModuleFireSafetyLink,
        NetworkAccessService.ModuleCalendar,
        NetworkAccessService.ModuleDefects,
        NetworkAccessService.ModuleDutyRoster,
        NetworkAccessService.ModuleCommandAid
    };

    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(60);

    private readonly IServiceScopeFactory _scopes;
    private readonly IMemoryCache _cache;

    public UserAccessService(IServiceScopeFactory scopes, IMemoryCache cache)
    {
        _scopes = scopes;
        _cache = cache;
    }

    /// <summary>Praefix des Anmeldenamens von Mitglieder-Konten ("member:1234").</summary>
    public const string MemberPrefix = "member:";

    public static string MemberPrincipalName(string memberNumber) => MemberPrefix + memberNumber;

    /// <summary>Kurzinfo zum Konto; null = existiert nicht (mehr) bzw. kein Zugang.</summary>
    /// <param name="LeadershipCircle">0 kein, 1 grosser, 2 kleiner Fuehrungskreis. Admins: 2 (sehen alles).</param>
    public sealed record AccessInfo(bool IsAdmin, bool HasListAccess, HashSet<string>? Modules,
        bool IsMember = false, int? MemberId = null, int LeadershipCircle = 0, bool IsStaff = false)
    {
        /// <summary>Aktuelle Rollen des Kontos (wie beim Anmelden vergeben).</summary>
        public string[] Roles { get; init; } = Array.Empty<string>();

        /// <summary>Sicherheitsstempel: aendert sich mit Passwort, Rolle, Listen-Zugriff und
        /// Benutzer-Verknuepfung. Steht im Cookie; weicht er ab, ist die Sitzung ungueltig.</summary>
        public string Stamp { get; init; } = "";

        /// <summary>
        /// Bleibt der Stempel beim naechsten Login gleich? Er enthaelt den Passwort-Hash, und ein
        /// Konto mit altem SHA-256-Hash bekommt beim naechsten Login einen PBKDF2-Hash - damit
        /// aendert sich der Stempel, ohne dass jemand sein Passwort geaendert haette. Sitzungen
        /// ohne Stempel bekommen deshalb erst einen, wenn er stabil ist (sonst wuerde die
        /// Umstellung alle anderen Geraete desselben Kontos abmelden).
        /// </summary>
        public bool StampStable { get; init; }

        /// <summary>Vollzugang: Admin oder Modulrecht "*" (Mitglieder nie).</summary>
        public bool IsFull => IsAdmin || (!IsMember && Modules == null);

        /// <summary>Darf Inhalte des Fuehrungskreises dieser Stufe sehen?</summary>
        /// Im Mitgliedslogin zaehlt nur die eigene Kreis-Stufe - auch wenn ein Admin verknuepft ist.
        public bool CanSeeCircle(int circle) => (IsAdmin && !IsMember) || (LeadershipCircle > 0 && LeadershipCircle >= circle);
    }

    public async Task<AccessInfo?> GetAsync(string? username)
    {
        if (string.IsNullOrWhiteSpace(username)) return null;
        var key = CacheKey(username);
        if (_cache.TryGetValue(key, out AccessInfo? cached)) return cached;

        using var scope = _scopes.CreateScope();
        AccessInfo? info;
        if (username.StartsWith(MemberPrefix, StringComparison.Ordinal))
        {
            // Mitglieder-Konto: nur aktiv und mit gesetztem Passwort gueltig.
            var members = scope.ServiceProvider.GetRequiredService<MemberRepository>();
            var m = await members.GetByMemberNumberAsync(username[MemberPrefix.Length..]);
            info = m == null || !m.IsActive || string.IsNullOrEmpty(m.PasswordHash)
                ? null
                : new AccessInfo(false, true, ParseModules(m.ModuleAccess) ?? new HashSet<string>(),
                    IsMember: true, MemberId: m.Id, LeadershipCircle: m.LeadershipCircle);
            // Verknuepfter Benutzer: Rechte des Benutzers kommen dazu (immer Anwesenheit + Einsatz).
            var linked = info == null ? null : await scope.ServiceProvider.GetRequiredService<UserRepository>().GetByMemberIdAsync(m!.Id);
            if (info != null && linked != null && linked.Role is UserRole.User or UserRole.Admin)
            {
                var mods = new HashSet<string>(info.Modules!, StringComparer.OrdinalIgnoreCase)
                    { NetworkAccessService.ModuleAttendance, NetworkAccessService.ModuleOperations };
                mods.UnionWith(ParseModules(linked.ModuleAccess) ?? new HashSet<string>(SelectableModules));
                info = info with
                {
                    IsAdmin = linked.Role == UserRole.Admin, Modules = mods, IsStaff = true
                };
            }
            if (info != null)
            {
                var linkedRole = linked is { Role: UserRole.User or UserRole.Admin } ? linked.Role.ToString() : null;
                info = info with
                {
                    Roles = linkedRole == null ? new[] { "Member" } : new[] { "Member", linkedRole },
                    Stamp = ComputeStamp(m!.PasswordHash, "Member", linkedRole, linked?.Id.ToString(), linked?.PasswordHash),
                    StampStable = IsFinalHash(m.PasswordHash) && IsFinalHash(linked?.PasswordHash)
                };
            }
        }
        else
        {
            var users = scope.ServiceProvider.GetRequiredService<UserRepository>();
            var user = await users.GetByUsernameAsync(username);
            // Geraetekonten melden sich nie per Benutzer-Cookie an (eigene Geraete-Sitzung).
            info = user == null || user.Role == UserRole.Device ? null : new AccessInfo(user.Role == UserRole.Admin, user.HasListAccess, ParseModules(user.ModuleAccess),
                LeadershipCircle: user.Role == UserRole.Admin ? LeadershipCircles.Small : LeadershipCircles.None)
            {
                Roles = new[] { user.Role.ToString() },
                Stamp = ComputeStamp(user.PasswordHash, user.Role.ToString(), user.HasListAccess ? "list" : "nolist"),
                StampStable = IsFinalHash(user.PasswordHash)
            };
        }
        _cache.Set(key, info, CacheTtl);
        return info;
    }

    private const string ItemsKey = "fw-user-access";

    /// <summary>Laedt die Rechte des Request-Benutzers einmal je Request vor (async, in der
    /// Middleware), damit die synchrone Modulpruefung nicht blockierend auf die DB wartet.</summary>
    public async Task<AccessInfo?> PreloadAsync(HttpContext ctx)
    {
        var info = ctx.User?.Identity?.IsAuthenticated == true ? await GetAsync(ctx.User.Identity.Name) : null;
        ctx.Items[ItemsKey] = info;
        return info;
    }

    /// <summary>Rechte des Request-Benutzers; null = nicht angemeldet bzw. unbekannt.</summary>
    public AccessInfo? Get(HttpContext ctx)
    {
        if (ctx.User?.Identity?.IsAuthenticated != true) return null;
        if (ctx.Items.TryGetValue(ItemsKey, out var v)) return v as AccessInfo;
        // Fallback ohne Vorladen (sollte dank Middleware nicht vorkommen).
        return GetAsync(ctx.User.Identity.Name).GetAwaiter().GetResult();
    }

    public void Invalidate(string? username)
    {
        if (!string.IsNullOrWhiteSpace(username)) _cache.Remove(CacheKey(username));
    }

    /// <summary>null = Vollzugang, sonst die erlaubten Module.</summary>
    public static HashSet<string>? ParseModules(string? raw)
    {
        var v = (raw ?? "").Trim();
        if (v == FullAccess) return null;
        return v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => x.ToLowerInvariant())
            .Where(x => SelectableModules.Contains(x))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Normalisiert die Eingabe aus der Verwaltung fuer die Datenbank.</summary>
    public static string SerializeModules(bool fullAccess, IEnumerable<string>? modules)
    {
        if (fullAccess) return FullAccess;
        var set = ParseModules(string.Join(',', modules ?? Array.Empty<string>())) ?? new HashSet<string>();
        return string.Join(',', SelectableModules.Where(set.Contains));
    }

    private static string CacheKey(string username) => "user-access:" + username;

    /// <summary>Konten, deren Standardpasswort beim Start ersetzt wurde: alte Sitzungen ohne
    /// Stempel werden fuer sie NICHT uebernommen (sie koennten mit "admin" entstanden sein).</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> LegacySessionsRevoked = new(StringComparer.Ordinal);

    /// <summary>Claim-Name des Sicherheitsstempels im Auth-Cookie.</summary>
    public const string StampClaim = "fw_stamp";

    /// <summary>Hash, der sich nicht mehr allein durch die Umstellung auf PBKDF2 aendert
    /// (kein Hash = kein Passwort gesetzt, aendert sich beim Setzen ohnehin bewusst).</summary>
    private static bool IsFinalHash(string? hash) =>
        string.IsNullOrEmpty(hash) || hash.StartsWith("pbkdf2$", StringComparison.Ordinal);

    private static string ComputeStamp(params string?[] parts)
    {
        var raw = string.Join("\u001f", parts.Select(p => p ?? ""));
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(raw)))[..32];
    }
}
