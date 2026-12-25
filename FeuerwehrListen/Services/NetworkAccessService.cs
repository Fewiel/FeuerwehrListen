using System.Net;
using FeuerwehrListen.Models;

namespace FeuerwehrListen.Services;

/// <summary>
/// Zugriffsschranke je Request.
///
/// Grundregel: Ohne Anmeldung geht nichts - egal aus welchem Netz. Angemeldet ist ein
/// Benutzer/Mitglied (Cookie fw_auth) oder ein Geraetekonto (Cookie fw_device, Kiosk-Geraete
/// wie ELW, KdoW, Geraetehaus-Tablet). Offen bleiben nur die ausdruecklich oeffentlichen Wege
/// (<see cref="IsLoginGateExemptPath"/>), z. B. Anmeldung, Ausweispruefung, Freigabe-Links.
///
/// Danach entscheiden Modul-Sichtbarkeit, Host-Profil (z. B. wachen.example.de zeigt nur
/// Wachen), die Bereiche des Geraetekontos bzw. die Rechte des Benutzers.
/// </summary>
public sealed class NetworkAccessService
{
    private readonly SettingsService _settings;
    private readonly InternalAuthSecret _secret;
    private readonly UserAccessService _userAccess;
    private readonly DeviceSessionService _devices;
    private readonly CommandAidStore _commandAid;

    public NetworkAccessService(SettingsService settings, InternalAuthSecret secret, UserAccessService userAccess, DeviceSessionService devices, CommandAidStore commandAid)
    {
        _settings = settings;
        _secret = secret;
        _userAccess = userAccess;
        _devices = devices;
        _commandAid = commandAid;
    }

    /// <summary>Angemeldetes Geraetekonto dieses Requests (Cookie fw_device), sonst null.</summary>
    public DeviceSessionService.DeviceInfo? GetDevice(HttpContext ctx) => _devices.Get(ctx);

    /// <summary>Darf die Passwort-Vergabe hosten: nur ein Geraetekonto mit Freigabe (Geraetehaus-Tablet).</summary>
    public bool IsEnrollmentDevice(HttpContext ctx) => GetDevice(ctx)?.AllowEnrollment ?? false;

    /// <summary>Schluessel, an den eine Passwort-Vergabe-Sitzung gebunden wird: die Geraete-Sitzung.</summary>
    public string EnrollmentClientKey(HttpContext ctx) =>
        GetDevice(ctx) is { } d ? "device:" + d.SessionId : "";

    /// <summary>Echter Server-eigener Self-Call (Server-Modus/Prerender)?</summary>
    private bool IsInternalCall(HttpContext ctx) => _secret.IsInternalRequest(ctx);

    /// <summary>
    /// Der Host, den der Nutzer tatsaechlich aufgerufen hat.
    ///
    /// Im Blazor-Server-Modus (Alt-Geraete) ruft der Server seine eigenen Endpunkte auf.
    /// Der Host-Header dieses Self-Calls ist dann eine technische Zieladresse und nicht
    /// die Adresse des Nutzers. Der echte Host kommt deshalb als X-Fw-Host mit - dem
    /// wird nur geglaubt, wenn der Aufruf das prozess-geheime X-Fw-Internal traegt.
    /// </summary>
    public string GetEffectiveHost(HttpContext ctx)
    {
        if (IsInternalCall(ctx))
        {
            var forwarded = ctx.Request.Headers["X-Fw-Host"].ToString();
            if (!string.IsNullOrWhiteSpace(forwarded)) return forwarded;
        }
        return ctx.Request.Host.Value ?? string.Empty;
    }

    public const string ModuleAttendance = "attendance";
    public const string ModuleOperations = "operations";
    public const string ModuleFireSafety = "firesafety";
    public const string ModuleDefects = "defects";
    public const string ModuleCalendar = "calendar";
    /// <summary>Einsatzfuehrungsdienst - an, sobald ein Dienstplan hinterlegt ist.</summary>
    public const string ModuleDutyRoster = "dutyroster";
    /// <summary>Fuehrungshilfen - an, sobald ein Inhaltspaket eingespielt ist.</summary>
    public const string ModuleCommandAid = "commandaid";
    /// <summary>Fuehrungskreis (Protokoll, Aufgaben) - nie global oder fuer Geraete, nur per Kreis-Stufe.</summary>
    public const string ModuleLeadership = "leadership";

    private static readonly string[] AllModules =
        { ModuleAttendance, ModuleOperations, ModuleFireSafety, ModuleDefects, ModuleCalendar, ModuleDutyRoster, ModuleCommandAid };

    /// <summary>
    /// Sonderprofil "approve": auf diesem Host ist NUR der Freigabe-Weg offen.
    /// Gedacht fuer eine Subdomain ohne Passwortschutz, deren Link per Mail nach
    /// draussen geht. Ein leeres Modulprofil reicht dafuer NICHT - Endpunkte wie
    /// die Mitgliedersuche oder die Anmeldung sind bewusst nicht modulgebunden
    /// und blieben sonst erreichbar.
    /// </summary>
    public const string ProfileApproveOnly = "approve";

    // ------------------------------------------------------------------ IP

    /// <summary>
    /// Adresse des Aufrufers - nur fuer die Login-Bremse und die Anzeige "zuletzt gesehen" bei
    /// Geraeten, NIE fuer Zugriffsentscheidungen. Im Server-Modus kommen Self-Calls technisch vom
    /// Server selbst; die echte Adresse reicht der SelfCookieHandler als X-Fw-Client-Ip durch
    /// (geglaubt nur zusammen mit dem prozess-geheimen X-Fw-Internal).
    /// </summary>
    public IPAddress? GetClientIp(HttpContext ctx)
    {
        if (IsInternalCall(ctx))
        {
            var forwardedIp = Normalize(ParseIp(ctx.Request.Headers["X-Fw-Client-Ip"].ToString()));
            if (forwardedIp != null) return forwardedIp;
        }
        return Normalize(ctx.Connection.RemoteIpAddress);
    }

    // ---------------------------------------------------------- Login-Pflicht

    /// <summary>True, wenn dieser Request erst nach einer Anmeldung weiter darf: weder
    /// Benutzer/Mitglied angemeldet noch ein Geraetekonto.</summary>
    public bool IsLoginRequired(HttpContext ctx)
    {
        if (ctx.User.Identity?.IsAuthenticated ?? false) return false;
        return GetDevice(ctx) == null;
    }

    /// <summary>
    /// Die einzigen Wege ohne Anmeldung (ausdruecklich oeffentlich): die Anmeldung selbst samt
    /// Blazor-Framework, die Dienstausweis-Pruefung, der per Mail verschickte Freigabe-Link,
    /// der SSO-Provider (leitet selbst zum Login) und die externe API (eigener API-Key).
    /// </summary>
    public static bool IsLoginGateExemptPath(PathString path)
    {
        if (!path.HasValue) return false;
        var p = path.Value!.ToLowerInvariant();
        if (p == "/login" || p.StartsWith("/login/") || p == "/logout") return true;
        // Nur die Anmeldung selbst - NICHT qr-identify (verraet Benutzernamen) o. ae.
        if (p is "/client-api/auth/login" or "/client-api/auth/qr" or "/client-api/auth/complete"
            or "/client-api/auth/logout" or "/client-api/auth/logout-redirect" or "/client-api/auth/me") return true;
        if (p.StartsWith("/client-api/app-context")) return true;
        if (p.StartsWith("/approve/") || p.StartsWith("/client-api/approve/") || p == "/nur-freigabe") return true;
        // Oeffentliche Dienstausweis-Pruefung (QR-Code) - zeigt nur Lichtbild + Gueltigkeit.
        if (p.StartsWith("/ausweis/") || p.StartsWith("/client-api/card-check/")) return true;
        if (p.StartsWith("/_framework/") || p.StartsWith("/_blazor") || p.StartsWith("/_content/")) return true;
        if (p.StartsWith("/sso/") || p == "/api" || p.StartsWith("/api/")) return true;
        if (p == "/error" || p.StartsWith("/favicon") || p == "/manifest.json" || p == "/manifest.webmanifest") return true;
        return false;
    }

    // -------------------------------------------------------------- Module

    /// <summary>Global eingeschaltete Module (Modul-Sichtbarkeit in den Einstellungen).</summary>
    private HashSet<string> GloballyEnabled()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (_settings.IsModuleVisible(SettingKeys.VisibilityAttendance)) set.Add(ModuleAttendance);
        if (_settings.IsModuleVisible(SettingKeys.VisibilityOperations)) set.Add(ModuleOperations);
        if (_settings.IsModuleVisible(SettingKeys.VisibilityFireSafetyWatch)) set.Add(ModuleFireSafety);
        if (_settings.IsModuleVisible(SettingKeys.VisibilityDefects)) set.Add(ModuleDefects);
        if (_settings.IsModuleVisible(SettingKeys.VisibilityCalendar)) set.Add(ModuleCalendar);
        if (DutyRosterService.IsConfigured(_settings)) set.Add(ModuleDutyRoster);
        if (_commandAid.HasContent) set.Add(ModuleCommandAid);
        return set;
    }

    /// <summary>
    /// Host-Profile aus den Einstellungen. Ein Eintrag je Zeile: "host = modul1, modul2".
    /// Gibt null zurueck, wenn fuer diesen Host kein Profil hinterlegt ist.
    /// </summary>
    public HashSet<string>? GetHostProfile(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return null;
        var raw = _settings.GetSetting(SettingKeys.SecurityHostProfiles);
        if (string.IsNullOrWhiteSpace(raw)) return null;

        // Port abschneiden, damit "wachen.example.de:8080" ebenfalls trifft.
        var h = host.Trim().ToLowerInvariant();
        var colon = h.LastIndexOf(':');
        if (colon > 0 && !h.Contains(']')) h = h[..colon];

        foreach (var line in raw.Split(new[] { '\n', '\r', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var profileHost = line[..eq].Trim().ToLowerInvariant();
            if (profileHost != h) continue;

            var mods = line[(eq + 1)..]
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => x.ToLowerInvariant())
                .Where(x => AllModules.Contains(x) || x == ProfileApproveOnly)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            return mods;
        }
        return null;
    }

    /// <summary>
    /// True, wenn fuer diesen Host nur der Freigabe-Weg offen ist.
    /// Gilt bewusst AUCH fuer angemeldete Benutzer und unabhaengig von
    /// HostProfilesApplyToLoggedIn: die Subdomain ist oeffentlich erreichbar,
    /// da darf es keinen Weg an der Beschraenkung vorbei geben.
    /// </summary>
    public bool IsApproveOnlyHost(HttpContext ctx)
    {
        var profile = GetHostProfile(GetEffectiveHost(ctx));
        return profile != null && profile.Contains(ProfileApproveOnly);
    }

    /// <summary>Die einzigen Endpunkte, die ein "approve"-Host erreichen darf:
    /// der Freigabe-Vorgang selbst und der App-Kontext fuer die Kopfzeile.</summary>
    public static bool IsApproveOnlyAllowedPath(PathString path)
    {
        if (!path.HasValue) return false;
        var p = path.Value!.ToLowerInvariant();
        return p.StartsWith("/client-api/approve") || p.StartsWith("/client-api/app-context");
    }

    /// <summary>Module, die dieser Request tatsaechlich nutzen darf.</summary>
    public HashSet<string> GetAllowedModules(HttpContext ctx)
    {
        var authenticated = ctx.User.Identity?.IsAuthenticated ?? false;

        // Ohne Anmeldung (und ohne Geraetekonto) gibt es nichts.
        if (IsLoginRequired(ctx)) return new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var allowed = GloballyEnabled();

        // 1. Host-Profil
        var profile = GetHostProfile(GetEffectiveHost(ctx));
        if (profile != null)
        {
            var applyToLoggedIn = IsTrue(_settings.GetSetting(SettingKeys.SecurityHostProfilesApplyToLoggedIn));
            if (!authenticated || applyToLoggedIn)
                allowed.IntersectWith(profile);
        }

        // 2. Geraetekonto ohne zusaetzliche Anmeldung: nur die fuer das Geraet freigegebenen Bereiche.
        if (!authenticated && GetDevice(ctx) is { } device)
            allowed.IntersectWith(device.Modules);

        // Der Wachen-Direktlink haengt am Wachen-Modul: wo Wachen sichtbar sind, geht auch der Link.
        if (allowed.Contains(ModuleFireSafety)) allowed.Add(UserAccessService.ModuleFireSafetyLink);

        // 3. Modulrechte des angemeldeten Benutzers (Admins und Vollzugang: keine Einschraenkung).
        if (authenticated)
        {
            var info = _userAccess.Get(ctx);
            if (info == null) allowed.Clear();
            else
            {
                if (!info.IsFull) allowed.IntersectWith(info.Modules!);
                // Fuehrungskreis haengt nicht am Host, sondern nur an der Kreis-Stufe.
                if (info.CanSeeCircle(Models.LeadershipCircles.Large)) allowed.Add(ModuleLeadership);
            }
        }

        return allowed;
    }

    /// <summary>Hat der Request-Benutzer Vollzugang ("Listen &amp; Daten")? Nur angemeldete
    /// Benutzer mit Vollzugang - Geraetekonten und Mitglieder nie.</summary>
    public bool HasFullUserAccess(HttpContext ctx)
    {
        if (!(ctx.User.Identity?.IsAuthenticated ?? false)) return false;
        return _userAccess.Get(ctx)?.IsFull ?? false;
    }

    /// <summary>
    /// Verwaltende Aktionen, die Mitglieder-Konten nicht ausfuehren duerfen, auch wenn sie das
    /// Modul sehen: Listen/Wachen schliessen, Entschuldigungen, Adresse aendern, Export-Token.
    /// Bisher "jeder Angemeldete" - das waren bis jetzt nur Verwaltungskonten.
    /// </summary>
    public static bool IsMemberForbiddenPath(PathString path, string method)
    {
        if (!path.HasValue) return false;
        var p = path.Value!.ToLowerInvariant();
        if (p == "/token") return true;
        if (HttpMethods.IsGet(method)) return p.Contains("/excuse-candidates");
        return p.EndsWith("/close") || p.EndsWith("/merge") || p.Contains("/excuse") || p.EndsWith("/address") || p.Contains("/entry/")
            || p.Contains("/calendar/series") || p.EndsWith("/create-attendance");
    }

    /// <summary>Endpunkte, die nur mit Vollzugang nutzbar sind (Listen &amp; Daten:
    /// abgeschlossene Listen, Archiv). Eingeschraenkte Benutzer sehen nur ihre Module.</summary>
    public static bool RequiresFullAccess(PathString path)
    {
        if (!path.HasValue) return false;
        var p = path.Value!.ToLowerInvariant();
        return p.StartsWith("/client-api/closed-lists") || p.StartsWith("/client-api/archived-lists")
            || p.StartsWith("/client-api/list/");
    }

    /// <summary>
    /// Modul einer Seiten-Route (fuer das Sperren direkt aufgerufener URLs). Spiegelt die
    /// @page-Routen des Clients. "*" = nur mit Vollzugang, null = nicht modulgebunden.
    /// </summary>
    public static string? ModuleForPagePath(PathString path)
    {
        if (!path.HasValue) return null;
        var p = path.Value!.ToLowerInvariant().TrimEnd('/');
        if (p.StartsWith("/wache/")) return UserAccessService.ModuleFireSafetyLink;
        if (p == "/create-attendance" || p.StartsWith("/attendance/")) return ModuleAttendance;
        if (p == "/create-operation" || p.StartsWith("/operation/")) return ModuleOperations;
        if (p == "/firesafetywatches" || p.StartsWith("/firesafetywatches/")) return ModuleFireSafety;
        if (p == "/defects") return ModuleDefects;
        if (p == "/kalender") return ModuleCalendar;
        if (p == "/einsatzfuehrungsdienst") return ModuleDutyRoster;
        if (p == "/fuehrungshilfen" || p.StartsWith("/fuehrungshilfen/")) return ModuleCommandAid;
        if (p == "/fuehrungskreis" || p.StartsWith("/fuehrungskreis/")) return ModuleLeadership;
        if (p == "/admin/closed-lists" || p == "/admin/archive" || p == "/admin/statistics") return UserAccessService.FullAccess;
        return null;
    }

    /// <summary>
    /// Modul eines Endpoints. null = nicht modulgebunden (Anmeldung, App-Kontext,
    /// Freigabe-Link, Admin-Bereich) und damit nie durch diese Schranke blockiert.
    /// </summary>
    public static string? ModuleForPath(PathString path)
    {
        if (!path.HasValue) return null;
        var p = path.Value!.ToLowerInvariant();

        // Freigabe-Link ist bewusst IMMER erreichbar - er geht per Mail nach draussen.
        if (p.StartsWith("/client-api/approve")) return null;
        // Admin- und Login-Wege haben eigene Absicherung.
        if (p.StartsWith("/client-api/admin") || p.StartsWith("/client-api/auth")) return null;
        if (p.StartsWith("/client-api/app-context")) return null;
        // Mitgliedersuche wird auch beim Buchen/Wachen-Eintragen gebraucht.
        if (p.StartsWith("/client-api/members/search")) return null;
        // Uebersichts-Endpoints filtern selbst nach erlaubten Modulen.
        if (p.StartsWith("/client-api/open-lists")) return null;

        // Wachen-Direktlink VOR dem allgemeinen Wachen-Praefix pruefen.
        if (p.StartsWith("/client-api/firesafetywatch-link")) return UserAccessService.ModuleFireSafetyLink;

        if (p.StartsWith("/client-api/attendance") || p.StartsWith("/client-api/export/attendance")) return ModuleAttendance;
        if (p.StartsWith("/client-api/operation") || p.StartsWith("/client-api/export/operation")
            || p.StartsWith("/client-api/keywords") || p.StartsWith("/client-api/feedback")) return ModuleOperations;
        if (p.StartsWith("/client-api/firesafetywatch")) return ModuleFireSafety;
        if (p.StartsWith("/client-api/calendar")) return ModuleCalendar;
        if (p.StartsWith("/client-api/duty-roster")) return ModuleDutyRoster;
        if (p.StartsWith("/client-api/command-aid")) return ModuleCommandAid;
        if (p.StartsWith("/client-api/leadership")) return ModuleLeadership;
        if (p.StartsWith("/client-api/defects") || p.StartsWith("/client-api/vehicles-active")) return ModuleDefects;

        return null;
    }

    // ------------------------------------------------------------ Helfer

    private static bool IsTrue(string? v) => v != null && v.Equals("true", StringComparison.OrdinalIgnoreCase);

    private static IPAddress? Normalize(IPAddress? ip)
    {
        if (ip == null) return null;
        // ::ffff:192.168.1.5 auf die echte IPv4 zurueckfuehren.
        return ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;
    }

    private static IPAddress? ParseIp(string s)
    {
        s = s.Trim();
        // "[::1]:1234" bzw. "1.2.3.4:1234"
        if (s.StartsWith('['))
        {
            var end = s.IndexOf(']');
            if (end > 0) s = s[1..end];
        }
        else if (s.Count(c => c == ':') == 1)
        {
            s = s[..s.IndexOf(':')];
        }
        return IPAddress.TryParse(s, out var ip) ? ip : null;
    }
}
