using FeuerwehrListen.Components;
using FeuerwehrListen.Models;
using FeuerwehrListen.Data;
using FeuerwehrListen.Services;
using FeuerwehrListen.Repositories;
using FeuerwehrListen.Middleware;
using FeuerwehrListen.Endpoints;
using LinqToDB;
using LinqToDB.AspNet;
using LinqToDB.AspNet.Logging;
using FluentMigrator.Runner;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using System.Security.Claims;
using System.Text.RegularExpressions;
using PdfSharp.Fonts;

var builder = WebApplication.CreateBuilder(args);

if (builder.Environment.IsProduction())
{
    builder.Configuration.AddJsonFile("appsettings.Production.json", optional: false, reloadOnChange: true);
}

GlobalFontSettings.FontResolver = new FontResolver();

builder.Services.AddRazorComponents()
    // Server-Komponenten bleiben registriert: liefern u. a. ProtectedLocalStorage, das die
    // bestehende serverseitige AuthenticationService/QR-Anmeldung benoetigt. Interaktive
    // Server-Circuits werden aber nicht mehr erzeugt (die App rendert global WebAssembly).
    .AddInteractiveServerComponents(options =>
    {
        options.DisconnectedCircuitRetentionPeriod = TimeSpan.FromMinutes(6);
        options.DisconnectedCircuitMaxRetained = 100;
    })
    .AddHubOptions(options =>
    {
        // Digital gezeichnete Unterschriften (PNG-DataURL vom Canvas) koennen groesser sein
        // als die Standard-32 KB.
        options.MaximumReceiveMessageSize = 5 * 1024 * 1024; // 5 MB
        options.ClientTimeoutInterval = TimeSpan.FromSeconds(120);
        options.KeepAliveInterval = TimeSpan.FromSeconds(15);
        options.HandshakeTimeout = TimeSpan.FromSeconds(30);
    })
    // WASM-Fundament: Client laeuft im Browser, Daten ueber Fast-Endpoints - kein SignalR.
    .AddInteractiveWebAssemblyComponents();

builder.Services.AddScoped<FeuerwehrListen.Services.AuthenticationService>();
builder.Services.AddScoped<AuthenticationStateProvider>(sp => sp.GetRequiredService<FeuerwehrListen.Services.AuthenticationService>());
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("Admin", p => p.RequireRole("Admin"));
    // Verwaltung durch Admins UND einfache Benutzer (z. B. Mitglieder pflegen) - nicht Mitglieder/Geraete.
    options.AddPolicy("Staff", p => p.RequireRole("Admin", "User"));
});

// Cookie-Auth fuer den WASM-Client (Admin-Bereich). Additiv - die bestehende
// serverseitige AuthenticationService/QR-Anmeldung bleibt unangetastet.
builder.Services.AddAuthentication("FwCookie")
    .AddCookie("FwCookie", options =>
    {
        options.Cookie.Name = "fw_auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.ExpireTimeSpan = TimeSpan.FromDays(30);
        options.SlidingExpiration = true;
        // API statt Redirects: 401/403 zurueckgeben.
        options.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = 401; return Task.CompletedTask; };
        options.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = 403; return Task.CompletedTask; };
        // Geloeschte Benutzer verlieren ihre Sitzung sofort - wichtig, seit die Login-Pflicht
        // der einzige Schutz vor dem Zugriff von aussen sein kann. Der Lookup ist gecacht.
        options.Events.OnValidatePrincipal = async ctx =>
        {
            var access = ctx.HttpContext.RequestServices.GetRequiredService<FeuerwehrListen.Services.UserAccessService>();
            var info = await access.GetAsync(ctx.Principal?.Identity?.Name);
            // Sicherheitsstempel: Passwort-, Rollen-, Listen-Zugriffs- oder Verknuepfungs-
            // aenderung beendet bestehende Sitzungen sofort (sonst bliebe ein herabgestufter
            // Admin bis zu 30 Tage Admin, ein gestohlenes Cookie ueberlebte den Passwortwechsel).
            if (info == null || ctx.Principal?.FindFirst(FeuerwehrListen.Services.UserAccessService.StampClaim)?.Value != info.Stamp)
            {
                ctx.RejectPrincipal();
                await ctx.HttpContext.SignOutAsync("FwCookie");
            }
        };
    });

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new() { 
        Title = "Feuerwehr Listen API", 
        Version = "v1",
        Description = "REST API für externe Tools zur Verwaltung von Anwesenheits- und Einsatzlisten"
    });
    c.AddSecurityDefinition("ApiKey", new()
    {
        Type = Microsoft.OpenApi.Models.SecuritySchemeType.ApiKey,
        In = Microsoft.OpenApi.Models.ParameterLocation.Header,
        Name = "X-API-Key",
        Description = "API Key für Authentifizierung"
    });
    c.AddSecurityRequirement(new()
    {
        {
            new()
            {
                Reference = new()
                {
                    Type = Microsoft.OpenApi.Models.ReferenceType.SecurityScheme,
                    Id = "ApiKey"
                }
            },
            Array.Empty<string>()
        }
    });
});

builder.Services.AddMemoryCache();
builder.Services.AddSingleton<DownloadTokenService>();
// Einmal-Login-Tickets fuer den Cookie-SignIn per Browser-GET (Server-Modus, s. AuthTicketService).
builder.Services.AddSingleton<AuthTicketService>();
// SSO-Provider: fluechtige Auth-Codes/Access-Tokens fuer den OAuth2-Flow (/sso/*).
builder.Services.AddSingleton<SsoTokenService>();

var dbProvider = builder.Configuration["DatabaseSettings:Provider"];
var connectionString = Environment.GetEnvironmentVariable("DATABASE_CONNECTION_STRING") 
                       ?? (dbProvider == "MySQL"
                           ? builder.Configuration["DatabaseSettings:MySQLConnection"]
                           : builder.Configuration["DatabaseSettings:SQLiteConnection"]);

builder.Services.AddLinqToDBContext<AppDbConnection>((provider, options) =>
{
    if (dbProvider == "MySQL")
    {
        return options.UseMySqlConnector(connectionString!);
    }
    else
    {
        return options.UseSQLite(connectionString!);
    }
});

builder.Services.AddFluentMigratorCore()
    .ConfigureRunner(rb =>
    {
        if (dbProvider == "MySQL")
        {
            rb.AddMySql5().WithGlobalConnectionString(connectionString);
        }
        else
        {
            rb.AddSQLite().WithGlobalConnectionString(connectionString);
        }
        rb.ScanIn(typeof(Program).Assembly).For.Migrations();
    })
    .AddLogging(lb => lb.AddFluentMigratorConsole());

builder.Services.AddScoped<AttendanceListRepository>();
builder.Services.AddScoped<OperationListRepository>();
builder.Services.AddScoped<AttendanceEntryRepository>();
builder.Services.AddScoped<OperationEntryRepository>();
builder.Services.AddScoped<MemberRepository>();
builder.Services.AddScoped<UserRepository>();
builder.Services.AddScoped<ApiKeyRepository>();
builder.Services.AddScoped<PermissionKeyRepository>();
builder.Services.AddScoped<SsoClientRepository>();
builder.Services.AddScoped<ScheduledListRepository>();
builder.Services.AddScoped<VehicleRepository>();
builder.Services.AddScoped<OperationFunctionRepository>();
builder.Services.AddScoped<OperationEntryFunctionRepository>();
builder.Services.AddScoped<KeywordRepository>();
builder.Services.AddScoped<PersonalRequirementRepository>();
builder.Services.AddScoped<FireSafetyWatchRepository>();
builder.Services.AddScoped<FireSafetyWatchRequirementRepository>();
builder.Services.AddScoped<FireSafetyWatchEntryRepository>();
builder.Services.AddScoped<SettingsRepository>();
builder.Services.AddScoped<DefectRepository>();
builder.Services.AddScoped<OperationReportRepository>();
builder.Services.AddScoped<RoomRepository>();
builder.Services.AddScoped<CalendarRepository>();
builder.Services.AddScoped<CalendarService>();
builder.Services.AddScoped<LeadershipRepository>();
builder.Services.AddScoped<LeadershipService>();
builder.Services.AddScoped<OperationMergeService>();
builder.Services.AddScoped<PushService>();
builder.Services.AddScoped<StatisticsService>();
builder.Services.AddScoped<PdfExportService>();
// GeocodingService ueber IHttpClientFactory (typed client) - kein new HttpClient() je Scope.
// OSM/Nominatim verlangt einen aussagekraeftigen User-Agent.
builder.Services.AddHttpClient<GeocodingService>(client =>
{
    client.BaseAddress = new Uri("https://nominatim.openstreetmap.org/");
    client.DefaultRequestHeaders.UserAgent.Clear();
    client.DefaultRequestHeaders.UserAgent.Add(new System.Net.Http.Headers.ProductInfoHeaderValue("FeuerwehrListen", "1.0"));
    client.DefaultRequestHeaders.Accept.Add(new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("application/json"));
});
builder.Services.AddScoped<PersonalRequirementsService>();
builder.Services.AddScoped<UnitAssignmentService>();
builder.Services.AddScoped<EmailSenderService>();
builder.Services.AddScoped<FeedbackService>();
builder.Services.AddScoped<ListNotificationService>();
builder.Services.AddHttpClient();
builder.Services.AddHttpContextAccessor();
// Server-seitiger HttpClient fuer server-gerenderte Client-Komponenten (Alt-Geraete /
// Server-Modus): BaseAddress = App selbst, Auth-Cookie wird weitergereicht. In WASM
// laeuft der Fetch im Browser und nutzt DIESE Registrierung nicht (nur beim Prerender/
// InteractiveServer).
builder.Services.AddSingleton<FeuerwehrListen.Services.AppBaseUrlProvider>();
builder.Services.AddSingleton<FeuerwehrListen.Services.AppUrlService>();
builder.Services.AddSingleton<FeuerwehrListen.Services.UserAccessService>();
builder.Services.AddSingleton<FeuerwehrListen.Services.DataPathService>();
// Data-Protection-Schluessel (Auth-Cookies, versiegelte Circuit-Daten) im Datenverzeichnis neben
// der Datenbank ablegen - im Docker-Volume. Ohne das liegen sie im Container und jedes Image-
// Update erzeugt neue Schluessel -> alle Benutzer-/Mitglieder-Anmeldungen waren ungueltig.
{
    var dataPath = new FeuerwehrListen.Services.DataPathService(builder.Configuration, builder.Environment).Root;
    var keyDir = Path.Combine(dataPath, "keys");
    try
    {
        Directory.CreateDirectory(keyDir);
        builder.Services.AddDataProtection()
            .SetApplicationName("FeuerwehrListen")
            .PersistKeysToFileSystem(new DirectoryInfo(keyDir));
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"Data-Protection-Schluesselordner {keyDir} nicht nutzbar ({ex.Message}) - Standardablage.");
    }
}
builder.Services.AddSingleton<FeuerwehrListen.Services.PasswordEnrollmentService>();
builder.Services.AddSingleton<FeuerwehrListen.Services.SimpleRateLimiter>();
builder.Services.AddSingleton<FeuerwehrListen.Services.LoginThrottle>();
builder.Services.AddScoped<FeuerwehrListen.Services.CircuitClientInfo>();
builder.Services.AddSingleton<FeuerwehrListen.Services.DeviceSessionService>();
builder.Services.AddScoped<DeviceSessionRepository>();
builder.Services.AddSingleton<FeuerwehrListen.Services.NetworkAccessService>();
builder.Services.AddSingleton<FeuerwehrListen.Services.InternalAuthSecret>();
builder.Services.AddSingleton<FeuerwehrListen.Services.SelfCallTarget>();
builder.Services.AddScoped<HttpClient>(sp =>
{
    var accessor = sp.GetRequiredService<IHttpContextAccessor>();
    var authState = sp.GetRequiredService<AuthenticationStateProvider>();
    var secret = sp.GetRequiredService<FeuerwehrListen.Services.InternalAuthSecret>();
    var target = sp.GetRequiredService<FeuerwehrListen.Services.SelfCallTarget>();
    var ctx = accessor.HttpContext;

    // Ziel der Self-Calls ist IMMER die feste interne Adresse (App.InternalBaseUrl bzw. die
    // eigene Kestrel-Adresse ueber Loopback) - NIE der Host-Header des Besuchers. Sonst
    // ginge der Self-Call samt internem Geheimnis an einen beliebigen fremden Host.
    var selfBase = target.Get();

    // Echten Nutzer-Host merken. Er wandert als X-Fw-Host mit dem Self-Call mit, damit
    // Host-Profile auch im Server-Modus fuer den richtigen Host ausgewertet werden.
    string? originHost = ctx?.Request.Host.Value;
    if (string.IsNullOrEmpty(originHost))
    {
        try
        {
            var nav = sp.GetService<Microsoft.AspNetCore.Components.NavigationManager>();
            if (nav != null && Uri.TryCreate(nav.BaseUri, UriKind.Absolute, out var ouri))
                originHost = ouri.IsDefaultPort ? ouri.Host : $"{ouri.Host}:{ouri.Port}";
        }
        catch { /* ausserhalb eines Circuits nicht verfuegbar */ }
    }

    // Echte Nutzer-IP fuer Login-Whitelist und Netz-Schranke: Self-Calls kommen technisch vom
    // Server selbst, die IP des Nutzers geht daher als X-Fw-Client-Ip mit.
    string? clientIp = ctx != null ? sp.GetRequiredService<FeuerwehrListen.Services.NetworkAccessService>().GetClientIp(ctx)?.ToString() : null;
    var handler = new FeuerwehrListen.Services.SelfCookieHandler(accessor, authState, secret, target, originHost, clientIp,
        sp.GetService<FeuerwehrListen.Services.CircuitClientInfo>())
    {
        InnerHandler = new HttpClientHandler
        {
            // Selbstsignierte Zertifikate NUR fuer die feste Self-Call-Adresse akzeptieren.
            // Fremd-Hosts (z. B. der 3D-Tag-Helfer) werden regulaer geprueft.
            ServerCertificateCustomValidationCallback = (message, cert, chain, errors) =>
                target.IsSelf(message.RequestUri) || errors == System.Net.Security.SslPolicyErrors.None
        }
    };
    var client = new HttpClient(handler);
    if (selfBase != null) client.BaseAddress = selfBase;
    return client;
});
builder.Services.AddScoped<NextcloudService>();

builder.Services.AddSingleton<SidebarService>();
builder.Services.AddSingleton<SettingsService>();
builder.Services.AddScoped<TagRenderService>();
// AppContextService wird von Client-Komponenten (NavMenu, Home, …) injiziert. Beim
// Server-Rendering (iOS-12-/Server-Modus + Prerender) rendert der SERVER diese Komponenten,
// daher MUSS der Service auch in der Server-DI registriert sein - sonst wirft NavMenu beim
// Render "no registered service of type AppContextService" -> Circuit stirbt -> weisse Seite.
// Nutzt den server-seitigen scoped HttpClient (SelfCookieHandler).
builder.Services.AddScoped<FeuerwehrListen.Client.Services.AppContextService>();
builder.Services.AddHostedService<ScheduledListBackgroundService>();

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var runner = scope.ServiceProvider.GetRequiredService<IMigrationRunner>();
    runner.MigrateUp();
}

// Pre-warm settings cache after migrations
var settingsService = app.Services.GetRequiredService<SettingsService>();
await settingsService.InitializeAsync();

// Sicherheits-Nacharbeiten beim Start (idempotent):
// 1. Konten mit dem ausgelieferten Standardpasswort "admin" bekommen ein Zufallspasswort,
//    das EINMAL ins Log geschrieben wird (docker logs). Sonst ist jede Neuinstallation offen.
// 2. QR-Anmeldecodes und Admin-PINs nicht mehr im Klartext speichern.
using (var scope = app.Services.CreateScope())
{
    var users = scope.ServiceProvider.GetRequiredService<UserRepository>();
    foreach (var u in await users.GetAllAsync())
    {
        var changed = false;
        if (!u.PasswordHash.StartsWith("pbkdf2$", StringComparison.Ordinal)
            && FeuerwehrListen.Services.AuthenticationService.VerifyPassword(u.PasswordHash, "admin"))
        {
            var pw = FeuerwehrListen.Services.PasswordHasher.Generate();
            u.PasswordHash = FeuerwehrListen.Services.PasswordHasher.Hash(pw);
            changed = true;
            Console.WriteLine("============================================================");
            Console.WriteLine($" SICHERHEIT: Konto '{u.Username}' hatte das Standardpasswort.");
            Console.WriteLine($" Neues Passwort: {pw}");
            Console.WriteLine(" Bitte anmelden und unter \"Passwort aendern\" ersetzen.");
            Console.WriteLine("============================================================");
        }
        if (!string.IsNullOrEmpty(u.QrAuthCode) && !FeuerwehrListen.Services.SecretCodes.IsHashed(u.QrAuthCode))
        {
            u.QrAuthCode = FeuerwehrListen.Services.SecretCodes.HashQr(u.QrAuthCode);
            changed = true;
        }
        if (!string.IsNullOrEmpty(u.AdminPin) && !u.AdminPin.StartsWith("pbkdf2$", StringComparison.Ordinal))
        {
            u.AdminPin = FeuerwehrListen.Services.PasswordHasher.Hash(u.AdminPin.Trim());
            changed = true;
        }
        if (changed) await users.UpdateAsync(u);
    }

    // API-Keys: Bestand auf Hash umstellen (Klartext-Key nur noch als kurzer Anfang).
    var apiKeys = scope.ServiceProvider.GetRequiredService<ApiKeyRepository>();
    foreach (var k in await apiKeys.GetAllAsync())
    {
        if (FeuerwehrListen.Services.SecretCodes.IsHashed(k.Key)) continue;
        k.KeyPrefix = k.Key.Length > 8 ? k.Key[..8] : k.Key;
        k.Key = FeuerwehrListen.Services.SecretCodes.Hash(k.Key);
        await apiKeys.UpdateAsync(k);
    }
}

// Data-Protection-Schluessel (signieren die Auth-Cookies) nur fuer den Prozess lesbar.
try
{
    var keyDir = Path.Combine(app.Services.GetRequiredService<FeuerwehrListen.Services.DataPathService>().Root, "keys");
    if (Directory.Exists(keyDir) && !OperatingSystem.IsWindows())
        File.SetUnixFileMode(keyDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
}
catch { /* nicht kritisch */ }

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(c => 
    {
        c.SwaggerEndpoint("/swagger/v1/swagger.json", "Feuerwehr Listen API v1");
    });
}

if (!app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}
// Hinter einem TLS-Reverse-Proxy sieht die App nur http. Kommt die Anfrage von einem
// hinterlegten Proxy (Security.TrustedProxies) mit X-Forwarded-Proto: https, gilt sie als
// HTTPS - dann bekommen Auth- und Geraete-Cookies das Secure-Flag.
app.Use(async (ctx, next) =>
{
    if (!ctx.Request.IsHttps
        && string.Equals(ctx.Request.Headers["X-Forwarded-Proto"].ToString().Split(',')[0].Trim(), "https", StringComparison.OrdinalIgnoreCase)
        && ctx.RequestServices.GetRequiredService<FeuerwehrListen.Services.NetworkAccessService>().IsFromTrustedProxy(ctx))
        ctx.Request.Scheme = "https";
    await next();
});

// Sicherheits-Header fuer alle Antworten. Bewusst ohne script-src: die App braucht
// Inline-Skripte und WebAssembly; die Regeln hier verhindern Einbetten, MIME-Raten und Plugins.
app.Use(async (ctx, next) =>
{
    var h = ctx.Response.Headers;
    h["X-Content-Type-Options"] = "nosniff";
    h["X-Frame-Options"] = "SAMEORIGIN";
    h["Referrer-Policy"] = "same-origin";
    h["Content-Security-Policy"] = "frame-ancestors 'self'; object-src 'none'; base-uri 'self'";
    await next();
});

// Branding (Logo, PWA-Icon) liegt im Datenordner (<data>/branding) - der ueberlebt Updates, das
// wwwroot im Container nicht (wird bei jedem "docker compose up --build" neu gebaut).
// manifest.json wird aus den Einstellungen erzeugt, damit App-Name und Icon immer passen.
app.Use(async (ctx, next) =>
{
    var p = ctx.Request.Path.Value ?? "";
    if (!HttpMethods.IsGet(ctx.Request.Method) && !HttpMethods.IsHead(ctx.Request.Method)) { await next(); return; }
    var dir = Path.Combine(ctx.RequestServices.GetRequiredService<FeuerwehrListen.Services.DataPathService>().Root, "branding");
    // App-Icon: eigenes PWA-Icon, sonst das hochgeladene Logo (nur Rastergrafik - iOS kann kein SVG).
    var icon = Path.Combine(dir, "icon.png");
    if (!File.Exists(icon))
        icon = new[] { "custom-logo.png", "custom-logo.jpg", "custom-logo.jpeg" }.Select(f => Path.Combine(dir, f)).FirstOrDefault(File.Exists) ?? icon;
    var iconType = icon.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";
    if (p.Equals("/manifest.json", StringComparison.OrdinalIgnoreCase))
    {
        var settings = ctx.RequestServices.GetRequiredService<SettingsService>();
        var appName = settings.GetSetting(SettingKeys.BrandingAppName);
        var v = File.Exists(icon) ? "?v=" + File.GetLastWriteTimeUtc(icon).Ticks : "";
        ctx.Response.Headers.CacheControl = "no-cache";
        await ctx.Response.WriteAsJsonAsync(new
        {
            name = string.IsNullOrWhiteSpace(appName) ? "Feuerwehr Listen" : appName,
            short_name = "FW Listen",
            description = "Feuerwehr Anwesenheits- und Einsatzlisten",
            start_url = "/", id = "/", display = "standalone",
            background_color = "#F5F6F8", theme_color = "#E4002B", orientation = "portrait",
            icons = new[]
            {
                new { src = "icon-192.png" + v, sizes = "192x192", type = iconType, purpose = "any" },
                new { src = "icon-512.png" + v, sizes = "512x512", type = iconType, purpose = "any" }
            }
        }, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = null }, "application/manifest+json");
        return;
    }
    string? file = null;
    if (p is "/icon-192.png" or "/icon-512.png" or "/apple-touch-icon.png" or "/favicon.png" && File.Exists(icon)) file = icon;
    else if (p.StartsWith("/custom-logo.", StringComparison.OrdinalIgnoreCase) && !p.Contains("..") && File.Exists(Path.Combine(dir, p.TrimStart('/'))))
        file = Path.Combine(dir, p.TrimStart('/'));
    if (file != null)
    {
        // Bei den Icon-Pfaden zaehlt der echte Dateityp (Logo kann ein JPG sein), nicht die Endung der URL.
        new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider().TryGetContentType(file, out var ct);
        ctx.Response.Headers.CacheControl = "no-cache";
        // SVG kann Skript enthalten: direkt aufgerufen nur in einer Sandbox ausfuehren.
        // (Als <img> eingebunden laeuft in SVG ohnehin kein Skript.)
        ctx.Response.Headers["Content-Security-Policy"] = "sandbox; default-src 'none'; style-src 'unsafe-inline'; img-src data:";
        await Results.File(file, ct ?? "application/octet-stream", lastModified: File.GetLastWriteTimeUtc(file), enableRangeProcessing: false).ExecuteAsync(ctx);
        return;
    }
    await next();
});

app.UseStaticFiles();

app.UseAuthentication();

// Interne Identity fuer Server-Modus-Self-Calls: kein Auth-Cookie, aber gueltiger
// prozess-geheimer Header -> Identity aus X-Fw-User/Role setzen. Nur der server-eigene
// SelfCookieHandler kennt das Geheimnis; von aussen nicht faelschbar.
app.Use(async (ctx, next) =>
{
    if (!(ctx.User.Identity?.IsAuthenticated ?? false)
        && ctx.RequestServices.GetRequiredService<FeuerwehrListen.Services.InternalAuthSecret>().IsInternalRequest(ctx))
    {
        // NUR mit Benutzernamen eine Identity bauen. Ein ClaimsIdentity mit gesetztem
        // authenticationType gilt sonst auch ohne Namen als angemeldet - und weil das
        // interne Kennzeichen bei JEDEM Self-Call mitgeht (auch fuer Gaeste), waeren
        // damit Netz-Schranke und Host-Profile ausgehebelt.
        var internalUser = ctx.Request.Headers["X-Fw-User"].ToString();
        // Rollen NICHT aus dem Header uebernehmen, sondern aus dem aktuellen Konto ableiten:
        // ein Circuit lebt Stunden, eine Herabstufung muss trotzdem sofort greifen.
        var info = string.IsNullOrWhiteSpace(internalUser) ? null
            : await ctx.RequestServices.GetRequiredService<FeuerwehrListen.Services.UserAccessService>().GetAsync(internalUser);
        if (info != null)
        {
            var claims = new List<System.Security.Claims.Claim>
            {
                new(System.Security.Claims.ClaimTypes.Name, internalUser)
            };
            foreach (var r in info.Roles)
                claims.Add(new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, r));
            ctx.User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(claims, "FwInternal"));
        }
    }
    else if (ctx.User.Identity?.IsAuthenticated ?? false)
    {
        // Oeffentliche Basis-URL als Rueckfall fuer absolute Links - nur von angemeldeten
        // Benutzern uebernehmen (ein Anonymer koennte sonst den Host-Header faelschen).
        var p = ctx.RequestServices.GetRequiredService<FeuerwehrListen.Services.AppBaseUrlProvider>();
        if (string.IsNullOrEmpty(p.BaseUrl)) p.BaseUrl = $"{ctx.Request.Scheme}://{ctx.Request.Host}";
    }
    await next();
});

app.UseAuthorization();

// Zugriffsschranke: Host-Profile (z. B. wachen.example.de zeigt nur Wachen) und die
// Netz-Schranke (ausserhalb der lokalen Netze nur freigegebene Module fuer Gaeste).
// Bewusst NACH der Authentifizierung, damit angemeldete Benutzer erkannt werden.
// /client-api/approve bleibt immer offen - der Link geht per Mail nach draussen.
app.Use(async (ctx, next) =>
{
    var path = ctx.Request.Path;

    // Benutzerrechte und Geraetekonto einmal je Request asynchron vorladen (Pruefungen sind synchron).
    await ctx.RequestServices.GetRequiredService<FeuerwehrListen.Services.UserAccessService>().PreloadAsync(ctx);
    var gate = ctx.RequestServices.GetRequiredService<FeuerwehrListen.Services.NetworkAccessService>();
    await ctx.RequestServices.GetRequiredService<FeuerwehrListen.Services.DeviceSessionService>().PreloadAsync(ctx, gate.GetClientIp(ctx)?.ToString());
    var isPageNavigation = HttpMethods.IsGet(ctx.Request.Method)
        && ctx.Request.Headers.Accept.ToString().Contains("text/html", StringComparison.OrdinalIgnoreCase);

    // Login-Pflicht (Einstellung Security.LoginRequired): ohne Anmeldung und ausserhalb der
    // IP-Whitelist nur die Anmeldung selbst. API-Aufrufe bekommen 401, Seitenaufrufe landen
    // auf dem Login. Andere Anfragen (Skripte, Styles, Framework) laufen weiter - sie
    // enthalten keine Daten, und alle Daten kommen ueber die hier gesperrte /client-api.
    if (gate.IsLoginRequired(ctx) && !FeuerwehrListen.Services.NetworkAccessService.IsLoginGateExemptPath(path))
    {
        if (path.StartsWithSegments("/client-api") || path.StartsWithSegments("/token"))
        {
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await ctx.Response.WriteAsJsonAsync(new { error = "login_required", message = "Bitte anmelden." });
            return;
        }
        // Alles andere, was bis hierher kommt, ist eine Seiten-Route (statische Dateien und
        // das Framework sind schon bedient bzw. ausgenommen) -> zum Login, egal welcher
        // Accept-Header. Nicht-GET auf Seiten gibt es nicht -> 401.
        if (HttpMethods.IsGet(ctx.Request.Method) || HttpMethods.IsHead(ctx.Request.Method))
        {
            var self = path + ctx.Request.QueryString;
            ctx.Response.Redirect(path == "/" ? "/login" : "/login?returnUrl=" + Uri.EscapeDataString(self.ToString()));
            return;
        }
        ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }

    // Mitglieder-Konten: keine verwaltenden Aktionen (Listen schliessen, Entschuldigungen,
    // Export-Token ...), auch wenn das Modul fuer sie sichtbar ist.
    if ((path.StartsWithSegments("/client-api") || path.StartsWithSegments("/token"))
        && FeuerwehrListen.Services.NetworkAccessService.IsMemberForbiddenPath(path, ctx.Request.Method)
        && !ctx.User.IsInRole("User") && !ctx.User.IsInRole("Admin")
        && (ctx.User.IsInRole("Member")
            || ctx.RequestServices.GetRequiredService<FeuerwehrListen.Services.UserAccessService>().Get(ctx) is { IsMember: true, IsStaff: false }))
    {
        ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
        await ctx.Response.WriteAsJsonAsync(new { error = "member_forbidden", message = "Diese Aktion ist Verwaltungskonten vorbehalten." });
        return;
    }

    // Seiten, fuer die ein ANGEMELDETER Benutzer kein Recht hat, auch bei direkter URL-Eingabe
    // sperren (zur Uebersicht). Gaeste behalten das bisherige Verhalten: die Seite laedt und
    // meldet "nicht verfuegbar", weil die Daten-Endpoints gesperrt sind.
    if (isPageNavigation && (ctx.User.Identity?.IsAuthenticated ?? false))
    {
        var pageModule = FeuerwehrListen.Services.NetworkAccessService.ModuleForPagePath(path);
        if (pageModule != null)
        {
            var permitted = pageModule == FeuerwehrListen.Services.UserAccessService.FullAccess
                ? gate.HasFullUserAccess(ctx)
                : gate.GetAllowedModules(ctx).Contains(pageModule);
            if (!permitted)
            {
                ctx.Response.Redirect("/");
                return;
            }
        }
    }

    // Freigabe-Host: Seitenaufrufe ausserhalb des Freigabe-Wegs auf eine
    // Hinweisseite umleiten. Ohne das laedt zwar keine Daten mehr, die
    // Anwendungshuelle mit Navigation waere aber weiterhin sichtbar.
    // Nur echte Seitennavigationen umleiten (Accept: text/html) - Skripte,
    // Stylesheets und das Blazor-Framework muessen weiterhin ausgeliefert werden.
    if (!path.StartsWithSegments("/client-api"))
    {
        var accessPage = ctx.RequestServices.GetRequiredService<FeuerwehrListen.Services.NetworkAccessService>();
        if (accessPage.IsApproveOnlyHost(ctx)
            && !path.StartsWithSegments("/approve")
            && !path.StartsWithSegments("/nur-freigabe")
            && !path.StartsWithSegments("/_framework")
            && !path.StartsWithSegments("/_blazor")
            && !path.StartsWithSegments("/_content")
            && ctx.Request.Headers.Accept.ToString().Contains("text/html", StringComparison.OrdinalIgnoreCase))
        {
            ctx.Response.Redirect("/nur-freigabe");
            return;
        }
    }

    if (path.StartsWithSegments("/client-api"))
    {
        var access = ctx.RequestServices.GetRequiredService<FeuerwehrListen.Services.NetworkAccessService>();

        // Freigabe-Host: alles ausser dem Freigabe-Vorgang sperren. Bewusst als
        // Positivliste - eine reine Modulsperre wuerde Mitgliedersuche, Anmeldung
        // und den QR-Pruefer offen lassen, die nicht modulgebunden sind.
        if (access.IsApproveOnlyHost(ctx)
            && !FeuerwehrListen.Services.NetworkAccessService.IsApproveOnlyAllowedPath(path))
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            await ctx.Response.WriteAsJsonAsync(new
            {
                error = "approve_only_host",
                message = "Ueber diese Adresse ist nur die Freigabe erreichbar."
            });
            return;
        }

        var module = FeuerwehrListen.Services.NetworkAccessService.ModuleForPath(path);
        if (module != null)
        {
            if (!access.GetAllowedModules(ctx).Contains(module))
            {
                ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                await ctx.Response.WriteAsJsonAsync(new
                {
                    error = "module_blocked",
                    module,
                    message = "Dieser Bereich ist von hier aus nicht verfuegbar. Bitte im Feuerwehrnetz oeffnen oder anmelden."
                });
                return;
            }
        }

        // Listen & Daten (abgeschlossene Listen, Archiv) nur mit Vollzugang.
        if (FeuerwehrListen.Services.NetworkAccessService.RequiresFullAccess(path) && !access.HasFullUserAccess(ctx))
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            await ctx.Response.WriteAsJsonAsync(new
            {
                error = "no_full_access",
                message = "Dieses Konto hat keinen Zugriff auf diesen Bereich."
            });
            return;
        }

        // Listen-Zugriff: reine SSO-Konten (HasListAccess=false, kein Admin) duerfen das
        // Listen-Tool nicht nutzen. Bewusst NUR fuer echte Cookie-Sessions (FwCookie) - die
        // interne Server-Render-Identity (FwInternal) traegt kein ListAccess-Claim und bliebe
        // sonst faelschlich gesperrt. Auth-Endpoints bleiben offen, damit An-/Abmeldung und
        // die SSO-Weiterleitung funktionieren. Bestandsnutzer haben ListAccess=true.
        if (ctx.User?.Identity?.AuthenticationType == "FwCookie"
            && !ctx.User.IsInRole("Admin")
            && ctx.User.FindFirst("ListAccess")?.Value != "true"
            && !path.StartsWithSegments("/client-api/auth"))
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            await ctx.Response.WriteAsJsonAsync(new
            {
                error = "no_list_access",
                message = "Dieses Konto hat keinen Zugriff auf das Listen-Tool."
            });
            return;
        }
    }
    await next();
});

app.UseMiddleware<ApiKeyAuthMiddleware>();

app.UseAntiforgery();

app.MapControllers();
// Download-Token nur fuer angemeldete Nutzer und nur fuer Export-Pfade ausstellen.
// Frueher anonym + beliebiger Pfad -> jeder konnte Export-PDFs (inkl. Mitgliederliste)
// per Token abrufen. Interaktive Nutzer nutzen zusaetzlich die neuen Inline-PDF-Endpoints
// (/client-api/export/*), dieser Token-Weg bleibt fuer den externen /api/export-Zugriff.
app.MapGet("/token", (HttpContext ctx, DownloadTokenService tokenSvc, string path) =>
{
    if (string.IsNullOrEmpty(path) || !path.StartsWith("/api/export/", StringComparison.Ordinal))
        return Results.BadRequest("Ungueltiger Pfad");
    var token = tokenSvc.CreateToken(path);
    return Results.Text(token, "text/plain");
// Nur Admins: die Tokens oeffnen /api/export (Mitgliederliste, alle Einsatzberichte) ohne
// Modul- oder Vollzugangspruefung. Die Oberflaeche nutzt die /client-api/export-Endpunkte.
}).RequireAuthorization("Admin");

// --- Client-API (Proof-of-Concept) ---------------------------------------------------
// Zustandslose JSON-Endpoints fuer einen circuit-freien Client (kein SignalR).
// BEWUSST getrennt von der externen /api (X-API-Key) - die bleibt voellig unveraendert;
// "/client-api" matcht die ApiKey-Middleware (StartsWithSegments "/api") nicht.
app.MapGet("/client-api/open-lists", async (
    HttpContext http,
    AttendanceListRepository attRepo,
    OperationListRepository opRepo,
    FireSafetyWatchRepository fswRepo,
    FireSafetyWatchRequirementRepository fswReqRepo,
    DefectRepository defectRepo,
    CalendarRepository calRepo,
    VehicleRepository vehicleRepo,
    RoomRepository roomRepo,
    NetworkAccessService access,
    SettingsService settings) =>
{
    // Nach den erlaubten Modulen filtern - sonst wuerden von aussen Titel und Zeiten
    // gesperrter Listen auf der Startseite auftauchen.
    var allowed = access.GetAllowedModules(http);

    var operations = allowed.Contains(NetworkAccessService.ModuleOperations)
        ? (await opRepo.GetOpenAsync())
            .OrderByDescending(x => x.AlertTime)
            .Select(o => new ListItemDto(
                o.Id,
                string.IsNullOrWhiteSpace(o.Keyword) ? o.OperationNumber : o.Keyword,
                o.Address ?? "",
                o.AlertTime,
                $"/operation/{o.Id}"))
            .ToList()
        : new List<ListItemDto>();

    var attendance = allowed.Contains(NetworkAccessService.ModuleAttendance)
        ? (await attRepo.GetOpenAsync())
            .OrderByDescending(x => x.CreatedAt)
            .Select(a => new ListItemDto(
                a.Id,
                a.Title,
                a.UnitNumber.HasValue ? settings.GetUnitLabel(a.UnitNumber.Value) : a.Unit,
                a.CreatedAt,
                $"/attendance/{a.Id}"))
            .ToList()
        : new List<ListItemDto>();

    var watchList = allowed.Contains(NetworkAccessService.ModuleFireSafety)
        ? (await fswRepo.GetAllAsync())
            .Where(w => !w.IsArchived && w.Status == FeuerwehrListen.Models.ListStatus.Open && w.EventDateTime >= DateTime.Now)
            .OrderBy(w => w.EventDateTime)
            .ToList()
        : new List<FeuerwehrListen.Models.FireSafetyWatch>();

    // Fahrzeuge je Wache gebuendelt nachladen (eine Abfrage statt einer je Wache).
    var watchVehicles = await fswReqRepo.GetVehicleNamesForWatchesAsync(watchList.Select(w => w.Id).ToList());

    var watches = watchList
        .Select(w => new ListItemDto(
            w.Id,
            w.Name,
            w.Location ?? "",
            w.EventDateTime,
            $"/firesafetywatches/{w.Id}",
            watchVehicles.TryGetValue(w.Id, out var wv) ? wv : new List<string>()))
        .ToList();

    // Anstehende Kalendertermine (Dienste, Veranstaltungen, Buchungen) inkl. Fahrzeugen
    // und Raeumen - bisher tauchten sie in der Uebersicht gar nicht auf.
    var calendarItems = new List<ListItemDto>();
    if (allowed.Contains(NetworkAccessService.ModuleCalendar))
    {
        // Nur was HEUTE stattfindet. Die Uebersicht ist die Tagesansicht der Wache -
        // die Vorausschau gehoert in den Kalender. Mehrtaegige Termine erscheinen an
        // jedem Tag, an dem sie laufen.
        var today = DateTime.Now.Date;
        var tomorrow = today.AddDays(1);
        var viewer = http.RequestServices.GetRequiredService<UserAccessService>().Get(http);
        var events = (await calRepo.GetEventsInRangeAsync(today, tomorrow))
            .Where(e => e.Status != CalendarEventStatus.Abgelehnt)
            // Dienst mit bereits geoeffneter Anwesenheitsliste: die Liste steht schon im Dashboard.
            .Where(e => !(e.Type == CalendarEventType.Dienst && e.AttendanceListId != null))
            .Where(e => e.Type != CalendarEventType.Fuehrungskreis || (viewer?.CanSeeCircle(LeadershipService.CircleOf(e)) ?? false))
            .OrderBy(e => e.StartTime)
            .Take(20)
            .ToList();

        if (events.Count > 0)
        {
            var res = await calRepo.GetResourcesForEventsAsync(events.Select(e => e.Id).ToList());
            var vehicleNames = (await vehicleRepo.GetAllAsync()).ToDictionary(v => v.Id, v => v.Name);
            var roomNames = (await roomRepo.GetAllAsync()).ToDictionary(r => r.Id, r => r.Name);

            foreach (var e in events)
            {
                var names = res.Where(r => r.CalendarEventId == e.Id)
                    .Select(r => r.ResourceKind == CalendarResourceKind.Vehicle
                        ? (vehicleNames.TryGetValue(r.ResourceId, out var vn) ? vn : null)
                        : (roomNames.TryGetValue(r.ResourceId, out var rn) ? rn : null))
                    .Where(n => n != null).Select(n => n!).Distinct().OrderBy(n => n).ToList();

                calendarItems.Add(new ListItemDto(
                    e.Id,
                    e.Title,
                    string.IsNullOrWhiteSpace(e.Location) ? TypeLabel(e.Type) : $"{TypeLabel(e.Type)} · {e.Location}",
                    e.StartTime,
                    e.Type == CalendarEventType.Fuehrungskreis ? $"/fuehrungskreis/termin/{e.Id}" : "/kalender",
                    names));
            }
        }
    }

    static string TypeLabel(CalendarEventType t) => t switch
    {
        CalendarEventType.Dienst => "Dienst",
        CalendarEventType.Fahrzeugbuchung => "Fahrzeugbuchung",
        CalendarEventType.Raumbuchung => "Raumbuchung",
        CalendarEventType.Fuehrungskreis => "Führungskreis",
        _ => "Veranstaltung"
    };

    var openDefects = allowed.Contains(NetworkAccessService.ModuleDefects)
        ? await defectRepo.GetCountAsync(DefectStatus.Open) + await defectRepo.GetCountAsync(DefectStatus.InProgress)
        : 0;

    return Results.Json(new
    {
        serverTime = DateTime.Now,
        operations,
        attendance,
        watches,
        calendar = calendarItems,
        openDefects
    });
});

// Layout-/Navigations-Kontext fuer den WASM-Client (Modul-Sichtbarkeit + Branding).
app.MapGet("/client-api/app-context", (HttpContext http, SettingsService settings, NetworkAccessService access) =>
{
    string? branding(string key)
    {
        var v = settings.GetSetting(key);
        return string.IsNullOrWhiteSpace(v) ? null : v;
    }
    // Die effektiv erlaubten Module melden (Host-Profil + Netz-Schranke), damit die
    // Oberflaeche nichts anbietet, was der Server anschliessend mit 403 ablehnt.
    var allowed = access.GetAllowedModules(http);
    return Results.Json(new
    {
        appName = branding(SettingKeys.BrandingAppName) ?? "Feuerwehr Listen",
        // Server-Version (Directory.Build.props) - zeigt am Geraet, ob das Update schon durch ist.
        version = AppVersion.Value,
        logoUrl = branding(SettingKeys.BrandingLogoUrl),
        modules = new
        {
            attendance = allowed.Contains(NetworkAccessService.ModuleAttendance),
            operations = allowed.Contains(NetworkAccessService.ModuleOperations),
            fireSafety = allowed.Contains(NetworkAccessService.ModuleFireSafety),
            defects = allowed.Contains(NetworkAccessService.ModuleDefects),
            calendar = allowed.Contains(NetworkAccessService.ModuleCalendar),
            fireSafetyLink = allowed.Contains(UserAccessService.ModuleFireSafetyLink),
            leadership = allowed.Contains(NetworkAccessService.ModuleLeadership),
            // Listen & Daten (abgeschlossene Listen, Archiv) - nur mit Vollzugang.
            fullAccess = access.HasFullUserAccess(http)
        },
        // Login-Pflicht greift fuer diesen Besucher (nicht angemeldet, nicht auf der Whitelist, kein Geraet).
        loginRequired = access.IsLoginRequired(http),
        // Geraetekonto (ELW, KdoW, Geraetehaus-Tablet) - zeigt die Oberflaeche den Geraetenamen.
        deviceName = access.GetDevice(http)?.Name,
        // Einheiten-Namen erst nach Anmeldung bzw. von der Whitelist - sonst nichts Internes verraten.
        unitLabels = access.IsLoginRequired(http) ? Array.Empty<object>()
            : Enumerable.Range(1, 9).Select(i => (object)new { number = i, label = settings.GetUnitLabel(i) })
    });
});

// --- Auth (Cookie) fuer den WASM-Admin-Bereich ---
// WICHTIG: Login/QR setzen NICHT mehr direkt den Cookie, sondern geben ein Einmal-Ticket
// zurueck. Der eigentliche Cookie-SignIn passiert in einer echten Browser-GET-Navigation
// (/client-api/auth/complete). Grund: Im Server-Modus (SignalR) laeuft dieser POST
// server-intern (SelfHttpClient) -> das Set-Cookie erreicht den Browser sonst nie.
app.MapPost("/client-api/auth/login", async (HttpContext http, UserRepository users, MemberRepository members, AuthTicketService tickets,
    NetworkAccessService access, LoginThrottle throttle, AuthLoginRequest req) =>
{
    var name = (req.Username ?? "").Trim();
    var ip = access.GetClientIp(http)?.ToString();

    // Bremse gegen Durchprobieren: Konto oder IP gesperrt -> gar nicht erst pruefen.
    // Von der Login-Whitelist (Geraetehaus) zaehlt nur die IP-Sperre - sonst koennte jeder
    // von aussen mit zehn Fehlversuchen das Admin-Konto fuer alle aussperren.
    var lockedUntil = access.IsLoginExemptIp(http) ? throttle.LockedUntilIp(ip) : throttle.LockedUntil(name, ip);
    if (lockedUntil is DateTime locked)
        return Results.Json(new { ok = false, error = "locked", until = locked }, statusCode: 429);

    async Task<IResult> Fail()
    {
        // Zaehlt, verzoegert (laenger je Fehlversuch) und meldet eine neu erreichte Sperre.
        var until = await throttle.FailAsync(name, ip);
        return until is DateTime u
            ? Results.Json(new { ok = false, error = "locked", until = u }, statusCode: 429)
            : Results.Json(new { ok = false });
    }

    // 1. Benutzerkonto (Admin/Verwaltung/Geraet) - hat Vorrang vor einer gleichlautenden Mitgliedsnummer.
    var user = await users.GetByUsernameAsync(name);
    if (user != null)
    {
        if (!FeuerwehrListen.Services.AuthenticationService.VerifyPassword(user.PasswordHash, req.Password)) return await Fail();
        throttle.Success(name);
        // Alte ungesalzene SHA-256-Hashes beim Login transparent auf PBKDF2 umstellen.
        if (!user.PasswordHash.StartsWith("pbkdf2$", StringComparison.Ordinal))
        {
            user.PasswordHash = PasswordHasher.Hash(req.Password ?? "");
            await users.UpdateAsync(user);
            http.RequestServices.GetRequiredService<UserAccessService>().Invalidate(user.Username);
        }
        // Geraetekonto: dauerhafte Geraete-Sitzung statt Benutzer-Anmeldung.
        if (user.Role == UserRole.Device)
            return Results.Json(new { ok = true, ticket = tickets.CreateDeviceTicket(user.Id), device = true });
        return Results.Json(new { ok = true, ticket = tickets.CreateTicket(user.Id) });
    }

    // 2. Mitglieder-Konto: Mitgliedsnummer + selbst gesetztes Passwort.
    var member = name.Length == 0 ? null : await members.GetByMemberNumberAsync(name);
    if (member == null || !member.IsActive || string.IsNullOrEmpty(member.PasswordHash))
    {
        // Unbekanntes Konto: trotzdem einen Hash pruefen, damit die Antwortzeit nicht verraet,
        // ob es den Namen gibt.
        FeuerwehrListen.Services.AuthenticationService.VerifyPassword(PasswordHasher.DummyHash, req.Password);
        return await Fail();
    }
    if (member.LockedUntil is DateTime lu && lu > DateTime.Now)
        return Results.Json(new { ok = false, error = "locked", until = lu }, statusCode: 429);
    if (!FeuerwehrListen.Services.AuthenticationService.VerifyPassword(member.PasswordHash, req.Password))
    {
        // Zusaetzlich dauerhaft in der DB: 5 Fehlversuche -> 15 Minuten gesperrt.
        member.FailedLogins++;
        if (member.FailedLogins >= 5) { member.LockedUntil = DateTime.Now.AddMinutes(15); member.FailedLogins = 0; }
        await members.UpdateAsync(member);
        return await Fail();
    }
    if (member.FailedLogins != 0 || member.LockedUntil != null)
    {
        member.FailedLogins = 0; member.LockedUntil = null;
        await members.UpdateAsync(member);
    }
    throttle.Success(name);
    return Results.Json(new { ok = true, ticket = tickets.CreateMemberTicket(member.Id), member = true });
}).DisableAntiforgery();

app.MapPost("/client-api/auth/qr", async (HttpContext http, UserRepository users, AuthTicketService tickets, NetworkAccessService access,
    LoginThrottle throttle, AuthQrRequest req) =>
{
    var ip = access.GetClientIp(http)?.ToString();
    var code = (req.Code ?? "").Trim();
    // Gleiche Bremse wie beim Passwort-Login: Codes und PINs lassen sich sonst durchprobieren.
    // Nur je IP bremsen: ein fester Konto-Schluessel ("qr") wuerde nach zehn Fehlversuchen
    // von irgendwem den QR-Login fuer ALLE sperren.
    if (throttle.LockedUntilIp(ip) is DateTime locked)
        return Results.Json(new { status = "locked", until = locked }, statusCode: 429);
    var user = await users.GetByQrAuthCodeAsync(code);
    if (user == null || user.Role == UserRole.Device)
    {
        var until = await throttle.FailIpAsync(ip);
        return until is DateTime u ? Results.Json(new { status = "locked", until = u }, statusCode: 429) : Results.Json(new { status = "invalid" });
    }
    if (user.Role == UserRole.Admin && !string.IsNullOrWhiteSpace(user.AdminPin))
    {
        if (throttle.LockedUntil(user.Username, ip) is DateTime pinLocked)
            return Results.Json(new { status = "locked", until = pinLocked }, statusCode: 429);
        if (string.IsNullOrWhiteSpace(req.Pin)) return Results.Json(new { status = "pin" });
        if (!FeuerwehrListen.Services.AuthenticationService.VerifyPassword(user.AdminPin, req.Pin.Trim()))
        {
            var until = await throttle.FailAsync(user.Username, ip);
            return until is DateTime u ? Results.Json(new { status = "locked", until = u }, statusCode: 429) : Results.Json(new { status = "badpin" });
        }
        throttle.Success(user.Username);
    }
    return Results.Json(new { status = "ok", ticket = tickets.CreateTicket(user.Id) });
}).DisableAntiforgery();

// Login-ABSCHLUSS: echte Top-Level-Browser-GET -> hier wird der Cookie gesetzt, sodass
// das Set-Cookie im Server-Modus tatsaechlich im Browser ankommt. Kein RequireAuthorization
// (das ist ja der Anmeldevorgang selbst). Ticket ist einmalig und 60s gueltig.
app.MapGet("/client-api/auth/complete", async (HttpContext ctx, UserRepository users, MemberRepository members, AuthTicketService tickets,
    DeviceSessionService devices, NetworkAccessService access, string? ticket, string? returnUrl) =>
{
    // Nach dem Cookie-SignIn zurueck zur Ausgangsseite (returnUrl) - so bleibt der QR-Direktlogin
    // auf einer Detailseite dort, statt auf / zu springen. Nur lokale Pfade (Open-Redirect-Schutz).
    var hasBack = IsLocalUrl(returnUrl);
    var back = hasBack ? returnUrl! : "/";
    if (!tickets.TryConsume(ticket, out var userId, out var kind)) return Results.Redirect("/login");
    if (kind == AuthTicketService.TicketKind.Device)
    {
        var dev = await users.GetByIdAsync(userId);
        if (dev == null || dev.Role != UserRole.Device) return Results.Redirect("/login");
        await devices.SignInAsync(ctx, dev, access.GetClientIp(ctx)?.ToString());
        return Results.Redirect("/");
    }
    if (kind == AuthTicketService.TicketKind.Member)
    {
        var member = await members.GetByIdAsync(userId);
        if (member == null || !member.IsActive || string.IsNullOrEmpty(member.PasswordHash)) return Results.Redirect("/login");
        await SignInMember(ctx, member);
        // Mitglieder starten im Mitgliederbereich, ausser sie kamen von einer bestimmten Seite.
        return Results.Redirect(hasBack && back != "/" ? back : "/mein");
    }
    var user = await users.GetByIdAsync(userId);
    if (user == null || user.Role == UserRole.Device) return Results.Redirect("/login");
    await SignInUser(ctx, user);
    return Results.Redirect(back);
}).DisableAntiforgery();

app.MapPost("/client-api/auth/logout", async (HttpContext ctx) =>
{
    await ctx.SignOutAsync("FwCookie");
    return Results.Ok();
}).DisableAntiforgery();

// Logout-ABSCHLUSS als echte Browser-GET: nur so wird der Cookie-Loesch-Header im Browser
// wirksam (analog complete, damit auch der Server-Modus den Cookie tatsaechlich entfernt).
app.MapGet("/client-api/auth/logout-redirect", async (HttpContext ctx) =>
{
    await ctx.SignOutAsync("FwCookie");
    return Results.Redirect("/");
}).DisableAntiforgery();

app.MapPost("/client-api/auth/change-password", async (HttpContext ctx, UserRepository users, MemberRepository members, UserAccessService userAccess, ChangePwRequest req) =>
{
    if (ctx.User?.Identity?.IsAuthenticated != true) return Results.Unauthorized();
    var principalName = ctx.User.Identity!.Name ?? "";
    if (principalName.StartsWith(UserAccessService.MemberPrefix, StringComparison.Ordinal))
    {
        var member = await members.GetByMemberNumberAsync(principalName[UserAccessService.MemberPrefix.Length..]);
        if (member == null) return Results.Unauthorized();
        if (!FeuerwehrListen.Services.AuthenticationService.VerifyPassword(member.PasswordHash, req.OldPassword))
            return Results.Json(new { ok = false });
        if ((req.NewPassword ?? "").Length < PasswordHasher.MinLength)
            return Results.Json(new { ok = false, error = "too_short" });
        member.PasswordHash = PasswordHasher.Hash(req.NewPassword!);
        member.PasswordSetAt = DateTime.Now;
        await members.UpdateAsync(member);
        userAccess.Invalidate(principalName);
        await SignInMember(ctx, member);
        return Results.Json(new { ok = true });
    }
    var user = await users.GetByUsernameAsync(ctx.User.Identity!.Name ?? "");
    if (user == null) return Results.Unauthorized();
    if (!FeuerwehrListen.Services.AuthenticationService.VerifyPassword(user.PasswordHash, req.OldPassword))
        return Results.Json(new { ok = false });
    if ((req.NewPassword ?? "").Length < PasswordHasher.MinLength)
        return Results.Json(new { ok = false, error = "too_short" });
    user.PasswordHash = PasswordHasher.Hash(req.NewPassword!);
    await users.UpdateAsync(user);
    // Neuer Sicherheitsstempel: andere Sitzungen enden, diese hier wird neu ausgestellt.
    await SignInUser(ctx, user);
    return Results.Json(new { ok = true });
}).RequireAuthorization().DisableAntiforgery();

// B14: Gescannten Code als BENUTZER-Ausweis identifizieren OHNE Login (kein Cookie, keine
// Anmeldung). Dient nur dazu, dem Client zu sagen, ob ein QR-Code zu einem User gehoert - damit
// er entscheiden kann, ob er das QuickActions-Menue (z. B. "Liste schliessen") anbietet. Die
// eigentlichen Admin-Aktionen laufen weiter ueber die normalen RequireAuthorization-Endpoints,
// d. h. QuickActions funktionieren nur, wenn der Nutzer ohnehin per Cookie angemeldet ist.
// Sicherheit: Bestaetigt lediglich Zugehoerigkeit + Rolle, verleiht KEINE Rechte.
app.MapGet("/client-api/auth/qr-identify", async (HttpContext http, UserRepository users, NetworkAccessService access,
    SimpleRateLimiter limiter, string? code) =>
{
    // Gebremst wie die Ausweispruefung - sonst liessen sich Codes durchprobieren.
    if (!limiter.Allow("qrid:" + access.GetClientIp(http), 30, TimeSpan.FromMinutes(1)))
        return Results.Json(new { isUser = false }, statusCode: 429);
    var c = (code ?? "").Trim();
    if (c.Length == 0) return Results.Json(new { isUser = false });
    var user = await users.GetByQrAuthCodeAsync(c);
    if (user == null || user.Role == UserRole.Device) return Results.Json(new { isUser = false });
    // Benutzername/Rolle nur fuer Angemeldete (dort zeigt die Oberflaeche die Schnellaktionen).
    if (http.User.Identity?.IsAuthenticated != true) return Results.Json(new { isUser = true });
    return Results.Json(new { isUser = true, username = user.Username, role = user.Role.ToString() });
});

app.MapGet("/client-api/auth/me", (HttpContext ctx) =>
{
    if (ctx.User?.Identity?.IsAuthenticated != true) return Results.Json(new { authenticated = false });
    return Results.Json(new
    {
        authenticated = true,
        username = ctx.User.Identity!.Name,
        isAdmin = ctx.User.IsInRole("Admin"),
        // Rolle fuer den Client (Admin/User/Member) - AuthorizeView Roles="Admin,User" braucht sie.
        role = ctx.User.FindFirst(ClaimTypes.Role)?.Value,
        roles = ctx.User.FindAll(ClaimTypes.Role).Select(c => c.Value).ToArray(),
        firstName = ctx.User.FindFirst("FirstName")?.Value,
        lastName = ctx.User.FindFirst("LastName")?.Value,
        // Admins haben implizit Listen-Zugriff; sonst entscheidet das ListAccess-Claim.
        hasListAccess = ctx.User.IsInRole("Admin") || ctx.User.FindFirst("ListAccess")?.Value == "true",
        isMember = (ctx.User.Identity!.Name ?? "").StartsWith(UserAccessService.MemberPrefix, StringComparison.Ordinal)
    });
});

// Mitgliederbereich (Profil, Lichtbild, Dienstausweis, Pruefung, Passwort-Vergabe) und
// Fuehrungskreis - eigene Dateien unter Endpoints/.
app.MapMemberArea();
app.MapLeadership();

// ================== SSO-Provider (OAuth2 Authorization Code Flow) ========================
// FeuerwehrListen als Identity-Provider fuer interne Systeme (z.B. alarmmonitor). Bewusst unter
// dem eigenen Praefix /sso: die ApiKey-Middleware (nur /api) und die Netz-/Modulschranke (nur
// /client-api) fassen diese Endpoints NICHT an -> server-to-server von aussen erreichbar. Der
// bestehende Login/Cookie-Flow wird WIEDERVERWENDET (Redirect nach /login?returnUrl=/sso/...),
// nicht veraendert.

// 1) Autorisierung: Browser-GET. Validiert Client + redirect_uri, erzwingt Login, prueft die
//    vom Client benoetigten Keys und gibt bei Erfolg einen Einmal-Code an die redirect_uri zurueck.
app.MapGet("/sso/authorize", async (HttpContext ctx, SsoClientRepository clients, UserRepository users,
    PermissionKeyRepository keys, SsoTokenService sso,
    string? client_id, string? redirect_uri, string? response_type, string? state, string? scope,
    string? code_challenge, string? code_challenge_method) =>
{
    var client = await clients.GetByClientIdAsync(client_id ?? "");
    if (client == null || !client.IsActive)
        return Results.Text("Unbekannter oder inaktiver client_id.", "text/plain", null, 400);

    // redirect_uri MUSS exakt einer registrierten URI entsprechen (Open-Redirect-Schutz).
    var allowedUris = client.RedirectUris
        .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    if (string.IsNullOrWhiteSpace(redirect_uri) || !allowedUris.Contains(redirect_uri, StringComparer.Ordinal))
        return Results.Text("Ungueltige redirect_uri.", "text/plain", null, 400);

    // Ab hier ist redirect_uri vertrauenswuerdig -> Fehler duerfen dorthin zurueckgegeben werden.
    if (response_type != "code")
        return Results.Redirect(AppendQuery(redirect_uri, ("error", "unsupported_response_type"), ("state", state)));
    // PKCE (RFC 7636): optional, aber wenn, dann nur S256.
    if (!string.IsNullOrEmpty(code_challenge) && code_challenge_method != "S256")
        return Results.Redirect(AppendQuery(redirect_uri, ("error", "invalid_request"), ("state", state)));

    // Nicht angemeldet -> bestehenden Login nutzen und danach hierher zurueckkehren.
    if (ctx.User?.Identity?.IsAuthenticated != true)
    {
        var self = ctx.Request.Path + ctx.Request.QueryString;
        return Results.Redirect("/login?returnUrl=" + Uri.EscapeDataString(self));
    }

    var user = await users.GetByUsernameAsync(ctx.User.Identity!.Name ?? "");
    if (user == null)
        return Results.Redirect(AppendQuery(redirect_uri, ("error", "access_denied"), ("state", state)));

    var userKeys = (await keys.GetKeysForUserAsync(user.Id)).Select(k => k.Name).ToArray();
    var requiredKeys = client.RequiredKeys
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    // Erforderlich -> Login-Sperre: hat der Client Keys definiert und der Nutzer KEINEN davon, ablehnen.
    if (requiredKeys.Length > 0 && !requiredKeys.Intersect(userKeys, StringComparer.Ordinal).Any())
        return Results.Redirect(AppendQuery(redirect_uri, ("error", "access_denied"), ("state", state)));

    // Gewaehrte Keys: bei definierten Required-Keys nur deren Schnittmenge, sonst alle Keys des Nutzers.
    var grantedKeys = requiredKeys.Length > 0
        ? requiredKeys.Intersect(userKeys, StringComparer.Ordinal).ToArray()
        : userKeys;

    var code = sso.CreateAuthCode(user.Id, client.ClientId, redirect_uri, grantedKeys, string.IsNullOrEmpty(code_challenge) ? null : code_challenge);
    return Results.Redirect(AppendQuery(redirect_uri, ("code", code), ("state", state)));
});

// 2) Token: server-to-server POST (application/x-www-form-urlencoded). Tauscht Code + Secret gegen
//    ein opakes Access-Token.
app.MapPost("/sso/token", async (HttpContext ctx, SsoClientRepository clients, SsoTokenService sso, LoginThrottle throttle, NetworkAccessService access) =>
{
    var ssoIp = access.GetClientIp(ctx)?.ToString();
    if (throttle.LockedUntilIp(ssoIp) != null) return Results.Json(new { error = "invalid_client" }, statusCode: 429);
    if (!ctx.Request.HasFormContentType) return Results.Json(new { error = "invalid_request" }, statusCode: 400);
    var form = await ctx.Request.ReadFormAsync();
    string? F(string k) => form[k].FirstOrDefault();

    if (F("grant_type") != "authorization_code")
        return Results.Json(new { error = "unsupported_grant_type" }, statusCode: 400);

    var client = await clients.GetByClientIdAsync(F("client_id") ?? "");
    if (client == null || !client.IsActive ||
        !FeuerwehrListen.Services.AuthenticationService.VerifyPassword(client.ClientSecretHash, F("client_secret") ?? ""))
    {
        await throttle.FailIpAsync(ssoIp);
        return Results.Json(new { error = "invalid_client" }, statusCode: 401);
    }

    if (!sso.TryConsumeAuthCode(F("code"), out var data)
        || data.ClientId != client.ClientId
        || data.RedirectUri != (F("redirect_uri") ?? ""))
        return Results.Json(new { error = "invalid_grant" }, statusCode: 400);
    if (data.CodeChallenge != null)
    {
        var verifier = F("code_verifier") ?? "";
        var computed = Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(verifier)))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        if (verifier.Length < 43 || !System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.ASCII.GetBytes(computed), System.Text.Encoding.ASCII.GetBytes(data.CodeChallenge)))
            return Results.Json(new { error = "invalid_grant" }, statusCode: 400);
    }

    var token = sso.CreateAccessToken(data.UserId, client.ClientId, data.GrantedKeys);
    return Results.Json(new
    {
        access_token = token,
        token_type = "Bearer",
        expires_in = (int)SsoTokenService.TokenLifetime.TotalSeconds,
        scope = string.Join(' ', data.GrantedKeys)
    });
}).DisableAntiforgery();

// 3) Userinfo: Bearer-Token -> Grundidentitaet + gewaehrte Keys.
app.MapGet("/sso/userinfo", async (HttpContext ctx, UserRepository users, SsoTokenService sso) =>
{
    var auth = ctx.Request.Headers.Authorization.FirstOrDefault() ?? "";
    var token = auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? auth["Bearer ".Length..].Trim() : null;
    if (!sso.TryGetAccessToken(token, out var data))
        return Results.Json(new { error = "invalid_token" }, statusCode: 401);
    var user = await users.GetByIdAsync(data.UserId);
    if (user == null) return Results.Json(new { error = "invalid_token" }, statusCode: 401);
    return Results.Json(new
    {
        sub = user.Id,
        username = user.Username,
        firstName = user.FirstName,
        lastName = user.LastName,
        email = user.Email,
        role = user.Role.ToString(),
        keys = data.GrantedKeys
    });
});

// ================== Inline-PDF fuer interaktive (per Cookie angemeldete) Nutzer ==========
// Inline-PDF fuer interaktive Nutzer, ohne Token-await - behebt iOS-WASM-Download.
// Grund: Die Client-Seiten mussten bisher erst `await Http.GetStringAsync("token?...")`
// und DANN oeffnen; der await zerstoert auf iOS die User-Aktivierung und die
// Content-Disposition:attachment-Antwort wird blockiert. Diese Endpoints brauchen kein
// Token (Cookie-Auth reicht) und liefern das PDF INLINE (Results.File ohne Dateiname ->
// Content-Disposition: inline), sodass die Seite es direkt in der Klick-Geste oeffnen kann.
// Der externe /api/export-Weg (Token + Content-Disposition:attachment) bleibt unveraendert.
// PDF-Downloads fuer Anwesenheit/Einsatz/Einsatzbericht bewusst OHNE Login (Kiosk-Wunsch).
// Mitglieder-/Statistik-PDF bleiben Admin (personenbezogene Gesamtlisten).
app.MapGet("/client-api/export/attendance/{id:int}/pdf", async (int id, HttpContext http, AttendanceListRepository lists, PdfExportService pdf) =>
    ListGate.Allowed(http, await lists.GetByIdAsync(id)) ? Results.File(await pdf.ExportAttendanceListAsync(id), "application/pdf") : Results.NotFound());

app.MapGet("/client-api/export/operation/{id:int}/pdf", async (int id, HttpContext http, OperationListRepository lists, PdfExportService pdf) =>
    ListGate.Allowed(http, await lists.GetByIdAsync(id)) ? Results.File(await pdf.ExportOperationListAsync(id), "application/pdf") : Results.NotFound());

app.MapGet("/client-api/export/operation-report/{id:int}/pdf", async (int id, HttpContext http, OperationListRepository lists, PdfExportService pdf) =>
    ListGate.Allowed(http, await lists.GetByIdAsync(id)) ? Results.File(await pdf.ExportOperationReportAsync(id), "application/pdf") : Results.NotFound());

app.MapGet("/client-api/export/members/pdf", async (PdfExportService pdf) =>
    Results.File(await pdf.ExportMemberListAsync(), "application/pdf"))
    .RequireAuthorization("Admin");

app.MapGet("/client-api/export/statistics/pdf", async (PdfExportService pdf,
    int? listType, DateTime? from, DateTime? to, int? unit) =>
{
    var lt = listType ?? 3; // Default wie ExportController.ExportStatisticsPdf
    var filter = new StatsFilter
    {
        ListType = Enum.IsDefined(typeof(StatListType), lt) ? (StatListType)lt : StatListType.All,
        From = from,
        To = to,
        Unit = unit ?? 0
    };
    return Results.File(await pdf.ExportStatisticsReportAsync(filter), "application/pdf");
}).RequireAuthorization("Staff");

// ================== Listen-Verwaltung (angemeldete Nutzer) ==================
var listMgmt = app.MapGroup("/client-api").RequireAuthorization().DisableAntiforgery();

listMgmt.MapGet("/closed-lists", async (AttendanceListRepository att, OperationListRepository op, FireSafetyWatchRepository fsw) =>
    Results.Json(new
    {
        operations = (await op.GetClosedAsync()).OrderByDescending(l => l.ClosedAt).Select(l => new { id = l.Id, title = $"{NextcloudService.StripLeadingYear(l.OperationNumber, l.AlertTime.Year)} - {l.Keyword}", sub = l.Address ?? "", closedAt = l.ClosedAt, href = $"/operation/{l.Id}" }),
        attendance = (await att.GetClosedAsync()).OrderByDescending(l => l.ClosedAt).Select(l => new { id = l.Id, title = l.Title, sub = l.Unit, closedAt = l.ClosedAt, href = $"/attendance/{l.Id}" }),
        watches = (await fsw.GetClosedAsync()).OrderByDescending(l => l.ClosedAt).Select(l => new { id = l.Id, title = l.Name, sub = l.Location, closedAt = l.ClosedAt, href = $"/firesafetywatches/{l.Id}" })
    }));

listMgmt.MapGet("/archived-lists", async (AttendanceListRepository att, OperationListRepository op, FireSafetyWatchRepository fsw) =>
    Results.Json(new
    {
        operations = (await op.GetArchivedAsync()).OrderByDescending(l => l.ClosedAt).Select(l => new { id = l.Id, title = $"{NextcloudService.StripLeadingYear(l.OperationNumber, l.AlertTime.Year)} - {l.Keyword}", sub = l.Address ?? "", closedAt = l.ClosedAt, href = $"/operation/{l.Id}" }),
        attendance = (await att.GetArchivedAsync()).OrderByDescending(l => l.ClosedAt).Select(l => new { id = l.Id, title = l.Title, sub = l.Unit, closedAt = l.ClosedAt, href = $"/attendance/{l.Id}" }),
        watches = (await fsw.GetArchivedAsync()).OrderByDescending(l => l.ClosedAt).Select(l => new { id = l.Id, title = l.Name, sub = l.Location, closedAt = l.ClosedAt, href = $"/firesafetywatches/{l.Id}" })
    }));

listMgmt.MapPost("/list/{type}/{id:int}/archive", async (string type, int id, AttendanceListRepository att, OperationListRepository op, FireSafetyWatchRepository fsw) =>
{
    switch (type)
    {
        case "attendance": var a = await att.GetByIdAsync(id); if (a != null) { a.IsArchived = true; await att.UpdateAsync(a); } break;
        case "operation": var o = await op.GetByIdAsync(id); if (o != null) { o.IsArchived = true; await op.UpdateAsync(o); } break;
        case "firesafety": var w = await fsw.GetByIdAsync(id); if (w != null) { w.IsArchived = true; await fsw.UpdateAsync(w); } break;
        default: return Results.BadRequest();
    }
    return Results.Ok();
});

// B6 (Sicherheit): Endgueltiges Loeschen ist Admin-only (Original: Archive.razor zeigte den
// Loesch-Button nur bei AuthService.IsAdmin). Daher explizit RequireAuthorization("Admin").
// Archivieren dagegen war im Original (ClosedLists.razor unter UserAuthCheck) fuer jeden
// angemeldeten Nutzer erlaubt und bleibt deshalb bei RequireAuthorization() der Gruppe.
listMgmt.MapDelete("/list/{type}/{id:int}", async (string type, int id, AttendanceListRepository att, OperationListRepository op, FireSafetyWatchRepository fsw) =>
{
    switch (type)
    {
        case "attendance": await att.DeleteAsync(id); break;
        case "operation": await op.DeleteAsync(id); break;
        case "firesafety": await fsw.DeleteAsync(id); break;
        default: return Results.BadRequest();
    }
    return Results.Ok();
}).RequireAuthorization("Admin");

// ================== ADMIN-CRUD (Cookie-Auth, Rolle Admin) ==================
var admin = app.MapGroup("/client-api/admin").RequireAuthorization("Admin").DisableAntiforgery();
// Mitgliederverwaltung: auch fuer einfache Benutzer (Zugang/Ausweis/Fuehrungskreis bleiben Admin).
var staff = app.MapGroup("/client-api/admin").RequireAuthorization("Staff").DisableAntiforgery();

// --- Fahrzeuge ---
admin.MapGet("/vehicles", async (VehicleRepository repo) =>
    Results.Json((await repo.GetAllAsync()).Select(v => new { id = v.Id, name = v.Name, callSign = v.CallSign, type = v.Type.ToString(), isActive = v.IsActive, showInOperations = v.ShowInOperations, isBookable = v.IsBookable, requiresApproval = v.RequiresApproval, approverEmails = v.ApproverEmails, createdAt = v.CreatedAt })));
admin.MapPost("/vehicles", async (VehicleRepository repo, VehicleReq r) =>
{
    var id = await repo.CreateAsync(new Vehicle
    {
        Name = r.Name.Trim(),
        CallSign = r.CallSign.Trim(),
        Type = Enum.TryParse<VehicleType>(r.Type, out var t) ? t : VehicleType.Sonstige,
        IsActive = r.IsActive,
        ShowInOperations = r.ShowInOperations,
        IsBookable = r.IsBookable,
        RequiresApproval = r.RequiresApproval,
        ApproverEmails = string.IsNullOrWhiteSpace(r.ApproverEmails) ? null : r.ApproverEmails.Trim(),
        CreatedAt = DateTime.Now
    });
    return Results.Json(new { id });
});
admin.MapPut("/vehicles/{id:int}", async (int id, VehicleRepository repo, VehicleReq r) =>
{
    var v = await repo.GetByIdAsync(id); if (v == null) return Results.NotFound();
    v.Name = r.Name.Trim(); v.CallSign = r.CallSign.Trim(); v.Type = Enum.TryParse<VehicleType>(r.Type, out var t) ? t : v.Type; v.IsActive = r.IsActive;
    v.ShowInOperations = r.ShowInOperations; v.IsBookable = r.IsBookable; v.RequiresApproval = r.RequiresApproval;
    v.ApproverEmails = string.IsNullOrWhiteSpace(r.ApproverEmails) ? null : r.ApproverEmails.Trim();
    await repo.UpdateAsync(v); return Results.Ok();
});

// --- Zugriffsschutz-Diagnose ---
// Zeigt fuer DIESEN Aufruf, was die App tatsaechlich sieht. Gedacht fuer die
// Einrichtung hinter einem Reverse-Proxy: dort ist die haeufigste Fehlerquelle,
// dass die Proxy-Adresse nicht stimmt oder der Host-Header nicht durchgereicht wird.
admin.MapGet("/access-check", (HttpContext http, NetworkAccessService access, SettingsService settings) =>
{
    var remote = http.Connection.RemoteIpAddress;
    var clientIp = access.GetClientIp(http);
    var host = http.Request.Host.Value ?? "";
    var profile = access.GetHostProfile(host);
    var allowed = access.GetAllowedModules(http);

    return Results.Json(new
    {
        host,
        remoteIp = remote?.ToString(),
        forwardedFor = http.Request.Headers["X-Forwarded-For"].ToString(),
        forwardedProto = http.Request.Headers["X-Forwarded-Proto"].ToString(),
        // Wird X-Forwarded-For ueberhaupt beruecksichtigt? Nur wenn der direkte
        // Absender als Proxy hinterlegt ist.
        proxyRecognised = remote != null && clientIp != null && !clientIp.Equals(remote),
        clientIp = clientIp?.ToString(),
        isTrustedNetwork = access.IsTrustedNetwork(http),
        // Weiterleitungs-Header von einer Adresse, die nicht als Proxy hinterlegt ist ->
        // Adresse des Nutzers unbekannt, Anfrage gilt als extern. Proxy unter
        // "Adressen des Reverse-Proxys" eintragen.
        untrustedProxyDetected = access.HasUntrustedForwarding(http),
        restrictExternal = (settings.GetSetting(SettingKeys.SecurityRestrictExternal) ?? "").Equals("true", StringComparison.OrdinalIgnoreCase),
        hostProfileFound = profile != null,
        hostProfileModules = profile?.OrderBy(x => x).ToArray() ?? Array.Empty<string>(),
        approveOnlyHost = access.IsApproveOnlyHost(http),
        allowedModules = allowed.OrderBy(x => x).ToArray(),
        authenticated = http.User.Identity?.IsAuthenticated ?? false,
        loginGateEnabled = access.IsLoginGateEnabled(),
        isLoginExemptIp = access.IsLoginExemptIp(http),
        deviceName = access.GetDevice(http)?.Name,
        configuredTrustedProxies = settings.GetSetting(SettingKeys.SecurityTrustedProxies) ?? "",
        configuredTrustedNetworks = string.IsNullOrWhiteSpace(settings.GetSetting(SettingKeys.SecurityTrustedNetworks))
            ? NetworkAccessService.DefaultTrustedNetworks + "  (Standard)"
            : settings.GetSetting(SettingKeys.SecurityTrustedNetworks)!
    });
});

// --- Raeume ---
admin.MapGet("/rooms", async (RoomRepository repo) =>
    Results.Json((await repo.GetAllAsync()).Select(x => new { id = x.Id, name = x.Name, description = x.Description, capacity = x.Capacity, requiresApproval = x.RequiresApproval, approverEmails = x.ApproverEmails, isActive = x.IsActive, createdAt = x.CreatedAt })));
admin.MapPost("/rooms", async (RoomRepository repo, RoomReq r) =>
{
    if (string.IsNullOrWhiteSpace(r.Name)) return Results.BadRequest();
    var id = await repo.CreateAsync(new Room
    {
        Name = r.Name.Trim(),
        Description = string.IsNullOrWhiteSpace(r.Description) ? null : r.Description.Trim(),
        Capacity = r.Capacity,
        RequiresApproval = r.RequiresApproval,
        ApproverEmails = string.IsNullOrWhiteSpace(r.ApproverEmails) ? null : r.ApproverEmails.Trim(),
        IsActive = r.IsActive,
        CreatedAt = DateTime.Now
    });
    return Results.Json(new { id });
});
admin.MapPut("/rooms/{id:int}", async (int id, RoomRepository repo, RoomReq r) =>
{
    if (string.IsNullOrWhiteSpace(r.Name)) return Results.BadRequest();
    var x = await repo.GetByIdAsync(id); if (x == null) return Results.NotFound();
    x.Name = r.Name.Trim();
    x.Description = string.IsNullOrWhiteSpace(r.Description) ? null : r.Description.Trim();
    x.Capacity = r.Capacity;
    x.RequiresApproval = r.RequiresApproval;
    x.ApproverEmails = string.IsNullOrWhiteSpace(r.ApproverEmails) ? null : r.ApproverEmails.Trim();
    x.IsActive = r.IsActive;
    await repo.UpdateAsync(x); return Results.Ok();
});
admin.MapDelete("/rooms/{id:int}", async (int id, RoomRepository repo) => { await repo.DeleteAsync(id); return Results.Ok(); });
admin.MapDelete("/vehicles/{id:int}", async (int id, VehicleRepository repo) => { await repo.DeleteAsync(id); return Results.Ok(); });

// --- Stichwoerter ---
admin.MapGet("/keywords", async (KeywordRepository repo) =>
    Results.Json((await repo.GetAllAsync()).Select(k => new { id = k.Id, name = k.Name, description = k.Description })));
admin.MapPost("/keywords", async (KeywordRepository repo, KeywordReq r) =>
{
    var id = await repo.CreateAsync(new Keyword { Name = r.Name.Trim(), Description = r.Description, IsActive = true, CreatedAt = DateTime.Now });
    return Results.Json(new { id });
});
admin.MapPut("/keywords/{id:int}", async (int id, KeywordRepository repo, KeywordReq r) =>
{
    var k = await repo.GetByIdAsync(id); if (k == null) return Results.NotFound();
    k.Name = r.Name.Trim(); k.Description = r.Description; await repo.UpdateAsync(k); return Results.Ok();
});
admin.MapDelete("/keywords/{id:int}", async (int id, KeywordRepository repo) => { await repo.DeleteAsync(id); return Results.Ok(); });
admin.MapGet("/keywords/{id:int}/requirements", async (int id, PersonalRequirementRepository repo) =>
    Results.Json((await repo.GetByKeywordIdAsync(id)).Select(r => new { functionDefId = r.FunctionDefId, minimumCount = r.MinimumCount, isRequired = r.IsRequired })));
admin.MapPost("/keywords/{id:int}/requirements", async (int id, PersonalRequirementRepository repo, List<ReqItem> body) =>
{
    await repo.DeleteByKeywordIdAsync(id);
    foreach (var r in body.Where(x => x.MinimumCount > 0 || x.IsRequired))
        await repo.CreateAsync(new PersonalRequirement { KeywordId = id, FunctionDefId = r.FunctionDefId, MinimumCount = r.MinimumCount, IsRequired = r.IsRequired, CreatedAt = DateTime.Now });
    return Results.Ok();
});

// --- Funktionen ---
// B1: StrengthPosition (Zaehlstelle) wird als int (1=Zugfuehrer, 2=Gruppenfuehrer, 3=Mannschaft)
// uebertragen. Der PUT laedt den bestehenden Datensatz und aktualisiert nur die Felder, statt
// ein neues OperationFunctionDef ohne StrengthPosition zu erzeugen (das setzte die Zaehlstelle
// still auf den Default Mannschaft zurueck = Datenverlust-Bug).
admin.MapGet("/functions", async (OperationFunctionRepository repo) =>
    Results.Json((await repo.GetAllAsync()).Select(f => new { id = f.Id, name = f.Name, isDefault = f.IsDefault, strengthPosition = (int)f.StrengthPosition })));
admin.MapPost("/functions", async (OperationFunctionRepository repo, FunctionReq r) =>
{
    var id = await repo.CreateAsync(new OperationFunctionDef
    {
        Name = r.Name.Trim(),
        IsDefault = r.IsDefault,
        StrengthPosition = Enum.IsDefined(typeof(StrengthPosition), r.StrengthPosition) ? (StrengthPosition)r.StrengthPosition : StrengthPosition.Mannschaft
    });
    return Results.Json(new { id });
});
admin.MapPut("/functions/{id:int}", async (int id, OperationFunctionRepository repo, FunctionReq r) =>
{
    var f = await repo.GetByIdAsync(id); if (f == null) return Results.NotFound();
    f.Name = r.Name.Trim();
    f.IsDefault = r.IsDefault;
    f.StrengthPosition = Enum.IsDefined(typeof(StrengthPosition), r.StrengthPosition) ? (StrengthPosition)r.StrengthPosition : f.StrengthPosition;
    await repo.UpdateAsync(f); return Results.Ok();
});
admin.MapDelete("/functions/{id:int}", async (int id, OperationFunctionRepository repo) => { await repo.DeleteAsync(id); return Results.Ok(); });

// --- API-Keys ---
// Keys liegen nur gehasht vor - die Liste zeigt den Anfang, der volle Key nur einmal beim Anlegen.
admin.MapGet("/apikeys", async (ApiKeyRepository repo) =>
    Results.Json((await repo.GetAllAsync()).Select(k => new { id = k.Id, key = (k.KeyPrefix ?? "") + "…", description = k.Description, isActive = k.IsActive, createdAt = k.CreatedAt })));
admin.MapPost("/apikeys", async (ApiKeyRepository repo, ApiKeyReq r) =>
{
    var key = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
    var id = await repo.CreateAsync(new ApiKey { Key = SecretCodes.Hash(key), KeyPrefix = key[..8], Description = r.Description?.Trim() ?? "", IsActive = true, CreatedAt = DateTime.Now });
    return Results.Json(new { id, key });
});
admin.MapPost("/apikeys/{id:int}/toggle", async (int id, ApiKeyRepository repo) =>
{
    var k = await repo.GetByIdAsync(id); if (k == null) return Results.NotFound();
    k.IsActive = !k.IsActive; await repo.UpdateAsync(k); return Results.Json(new { isActive = k.IsActive });
});
admin.MapDelete("/apikeys/{id:int}", async (int id, ApiKeyRepository repo) => { await repo.DeleteAsync(id); return Results.Ok(); });

// --- Mitglieder ---
staff.MapGet("/members", async (MemberRepository repo) =>
{
    var members = await repo.GetAllAsync();
    var units = await repo.GetUnitsForMembersAsync(members.Select(m => m.Id));
    return Results.Json(members.OrderBy(m => m.LastName).ThenBy(m => m.FirstName).Select(m => new
    {
        id = m.Id, memberNumber = m.MemberNumber, firstName = m.FirstName, lastName = m.LastName, isActive = m.IsActive, birthDate = m.BirthDate,
        units = units.TryGetValue(m.Id, out var u) && u.Count > 0 ? u : (m.UnitNumber.HasValue ? new List<int> { m.UnitNumber.Value } : new List<int>())
    }));
});
// Tag-Vorschau (SVG: Body blau + Inlay rot an SCAD-Positionen, echter QR).
// Das eigentliche STL-Rendering (OpenSCAD) laeuft NICHT hier, sondern client-seitig
// ueber einen lokalen Helfer (fwtag-helper) - die kleine VM soll nicht rendern.
staff.MapGet("/members/{id:int}/tag-preview", async (int id, MemberRepository repo, TagRenderService tags) =>
{
    var m = await repo.GetByIdAsync(id);
    if (m == null) return Results.NotFound();
    return Results.Content(tags.BuildPreviewSvg(m), "image/svg+xml");
});
// Name/Nummer fuer den lokalen Helfer (Client baut daraus die OpenSCAD-Parameter).
staff.MapGet("/members/{id:int}/tag-info", async (int id, MemberRepository repo) =>
{
    var m = await repo.GetByIdAsync(id);
    if (m == null) return Results.NotFound();
    return Results.Json(new { number = (m.MemberNumber ?? "").Trim(), name = TagRenderService.DisplayName(m) });
});
staff.MapPost("/members", async (MemberRepository repo, MemberReq r) =>
{
    var units = (r.Units ?? new()).Where(u => u >= 1 && u <= 9).OrderBy(u => u).ToList();
    int? primary = units.Count > 0 ? units.First() : null;
    var id = await repo.CreateAsync(new Member { MemberNumber = r.MemberNumber.Trim(), FirstName = r.FirstName.Trim(), LastName = r.LastName.Trim(), IsActive = r.IsActive, UnitNumber = primary, BirthDate = r.BirthDate?.Date, CreatedAt = DateTime.Now });
    await repo.SetUnitsForMemberAsync(id, units, primary);
    return Results.Json(new { id });
});
staff.MapPut("/members/{id:int}", async (int id, MemberRepository repo, MemberReq r) =>
{
    var m = await repo.GetByIdAsync(id); if (m == null) return Results.NotFound();
    var units = (r.Units ?? new()).Where(u => u >= 1 && u <= 9).OrderBy(u => u).ToList();
    int? primary = units.Count > 0 ? units.First() : null;
    m.MemberNumber = r.MemberNumber.Trim(); m.FirstName = r.FirstName.Trim(); m.LastName = r.LastName.Trim(); m.IsActive = r.IsActive; m.UnitNumber = primary;
    m.BirthDate = r.BirthDate?.Date;
    await repo.UpdateAsync(m);
    await repo.SetUnitsForMemberAsync(id, units, primary);
    return Results.Ok();
});
staff.MapDelete("/members/{id:int}", async (int id, MemberRepository repo) => { await repo.DeleteAsync(id); return Results.Ok(); });
staff.MapPost("/members/import-csv", async (MemberRepository repo, CsvReq r) =>
{
    var lines = (r.Csv ?? "").Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
    if (lines.Length < 2) return Results.Json(new { imported = 0, skipped = 0, errors = new[] { "Keine Datenzeilen." } });
    var existing = (await repo.GetAllAsync()).Select(m => m.MemberNumber.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
    int imported = 0, skipped = 0; var errors = new List<string>();
    for (var i = 1; i < lines.Length; i++)
    {
        var parts = lines[i].Trim().Split(';');
        if (parts.Length < 3) { errors.Add($"Zeile {i + 1}: zu wenige Spalten."); continue; }
        var num = parts[0].Trim(); var fn = parts[1].Trim(); var ln = parts[2].Trim();
        if (num == "" || fn == "" || ln == "") { errors.Add($"Zeile {i + 1}: Pflichtfeld leer."); continue; }
        if (existing.Contains(num)) { skipped++; continue; }
        var active = parts.Length < 4 || parts[3].Trim().ToLowerInvariant() is "ja" or "true" or "1" or "";
        var allUnits = new List<int>();
        if (parts.Length >= 5)
            foreach (var t in parts[4].Split(new[] { ',', ' ', '|', '/' }, StringSplitOptions.RemoveEmptyEntries))
                if (int.TryParse(t.Trim(), out var pu) && pu >= 1 && pu <= 9 && !allUnits.Contains(pu)) allUnits.Add(pu);
        int? primary = allUnits.Count > 0 ? allUnits.First() : null;
        var newId = await repo.CreateAsync(new Member { MemberNumber = num, FirstName = fn, LastName = ln, IsActive = active, UnitNumber = primary, CreatedAt = DateTime.Now });
        if (allUnits.Count > 0) await repo.SetUnitsForMemberAsync(newId, allUnits, primary);
        existing.Add(num); imported++;
    }
    return Results.Json(new { imported, skipped, errors });
});

// --- Benutzer ---
// B15: GET liefert die Email mit. POST/PUT uebernehmen die Email. Beim Anlegen kann der Client
// ein selbst generiertes Klartext-Passwort mitschicken (B17: einmalige Anzeige im Frontend);
// ist SendWelcomeMail gesetzt und eine Email vorhanden, werden die Zugangsdaten (Benutzername +
// Klartext-Passwort) per Mail versendet. Der Mail-Versand darf den Anlage-Vorgang nicht crashen.
admin.MapGet("/users", async (UserRepository repo, PermissionKeyRepository keys, DeviceSessionRepository sessions) =>
{
    var users = await repo.GetAllAsync();
    var devices = await sessions.GetActiveSummaryAsync();
    var result = new List<object>(users.Count);
    foreach (var u in users)
        result.Add(new { id = u.Id, username = u.Username, firstName = u.FirstName, lastName = u.LastName, email = u.Email, role = u.Role.ToString(), hasQr = !string.IsNullOrEmpty(u.QrAuthCode), hasPin = !string.IsNullOrEmpty(u.AdminPin), hasListAccess = u.HasListAccess,
            allowEnrollment = u.AllowEnrollment, memberId = u.MemberId,
            deviceCount = devices.TryGetValue(u.Id, out var ds) ? ds.Count : 0, deviceLastSeen = devices.TryGetValue(u.Id, out var ds2) ? ds2.LastSeen : null, deviceLastIp = devices.TryGetValue(u.Id, out var ds3) ? ds3.LastIp : null, fullAccess = u.ModuleAccess == UserAccessService.FullAccess, modules = UserAccessService.ParseModules(u.ModuleAccess)?.OrderBy(x => Array.IndexOf(UserAccessService.SelectableModules, x)).ToArray() ?? UserAccessService.SelectableModules, keyIds = await keys.GetKeyIdsForUserAsync(u.Id), createdAt = u.CreatedAt });
    return Results.Json(result);
});
admin.MapPost("/users", async (UserRepository repo, PermissionKeyRepository keys, EmailSenderService email, UserReq r) =>
{
    if (string.IsNullOrWhiteSpace(r.Username)) return Results.BadRequest("Benutzername erforderlich.");
    if ((r.Password ?? "").Length < PasswordHasher.MinLength)
        return Results.BadRequest($"Das Passwort muss mindestens {PasswordHasher.MinLength} Zeichen haben.");
    if (await repo.GetByUsernameAsync(r.Username.Trim()) != null) return Results.BadRequest("Benutzername ist schon vergeben.");
    var user = new User
    {
        Username = r.Username.Trim(),
        FirstName = r.FirstName?.Trim() ?? "", LastName = r.LastName?.Trim() ?? "",
        Email = r.Email?.Trim() ?? "",
        Role = Enum.TryParse<UserRole>(r.Role, out var role) ? role : UserRole.User,
        PasswordHash = PasswordHasher.Hash(r.Password!),
        QrAuthCode = string.IsNullOrWhiteSpace(r.QrAuthCode) ? null : SecretCodes.HashQr(r.QrAuthCode),
        AdminPin = string.IsNullOrWhiteSpace(r.AdminPin) ? null : PasswordHasher.Hash(r.AdminPin.Trim()),
        HasListAccess = r.HasListAccess,
        // Neue Benutzer: Vollzugang oder gezielt ausgewaehlte Module.
        ModuleAccess = UserAccessService.SerializeModules(r.FullAccess, r.Modules),
        AllowEnrollment = r.AllowEnrollment,
        MemberId = r.MemberId,
        CreatedAt = DateTime.Now
    };
    // Geraetekonten: nie Vollzugang, kein Listen-Tool als Benutzer, kein QR/PIN.
    if (user.Role == UserRole.Device)
    {
        user.ModuleAccess = UserAccessService.SerializeModules(false, r.Modules);
        user.HasListAccess = false; user.QrAuthCode = null; user.AdminPin = null;
    }
    var id = await repo.CreateAsync(user);
    await keys.SetKeysForUserAsync(id, r.KeyIds ?? new List<int>());

    // Willkommens-Mail mit Zugangsdaten (nur wenn angefordert, Email + Klartext-Passwort vorhanden).
    if (r.SendWelcomeMail && !string.IsNullOrWhiteSpace(user.Email) && !string.IsNullOrWhiteSpace(r.Password))
    {
        try
        {
            var body = "Hallo " + user.FirstName + " " + user.LastName + ",\n\n" +
                "Ihr Konto bei Feuerwehr Listen wurde erfolgreich eingerichtet.\n\n" +
                "Ihre Zugangsdaten:\n" +
                "  Benutzername: " + user.Username + "\n" +
                "  Passwort:     " + r.Password + "\n\n" +
                "Bitte melden Sie sich an und ändern Sie Ihr Passwort unter \"Passwort ändern\" in der Navigation.\n\n" +
                "Mit freundlichen Grüßen\n" +
                "Feuerwehr Listen";
            await email.SendAsync(new[] { user.Email }, "Ihre Zugangsdaten - Feuerwehr Listen", body);
        }
        catch (Exception ex)
        {
            app.Logger.LogWarning(ex, "Willkommens-Mail an {Email} konnte nicht versendet werden", user.Email);
        }
    }
    return Results.Json(new { id });
});
admin.MapPut("/users/{id:int}", async (int id, UserRepository repo, PermissionKeyRepository keys, UserAccessService userAccess, DeviceSessionService devices, MemberRepository members, UserReq r) =>
{
    var u = await repo.GetByIdAsync(id); if (u == null) return Results.NotFound();
    if (string.IsNullOrWhiteSpace(r.Username)) return Results.BadRequest("Benutzername erforderlich.");
    if (!string.IsNullOrEmpty(r.Password) && r.Password.Length < PasswordHasher.MinLength)
        return Results.BadRequest($"Das Passwort muss mindestens {PasswordHasher.MinLength} Zeichen haben.");
    if (!string.Equals(u.Username, r.Username.Trim(), StringComparison.Ordinal) && await repo.GetByUsernameAsync(r.Username.Trim()) != null)
        return Results.BadRequest("Benutzername ist schon vergeben.");
    userAccess.Invalidate(u.Username);
    var passwordChanged = !string.IsNullOrWhiteSpace(r.Password);
    u.Username = r.Username.Trim(); u.FirstName = r.FirstName?.Trim() ?? ""; u.LastName = r.LastName?.Trim() ?? "";
    u.Email = r.Email?.Trim() ?? "";
    u.Role = Enum.TryParse<UserRole>(r.Role, out var role) ? role : u.Role;
    if (!string.IsNullOrWhiteSpace(r.Password)) u.PasswordHash = PasswordHasher.Hash(r.Password);
    // QR-Code/PIN liegen nur gehasht vor: leer = unveraendert, Entfernen nur ausdruecklich.
    if (r.ClearQrAuthCode) u.QrAuthCode = null;
    else if (!string.IsNullOrWhiteSpace(r.QrAuthCode)) u.QrAuthCode = SecretCodes.HashQr(r.QrAuthCode);
    if (r.ClearAdminPin) u.AdminPin = null;
    else if (!string.IsNullOrWhiteSpace(r.AdminPin)) u.AdminPin = PasswordHasher.Hash(r.AdminPin.Trim());
    u.HasListAccess = r.HasListAccess;
    u.ModuleAccess = UserAccessService.SerializeModules(r.FullAccess, r.Modules);
    u.AllowEnrollment = r.AllowEnrollment;
    if (u.MemberId != r.MemberId && u.MemberId is int oldMid && await members.GetByIdAsync(oldMid) is Member oldM)
        userAccess.Invalidate(UserAccessService.MemberPrincipalName(oldM.MemberNumber));
    u.MemberId = u.Role == UserRole.Device ? null : r.MemberId;
    if (u.MemberId is int newMid && await members.GetByIdAsync(newMid) is Member newM)
        userAccess.Invalidate(UserAccessService.MemberPrincipalName(newM.MemberNumber));
    if (u.Role == UserRole.Device)
    {
        u.ModuleAccess = UserAccessService.SerializeModules(false, r.Modules);
        u.HasListAccess = false; u.QrAuthCode = null; u.AdminPin = null;
    }
    await repo.UpdateAsync(u);
    userAccess.Invalidate(u.Username);
    // Passwort neu oder Rolle weg von "Geraet": alle Geraete dieses Kontos abmelden.
    if (passwordChanged || u.Role != UserRole.Device) await devices.RevokeAllAsync(u.Id);
    await keys.SetKeysForUserAsync(id, r.KeyIds ?? new List<int>());
    return Results.Ok();
});
admin.MapDelete("/users/{id:int}", async (int id, UserRepository repo, PermissionKeyRepository keys, UserAccessService userAccess, DeviceSessionService devices, DeviceSessionRepository sessions) =>
{
    var existing = await repo.GetByIdAsync(id);
    if (existing != null) userAccess.Invalidate(existing.Username);
    await devices.RevokeAllAsync(id);
    await sessions.DeleteForUserAsync(id);
    await keys.DeleteAssignmentsForUserAsync(id);
    await repo.DeleteAsync(id);
    return Results.Ok();
});

// Login-Bremse: Sperre eines Kontos (Fehlversuche) aufheben.
admin.MapPost("/users/{id:int}/unlock", async (int id, UserRepository repo, LoginThrottle throttle) =>
{
    var u = await repo.GetByIdAsync(id); if (u == null) return Results.NotFound();
    throttle.Unlock(u.Username);
    return Results.Ok();
});

// Abwesenheiten im Voraus (Mitgliedsmodus mit verknuepftem Benutzer bzw. Admin/User).
var absences = app.MapGroup("/client-api/absences").RequireAuthorization("Staff").DisableAntiforgery();
absences.MapGet("", async (AppDbConnection db) =>
{
    var list = await db.MemberAbsences.Where(a => a.To >= DateTime.Now.AddDays(-1)).OrderBy(a => a.From).ToListAsync();
    var ids = list.Select(a => a.MemberId).Distinct().ToList();
    var names = (await db.Members.Where(m => ids.Contains(m.Id)).ToListAsync()).ToDictionary(m => m.Id, m => $"{m.FirstName} {m.LastName} ({m.MemberNumber})");
    return Results.Json(list.Select(a => new { id = a.Id, memberId = a.MemberId, name = names.GetValueOrDefault(a.MemberId, "?"), from = a.From, to = a.To, note = a.Note, createdBy = a.CreatedBy }));
});
absences.MapPost("", async (HttpContext http, AppDbConnection db, AttendanceListRepository lists, AbsenceRequest r) =>
{
    if (r.To <= r.From || !await db.Members.AnyAsync(m => m.Id == r.MemberId)) return Results.BadRequest("Ungültige Angaben.");
    var who = $"{http.User.FindFirst("FirstName")?.Value} {http.User.FindFirst("LastName")?.Value}".Trim();
    await db.InsertAsync(new MemberAbsence { MemberId = r.MemberId, From = r.From, To = r.To, Note = r.Note?.Trim() ?? "",
        CreatedBy = who.Length > 0 ? who : http.User.Identity?.Name ?? "", CreatedAt = DateTime.Now });
    // Bereits offene Listen im Zeitraum sofort nachziehen.
    var applied = 0;
    foreach (var l in await lists.GetOpenAsync()) applied += await lists.ApplyAbsencesAsync(l);
    return Results.Json(new { ok = true, applied });
});
absences.MapDelete("/{id:int}", async (int id, AppDbConnection db) =>
{
    await db.MemberAbsences.Where(a => a.Id == id).DeleteAsync();
    return Results.Ok();
});

// Geraetekonto: alle angemeldeten Geraete abmelden (verlorenes iPad, Weitergabe des Passworts).
admin.MapPost("/users/{id:int}/devices/logout-all", async (int id, DeviceSessionService devices) =>
{
    await devices.RevokeAllAsync(id);
    return Results.Ok();
});

// --- Berechtigungskeys (Permission Keys) ---
admin.MapGet("/permission-keys", async (PermissionKeyRepository repo) =>
    Results.Json((await repo.GetAllAsync()).Select(k => new { id = k.Id, name = k.Name, description = k.Description, createdAt = k.CreatedAt })));
admin.MapPost("/permission-keys", async (PermissionKeyRepository repo, PermissionKeyReq r) =>
{
    var name = (r.Name ?? "").Trim();
    if (string.IsNullOrWhiteSpace(name)) return Results.BadRequest("Name erforderlich.");
    var id = await repo.CreateAsync(new PermissionKey { Name = name, Description = r.Description?.Trim() ?? "", CreatedAt = DateTime.Now });
    return Results.Json(new { id });
});
admin.MapPut("/permission-keys/{id:int}", async (int id, PermissionKeyRepository repo, PermissionKeyReq r) =>
{
    var k = await repo.GetByIdAsync(id); if (k == null) return Results.NotFound();
    var name = (r.Name ?? "").Trim();
    if (string.IsNullOrWhiteSpace(name)) return Results.BadRequest("Name erforderlich.");
    k.Name = name; k.Description = r.Description?.Trim() ?? "";
    await repo.UpdateAsync(k); return Results.Ok();
});
admin.MapDelete("/permission-keys/{id:int}", async (int id, PermissionKeyRepository repo) => { await repo.DeleteAsync(id); return Results.Ok(); });

// --- SSO-Clients (externe Systeme) ---
admin.MapGet("/sso-clients", async (SsoClientRepository repo) =>
    Results.Json((await repo.GetAllAsync()).Select(c => new { id = c.Id, clientId = c.ClientId, name = c.Name, redirectUris = c.RedirectUris, requiredKeys = c.RequiredKeys, isActive = c.IsActive, createdAt = c.CreatedAt })));
admin.MapPost("/sso-clients", async (SsoClientRepository repo, SsoClientReq r) =>
{
    // client_id + Secret werden erzeugt; das Secret wird nur JETZT im Klartext zurueckgegeben.
    var clientId = "cli_" + Convert.ToHexString(Guid.NewGuid().ToByteArray())[..16].ToLowerInvariant();
    var secret = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
    var id = await repo.CreateAsync(new SsoClient
    {
        ClientId = clientId,
        ClientSecretHash = FeuerwehrListen.Services.AuthenticationService.HashPassword(secret),
        Name = r.Name?.Trim() ?? "",
        RedirectUris = (r.RedirectUris ?? "").Trim(),
        RequiredKeys = (r.RequiredKeys ?? "").Trim(),
        IsActive = r.IsActive,
        CreatedAt = DateTime.Now
    });
    return Results.Json(new { id, clientId, clientSecret = secret });
});
admin.MapPut("/sso-clients/{id:int}", async (int id, SsoClientRepository repo, SsoClientReq r) =>
{
    var c = await repo.GetByIdAsync(id); if (c == null) return Results.NotFound();
    c.Name = r.Name?.Trim() ?? "";
    c.RedirectUris = (r.RedirectUris ?? "").Trim();
    c.RequiredKeys = (r.RequiredKeys ?? "").Trim();
    c.IsActive = r.IsActive;
    string? newSecret = null;
    if (r.RegenerateSecret)
    {
        newSecret = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        c.ClientSecretHash = FeuerwehrListen.Services.AuthenticationService.HashPassword(newSecret);
    }
    await repo.UpdateAsync(c);
    return Results.Json(new { clientSecret = newSecret });
});
admin.MapDelete("/sso-clients/{id:int}", async (int id, SsoClientRepository repo) => { await repo.DeleteAsync(id); return Results.Ok(); });

// --- Statistik ---
// Vollstaendige Auswertung MIT Filter (Listentyp/Zeitraum/Einheit). Die Fahrzeug-,
// Funktions-, Atemschutz-, Stichwort-, Requirements- und Trend-Sektionen gelten nur fuer
// Einsatzlisten (filter.IncludeOperations); bei anderem ListType liefern die Service-
// Methoden leere Listen/Nullwerte - die UI blendet sie dann aus.
// Einzelansicht eines Mitglieds (Klick in der Statistik). Zeitraum wie die Uebersicht.
staff.MapGet("/statistics/member/{number}", async (StatisticsService stats, string number, DateTime? from, DateTime? to) =>
{
    var d = await stats.GetMemberDetailAsync(number, new StatsFilter { ListType = StatListType.All, From = from, To = to });
    return d == null ? Results.NotFound() : Results.Json(d);
});

staff.MapGet("/statistics", async (StatisticsService stats, int? listType, DateTime? from, DateTime? to, int? unit) =>
{
    var lt = listType ?? 0;
    var filter = new StatsFilter
    {
        ListType = Enum.IsDefined(typeof(StatListType), lt) ? (StatListType)lt : StatListType.Operation,
        From = from,
        To = to,
        Unit = unit ?? 0
    };

    var list = await stats.GetListStatisticsAsync(filter);
    var top = await stats.GetTopParticipantsAsync(filter, 10);
    var members = await stats.GetMemberStatisticsAsync(filter);
    var vehicles = await stats.GetVehicleStatisticsAsync(filter);
    var functions = await stats.GetFunctionStatisticsAsync(filter);
    var breathing = await stats.GetBreathingApparatusStatisticsAsync(filter);
    var keywords = await stats.GetKeywordStatisticsAsync(filter);
    var requirements = await stats.GetPersonalRequirementsStatisticsAsync(filter);
    var typeTrends = await stats.GetParticipationTrendByTypeAsync(filter);
    var opComposition = await stats.GetOperationCompositionAsync(filter, 100);
    var memberKeywords = await stats.GetMemberKeywordMatrixAsync(filter);

    return Results.Json(new
    {
        includeOperations = filter.IncludeOperations,
        memberKeywords = new
        {
            keywords = memberKeywords.Keywords.Select(k => new { k.Name, k.Operations }),
            rows = memberKeywords.Rows.Select(r => new { r.MemberName, r.MemberNumber, r.Total, r.Counts })
        },
        list = new
        {
            list.TotalLists, list.OpenLists, list.ClosedLists, list.ArchivedLists,
            list.AverageParticipants, list.TotalParticipants
        },
        top = top.Select(t => new { t.MemberName, t.MemberNumber, t.ParticipationCount, t.Percentage }),
        members = members.Select(m => new
        {
            m.MemberName, m.MemberNumber, m.TotalAttendance, m.TotalOperations,
            m.AttendancePercentage, m.LastParticipation
        }),
        vehicles = vehicles.Select(v => new { v.VehicleName, v.UsageCount, v.UsagePercentage, v.AverageCrew }),
        functions = functions.Select(f => new { f.FunctionName, f.Count, f.Percentage }),
        breathing = new { breathing.WithApparatus, breathing.WithoutApparatus, breathing.WithApparatusPercentage },
        keywords = keywords.Select(k => new
        {
            k.KeywordName, k.UsageCount, k.UsagePercentage, k.TotalOperations,
            k.OperationsWithRequirements, k.OperationsFulfillingRequirements, k.RequirementsFulfillmentRate
        }),
        requirements = new
        {
            requirements.TotalOperations,
            requirements.OperationsWithKeywords,
            requirements.OperationsWithRequirements,
            requirements.OperationsFulfillingRequirements,
            requirements.RequirementsFulfillmentRate,
            keywordSummaries = requirements.KeywordSummaries.Select(s => new
            {
                s.KeywordName, s.OperationsCount, s.RequirementsDefined,
                s.RequirementsFulfilled, s.FulfillmentRate
            })
        },
        typeTrends = typeTrends.Select(t => new
        {
            t.Einsatzart, t.OperationCount, t.AverageParticipants, t.Series, t.TrendPercent
        }),
        // Einsatz-Uebersicht: verschachtelte Dictionaries (Funktion->Anzahl) werden von
        // System.Text.Json direkt als JSON-Objekte (string->int) serialisiert.
        operationComposition = opComposition.Select(o => new
        {
            o.OperationNumber, o.Keyword, o.KeywordId, o.Address, o.TotalParticipants,
            o.FunctionCounts, o.NoVehicleFunctionCounts,
            o.WithVehicleTruppCount, o.WithoutVehicleTruppCount,
            o.HasPersonalRequirements, o.RequirementsFulfillmentRate, o.RequirementsFulfilled
        })
    });
});

// --- Einstellungen (Key-Value) ---
// Passwoerter werden nie an den Browser zurueckgegeben (nur "gesetzt"-Platzhalter), der
// private VAPID-Schluessel gar nicht. Beim Speichern bleibt ein unveraenderter Platzhalter
// wirkungslos.
admin.MapGet("/settings", async (SettingsService settings) =>
    Results.Json((await settings.GetAllSettingsAsync())
        .Where(kv => !SecretSettings.IsHidden(kv.Key))
        .ToDictionary(kv => kv.Key, kv => SecretSettings.IsMasked(kv.Key) && !string.IsNullOrEmpty(kv.Value) ? SecretSettings.Mask : kv.Value)));
admin.MapPost("/settings", async (SettingsService settings, IWebHostEnvironment env, Dictionary<string, string> body) =>
{
    foreach (var kv in body)
    {
        if (SecretSettings.IsHidden(kv.Key)) continue;
        if (SecretSettings.IsMasked(kv.Key) && kv.Value == SecretSettings.Mask) continue;
        await settings.UpdateSettingAsync(kv.Key, kv.Value ?? "");
    }
    // manifest.json wird dynamisch aus den Einstellungen erzeugt (siehe Branding-Middleware).
    return Results.Ok();
});

// --- Geplante Listen ---
admin.MapGet("/scheduled", async (ScheduledListRepository repo) =>
    Results.Json((await repo.GetAllAsync()).OrderBy(s => s.ScheduledEventTime).Select(s => new
    {
        id = s.Id, type = s.Type.ToString(), title = s.Title, unit = s.Unit, unitNumber = s.UnitNumber,
        operationNumber = s.OperationNumber, keyword = s.Keyword,
        eventTime = s.ScheduledEventTime, minutesBefore = s.MinutesBeforeEvent,
        openTime = s.ScheduledEventTime.AddMinutes(-s.MinutesBeforeEvent), isProcessed = s.IsProcessed
    })));
admin.MapPost("/scheduled", async (ScheduledListRepository repo, ScheduledReq r) =>
{
    var isAtt = r.Type == "Attendance";
    if (!isAtt && !string.IsNullOrWhiteSpace(r.OperationNumber) && !NextcloudService.IsValidOperationNumber(r.OperationNumber))
        return Results.BadRequest("Ungültige Einsatznummer.");
    var id = await repo.CreateAsync(new ScheduledList
    {
        Type = isAtt ? ScheduledListType.Attendance : ScheduledListType.Operation,
        Title = r.Title?.Trim() ?? "", Unit = r.Unit?.Trim() ?? "", Description = r.Description?.Trim() ?? "",
        OperationNumber = r.OperationNumber?.Trim() ?? "", Keyword = r.Keyword?.Trim() ?? "",
        UnitNumber = isAtt ? r.UnitNumber : null,
        ScheduledEventTime = r.EventTime, MinutesBeforeEvent = r.MinutesBefore, IsProcessed = false, CreatedAt = DateTime.Now
    });
    return Results.Json(new { id });
});
admin.MapDelete("/scheduled/{id:int}", async (int id, ScheduledListRepository repo) => { await repo.DeleteAsync(id); return Results.Ok(); });
// B5: Geplante Liste sofort "Jetzt oeffnen" - erzeugt sofort die echte Anwesenheits-/Einsatzliste
// (gleiche Erzeugungslogik wie ScheduledListBackgroundService) und setzt IsProcessed=true.
// Rueckgabe: neue Listen-Id + Typ ("attendance"/"operation"), damit der Client dorthin navigieren kann.
admin.MapPost("/scheduled/{id:int}/process", async (int id, ScheduledListRepository repo, AttendanceListRepository att, OperationListRepository op) =>
{
    var s = await repo.GetByIdAsync(id);
    if (s == null) return Results.NotFound();
    if (s.IsProcessed) return Results.BadRequest(new { error = "Bereits verarbeitet." });

    int newId; string type;
    if (s.Type == ScheduledListType.Attendance)
    {
        newId = await att.CreateAsync(new AttendanceList
        {
            Title = s.Title,
            Unit = s.Unit,
            Description = s.Description,
            UnitNumber = s.UnitNumber,
            CreatedAt = DateTime.Now,
            Status = ListStatus.Open
        });
        type = "attendance";
    }
    else
    {
        newId = await op.CreateAsync(new OperationList
        {
            OperationNumber = s.OperationNumber,
            Keyword = s.Keyword,
            AlertTime = s.ScheduledEventTime,
            CreatedAt = DateTime.Now,
            Status = ListStatus.Open
        });
        type = "operation";
    }

    s.IsProcessed = true;
    await repo.UpdateAsync(s);
    return Results.Json(new { id = newId, type });
});

// B4: Nextcloud "Verbindung testen". Body optional (url/user/pass); ohne Body werden die
// gespeicherten Settings getestet (TestConnectionAsync faellt auf Config() zurueck).
admin.MapPost("/nextcloud/test", async (NextcloudService nc, SettingsService settings, NextcloudTestReq? req) =>
{
    // Gespeichertes Passwort nur an die gespeicherte Adresse/den gespeicherten Benutzer schicken -
    // sonst liesse es sich mit einer fremden URL abgreifen.
    var pass = req?.Pass;
    if (string.IsNullOrEmpty(pass) || pass == SecretSettings.Mask)
    {
        var sameTarget = (req?.Url == null || req.Url.Trim().TrimEnd('/') == (settings.GetSetting(SettingKeys.NextcloudUrl) ?? "").Trim().TrimEnd('/'))
            && (req?.User == null || req.User.Trim() == (settings.GetSetting(SettingKeys.NextcloudUsername) ?? "").Trim());
        if (!sameTarget) return Results.Json(new { ok = false, message = "Bei geänderter Adresse oder geändertem Benutzer bitte das App-Passwort neu eingeben." });
        pass = null;
    }
    var (ok, message) = await nc.TestConnectionAsync(req?.Url, req?.User, pass);
    return Results.Json(new { ok, message });
});

// B2/B3: Branding - Logo- und PWA-Icon-Upload (portiert aus Settings.razor).
// Logo: schreibt <data>/branding/custom-logo.<ext>, setzt Setting BrandingLogoUrl, gibt { logoUrl } zurueck.
admin.MapPost("/branding/logo", async (HttpRequest http, DataPathService data, SettingsService settings) =>
{
    var form = await http.ReadFormAsync();
    var file = form.Files.FirstOrDefault();
    if (file == null || file.Length == 0) return Results.BadRequest(new { error = "Keine Datei." });
    if (file.Length > 5 * 1024 * 1024) return Results.BadRequest(new { error = "Datei zu gross (max. 5 MB)." });
    var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
    if (ext is not ".png" and not ".jpg" and not ".jpeg" and not ".svg")
        return Results.BadRequest(new { error = "Ungueltiger Dateityp (erlaubt: png, jpg, jpeg, svg)." });
    try
    {
        var dir = Directory.CreateDirectory(Path.Combine(data.Root, "branding")).FullName;
        foreach (var old in Directory.GetFiles(dir, "custom-logo.*")) File.Delete(old);
        var fileName = $"custom-logo{ext}";
        await using (var fs = new FileStream(Path.Combine(dir, fileName), FileMode.Create))
            await file.CopyToAsync(fs);
        var logoUrl = $"/{fileName}?v={DateTime.UtcNow.Ticks}";
        await settings.UpdateSettingAsync(SettingKeys.BrandingLogoUrl, logoUrl);
        return Results.Json(new { logoUrl });
    }
    catch (Exception ex)
    {
        app.Logger.LogWarning(ex, "Logo-Upload fehlgeschlagen (evtl. read-only Container)");
        return Results.Problem("Logo konnte nicht gespeichert werden (Dateisystem schreibgeschuetzt?).");
    }
});
admin.MapPost("/branding/logo/remove", async (DataPathService data, SettingsService settings) =>
{
    try
    {
        var current = settings.GetSetting(SettingKeys.BrandingLogoUrl);
        if (!string.IsNullOrWhiteSpace(current) && current.StartsWith("/custom-logo"))
        {
            var dir = Path.Combine(data.Root, "branding");
            if (Directory.Exists(dir)) foreach (var old in Directory.GetFiles(dir, "custom-logo.*")) File.Delete(old);
        }
        await settings.UpdateSettingAsync(SettingKeys.BrandingLogoUrl, "");
        return Results.Ok();
    }
    catch (Exception ex)
    {
        app.Logger.LogWarning(ex, "Logo-Entfernen fehlgeschlagen");
        return Results.Problem("Logo konnte nicht entfernt werden.");
    }
});
// Icon: speichert <data>/branding/icon.png; ausgeliefert als icon-192/512, apple-touch-icon und
// favicon (Branding-Middleware), manifest.json verweist darauf.
admin.MapPost("/branding/icon", async (HttpRequest http, DataPathService data) =>
{
    var form = await http.ReadFormAsync();
    var file = form.Files.FirstOrDefault();
    if (file == null || file.Length == 0) return Results.BadRequest(new { error = "Keine Datei." });
    if (file.Length > 5 * 1024 * 1024) return Results.BadRequest(new { error = "Datei zu gross (max. 5 MB)." });
    if (!file.FileName.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        return Results.BadRequest(new { error = "Nur PNG erlaubt." });
    try
    {
        var dir = Directory.CreateDirectory(Path.Combine(data.Root, "branding")).FullName;
        await using (var fs = new FileStream(Path.Combine(dir, "icon.png"), FileMode.Create))
            await file.CopyToAsync(fs);
        return Results.Json(new { ok = true });
    }
    catch (Exception ex)
    {
        app.Logger.LogWarning(ex, "Icon-Upload fehlgeschlagen (evtl. read-only Container)");
        return Results.Problem("Icon konnte nicht gespeichert werden (Dateisystem schreibgeschuetzt?).");
    }
});

// Anwesenheitsliste: Detail + Eintraege
app.MapGet("/client-api/attendance/{id:int}", async (int id, HttpContext http, AttendanceListRepository repo, AttendanceEntryRepository entryRepo, SettingsService settings) =>
{
    var list = await repo.GetByIdAsync(id);
    if (list == null || !ListGate.Allowed(http, list)) return Results.NotFound();
    var entries = await entryRepo.GetByListIdAsync(id);
    return Results.Json(new
    {
        id = list.Id,
        title = list.Title,
        unit = list.Unit,
        unitNumber = list.UnitNumber,
        unitAlias = list.UnitNumber.HasValue ? settings.GetUnitAlias(list.UnitNumber.Value) : null,
        description = list.Description,
        createdAt = list.CreatedAt,
        isOpen = list.Status == ListStatus.Open,
        entries = entries.Select(e => new { id = e.Id, name = e.NameOrId, enteredAt = e.EnteredAt, isExcused = e.IsExcused })
    });
});

// Anwesenheit eintragen (Mitglieds-Lookup + Einheiten-Umleitung + Duplikatpruefung serverseitig)
app.MapPost("/client-api/attendance/{id:int}/add", async (int id, HttpContext http, AttendanceListRepository repo, AttendanceEntryRepository entryRepo, MemberRepository memberRepo, UnitAssignmentService unitSvc, AttendanceAddRequest req) =>
{
    var list = await repo.GetByIdAsync(id);
    if (list == null || !ListGate.Allowed(http, list)) return Results.NotFound();
    // Geschlossene Listen: Nachtragen nur fuer Verwaltungskonten
    if (list.Status != ListStatus.Open && !ListGate.MayEditClosed(http)) return Results.Forbid();

    Member? member = null;
    if (req.MemberId is int mid)
    {
        member = await memberRepo.GetByIdAsync(mid);
    }
    else if (!string.IsNullOrWhiteSpace(req.Code))
    {
        var input = req.Code.Trim();
        var o = input.LastIndexOf('('); var c = input.LastIndexOf(')');
        if (o >= 0 && c > o)
        {
            var inside = input.Substring(o + 1, c - o - 1).Trim();
            if (inside.Length > 0 && await memberRepo.GetByMemberNumberAsync(inside) != null) input = inside;
        }
        // Dienstausweis-QR (Mitgliederbereich) wie ein Mitglieds-Code akzeptieren.
        member ??= await memberRepo.GetByCardCodeAsync(input);
        if (member == null && int.TryParse(input, out _)) member = await memberRepo.GetByMemberNumberAsync(input);
        if (member == null && http.RequestServices.GetRequiredService<NetworkAccessService>().MayLookupMembersByName(http))
        {
            var found = await memberRepo.SearchAsync(input);
            if (found.Count == 1) member = found[0];
            else if (found.Count > 1)
                return Results.Json(new { status = "choose-member", members = found.Select(m => new { id = m.Id, name = $"{m.FirstName} {m.LastName}", number = m.MemberNumber }) });
        }
    }
    if (member == null) return Results.Json(new { status = "notfound" });

    var name = $"{member.FirstName} {member.LastName}";
    int targetListId = req.TargetListId ?? id;
    // Umleitungsziel muss ebenfalls eine erlaubte Liste sein (offen bzw. Verwaltungskonto).
    if (targetListId != id)
    {
        var target = await repo.GetByIdAsync(targetListId);
        if (target == null || (target.Status != ListStatus.Open && !ListGate.MayEditClosed(http))) return Results.NotFound();
    }

    if (req.TargetListId == null && list.Status == ListStatus.Open && list.UnitNumber.HasValue)
    {
        var units = await unitSvc.ResolveAllUnitNumbersAsync(member);
        if (!units.Contains(list.UnitNumber.Value) && units.Count > 0)
        {
            var avail = new List<AttendanceList>();
            foreach (var u in units)
                foreach (var l in await repo.GetAllOpenByUnitNumberAsync(u))
                    if (!avail.Any(a => a.Id == l.Id)) avail.Add(l);
            foreach (var l in await repo.GetOpenWithoutUnitAsync())
                if (!avail.Any(a => a.Id == l.Id)) avail.Add(l);

            if (avail.Count == 0) return Results.Json(new { status = "nomatch", units = string.Join(", ", units.Select(u => $"Einheit {u}")) });
            if (avail.Count == 1) targetListId = avail[0].Id;
            else return Results.Json(new { status = "choose-list", memberId = member.Id, name, lists = avail.Select(l => new { id = l.Id, title = l.Title }) });
        }
    }

    var targetEntries = await entryRepo.GetByListIdAsync(targetListId);
    var own = targetEntries.Where(e => e.NameOrId.Contains($"({member.MemberNumber})")).ToList();
    if (own.Any(e => !e.IsExcused))
        return Results.Json(new { status = "duplicate", name });
    // War als entschuldigt eingetragen (z. B. aus einer Abwesenheitsmeldung), ist aber doch da:
    // Entschuldigung entfernen und normal als anwesend eintragen.
    foreach (var ex in own) await entryRepo.DeleteAsync(ex.Id);

    await entryRepo.CreateAsync(new AttendanceEntry
    {
        AttendanceListId = targetListId,
        NameOrId = $"{name} ({member.MemberNumber})",
        EnteredAt = DateTime.Now,
        IsExcused = false
    });
    return Results.Json(new { status = targetListId == id ? "added" : "redirected", name, listId = targetListId });
}).DisableAntiforgery();

// Einsatzliste: Detail + Fahrzeuge + Funktionen + Eintraege
app.MapGet("/client-api/operation/{id:int}", async (int id, HttpContext http, OperationListRepository repo, OperationEntryRepository entryRepo, OperationEntryFunctionRepository efRepo, VehicleRepository vehicleRepo, OperationFunctionRepository funcRepo, PersonalRequirementsService reqSvc) =>
{
    var list = await repo.GetByIdAsync(id);
    if (list == null || !ListGate.Allowed(http, list)) return Results.NotFound();
    var entries = await entryRepo.GetByListIdAsync(id);
    var funcMap = await efRepo.GetFunctionsForEntriesAsync(entries.Select(e => e.Id).ToList());
    // Doppelalarmierung: gibt es eine weitere (nicht archivierte) Liste mit derselben Nummer?
    var twin = (await repo.GetForFeedbackAsync()).FirstOrDefault(o => o.Id != list.Id
        && string.Equals(o.OperationNumber?.Trim(), list.OperationNumber?.Trim(), StringComparison.OrdinalIgnoreCase));
    // Nur einsatz-taugliche Fahrzeuge anbieten - kalender-only-Fahrzeuge bleiben aussen vor.
    var vehicles = await vehicleRepo.GetForOperationsAsync();
    var funcs = await funcRepo.GetAllAsync();

    // B10: Personal-Requirements-Status (nur wenn ein Stichwort mit definierten Requirements gesetzt
    // ist). ValidateRequirementsAsync liefert bei fehlendem Stichwort/keinen Requirements eine leere
    // MissingRequirements-Liste mit IsValid=true -> dann geben wir requirements=null zurueck.
    object? requirements = null;
    if (list.KeywordId.HasValue)
    {
        var validation = await reqSvc.ValidateRequirementsAsync(list.Id, list.KeywordId.Value);
        // Nur ausgeben, wenn tatsaechlich Requirements definiert sind (sonst sind sowohl IsValid als
        // auch die Missing-Liste leer/true und es gibt nichts anzuzeigen).
        if (validation.MissingRequirements.Count > 0 || !validation.IsValid)
        {
            requirements = new
            {
                isValid = validation.IsValid,
                missing = validation.MissingRequirements.Select(m => new
                {
                    functionName = m.FunctionName,
                    currentCount = m.CurrentCount,
                    requiredCount = m.RequiredCount,
                    isRequired = m.IsRequired
                })
            };
        }
    }

    return Results.Json(new
    {
        id = list.Id,
        number = NextcloudService.StripLeadingYear(list.OperationNumber, list.AlertTime.Year),
        duplicateOf = twin == null ? null : new { id = twin.Id, keyword = twin.Keyword, alertTime = twin.AlertTime, isOpen = twin.Status == ListStatus.Open },
        keyword = list.Keyword,
        address = list.Address,
        alertTime = list.AlertTime,
        createdAt = list.CreatedAt,
        isOpen = list.Status == ListStatus.Open,
        entries = entries.Select(e => new
        {
            id = e.Id,
            name = e.NameOrId,
            enteredAt = e.EnteredAt,
            vehicle = e.Vehicle,
            breathing = e.WithBreathingApparatus,
            functions = funcMap.TryGetValue(e.Id, out var fl) ? fl.Select(f => f.Name).ToArray() : Array.Empty<string>()
        }),
        vehicles = vehicles.Select(v => new { id = v.Id, name = v.Name }),
        functions = funcs.Select(f => new { id = f.Id, name = f.Name }),
        requirements
    });
});

// Einsatzbericht: laden (angemeldet)
app.MapGet("/client-api/operation/{id:int}/report", async (int id, HttpContext http, OperationListRepository opRepo, OperationReportRepository repo, OperationEntryRepository entryRepo, OperationEntryFunctionRepository efRepo, VehicleRepository vRepo, NextcloudService nc) =>
{
    var list = await opRepo.GetByIdAsync(id);
    if (list == null || !ListGate.Allowed(http, list)) return Results.NotFound();
    var report = await repo.GetOrCreateAsync(id);
    if (string.IsNullOrWhiteSpace(report.Strasse) && !string.IsNullOrWhiteSpace(list.Address)) report.Strasse = list.Address;
    var entries = await entryRepo.GetByListIdAsync(id);
    var funcMap = await efRepo.GetFunctionsForEntriesAsync(entries.Select(e => e.Id).ToList());
    var extForces = await repo.GetExternalForcesAsync(report.Id);
    var mittel = await repo.GetMittelAsync(report.Id);
    var vehicles = (await vRepo.GetForOperationsAsync()).Where(v => !StrengthCalc.IsNoVehicle(v.Name)).ToList();
    var strengths = await repo.GetVehicleStrengthsAsync(report.Id);
    var gesamt = StrengthCalc.CombinedTotal(entries, funcMap, strengths.Select(v => (v.VehicleName, v.Staerke)), extForces.Select(e => e.Staerke));
    return Results.Json(new
    {
        report,
        // B7: Einsatz-Kopfdaten fuer die Berichtsanzeige (Einsatznummer, Stichwort, Alarmzeit).
        operationNumber = NextcloudService.StripLeadingYear(list.OperationNumber, list.AlertTime.Year),
        keyword = list.Keyword,
        alertTime = list.AlertTime,
        externalForces = extForces.Select(f => new { id = f.Id, rufname = f.Rufname, staerke = f.Staerke }),
        mittel = mittel.Select(m => new { name = m.Name, anzahl = m.Anzahl, dauer = m.Dauer, isCustom = m.IsCustom }),
        vehicleStrengths = vehicles.Select(v => new { vehicleName = v.Name, staerke = strengths.FirstOrDefault(s => s.VehicleName == v.Name)?.Staerke }),
        entries = entries.Where(e => !StrengthCalc.IsNoVehicle(e.Vehicle)).Select(e => new { name = e.NameOrId, vehicle = e.Vehicle, functions = funcMap.TryGetValue(e.Id, out var fl) ? fl.Select(f => f.Name).ToArray() : new[] { e.Function.ToString() }, breathing = e.WithBreathingApparatus }),
        gesamtStaerke = gesamt,
        nextcloud = new { configured = nc.IsConfigured, folder = nc.IsConfigured ? nc.BuildOperationFolder(list.AlertTime.Year, list.OperationNumber) : "" }
    });
}).DisableAntiforgery(); // Einsatzbericht bewusst ohne Login (Kiosk-Wunsch)

// Einsatzbericht: speichern (Report + externe Kräfte + Mittel + Fahrzeug-Stärken)
app.MapPost("/client-api/operation/{id:int}/report", async (int id, HttpContext http, OperationListRepository opRepo, OperationReportRepository repo, ReportSaveRequest req) =>
{
    if (!ListGate.Allowed(http, await opRepo.GetByIdAsync(id))) return Results.NotFound();
    // Ohne Bericht im Body gab es bisher einen 500er statt einer sauberen 400.
    if (req?.Report == null) return Results.BadRequest("Bericht fehlt.");
    // Unterschriften: nur PNG-Data-URLs mit begrenzter Groesse/Abmessung - sonst kann ein
    // praepariertes Bild beim PDF-Export Gigabytes an Speicher belegen.
    if (!SignatureImage.IsAcceptable(req.Report.UnterschriftIukImage) || !SignatureImage.IsAcceptable(req.Report.UnterschriftEinsatzleiterImage))
        return Results.BadRequest("Unterschrift ungültig oder zu groß.");
    var existing = await repo.GetOrCreateAsync(id);
    var r = req.Report;
    r.Id = existing.Id; r.OperationListId = id; r.CreatedAt = existing.CreatedAt; r.UpdatedAt = DateTime.Now;
    // Unterschriften nie stillschweigend durch "leer" ueberschreiben: Ein zweites Geraet, das den
    // Bericht vor der Unterschrift geladen hatte, wuerde sie sonst beim Speichern loeschen. Entfernt
    // wird nur auf ausdrueckliches Loeschen (Flag).
    if (string.IsNullOrEmpty(r.UnterschriftIukImage) && !req.ClearIukSignature) r.UnterschriftIukImage = existing.UnterschriftIukImage;
    if (string.IsNullOrEmpty(r.UnterschriftEinsatzleiterImage) && !req.ClearElSignature) r.UnterschriftEinsatzleiterImage = existing.UnterschriftEinsatzleiterImage;
    await repo.UpdateAsync(r);

    var oldForces = await repo.GetExternalForcesAsync(existing.Id);
    foreach (var f in oldForces) await repo.DeleteExternalForceAsync(f.Id);
    foreach (var f in req.ExternalForces ?? new())
        await repo.InsertExternalForceAsync(new OperationReportExternalForce { OperationReportId = existing.Id, Rufname = f.Rufname, Staerke = f.Staerke });

    await repo.ReplaceMittelAsync(existing.Id, (req.Mittel ?? new()).Select(m => new OperationReportMittel { Name = m.Name, Anzahl = m.Anzahl, Dauer = m.Dauer, IsCustom = m.IsCustom }));
    await repo.ReplaceVehicleStrengthsAsync(existing.Id, (req.VehicleStrengths ?? new()).Select(v => new OperationReportVehicleStrength { VehicleName = v.VehicleName, Staerke = v.Staerke }));
    return Results.Ok();
}).DisableAntiforgery(); // Einsatzbericht bewusst ohne Login (Kiosk-Wunsch)

// B8: Gesamtstaerke live neu berechnen. Nimmt die aktuellen (noch ungespeicherten) externen
// Kraefte + Fahrzeug-Staerken aus dem Body; die gescannten Einsatz-Eintraege + funcMap holt der
// Endpoint selbst aus der DB (analog report-GET). Rueckgabe { gesamt } im "F/M/Gesamt"-Format.
app.MapPost("/client-api/operation/{id:int}/report/strength", async (int id, HttpContext http, OperationListRepository opRepo, OperationEntryRepository entryRepo, OperationEntryFunctionRepository efRepo, ReportStrengthReq req) =>
{
    if (!ListGate.Allowed(http, await opRepo.GetByIdAsync(id))) return Results.NotFound();
    var entries = await entryRepo.GetByListIdAsync(id);
    var funcMap = await efRepo.GetFunctionsForEntriesAsync(entries.Select(e => e.Id).ToList());
    var gesamt = StrengthCalc.CombinedTotal(
        entries,
        funcMap,
        (req.VehicleStrengths ?? new()).Select(v => (v.VehicleName, v.Staerke)),
        (req.ExternalForces ?? new()).Select(e => e.Staerke));
    return Results.Json(new { gesamt });
}).DisableAntiforgery(); // Einsatzbericht bewusst ohne Login (Kiosk-Wunsch)

// Einsatzbericht: Bildanzahl (Nextcloud)
app.MapGet("/client-api/operation/{id:int}/report/image-count", async (int id, HttpContext http, OperationListRepository opRepo, NextcloudService nc) =>
{
    var list = await opRepo.GetByIdAsync(id);
    if (list == null || !nc.IsConfigured || !ListGate.Allowed(http, list)) return Results.Json(new { count = 0 });
    var folder = nc.BuildOperationFolder(list.AlertTime.Year, list.OperationNumber);
    var count = await nc.CountFilesAsync(folder);
    return Results.Json(new { count = count >= 0 ? count : 0 });
}).DisableAntiforgery(); // Einsatzbericht bewusst ohne Login (Kiosk-Wunsch)

// Einsatzbericht: Bilder hochladen (Nextcloud)
app.MapPost("/client-api/operation/{id:int}/report/images", async (int id, HttpRequest http, OperationListRepository opRepo, NextcloudService nc) =>
{
    var list = await opRepo.GetByIdAsync(id);
    if (list == null || !nc.IsConfigured || !ListGate.Allowed(http.HttpContext, list)) return Results.BadRequest();
    var folder = nc.BuildOperationFolder(list.AlertTime.Year, list.OperationNumber);
    var existing = await nc.GetExistingFileNamesAsync(folder);
    var form = await http.ReadFormAsync();
    int ok = 0, skipped = 0; var errors = new List<string>();
    if (form.Files.Count > UploadImages.MaxFiles) return Results.BadRequest($"Höchstens {UploadImages.MaxFiles} Bilder auf einmal.");
    foreach (var f in form.Files)
    {
        var name = string.Join("_", f.FileName.Split(Path.GetInvalidFileNameChars()));
        if (existing.Contains(name)) { skipped++; continue; }
        try
        {
            var img = await UploadImages.ReadAsync(f);
            if (img == null) { errors.Add($"{f.FileName}: kein unterstütztes Bild (JPG, PNG, GIF, WebP, HEIC; max. 20 MB)"); continue; }
            await nc.UploadAsync(folder, name, img.Value.Data, img.Value.ContentType); ok++;
        }
        catch (Exception ex) { app.Logger.LogWarning(ex, "Bild-Upload fehlgeschlagen"); errors.Add($"{f.FileName}: Hochladen fehlgeschlagen"); }
    }
    var count = await nc.CountFilesAsync(folder);
    return Results.Json(new { ok, skipped, errors, count = count >= 0 ? count : ok });
}).DisableAntiforgery(); // Einsatzbericht bewusst ohne Login (Kiosk-Wunsch)

// Einsatzbericht: vorhandene Bilder auflisten / anzeigen / loeschen (Nextcloud).
// Wie der Upload bewusst ohne Login (Kiosk-Wunsch); Dateinamen werden gegen den Ordnerinhalt geprueft.
app.MapGet("/client-api/operation/{id:int}/report/images", async (int id, HttpContext http, OperationListRepository opRepo, NextcloudService nc) =>
{
    var list = await opRepo.GetByIdAsync(id);
    if (list == null || !nc.IsConfigured || !ListGate.Allowed(http, list)) return Results.Json(Array.Empty<object>());
    var files = await nc.ListFilesAsync(nc.BuildOperationFolder(list.AlertTime.Year, list.OperationNumber));
    return Results.Json(files.Where(f => f.ContentType == null || f.ContentType.StartsWith("image/") || Regex.IsMatch(f.Name, @"\.(jpe?g|png|gif|webp|heic)$", RegexOptions.IgnoreCase))
        .Select(f => new { name = f.Name, size = f.Size }));
}).DisableAntiforgery();

app.MapGet("/client-api/operation/{id:int}/report/images/{name}", async (int id, string name, bool? thumb, HttpContext http,
    OperationListRepository opRepo, NextcloudService nc) =>
{
    var list = await opRepo.GetByIdAsync(id);
    if (list == null || !nc.IsConfigured || !IsSafeFileName(name) || !ListGate.Allowed(http, list)) return Results.NotFound();
    var folder = nc.BuildOperationFolder(list.AlertTime.Year, list.OperationNumber);
    var file = thumb == true ? await nc.PreviewAsync(folder, name, 320) : await nc.DownloadAsync(folder, name);
    if (file == null) return Results.NotFound();
    http.Response.Headers.CacheControl = "private, max-age=3600";
    return UploadImages.Serve(http, file.Value.Data, name, thumb == true);
}).DisableAntiforgery();

app.MapDelete("/client-api/operation/{id:int}/report/images/{name}", async (int id, string name, HttpContext http, OperationListRepository opRepo, NextcloudService nc) =>
{
    var list = await opRepo.GetByIdAsync(id);
    if (list == null || !nc.IsConfigured || !IsSafeFileName(name) || !ListGate.Allowed(http, list)) return Results.NotFound();
    var folder = nc.BuildOperationFolder(list.AlertTime.Year, list.OperationNumber);
    var existing = await nc.GetExistingFileNamesAsync(folder);
    if (!existing.Contains(name)) return Results.NotFound();
    return await nc.DeleteAsync(folder, name) ? Results.Ok() : Results.Problem("Löschen in Nextcloud fehlgeschlagen.");
}).DisableAntiforgery();

// Zwei Einsatzlisten zusammenlegen (Doppelalarmierung der Leitstelle): Eintraege, Bericht und
// Bilder des Quell-Einsatzes wandern in diesen Einsatz, die Quelle wird geloescht. Angemeldet.
app.MapPost("/client-api/operation/{id:int}/merge", async (int id, OperationMergeService merge, MergeRequest req) =>
{
    var result = await merge.MergeAsync(id, req.SourceId);
    return result.Error != null ? Results.BadRequest(result.Error) : Results.Json(result);
}).RequireAuthorization().DisableAntiforgery();

// Maengel-Bilder (Nextcloud: <Basis Maengel>/JJJJ/<MangelID>/). Ansehen/Hochladen wie das Melden
// (Modul "defects"), Loeschen nur Verwaltungskonten.
app.MapGet("/client-api/defects/{id:int}/images", async (int id, DefectRepository repo, NextcloudService nc) =>
{
    var d = await repo.GetByIdAsync(id);
    if (d == null || !nc.IsConfigured) return Results.Json(Array.Empty<object>());
    var files = await nc.ListFilesAsync(nc.BuildDefectFolder(d.ReportedAt.Year, d.Id));
    return Results.Json(files.Select(f => new { name = f.Name, size = f.Size }));
}).DisableAntiforgery();

app.MapGet("/client-api/defects/{id:int}/images/{name}", async (int id, string name, bool? thumb, HttpContext http, DefectRepository repo, NextcloudService nc) =>
{
    var d = await repo.GetByIdAsync(id);
    if (d == null || !nc.IsConfigured || !IsSafeFileName(name)) return Results.NotFound();
    var folder = nc.BuildDefectFolder(d.ReportedAt.Year, d.Id);
    var file = thumb == true ? await nc.PreviewAsync(folder, name, 320) : await nc.DownloadAsync(folder, name);
    if (file == null) return Results.NotFound();
    http.Response.Headers.CacheControl = "private, max-age=3600";
    return UploadImages.Serve(http, file.Value.Data, name, thumb == true);
}).DisableAntiforgery();

app.MapPost("/client-api/defects/{id:int}/images", async (int id, HttpRequest http, DefectRepository repo, NextcloudService nc) =>
{
    var d = await repo.GetByIdAsync(id);
    if (d == null || !nc.IsConfigured) return Results.BadRequest("Nextcloud ist nicht eingerichtet.");
    var folder = nc.BuildDefectFolder(d.ReportedAt.Year, d.Id);
    var existing = await nc.GetExistingFileNamesAsync(folder);
    var form = await http.ReadFormAsync();
    int ok = 0; var errors = new List<string>();
    if (form.Files.Count > UploadImages.MaxFiles) return Results.BadRequest($"Höchstens {UploadImages.MaxFiles} Bilder auf einmal.");
    foreach (var f in form.Files)
    {
        var name = string.Join("_", f.FileName.Split(Path.GetInvalidFileNameChars()));
        // Gleicher Name schon vorhanden (z. B. "image.jpg" vom Handy) -> eindeutig machen statt ueberspringen.
        if (existing.Contains(name)) name = $"{Path.GetFileNameWithoutExtension(name)}-{DateTime.Now:HHmmss}{ok}{Path.GetExtension(name)}";
        try
        {
            var img = await UploadImages.ReadAsync(f);
            if (img == null) { errors.Add($"{f.FileName}: kein unterstütztes Bild (JPG, PNG, GIF, WebP, HEIC; max. 20 MB)"); continue; }
            await nc.UploadAsync(folder, name, img.Value.Data, img.Value.ContentType); ok++; existing.Add(name);
        }
        catch (Exception ex) { app.Logger.LogWarning(ex, "Bild-Upload fehlgeschlagen"); errors.Add($"{f.FileName}: Hochladen fehlgeschlagen"); }
    }
    return Results.Json(new { ok, errors });
}).DisableAntiforgery();

app.MapDelete("/client-api/defects/{id:int}/images/{name}", async (int id, string name, DefectRepository repo, NextcloudService nc) =>
{
    var d = await repo.GetByIdAsync(id);
    if (d == null || !nc.IsConfigured || !IsSafeFileName(name)) return Results.NotFound();
    var folder = nc.BuildDefectFolder(d.ReportedAt.Year, d.Id);
    if (!(await nc.GetExistingFileNamesAsync(folder)).Contains(name)) return Results.NotFound();
    return await nc.DeleteAsync(folder, name) ? Results.Ok() : Results.Problem("Löschen in Nextcloud fehlgeschlagen.");
}).RequireAuthorization("Staff").DisableAntiforgery();

// Einsatz-Eintrag loeschen (Bearbeiten-Seite, angemeldet)
app.MapDelete("/client-api/operation/{id:int}/entry/{entryId:int}", async (int id, int entryId, OperationEntryRepository repo) =>
    await repo.DeleteFromListAsync(id, entryId) > 0 ? Results.Ok() : Results.NotFound())
    .RequireAuthorization("Staff").DisableAntiforgery();

// Mitglied fuer Einsatz-Eintrag aufloesen (danach waehlt der Client Fahrzeug + Funktionen)
// Bewusst anonym fuer Kiosk-LAN; bei oeffentlicher Erreichbarkeit absichern (DSGVO).
app.MapPost("/client-api/operation/{id:int}/resolve", async (int id, HttpContext http, NetworkAccessService access, MemberRepository memberRepo, OperationResolveRequest req) =>
{
    var input = (req.Code ?? "").Trim();
    if (input.Length == 0) return Results.Json(new { status = "notfound" });
    var o = input.LastIndexOf('('); var c = input.LastIndexOf(')');
    if (o >= 0 && c > o)
    {
        var inside = input.Substring(o + 1, c - o - 1).Trim();
        if (inside.Length > 0 && await memberRepo.GetByMemberNumberAsync(inside) != null) input = inside;
    }
    Member? member = null;
    // Dienstausweis-QR (Mitgliederbereich) wie ein Mitglieds-Code akzeptieren.
        member ??= await memberRepo.GetByCardCodeAsync(input);
        if (member == null && int.TryParse(input, out _)) member = await memberRepo.GetByMemberNumberAsync(input);
    if (member == null && access.MayLookupMembersByName(http))
    {
        var found = await memberRepo.SearchAsync(input);
        if (found.Count == 1) member = found[0];
        else if (found.Count > 1)
            return Results.Json(new { status = "choose-member", members = found.Select(m => new { id = m.Id, name = $"{m.FirstName} {m.LastName}", number = m.MemberNumber }) });
    }
    if (member == null) return Results.Json(new { status = "notfound" });
    return Results.Json(new { status = "found", member = new { id = member.Id, name = $"{member.FirstName} {member.LastName}", number = member.MemberNumber } });
}).DisableAntiforgery();

// Einsatz-Eintrag speichern (mit Fahrzeug + Funktionen)
app.MapPost("/client-api/operation/{id:int}/add", async (int id, HttpContext http, OperationListRepository repo, OperationEntryRepository entryRepo, OperationEntryFunctionRepository efRepo, MemberRepository memberRepo, VehicleRepository vehicleRepo, OperationAddRequest req) =>
{
    var list = await repo.GetByIdAsync(id);
    if (list == null || !ListGate.Allowed(http, list)) return Results.NotFound();
    // Geschlossene Listen: Nachtragen nur fuer Verwaltungskonten (analog attendance/add).
    if (list.Status != ListStatus.Open && !ListGate.MayEditClosed(http)) return Results.Forbid();
    var member = await memberRepo.GetByIdAsync(req.MemberId);
    if (member == null) return Results.Json(new { status = "notfound" });

    var entries = await entryRepo.GetByListIdAsync(id);
    if (entries.Any(e => e.NameOrId.Contains($"({member.MemberNumber})")))
        return Results.Json(new { status = "duplicate", name = $"{member.FirstName} {member.LastName}" });

    // Serverseitig pruefen, dass das Fahrzeug ueberhaupt einsatz-tauglich ist. Ein reines
    // Ausblenden im GET reicht nicht - der Endpoint ist anonym und direkt aufrufbar.
    var vehicleName = "Ohne Fahrzeug";
    if (!req.NoVehicle && req.VehicleId is int vid)
    {
        var veh = await vehicleRepo.GetByIdAsync(vid);
        if (veh != null && veh.IsActive && veh.ShowInOperations) vehicleName = veh.Name;
    }

    var entryId = await entryRepo.CreateAsync(new OperationEntry
    {
        OperationListId = id,
        NameOrId = $"{member.FirstName} {member.LastName} ({member.MemberNumber})",
        Vehicle = vehicleName,
        Function = OperationFunction.Trupp,
        WithBreathingApparatus = req.BreathingApparatus,
        EnteredAt = DateTime.Now
    });
    if (req.FunctionIds is { Count: > 0 })
        await efRepo.SetFunctionsForEntryAsync(entryId, req.FunctionIds);

    return Results.Json(new { status = "added", name = $"{member.FirstName} {member.LastName}" });
}).DisableAntiforgery();

// Aktive Fahrzeuge (öffentlich, z. B. für Mangel-Meldung)
// Nur von der Maengelliste benutzt (der Name klingt allgemeiner, als der Endpoint ist).
// Bewusst OHNE ShowInOperations-Filter: auch ein kalender-only-Fahrzeug kann Maengel haben.
app.MapGet("/client-api/vehicles-active", async (VehicleRepository repo) =>
    Results.Json((await repo.GetActiveAsync()).Select(v => new { id = v.Id, name = $"{v.Name} ({v.CallSign})" })));

// Mängelliste (öffentlich, mitgliedsnummer-basiert)
app.MapGet("/client-api/defects", async (DefectRepository repo) =>
    Results.Json((await repo.GetPagedAsync(1, 2000, null)).Select(d => new
    {
        id = d.Id, description = d.Description,
        vehicle = string.IsNullOrWhiteSpace(d.CustomVehicle) ? (d.VehicleName ?? "—") : d.CustomVehicle,
        status = d.Status.ToString(), reportedByName = d.ReportedByName, reportedAt = d.ReportedAt,
        resolvedByName = d.ResolvedByName, resolvedAt = d.ResolvedAt
    })));
app.MapPost("/client-api/defects", async (DefectRepository repo, VehicleRepository vRepo, MemberRepository mRepo, EmailSenderService email, SettingsService settings, DefectReportRequest r) =>
{
    var member = await mRepo.GetByMemberNumberAsync((r.ReporterNumber ?? "").Trim());
    if (member == null) return Results.Json(new { status = "notfound" });
    int? vehicleId = null; string? vehicleName = null; string? custom = null;
    if (!string.IsNullOrWhiteSpace(r.CustomVehicle)) custom = r.CustomVehicle.Trim();
    else if (r.VehicleId is int vid && vid > 0) { var v = await vRepo.GetByIdAsync(vid); vehicleId = vid; vehicleName = v != null ? $"{v.Name} ({v.CallSign})" : "Unbekannt"; }
    var defect = new Defect { Description = r.Description.Trim(), VehicleId = vehicleId, VehicleName = vehicleName, CustomVehicle = custom, Status = DefectStatus.Open, ReportedByMemberId = member.Id, ReportedByName = $"{member.FirstName} {member.LastName} ({member.MemberNumber})", ReportedAt = DateTime.Now };
    defect.Id = await repo.CreateAsync(defect);
    try
    {
        var recipients = settings.GetSetting(SettingKeys.NotificationDefectRecipients);
        if (!string.IsNullOrWhiteSpace(recipients))
        {
            var disp = custom ?? vehicleName ?? "—";
            await email.SendAsync(new[] { recipients }, $"Neuer Mangel: {disp} - Feuerwehr Listen",
                $"Neuer Mangel gemeldet\n\nEingetragen am: {defect.ReportedAt:dd.MM.yyyy HH:mm}\nDurch: {defect.ReportedByName}\nFahrzeug: {disp}\n\nBeschreibung:\n{defect.Description}");
        }
    }
    catch { }
    return Results.Json(new { status = "ok", id = defect.Id });
}).DisableAntiforgery();
app.MapGet("/client-api/defects/{id:int}/history", async (int id, DefectRepository repo) =>
    Results.Json((await repo.GetStatusChangesAsync(id)).Select(c => new { oldStatus = c.OldStatus.ToString(), newStatus = c.NewStatus.ToString(), changedByName = c.ChangedByName, changedAt = c.ChangedAt, comment = c.Comment })));
// Statusaenderung wie das MELDEN bewusst ohne Anmeldung (Kiosk/Geraetewart-Flow): Der
// Bearbeiter identifiziert sich per Mitgliedsnummer, die zu einem gueltigen Mitglied
// aufloesen MUSS -> "bearbeitet durch"-Nachweis. (Frueher RequireAuthorization; das hat den
// Geraetewart am PC ohne Login blockiert -> 401/"Speichern fehlgeschlagen".)
app.MapPost("/client-api/defects/{id:int}/status", async (int id, DefectRepository repo, MemberRepository mRepo, PushService push, DefectStatusRequest r) =>
{
    var d = await repo.GetByIdAsync(id); if (d == null) return Results.NotFound();
    if (!Enum.TryParse<DefectStatus>(r.NewStatus, out var ns) || !Enum.IsDefined(ns) || ns == d.Status) return Results.BadRequest();
    var member = await mRepo.GetByMemberNumberAsync((r.MemberNumber ?? "").Trim());
    if (member == null) return Results.Json(new { status = "notfound" });
    var disp = $"{member.FirstName} {member.LastName} ({member.MemberNumber})";
    await repo.AddStatusChangeAsync(new DefectStatusChange { DefectId = id, OldStatus = d.Status, NewStatus = ns, ChangedByName = disp, ChangedAt = DateTime.Now, Comment = string.IsNullOrWhiteSpace(r.Comment) ? null : r.Comment.Trim() });
    d.Status = ns;
    if (ns == DefectStatus.Done) { d.ResolvedAt = DateTime.Now; d.ResolvedByMemberId = member.Id; d.ResolvedByName = disp; }
    else { d.ResolvedAt = null; d.ResolvedByMemberId = null; d.ResolvedByName = null; } // Wiedereroeffnet
    await repo.UpdateAsync(d);
    // Push an die meldende Person (nicht an sich selbst).
    if (d.ReportedByMemberId is int reporter && reporter != member.Id)
    {
        var label = ns switch { DefectStatus.Done => "erledigt", DefectStatus.InProgress => "in Arbeit", _ => "offen" };
        await push.SendToMemberAsync(reporter, $"Mangel {label}: {d.VehicleName ?? d.CustomVehicle}",
            string.IsNullOrWhiteSpace(r.Comment) ? d.Description : $"Notiz: {r.Comment.Trim()}", "/mein/maengel");
    }
    return Results.Json(new { status = "ok" });
}).DisableAntiforgery();

// Notiz zu einem Mangel ohne Statuswechsel (Verlaufseintrag mit gleichem Status).
app.MapPost("/client-api/defects/{id:int}/note", async (int id, DefectRepository repo, MemberRepository mRepo, PushService push, DefectStatusRequest r) =>
{
    var d = await repo.GetByIdAsync(id); if (d == null) return Results.NotFound();
    if (string.IsNullOrWhiteSpace(r.Comment)) return Results.BadRequest();
    var member = await mRepo.GetByMemberNumberAsync((r.MemberNumber ?? "").Trim());
    if (member == null) return Results.Json(new { status = "notfound" });
    await repo.AddStatusChangeAsync(new DefectStatusChange { DefectId = id, OldStatus = d.Status, NewStatus = d.Status,
        ChangedByName = $"{member.FirstName} {member.LastName} ({member.MemberNumber})", ChangedAt = DateTime.Now, Comment = r.Comment.Trim() });
    if (d.ReportedByMemberId is int reporter && reporter != member.Id)
        await push.SendToMemberAsync(reporter, $"Neue Notiz zu deinem Mangel: {d.VehicleName ?? d.CustomVehicle}", r.Comment.Trim(), "/mein/maengel");
    return Results.Json(new { status = "ok" });
}).DisableAntiforgery();

// B18: Mitglieder-Namenssuche fuer den Maengel-Flow (Melden UND Status). Das Melden ist bewusst
// anonym (Kiosk, keine Anmeldung), daher ist auch diese Suche anonym - analog zur bestehenden
// anonymen Mitglieds-Aufloesung (z. B. /client-api/operation/{id}/resolve). Es werden nur wenige
// Treffer (max 8) mit begrenzten Feldern (id, name, number) zurueckgegeben.
app.MapGet("/client-api/members/search", async (HttpContext http, NetworkAccessService access, MemberRepository repo, string? q) =>
{
    var term = (q ?? "").Trim();
    // Anonyme Besucher von aussen: keine Namenssuche (sonst Mitgliederliste abfragbar).
    if (term.Length < 2 || !access.MayLookupMembersByName(http)) return Results.Json(Array.Empty<object>());
    var found = await repo.SearchAsync(term, 8);
    return Results.Json(found.Select(m => new { id = m.Id, name = $"{m.FirstName} {m.LastName}", number = m.MemberNumber }));
}).DisableAntiforgery();

// Brandsicherheitswache: Detail (öffentlich) + Registrieren/Austragen/Abschließen
app.MapGet("/client-api/firesafetywatch/{id:int}", async (int id, HttpContext http, FireSafetyWatchRepository repo, FireSafetyWatchRequirementRepository reqRepo, FireSafetyWatchEntryRepository entryRepo) =>
    await FswDetailAsync(await VisibleWatchAsync(http, await repo.GetByIdAsync(id)), reqRepo, entryRepo));

// Direktlink /wache/{guid}: gleiche Daten, aber ueber die nicht erratbare PublicId. Eigenes
// Modul (firesafety-link), damit Konten NUR per Link an Wachen kommen - nicht per Id/Liste.
app.MapGet("/client-api/firesafetywatch-link/{publicId}", async (string publicId, HttpContext http, FireSafetyWatchRepository repo, FireSafetyWatchRequirementRepository reqRepo, FireSafetyWatchEntryRepository entryRepo) =>
    await FswDetailAsync(await VisibleWatchAsync(http, await repo.GetByPublicIdAsync(publicId)), reqRepo, entryRepo));

app.MapPost("/client-api/firesafetywatch-link/{publicId}/register", async (string publicId, HttpContext http, FireSafetyWatchRepository watchRepo, FireSafetyWatchRequirementRepository reqRepo, FireSafetyWatchEntryRepository entryRepo, MemberRepository memberRepo, FswRegisterRequest req) =>
    await FswRegisterAsync(await watchRepo.GetByPublicIdAsync(publicId), http, reqRepo, entryRepo, memberRepo, req)).DisableAntiforgery();

app.MapPost("/client-api/firesafetywatch/{id:int}/register", async (int id, HttpContext http, FireSafetyWatchRepository watchRepo, FireSafetyWatchRequirementRepository reqRepo, FireSafetyWatchEntryRepository entryRepo, MemberRepository memberRepo, FswRegisterRequest req) =>
    await FswRegisterAsync(await watchRepo.GetByIdAsync(id), http, reqRepo, entryRepo, memberRepo, req)).DisableAntiforgery();

app.MapDelete("/client-api/firesafetywatch/{id:int}/entry/{entryId:int}", async (int id, int entryId, FireSafetyWatchEntryRepository entryRepo) =>
    await entryRepo.DeleteFromWatchAsync(id, entryId) > 0 ? Results.Ok() : Results.NotFound())
    .RequireAuthorization("Admin").DisableAntiforgery();

app.MapPost("/client-api/firesafetywatch/{id:int}/close", async (int id, FireSafetyWatchRepository repo, ListNotificationService notif) =>
{
    var w = await repo.GetByIdAsync(id); if (w == null) return Results.NotFound();
    w.Status = ListStatus.Closed; w.ClosedAt = DateTime.Now;
    await repo.UpdateAsync(w);
    await notif.NotifyFireSafetyWatchClosedAsync(w);
    return Results.Ok();
}).RequireAuthorization().DisableAntiforgery();

admin.MapPost("/firesafetywatches", async (FireSafetyWatchRepository repo, VehicleRepository vehicleRepo, CalendarService calendar, FswCreateRequest r) =>
{
    // Name/Ort ohne Null-Check zu trimmen wuerde bei leerem Body eine 500 werfen statt 400.
    if (string.IsNullOrWhiteSpace(r.Name) || string.IsNullOrWhiteSpace(r.Location)) return Results.BadRequest();

    // Ende: entweder angegeben oder Standarddauer ab Beginn.
    var end = r.EventEndTime is DateTime e && e > r.EventTime
        ? e
        : r.EventTime.AddHours(calendar.GetWatchDefaultHours());

    var watch = new FireSafetyWatch
    {
        Name = r.Name.Trim(),
        Location = r.Location.Trim(),
        EventDateTime = r.EventTime,
        EndDateTime = end,
        Status = ListStatus.Open
    };
    // Nur einsatz-taugliche Fahrzeuge zulassen; unbekannte/kalender-only werden zu "ohne Fahrzeug".
    var allowedVehicleIds = (await vehicleRepo.GetForOperationsAsync()).Select(v => v.Id).ToHashSet();
    // Keine Funktion gewaehlt (FunctionDefId = 0) ist erlaubt -> Anzeige faellt auf "Trupp" zurueck.
    var reqs = (r.Requirements ?? new()).Where(x => x.Amount > 0)
        .Select(x => new FireSafetyWatchRequirement
        {
            FunctionDefId = x.FunctionDefId,
            Amount = x.Amount,
            VehicleId = x.VehicleId is int vid && allowedVehicleIds.Contains(vid) ? vid : null
        }).ToList();
    if (reqs.Count == 0) return Results.BadRequest();

    // Gegenrichtung: ein im Kalender bereits gebuchtes Fahrzeug blockiert die Wache.
    var vehicleIds = reqs.Where(x => x.VehicleId.HasValue).Select(x => x.VehicleId!.Value).ToList();
    if (vehicleIds.Count > 0)
    {
        var conflicts = await calendar.GetWatchVehicleConflictsAsync(vehicleIds, r.EventTime, end);
        if (conflicts.Count > 0)
        {
            return Results.Json(new
            {
                status = "conflict",
                conflicts = conflicts.Select(c => new { resource = c.ResourceName, title = c.ConflictTitle, start = c.Start, end = c.End })
            }, statusCode: StatusCodes.Status409Conflict);
        }
    }

    await repo.InsertFireSafetyWatchWithRequirements(watch, reqs);
    return Results.Ok();
});

// ===================== Kalender =====================
// Lesen ist bewusst anonym (wie die uebrigen Listen, Kiosk-Betrieb). Buchen ebenfalls,
// aber mit Pflicht-Identifikation (Name oder Mitgliedsnummer) - analog "Mangel melden".
// Aendern/Stornieren/Loeschen verlangt Login, genau wie beim Loeschen von Listeneintraegen.

app.MapGet("/client-api/calendar", async (DateTime? from, DateTime? to, HttpContext http, UserAccessService ua,
    CalendarRepository repo, FireSafetyWatchRepository fswRepo, ScheduledListRepository schedRepo, CalendarService svc) =>
{
    var viewer = ua.Get(http);
    var start = (from ?? DateTime.Now.Date.AddDays(-31));
    var end = (to ?? start.AddMonths(2));
    if (end <= start) end = start.AddMonths(1);

    // Fuehrungskreis-Sitzungen sieht nur, wer den Kreis sehen darf (klein sieht klein + gross).
    // Mitglieder: Termine mit Einheitenzuordnung nur fuer die eigene Einheit (ohne Zuordnung: alle).
    // Mit Benutzer/Admin verknuepfte Mitglieder sehen - wie im Benutzer-Login - alle Einheiten.
    HashSet<int>? myUnits = null;
    if (viewer is { IsMember: true, IsStaff: false, MemberId: int myId })
    {
        var memberRepo = http.RequestServices.GetRequiredService<MemberRepository>();
        myUnits = (await memberRepo.GetUnitsForMemberAsync(myId)).ToHashSet();
        if ((await memberRepo.GetByIdAsync(myId))?.UnitNumber is int pu) myUnits.Add(pu);
    }
    var events = (await repo.GetEventsInRangeAsync(start, end))
        .Where(e => e.Type != CalendarEventType.Fuehrungskreis || (viewer?.CanSeeCircle(LeadershipService.CircleOf(e)) ?? false))
        .Where(e => myUnits == null || e.UnitNumber is not int u || myUnits.Contains(u))
        .ToList();
    var resources = await repo.GetResourcesForEventsAsync(events.Select(e => e.Id).ToList());

    var items = new List<object>();

    foreach (var e in events)
    {
        var res = resources.Where(r => r.CalendarEventId == e.Id).ToList();
        items.Add(new
        {
            id = e.Id,
            kind = e.Type switch
            {
                CalendarEventType.Dienst => "dienst",
                CalendarEventType.Fahrzeugbuchung => "fahrzeug",
                CalendarEventType.Raumbuchung => "raum",
                CalendarEventType.Fuehrungskreis => "fuehrungskreis",
                _ => "veranstaltung"
            },
            title = e.Title,
            location = e.Location,
            start = e.StartTime,
            end = e.EndTime,
            allDay = e.IsAllDay,
            status = e.Status.ToString(),
            requestedBy = e.RequestedBy,
            unitNumber = e.UnitNumber,
            seriesId = e.SeriesId,
            attendanceListId = e.AttendanceListId,
            pendingApprovals = res.Count(r => r.Status == CalendarResourceStatus.Angefragt),
            leadershipCircle = e.LeadershipCircle,
            href = e.Type == CalendarEventType.Fuehrungskreis ? $"/fuehrungskreis/termin/{e.Id}"
                : e.AttendanceListId is int alid ? $"/attendance/{alid}" : null
        });
    }

    // Brandsicherheitswachen werden projiziert, nicht dupliziert. Ohne hinterlegtes Ende
    // (Altdaten) gilt die einstellbare Standarddauer.
    var watchDefaultHours = svc.GetWatchDefaultHours();
    foreach (var w in await fswRepo.GetInRangeAsync(start, end))
    {
        items.Add(new
        {
            id = w.Id,
            kind = "wache",
            title = w.Name,
            location = w.Location,
            start = w.EventDateTime,
            end = w.EndDateTime ?? w.EventDateTime.AddHours(watchDefaultHours),
            allDay = false,
            status = w.Status == ListStatus.Open ? "Offen" : "Abgeschlossen",
            requestedBy = (string?)null,
            unitNumber = (int?)null,
            seriesId = (int?)null,
            attendanceListId = (int?)null,
            pendingApprovals = 0,
            href = $"/firesafetywatches/{w.Id}"
        });
    }

    // Geplante Listen als Termin mit anzeigen (noch nicht geoeffnete Anwesenheits-/Einsatzlisten).
    foreach (var s in (await schedRepo.GetPendingAsync()).Where(s => s.ScheduledEventTime >= start && s.ScheduledEventTime < end))
    {
        items.Add(new
        {
            id = s.Id,
            kind = "geplant",
            title = s.Title,
            location = (string?)null,
            start = s.ScheduledEventTime,
            end = s.ScheduledEventTime.AddHours(2),
            allDay = false,
            status = "Geplant",
            requestedBy = (string?)null,
            unitNumber = s.UnitNumber,
            seriesId = (int?)null,
            attendanceListId = (int?)null,
            pendingApprovals = 0,
            href = (string?)null
        });
    }

    // Serverzeit mitliefern: die Uhr alter iPads ist unzuverlaessig, "heute" muss vom Server kommen.
    return Results.Json(new { serverTime = DateTime.Now, from = start, to = end, items });
});

// Vorlauf, mit dem die Anwesenheitsliste eines Diensts geoeffnet wird.
static int DienstLeadMinutes(SettingsService settings)
{
    var raw = settings.GetSetting(SettingKeys.CalendarDienstLeadMinutes);
    return int.TryParse(raw, out var m) && m >= 0 ? m : 30;
}

// Einzelner Termin mit allen Angaben - fuer das Detail-Fenster im Kalender.
app.MapGet("/client-api/calendar/events/{id:int}", async (int id, HttpContext http, UserAccessService ua, CalendarRepository repo,
    VehicleRepository vRepo, RoomRepository rRepo, SettingsService settings) =>
{
    var e = await repo.GetEventAsync(id);
    if (e == null) return Results.NotFound();
    if (e.Type == CalendarEventType.Fuehrungskreis && !(ua.Get(http)?.CanSeeCircle(LeadershipService.CircleOf(e)) ?? false))
        return Results.NotFound();
    var res = await repo.GetResourcesForEventAsync(id);

    var resources = new List<object>();
    foreach (var r in res)
    {
        var name = r.ResourceKind == CalendarResourceKind.Vehicle
            ? (await vRepo.GetByIdAsync(r.ResourceId))?.Name ?? $"Fahrzeug #{r.ResourceId}"
            : (await rRepo.GetByIdAsync(r.ResourceId))?.Name ?? $"Raum #{r.ResourceId}";
        resources.Add(new
        {
            kind = r.ResourceKind == CalendarResourceKind.Vehicle ? "Fahrzeug" : "Raum",
            name,
            status = r.Status.ToString(),
            approvedBy = r.ApprovedBy,
            approvedAt = r.ApprovedAt,
            comment = r.DecisionComment
        });
    }

    return Results.Json(new
    {
        id = e.Id,
        type = e.Type.ToString(),
        title = e.Title,
        description = e.Description,
        location = e.Location,
        start = e.StartTime,
        end = e.EndTime,
        allDay = e.IsAllDay,
        status = e.Status.ToString(),
        requestedBy = e.RequestedBy,
        requestedByEmail = e.RequestedByEmail,
        unitNumber = e.UnitNumber,
        unitLabel = e.UnitNumber is int un ? settings.GetUnitLabel(un) : null,
        seriesId = e.SeriesId,
        isSeriesException = e.IsSeriesException,
        attendanceListId = e.AttendanceListId,
        createdAt = e.CreatedAt,
        resources
    });
});

// Buchbare Ressourcen fuer das Buchungsformular (anonym, damit auch ohne Login buchbar).
app.MapGet("/client-api/calendar/resources", async (VehicleRepository vRepo, RoomRepository rRepo) =>
{
    var vehicles = await vRepo.GetBookableAsync();
    var rooms = await rRepo.GetActiveAsync();
    return Results.Json(new
    {
        vehicles = vehicles.Select(v => new { id = v.Id, name = v.Name, callSign = v.CallSign, requiresApproval = v.RequiresApproval }),
        rooms = rooms.Select(r => new { id = r.Id, name = r.Name, capacity = r.Capacity, requiresApproval = r.RequiresApproval })
    });
});

// Belegungen im Zeitraum - fuer die Verfuegbarkeitsanzeige im Buchungsdialog.
app.MapGet("/client-api/calendar/availability", async (DateTime from, DateTime to, CalendarRepository repo, CalendarService svc) =>
{
    var rows = await repo.GetBookingsInRangeAsync(from, to);
    var result = new List<object>();
    foreach (var (r, e) in rows)
    {
        result.Add(new
        {
            kind = r.ResourceKind.ToString(),
            resourceId = r.ResourceId,
            start = e.StartTime,
            end = e.EndTime,
            title = e.Title,
            status = r.Status.ToString()
        });
    }
    return Results.Json(result);
});

app.MapPost("/client-api/calendar/events", async (HttpContext http, CalendarEventRequest r, CalendarService svc, MemberRepository memberRepo,
    SettingsService settings, UserAccessService ua, LeadershipService leadership, CalendarRepository calRepo) =>
{
    var viewer = ua.Get(http);
    var type = Enum.TryParse<CalendarEventType>(r.Type, true, out var parsedType) ? parsedType : CalendarEventType.Veranstaltung;
    // Mitglieder ohne verknuepften Benutzer: nur ansehen, nichts eintragen. Ausnahme: Sitzungen des
    // eigenen Fuehrungskreises (Berechtigung wird unten geprueft).
    if (viewer is { IsMember: true, IsStaff: false } && type != CalendarEventType.Fuehrungskreis)
        return Results.Json(new { status = "invalid", message = "Termine können nur Benutzer anlegen." }, statusCode: 403);
    int? circle = null;
    if (type == CalendarEventType.Fuehrungskreis)
    {
        // Sitzungen legt nur an, wer den Kreis selbst sieht.
        circle = LeadershipCircles.IsValid(r.LeadershipCircle ?? 0) ? r.LeadershipCircle : LeadershipCircles.Large;
        if (viewer == null || !viewer.CanSeeCircle(circle!.Value))
            return Results.Json(new { status = "invalid", message = "Keine Berechtigung für Sitzungen dieses Führungskreises." });
    }

    // Identifikation ist Pflicht - entweder ein aufloesbares Mitglied oder ein Freitext-Name.
    // Angemeldete Mitglieder werden automatisch eingetragen.
    var who = (r.RequestedBy ?? "").Trim();
    if (string.IsNullOrWhiteSpace(who) && viewer is { IsMember: true, MemberId: int selfId }
        && await memberRepo.GetByIdAsync(selfId) is Member self)
        who = self.MemberNumber;
    if (string.IsNullOrWhiteSpace(who) && viewer != null)
        who = http.User.Identity?.Name ?? "";
    if (string.IsNullOrWhiteSpace(who))
        return Results.Json(new { status = "invalid", message = "Bitte Name oder Mitgliedsnummer angeben." });

    int? memberId = null;
    if (int.TryParse(who, out _))
    {
        var m = await memberRepo.GetByMemberNumberAsync(who);
        if (m != null) { memberId = m.Id; who = $"{m.FirstName} {m.LastName} ({m.MemberNumber})"; }
    }

    var ev = new CalendarEvent
    {
        Type = type,
        LeadershipCircle = circle,
        Title = (r.Title ?? "").Trim(),
        Description = string.IsNullOrWhiteSpace(r.Description) ? null : r.Description.Trim(),
        Location = string.IsNullOrWhiteSpace(r.Location) ? null : r.Location.Trim(),
        StartTime = r.Start,
        EndTime = r.End,
        IsAllDay = r.AllDay,
        UnitNumber = r.UnitNumber is int u && u >= 1 && u <= 9 ? u : null,
        RequestedBy = who,
        RequestedByEmail = string.IsNullOrWhiteSpace(r.RequestedByEmail) ? null : r.RequestedByEmail.Trim(),
        MemberId = memberId,
        // Ohne Angabe gilt der eingestellte Vorlauf (Standard 30 Minuten).
        MinutesBeforeEvent = r.MinutesBeforeEvent is int mb && mb >= 0 ? mb : DienstLeadMinutes(settings)
    };

    var resources = new List<(CalendarResourceKind, int)>();
    foreach (var id in r.VehicleIds ?? new()) resources.Add((CalendarResourceKind.Vehicle, id));
    foreach (var id in r.RoomIds ?? new()) resources.Add((CalendarResourceKind.Room, id));

    var result = await svc.CreateEventAsync(ev, resources);
    // Sitzung -> Protokoll gleich anlegen, damit es vorbereitet werden kann.
    if (result.Outcome == CalendarBookingOutcome.Created && type == CalendarEventType.Fuehrungskreis
        && result.EventId is int newId && await calRepo.GetEventAsync(newId) is CalendarEvent created)
    {
        var protocol = await leadership.EnsureProtocolAsync(created);
        if (r.KeeperMemberId is int keeper)
        {
            protocol.KeeperMemberId = keeper;
            await http.RequestServices.GetRequiredService<LeadershipRepository>().UpdateProtocolAsync(protocol);
        }
    }
    return result.Outcome switch
    {
        CalendarBookingOutcome.Created => Results.Json(new
        {
            status = "ok",
            id = result.EventId,
            approvalRequired = result.ApprovalRequired,
            mailSent = result.MailSent,
            message = result.Message
        }),
        CalendarBookingOutcome.Conflict => Results.Json(new
        {
            status = "conflict",
            conflicts = result.Conflicts.Select(c => new { resource = c.ResourceName, title = c.ConflictTitle, start = c.Start, end = c.End })
        }),
        CalendarBookingOutcome.ResourceNotFound => Results.Json(new { status = "notfound", message = result.Message }),
        _ => Results.Json(new { status = "invalid", message = result.Message })
    };
}).DisableAntiforgery();

// Stornieren/Loeschen: angemeldet (anonym anlegen ja, fremde Termine entfernen nein).
listMgmt.MapPost("/calendar/events/{id:int}/cancel", async (int id, HttpContext http, UserAccessService ua, CalendarRepository repo) =>
{
    var e = await repo.GetEventAsync(id); if (e == null) return Results.NotFound();
    if (!CanEditCalendarEvent(ua.Get(http), e)) return Results.Forbid();
    e.Status = CalendarEventStatus.Storniert;
    // Als Ausnahme markieren, damit die Serien-Materialisierung den Termin nicht neu erzeugt.
    if (e.SeriesId != null) e.IsSeriesException = true;
    await repo.UpdateEventAsync(e);
    return Results.Ok();
});

listMgmt.MapPut("/calendar/events/{id:int}", async (int id, HttpContext http, UserAccessService ua, LeadershipService leadership,
    CalendarEventRequest r, CalendarRepository repo) =>
{
    var e = await repo.GetEventAsync(id); if (e == null) return Results.NotFound();
    if (!CanEditCalendarEvent(ua.Get(http), e)) return Results.Forbid();
    if (e.Type == CalendarEventType.Fuehrungskreis && LeadershipCircles.IsValid(r.LeadershipCircle ?? 0)
        && ua.Get(http)!.CanSeeCircle(r.LeadershipCircle!.Value))
        e.LeadershipCircle = r.LeadershipCircle;
    if (!string.IsNullOrWhiteSpace(r.Title)) e.Title = r.Title.Trim();
    e.Description = string.IsNullOrWhiteSpace(r.Description) ? null : r.Description.Trim();
    e.Location = string.IsNullOrWhiteSpace(r.Location) ? null : r.Location.Trim();
    if (r.End > r.Start) { e.StartTime = r.Start; e.EndTime = r.End; }
    e.IsAllDay = r.AllDay;
    e.UnitNumber = r.UnitNumber is int u && u >= 1 && u <= 9 ? u : null;
    if (r.MinutesBeforeEvent is int mbe && mbe >= 0) e.MinutesBeforeEvent = mbe;
    // Einzeln geaendert -> Serien-Materialisierung fasst diesen Termin nicht mehr an.
    if (e.SeriesId != null) e.IsSeriesException = true;
    await repo.UpdateEventAsync(e);
    if (e.Type == CalendarEventType.Fuehrungskreis) await leadership.EnsureProtocolAsync(e);
    return Results.Ok();
});

admin.MapDelete("/calendar/events/{id:int}", async (int id, CalendarRepository repo) =>
{
    await repo.DeleteEventAsync(id); return Results.Ok();
});

// Dienst -> Anwesenheitsliste sofort anlegen (sonst macht es der Hintergrunddienst kurz vorher).
listMgmt.MapPost("/calendar/events/{id:int}/create-attendance", async (int id, HttpContext http, UserAccessService ua, CalendarRepository repo, AttendanceListRepository listRepo, SettingsService settings) =>
{
    var e = await repo.GetEventAsync(id); if (e == null) return Results.NotFound();
    // Sitzungen bekommen ihre Anwesenheit im Protokoll; Mitglieder legen keine Listen an.
    if (e.Type == CalendarEventType.Fuehrungskreis || ua.Get(http)?.IsMember == true) return Results.Forbid();
    if (e.AttendanceListId is int existing) return Results.Json(new { status = "exists", id = existing });

    var listId = await listRepo.CreateAsync(new AttendanceList
    {
        Title = e.Title,
        Unit = e.UnitNumber is int un ? settings.GetUnitLabel(un) : "Allgemein",
        // Unit und Description sind in der DB NOT NULL - null wuerde die Zeile ablehnen.
        Description = e.Description ?? string.Empty,
        UnitNumber = e.UnitNumber,
        Status = ListStatus.Open,
        CreatedAt = DateTime.Now
    });
    e.AttendanceListId = listId;
    await repo.UpdateEventAsync(e);
    return Results.Json(new { status = "ok", id = listId });
});

// --- Serien (angemeldet: organisatorische Planung) ---
listMgmt.MapGet("/calendar/series", async (CalendarRepository repo) =>
    Results.Json((await repo.GetAllSeriesAsync()).Select(s => new
    {
        id = s.Id, title = s.Title, type = s.Type.ToString(), frequency = s.Frequency.ToString(),
        weekdayMask = s.WeekdayMask, dayOfMonth = s.DayOfMonth, startMinuteOfDay = s.StartMinuteOfDay,
        durationMinutes = s.DurationMinutes, seriesStart = s.SeriesStart, seriesEnd = s.SeriesEnd,
        unitNumber = s.UnitNumber, isActive = s.IsActive
    })));

listMgmt.MapPost("/calendar/series", async (CalendarSeriesRequest r, CalendarRepository repo, CalendarService svc, SettingsService settings) =>
{
    if (string.IsNullOrWhiteSpace(r.Title)) return Results.BadRequest();
    // Sitzungen des Fuehrungskreises werden einzeln angelegt (eigenes Protokoll je Termin).
    if (string.Equals(r.Type, nameof(CalendarEventType.Fuehrungskreis), StringComparison.OrdinalIgnoreCase)) return Results.BadRequest();
    var s = new CalendarEventSeries
    {
        Type = Enum.TryParse<CalendarEventType>(r.Type, true, out var t) ? t : CalendarEventType.Dienst,
        Title = r.Title.Trim(),
        Description = string.IsNullOrWhiteSpace(r.Description) ? null : r.Description.Trim(),
        Location = string.IsNullOrWhiteSpace(r.Location) ? null : r.Location.Trim(),
        UnitNumber = r.UnitNumber is int u && u >= 1 && u <= 9 ? u : null,
        Frequency = Enum.TryParse<CalendarFrequency>(r.Frequency, true, out var f) ? f : CalendarFrequency.Woechentlich,
        WeekdayMask = r.WeekdayMask,
        DayOfMonth = r.DayOfMonth,
        StartMinuteOfDay = Math.Clamp(r.StartMinuteOfDay, 0, 24 * 60 - 1),
        DurationMinutes = r.DurationMinutes > 0 ? r.DurationMinutes : 120,
        SeriesStart = r.SeriesStart,
        SeriesEnd = r.SeriesEnd,
        MinutesBeforeEvent = r.MinutesBeforeEvent is int mb && mb >= 0 ? mb : DienstLeadMinutes(settings),
        RequestedBy = string.IsNullOrWhiteSpace(r.RequestedBy) ? "Planung" : r.RequestedBy.Trim(),
        IsActive = true,
        CreatedAt = DateTime.Now
    };
    var id = await repo.InsertSeriesAsync(s);
    s.Id = id;
    var created = await svc.MaterializeSeriesAsync(s, DateTime.Now.Date, DateTime.Now.AddMonths(12));
    return Results.Json(new { id, created });
});

listMgmt.MapPut("/calendar/series/{id:int}", async (int id, CalendarSeriesRequest r, CalendarRepository repo, CalendarService svc) =>
{
    var s = await repo.GetSeriesAsync(id); if (s == null) return Results.NotFound();
    if (!string.IsNullOrWhiteSpace(r.Title)) s.Title = r.Title.Trim();
    s.Description = string.IsNullOrWhiteSpace(r.Description) ? null : r.Description.Trim();
    s.Location = string.IsNullOrWhiteSpace(r.Location) ? null : r.Location.Trim();
    s.UnitNumber = r.UnitNumber is int u && u >= 1 && u <= 9 ? u : null;
    if (Enum.TryParse<CalendarFrequency>(r.Frequency, true, out var f)) s.Frequency = f;
    s.WeekdayMask = r.WeekdayMask;
    s.DayOfMonth = r.DayOfMonth;
    s.StartMinuteOfDay = Math.Clamp(r.StartMinuteOfDay, 0, 24 * 60 - 1);
    if (r.DurationMinutes > 0) s.DurationMinutes = r.DurationMinutes;
    s.SeriesStart = r.SeriesStart;
    s.SeriesEnd = r.SeriesEnd;
    if (r.MinutesBeforeEvent is int mb && mb >= 0) s.MinutesBeforeEvent = mb;
    await repo.UpdateSeriesAsync(s);

    // Kuenftige Termine neu aufbauen - Ausnahmen bleiben dabei unangetastet.
    await repo.DeleteFutureSeriesEventsAsync(id, DateTime.Now.Date);
    var created = await svc.MaterializeSeriesAsync(s, DateTime.Now.Date, DateTime.Now.AddMonths(12));
    return Results.Json(new { created });
});

listMgmt.MapDelete("/calendar/series/{id:int}", async (int id, CalendarRepository repo) =>
{
    var s = await repo.GetSeriesAsync(id); if (s == null) return Results.NotFound();
    s.IsActive = false;
    s.SeriesEnd = DateTime.Now;
    await repo.UpdateSeriesAsync(s);
    // Nur kuenftige, nicht individuell geaenderte Termine entfernen; Vergangenheit bleibt.
    await repo.DeleteFutureSeriesEventsAsync(id, DateTime.Now.Date);
    return Results.Ok();
});

// --- Freigabe per Einmal-Link ---
// GET liest NUR. Ein mutierender GET wuerde von Mail-Scannern und Browser-Prefetch
// automatisch ausgeloest und damit ungewollt freigeben.
app.MapGet("/client-api/approve/{token}", async (string token, CalendarService svc) =>
{
    var (outcome, row, ev, name) = await svc.LoadApprovalAsync(token);
    if (outcome == ApprovalOutcome.UnknownToken || row == null || ev == null)
        return Results.Json(new { status = "unknown" });

    return Results.Json(new
    {
        status = outcome switch
        {
            ApprovalOutcome.Ok => "open",
            ApprovalOutcome.AlreadyDecided => "decided",
            ApprovalOutcome.Expired => "expired",
            _ => "unknown"
        },
        resource = name,
        kind = row.ResourceKind.ToString(),
        title = ev.Title,
        description = ev.Description,
        location = ev.Location,
        start = ev.StartTime,
        end = ev.EndTime,
        requestedBy = ev.RequestedBy,
        decision = row.Status.ToString(),
        decidedBy = row.ApprovedBy,
        decidedAt = row.ApprovedAt,
        comment = row.DecisionComment
    });
});

app.MapPost("/client-api/approve/{token}", async (string token, ApprovalDecisionRequest r, CalendarService svc) =>
{
    var outcome = await svc.DecideAsync(token, r.Approve, r.DecidedBy ?? "", r.Comment);
    return Results.Json(new
    {
        status = outcome switch
        {
            ApprovalOutcome.Ok => "ok",
            ApprovalOutcome.AlreadyDecided => "decided",
            ApprovalOutcome.Expired => "expired",
            _ => "unknown"
        }
    });
}).DisableAntiforgery();

// Brandsicherheitswache zum Bearbeiten laden (Rohdaten inkl. FunctionDefId und Belegung).
admin.MapGet("/firesafetywatches/{id:int}", async (int id, FireSafetyWatchRepository repo,
    FireSafetyWatchRequirementRepository reqRepo, FireSafetyWatchEntryRepository entryRepo) =>
{
    var w = await repo.GetByIdAsync(id);
    if (w == null) return Results.NotFound();
    var reqs = await reqRepo.GetByWatchIdAsync(id);
    var counts = await entryRepo.GetEntryCountsByRequirementAsync(id);

    return Results.Json(new
    {
        id = w.Id,
        name = w.Name,
        location = w.Location,
        eventTime = w.EventDateTime,
        eventEndTime = w.EndDateTime,
        isOpen = w.Status == ListStatus.Open,
        requirements = reqs.Select(r => new
        {
            id = r.Id,
            functionDefId = r.FunctionDefId,
            amount = r.Amount,
            vehicleId = r.VehicleId,
            // Wie viele Personen haengen an dieser Anforderung? Entscheidet, ob sie
            // gefahrlos entfernt werden kann.
            assigned = counts.TryGetValue(r.Id, out var c) ? c : 0
        })
    });
});

// Brandsicherheitswache aendern.
admin.MapPut("/firesafetywatches/{id:int}", async (int id, FswUpdateRequest r,
    FireSafetyWatchRepository repo, FireSafetyWatchRequirementRepository reqRepo,
    VehicleRepository vehicleRepo, CalendarService calendar) =>
{
    if (string.IsNullOrWhiteSpace(r.Name) || string.IsNullOrWhiteSpace(r.Location)) return Results.BadRequest();
    var w = await repo.GetByIdAsync(id);
    if (w == null) return Results.NotFound();

    var end = r.EventEndTime is DateTime e && e > r.EventTime
        ? e
        : r.EventTime.AddHours(calendar.GetWatchDefaultHours());

    var allowedVehicleIds = (await vehicleRepo.GetForOperationsAsync()).Select(v => v.Id).ToHashSet();
    var incoming = (r.Requirements ?? new()).Where(x => x.Amount > 0).ToList();
    if (incoming.Count == 0) return Results.BadRequest();

    // Gegenrichtung wie beim Anlegen: die Fahrzeuge duerfen im neuen Zeitraum nicht
    // bereits im Kalender gebucht sein.
    var vehicleIds = incoming.Where(x => x.VehicleId is int v && allowedVehicleIds.Contains(v))
        .Select(x => x.VehicleId!.Value).Distinct().ToList();
    if (vehicleIds.Count > 0)
    {
        var conflicts = await calendar.GetWatchVehicleConflictsAsync(vehicleIds, r.EventTime, end);
        if (conflicts.Count > 0)
        {
            return Results.Json(new
            {
                status = "conflict",
                conflicts = conflicts.Select(c => new { resource = c.ResourceName, title = c.ConflictTitle, start = c.Start, end = c.End })
            }, statusCode: StatusCodes.Status409Conflict);
        }
    }

    w.Name = r.Name.Trim();
    w.Location = r.Location.Trim();
    w.EventDateTime = r.EventTime;
    w.EndDateTime = end;
    await repo.UpdateAsync(w);

    // Anforderungen abgleichen: vorhandene aktualisieren, neue anlegen, entfallene loeschen.
    var existing = await reqRepo.GetByWatchIdAsync(id);
    var keepIds = incoming.Where(x => x.Id > 0).Select(x => x.Id).ToHashSet();

    foreach (var old in existing.Where(x => !keepIds.Contains(x.Id)))
        await reqRepo.DeleteAsync(old.Id);

    foreach (var item in incoming)
    {
        var vid = item.VehicleId is int v && allowedVehicleIds.Contains(v) ? v : (int?)null;
        var match = existing.FirstOrDefault(x => x.Id == item.Id);
        if (match != null)
        {
            match.FunctionDefId = item.FunctionDefId;
            match.Amount = item.Amount;
            match.VehicleId = vid;
            await reqRepo.UpdateAsync(match);
        }
        else
        {
            await reqRepo.InsertAsync(new FireSafetyWatchRequirement
            {
                FireSafetyWatchId = id,
                FunctionDefId = item.FunctionDefId,
                Amount = item.Amount,
                VehicleId = vid
            });
        }
    }

    return Results.Ok();
});

// Anwesenheitsliste: abschliessen (angemeldet)
app.MapPost("/client-api/attendance/{id:int}/close", async (int id, AttendanceListRepository repo, ListNotificationService notif) =>
{
    var l = await repo.GetByIdAsync(id); if (l == null) return Results.NotFound();
    l.Status = ListStatus.Closed; l.ClosedAt = DateTime.Now;
    await repo.UpdateAsync(l);
    await notif.NotifyAttendanceClosedAsync(l);
    return Results.Ok();
}).RequireAuthorization().DisableAntiforgery();

// Anwesenheitsliste: Eintrag loeschen (angemeldet)
app.MapDelete("/client-api/attendance/{id:int}/entry/{entryId:int}", async (int id, int entryId, AttendanceEntryRepository repo) =>
    await repo.DeleteFromListAsync(id, entryId) > 0 ? Results.Ok() : Results.NotFound())
    .RequireAuthorization("Staff").DisableAntiforgery();

// Anwesenheitsliste: als entschuldigt eintragen (jeder angemeldete Nutzer)
app.MapPost("/client-api/attendance/{id:int}/excuse", async (int id, AttendanceEntryRepository entryRepo, MemberRepository memberRepo, ExcuseReq req) =>
{
    var member = await memberRepo.FindByNameOrNumberAsync((req.Code ?? "").Trim());
    if (member == null) return Results.Json(new { status = "notfound" });
    var entries = await entryRepo.GetByListIdAsync(id);
    if (entries.Any(e => e.NameOrId.Contains($"({member.MemberNumber})"))) return Results.Json(new { status = "duplicate", name = $"{member.FirstName} {member.LastName}" });
    await entryRepo.CreateAsync(new AttendanceEntry { AttendanceListId = id, NameOrId = $"{member.FirstName} {member.LastName} ({member.MemberNumber})", EnteredAt = DateTime.Now, IsExcused = true });
    return Results.Json(new { status = "added", name = $"{member.FirstName} {member.LastName}" });
}).RequireAuthorization().DisableAntiforgery();

// Entschuldigt-Kandidaten fuer die Switch-Liste: alle aktiven Mitglieder (nach Nachname a-z)
// mit aktuellem Status fuer diese Liste. Angemeldet.
app.MapGet("/client-api/attendance/{id:int}/excuse-candidates", async (int id, AttendanceEntryRepository entryRepo, MemberRepository memberRepo) =>
{
    var members = (await memberRepo.GetAllAsync()).Where(m => m.IsActive);
    var entries = await entryRepo.GetByListIdAsync(id);
    return Results.Json(members
        .OrderBy(m => m.LastName).ThenBy(m => m.FirstName)
        .Select(m => new
        {
            id = m.Id,
            name = $"{m.LastName}, {m.FirstName}",
            number = m.MemberNumber,
            isExcused = entries.Any(e => e.NameOrId.Contains($"({m.MemberNumber})") && e.IsExcused),
            isPresent = entries.Any(e => e.NameOrId.Contains($"({m.MemberNumber})") && !e.IsExcused)
        }));
}).RequireAuthorization().DisableAntiforgery();

// Entschuldigt umschalten (Switch): fuegt einen Entschuldigt-Eintrag hinzu oder entfernt ihn.
// Anwesenheits-Eintraege werden dabei NICHT geloescht. Angemeldet.
app.MapPost("/client-api/attendance/{id:int}/excuse-toggle", async (int id, AttendanceEntryRepository entryRepo, MemberRepository memberRepo, ExcuseToggleReq req) =>
{
    var member = await memberRepo.GetByIdAsync(req.MemberId);
    if (member == null) return Results.NotFound();
    var entries = await entryRepo.GetByListIdAsync(id);
    var existing = entries.FirstOrDefault(e => e.NameOrId.Contains($"({member.MemberNumber})"));
    if (req.Excused)
    {
        if (existing != null) return Results.Json(new { status = existing.IsExcused ? "already" : "present", excused = existing.IsExcused });
        await entryRepo.CreateAsync(new AttendanceEntry { AttendanceListId = id, NameOrId = $"{member.FirstName} {member.LastName} ({member.MemberNumber})", EnteredAt = DateTime.Now, IsExcused = true });
        return Results.Json(new { status = "added", excused = true });
    }
    if (existing != null && existing.IsExcused) await entryRepo.DeleteAsync(existing.Id);
    return Results.Json(new { status = "removed", excused = false });
}).RequireAuthorization().DisableAntiforgery();

// Einsatzliste: abschliessen (angemeldet) - inkl. Fahrzeug-Staerken-Korrektur im Bericht
app.MapPost("/client-api/operation/{id:int}/close", async (int id, OperationListRepository repo, OperationEntryRepository entryRepo, OperationEntryFunctionRepository efRepo, OperationReportRepository reportRepo, ListNotificationService notif, OpCloseReq req) =>
{
    var l = await repo.GetByIdAsync(id); if (l == null) return Results.NotFound();
    if (!string.IsNullOrWhiteSpace(req?.Address)) l.Address = req!.Address!.Trim();
    l.Status = ListStatus.Closed; l.ClosedAt = DateTime.Now;
    await repo.UpdateAsync(l);
    var report = await reportRepo.GetByOperationListIdAsync(id);
    if (report != null)
    {
        var entries = await entryRepo.GetByListIdAsync(id);
        var funcs = await efRepo.GetFunctionsForEntriesAsync(entries.Select(e => e.Id).ToList());
        foreach (var g in entries.Where(e => !StrengthCalc.IsNoVehicle(e.Vehicle)).GroupBy(e => e.Vehicle))
            await reportRepo.UpsertVehicleStrengthAsync(report.Id, g.Key, StrengthCalc.VehicleFuehrerMannschaft(g, funcs));
    }
    await notif.NotifyOperationClosedAsync(l);
    return Results.Ok();
}).RequireAuthorization().DisableAntiforgery();

// Einsatzliste: Adresse aktualisieren (+ Geocoding) (angemeldet)
app.MapPost("/client-api/operation/{id:int}/address", async (int id, OperationListRepository repo, GeocodingService geo, OpCloseReq req) =>
{
    var l = await repo.GetByIdAsync(id); if (l == null) return Results.NotFound();
    l.Address = string.IsNullOrWhiteSpace(req.Address) ? null : req.Address.Trim();
    if (!string.IsNullOrWhiteSpace(l.Address)) { var (lat, lon) = await geo.GeocodeAsync(l.Address); l.Latitude = lat; l.Longitude = lon; }
    await repo.UpdateAsync(l);
    return Results.Ok();
}).RequireAuthorization().DisableAntiforgery();

// Brandsicherheitswachen-Liste
// Abgeschlossene/abgelaufene Wachen sehen nur Admins (die Wachen anlegen duerfen).
app.MapGet("/client-api/firesafetywatches", async (HttpContext http, FireSafetyWatchRepository repo) =>
    Results.Json((await repo.GetAllWithStatusAsync())
        .Where(w => !w.IsArchived)
        .Where(w => http.User.IsInRole("Admin") || w.Status == ListStatus.Open)
        .OrderBy(w => w.EventDateTime)
        .Select(w => new { id = w.Id, name = w.Name, location = w.Location, time = w.EventDateTime, required = w.TotalRequired, assigned = w.TotalAssigned })));

// Stichwoerter (fuer die Einsatzliste-Anlage)
app.MapGet("/client-api/keywords", async (KeywordRepository kw) =>
    Results.Json((await kw.GetAllAsync()).Select(k => new { name = k.Name, description = k.Description })));

// Anwesenheitsliste anlegen
// Bewusst anonym fuer Kiosk-LAN; bei oeffentlicher Erreichbarkeit absichern (DSGVO).
app.MapPost("/client-api/attendance/create", async (AttendanceListRepository repo, CreateAttendanceRequest req) =>
{
    if (string.IsNullOrWhiteSpace(req.Title) || string.IsNullOrWhiteSpace(req.Unit)) return Results.BadRequest();
    var id = await repo.CreateAsync(new AttendanceList
    {
        Title = req.Title.Trim(),
        Unit = req.Unit.Trim(),
        Description = req.Description ?? "",
        UnitNumber = req.UnitNumber,
        CreatedAt = DateTime.Now,
        Status = ListStatus.Open
    });
    return Results.Json(new { id });
}).DisableAntiforgery();

// Einsatzliste anlegen (Stichwort anlegen falls neu)
// Bewusst anonym fuer Kiosk-LAN; bei oeffentlicher Erreichbarkeit absichern (DSGVO).
app.MapPost("/client-api/operation/create", async (OperationListRepository repo, KeywordRepository kw, CreateOperationRequest req) =>
{
    if (string.IsNullOrWhiteSpace(req.OperationNumber) || string.IsNullOrWhiteSpace(req.Keyword)) return Results.BadRequest();
    if (!NextcloudService.IsValidOperationNumber(req.OperationNumber))
        return Results.BadRequest("Die Einsatznummer darf keine Schrägstriche oder Steuerzeichen enthalten (max. 50 Zeichen).");
    // Doppelalarmierung: die Leitstelle schickt meist dieselbe Einsatznummer noch einmal. Gibt es
    // dazu schon eine offene Liste, nicht stillschweigend eine zweite anlegen, sondern melden -
    // der Client bietet dann "vorhandene Liste oeffnen" oder "trotzdem anlegen" (Force) an.
    if (!req.Force)
    {
        var number = req.OperationNumber.Trim();
        var dup = (await repo.GetOpenAsync()).FirstOrDefault(o => string.Equals(o.OperationNumber?.Trim(), number, StringComparison.OrdinalIgnoreCase));
        if (dup != null)
            return Results.Json(new { status = "duplicate", id = dup.Id, keyword = dup.Keyword, alertTime = dup.AlertTime, address = dup.Address });
    }
    var name = req.Keyword.Trim();
    var all = await kw.GetAllAsync();
    var existing = all.FirstOrDefault(k => k.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    int keywordId;
    if (existing != null) { keywordId = existing.Id; name = existing.Name; }
    else keywordId = await kw.CreateAsync(new Keyword { Name = name, IsActive = true, CreatedAt = DateTime.Now });

    var id = await repo.CreateAsync(new OperationList
    {
        OperationNumber = req.OperationNumber.Trim(),
        Keyword = name,
        KeywordId = keywordId,
        AlertTime = req.AlertTime,
        CreatedAt = DateTime.Now,
        Status = ListStatus.Open,
        Address = string.IsNullOrWhiteSpace(req.Address) ? null : req.Address!.Trim()
    });
    return Results.Json(new { status = "ok", id });
}).DisableAntiforgery();

// Einsatz-Auswahl/-Suche fuer das Feedback (letzte 5 bzw. Suche nach Adresse/Stichwort/Nummer).
app.MapGet("/client-api/operations/recent", async (OperationListRepository opRepo, string? q) =>
{
    var ops = await opRepo.GetForFeedbackAsync();
    IEnumerable<OperationList> sel = ops;
    if (!string.IsNullOrWhiteSpace(q))
    {
        var s = q.Trim();
        sel = ops.Where(o => (o.Address ?? "").Contains(s, StringComparison.OrdinalIgnoreCase)
                          || (o.Keyword ?? "").Contains(s, StringComparison.OrdinalIgnoreCase)
                          || (o.OperationNumber ?? "").Contains(s, StringComparison.OrdinalIgnoreCase));
    }
    else sel = ops.Take(5);

    return Results.Json(sel.Take(25).Select(o => new
    {
        id = o.Id,
        keyword = o.Keyword,
        address = o.Address ?? "",
        number = NextcloudService.StripLeadingYear(o.OperationNumber, o.AlertTime.Year),
        time = o.AlertTime
    }));
});

// Feedback absenden (wie bisher: an in den Settings hinterlegte Empfaenger).
// Bewusst anonym fuer Kiosk-LAN; bei oeffentlicher Erreichbarkeit absichern (DSGVO).
app.MapPost("/client-api/feedback", async (OperationListRepository opRepo, FeedbackService feedback, FeedbackRequest req) =>
{
    var op = await opRepo.GetByIdAsync(req.OperationId);
    if (op == null) return Results.NotFound();
    var result = await feedback.SendFeedbackAsync(op, req.Text ?? "", req.SubmitterName, req.SubmitterNumber);
    return Results.Json(new { result = result.ToString() });
}).DisableAntiforgery();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .AddInteractiveWebAssemblyRenderMode()
    .AddAdditionalAssemblies(typeof(FeuerwehrListen.Client._Imports).Assembly);

app.Run();

// Haengt Query-Parameter an eine (ggf. schon parametrisierte) URL an. Leere Werte werden
// uebersprungen; Werte werden URL-kodiert. Genutzt fuer die SSO-Redirects an die redirect_uri.
static string AppendQuery(string url, params (string Key, string? Value)[] pairs)
{
    var sep = url.Contains('?') ? '&' : '?';
    foreach (var (key, value) in pairs)
    {
        if (string.IsNullOrEmpty(value)) continue;
        url += $"{sep}{key}={Uri.EscapeDataString(value)}";
        sep = '&';
    }
    return url;
}

// Abgeschlossene Wachen nur fuer Admins sichtbar (andere bekommen 404).
static Task<FireSafetyWatch?> VisibleWatchAsync(HttpContext http, FireSafetyWatch? w) =>
    Task.FromResult(w != null && (w.Status == ListStatus.Open || http.User.IsInRole("Admin")) ? w : null);

// Brandsicherheitswache: Detaildaten - gemeinsam fuer Aufruf per Id und per Direktlink.
static async Task<IResult> FswDetailAsync(FireSafetyWatch? w, FireSafetyWatchRequirementRepository reqRepo, FireSafetyWatchEntryRepository entryRepo)
{
    if (w == null) return Results.NotFound();
    var reqs = await reqRepo.GetByWatchIdAsync(w.Id);
    var entries = await entryRepo.GetByWatchIdAsync(w.Id);
    return Results.Json(new
    {
        id = w.Id, publicId = w.PublicId, name = w.Name, location = w.Location, eventTime = w.EventDateTime, isOpen = w.Status == ListStatus.Open,
        requirements = reqs.OrderBy(r => r.VehicleId == null ? 1 : 0).Select(r => new
        {
            id = r.Id, functionName = r.FunctionDef?.Name ?? "Trupp", vehicleId = r.VehicleId, vehicleName = r.VehicleId == null ? "Ohne Fahrzeug" : r.Vehicle?.Name, amount = r.Amount,
            entries = entries.Where(e => e.RequirementId == r.Id).Select(e => new { entryId = e.Id, memberName = $"{e.Member?.FirstName} {e.Member?.LastName}" })
        })
    });
}

// Brandsicherheitswache: Eintragen - gemeinsam fuer Aufruf per Id und per Direktlink.
static async Task<IResult> FswRegisterAsync(FireSafetyWatch? watch, HttpContext http, FireSafetyWatchRequirementRepository reqRepo, FireSafetyWatchEntryRepository entryRepo, MemberRepository memberRepo, FswRegisterRequest req)
{
    // Geschlossene Wachen: Nachtragen nur fuer angemeldete Benutzer (analog attendance/add).
    if (watch == null) return Results.NotFound();
    if (watch.Status != ListStatus.Open && !ListGate.MayEditClosed(http)) return Results.Forbid();
    // Die Anforderung muss zu DIESER Wache gehoeren - sonst liesse sich ueber den Direktlink
    // einer Wache in eine fremde Wache eintragen.
    if (!(await reqRepo.GetByWatchIdAsync(watch.Id)).Any(r => r.Id == req.RequirementId)) return Results.BadRequest();

    Member? member = null;
    // Auswahl per interner Id nur, wo auch die Namenssuche erlaubt ist (sonst liessen sich
    // Namen per fortlaufender Id abfragen). Von aussen: Mitgliedsnummer oder Dienstausweis-QR.
    var mayLookup = http.RequestServices.GetRequiredService<NetworkAccessService>().MayLookupMembersByName(http);
    if (req.MemberId is int mid) member = mayLookup ? await memberRepo.GetByIdAsync(mid) : null;
    else if (!string.IsNullOrWhiteSpace(req.Code))
    {
        var input = req.Code.Trim();
        // Dienstausweis-QR (Mitgliederbereich) wie ein Mitglieds-Code akzeptieren.
        member ??= await memberRepo.GetByCardCodeAsync(input);
        if (member == null && int.TryParse(input, out _)) member = await memberRepo.GetByMemberNumberAsync(input);
        if (member == null && mayLookup)
        {
            var found = await memberRepo.SearchAsync(input);
            if (found.Count == 1) member = found[0];
            else if (found.Count > 1) return Results.Json(new { status = "choose-member", members = found.Select(m => new { id = m.Id, name = $"{m.FirstName} {m.LastName}", number = m.MemberNumber }) });
        }
    }
    if (member == null) return Results.Json(new { status = "notfound" });

    var entries = await entryRepo.GetByWatchIdAsync(watch.Id);
    if (entries.Any(e => e.MemberId == member.Id)) return Results.Json(new { status = "duplicate", name = $"{member.FirstName} {member.LastName}" });

    await entryRepo.InsertAsync(new FireSafetyWatchEntry { FireSafetyWatchId = watch.Id, RequirementId = req.RequirementId, MemberId = member.Id });
    return Results.Json(new { status = "added", name = $"{member.FirstName} {member.LastName}" });
}

// Termine aendern/stornieren: Mitglieder nur eigene Termine und Sitzungen ihres Kreises;
// Fuehrungskreis-Sitzungen generell nur, wer den Kreis sieht. Sonst wie bisher jeder Angemeldete.
static bool CanEditCalendarEvent(UserAccessService.AccessInfo? viewer, CalendarEvent e)
{
    if (viewer == null) return false;
    if (e.Type == CalendarEventType.Fuehrungskreis) return viewer.CanSeeCircle(LeadershipService.CircleOf(e));
    if (viewer.IsMember) return e.MemberId != null && e.MemberId == viewer.MemberId;
    return true;
}

// Mitglieder-Konto: Name "member:{Nummer}" - darueber loest UserAccessService die Rechte auf.
static async Task SignInMember(HttpContext ctx, Member member)
{
    var access = ctx.RequestServices.GetRequiredService<UserAccessService>();
    var principalName = UserAccessService.MemberPrincipalName(member.MemberNumber);
    access.Invalidate(principalName);
    var info = await access.GetAsync(principalName);
    if (info == null) return;
    var linked = await ctx.RequestServices.GetRequiredService<UserRepository>().GetByMemberIdAsync(member.Id);
    var claims = new List<Claim>
    {
        new(ClaimTypes.Name, UserAccessService.MemberPrincipalName(member.MemberNumber)),
        new(ClaimTypes.Role, "Member"),
        new("FirstName", member.FirstName ?? ""),
        new("LastName", member.LastName ?? ""),
        new("ListAccess", "true"),
        new("MemberId", member.Id.ToString()),
        new(UserAccessService.StampClaim, info.Stamp)
    };
    // Verknuepfter Benutzer (Admin/User): dessen Rolle zusaetzlich - Listen bearbeiten, abschliessen ...
    if (linked is { Role: UserRole.User or UserRole.Admin }) claims.Add(new(ClaimTypes.Role, linked.Role.ToString()));
    var identity = new ClaimsIdentity(claims, "FwCookie", ClaimTypes.Name, ClaimTypes.Role);
    await ctx.SignInAsync("FwCookie", new ClaimsPrincipal(identity),
        new AuthenticationProperties { IsPersistent = true });
}

// Lokaler Pfad fuer Weiterleitungen (Logik wie Url.IsLocalUrl): beginnt mit genau einem "/",
// danach kein "/" oder "\\" und keine Steuerzeichen - "/\\evil.de" waere fuer Browser "//evil.de".
static bool IsLocalUrl(string? url) =>
    !string.IsNullOrEmpty(url) && url[0] == '/'
    && (url.Length == 1 || (url[1] != '/' && url[1] != '\\'))
    && !url.Any(char.IsControl);

// Dateiname aus der URL: nur ein einzelner Name, keine Pfade.
// (UploadImages: siehe Ende der Datei)

static bool IsSafeFileName(string? name) =>
    !string.IsNullOrWhiteSpace(name) && name.Length <= 255 && name != "." && name != ".."
    && name.IndexOfAny(new[] { '/', '\\', '\0' }) < 0;

static async Task SignInUser(HttpContext ctx, User user)
{
    var access = ctx.RequestServices.GetRequiredService<UserAccessService>();
    access.Invalidate(user.Username);
    var info = await access.GetAsync(user.Username);
    if (info == null) return;
    var claims = new List<Claim>
    {
        new(UserAccessService.StampClaim, info.Stamp),
        new(ClaimTypes.Name, user.Username),
        new(ClaimTypes.Role, user.Role.ToString()),
        new("FirstName", user.FirstName ?? ""),
        new("LastName", user.LastName ?? ""),
        new("ListAccess", user.HasListAccess ? "true" : "false")
    };
    var identity = new ClaimsIdentity(claims, "FwCookie", ClaimTypes.Name, ClaimTypes.Role);
    await ctx.SignInAsync("FwCookie", new ClaimsPrincipal(identity),
        new AuthenticationProperties { IsPersistent = true });
}

// ShowInOperations/IsBookable mit Default true: fehlt das Feld im Body, wuerde .NET es
// still als false deserialisieren und das Fahrzeug ungewollt ausblenden.
public record VehicleReq(string Name, string CallSign, string Type, bool IsActive,
    bool ShowInOperations = true, bool IsBookable = true, bool RequiresApproval = false, string? ApproverEmails = null);
public record KeywordReq(string Name, string? Description);
public record RoomReq(string Name, string? Description, int? Capacity, bool RequiresApproval, string? ApproverEmails, bool IsActive = true);
/// <summary>Eintrag fuer /client-api/open-lists - passt zu Client/Models/ListItem.
/// Vehicles enthaelt Fahrzeuge bzw. Raeume, sofern dem Eintrag welche zugeordnet sind.</summary>
public record ListItemDto(int Id, string Title, string? Sub, DateTime Time, string Href, List<string>? Vehicles = null);
public record CalendarEventRequest(
    string? Type, string? Title, string? Description, string? Location,
    DateTime Start, DateTime End, bool AllDay, int? UnitNumber,
    string? RequestedBy, string? RequestedByEmail,
    List<int>? VehicleIds, List<int>? RoomIds, int? MinutesBeforeEvent, int? LeadershipCircle = null, int? KeeperMemberId = null);
public record CalendarSeriesRequest(
    string? Type, string? Title, string? Description, string? Location, int? UnitNumber,
    string? Frequency, int WeekdayMask, int? DayOfMonth, int StartMinuteOfDay, int DurationMinutes,
    DateTime SeriesStart, DateTime? SeriesEnd, int? MinutesBeforeEvent, string? RequestedBy);
public record ApprovalDecisionRequest(bool Approve, string? DecidedBy, string? Comment);
// B1: StrengthPosition als int (1=Zugfuehrer, 2=Gruppenfuehrer, 3=Mannschaft). Default 3.
public record FunctionReq(string Name, bool IsDefault, int StrengthPosition = 3);
public record ReqItem(int FunctionDefId, int MinimumCount, bool IsRequired);
public record MemberReq(string MemberNumber, string FirstName, string LastName, bool IsActive, List<int>? Units, DateTime? BirthDate = null);
public record CsvReq(string? Csv);
public record ApiKeyReq(string? Description);
// B15/B17: Email + optionaler Willkommens-Mail-Versand. Der Client generiert das Klartext-Passwort
// (Password) und zeigt es einmalig an; ist SendWelcomeMail=true und Email gesetzt, versendet der
// POST die Zugangsdaten (Benutzername + Klartext-Passwort) per Mail.
public record UserReq(string Username, string? FirstName, string? LastName, string Role, string? Password, string? QrAuthCode, string? AdminPin, string? Email = null, bool SendWelcomeMail = false, bool HasListAccess = true, List<int>? KeyIds = null,
    bool FullAccess = true, List<string>? Modules = null, bool AllowEnrollment = false, int? MemberId = null,
    bool ClearQrAuthCode = false, bool ClearAdminPin = false);
public record PermissionKeyReq(string? Name, string? Description);
// RedirectUris zeilenweise, RequiredKeys kommagetrennt. RegenerateSecret nur bei PUT relevant.
public record SsoClientReq(string? Name, string? RedirectUris, string? RequiredKeys, bool IsActive = true, bool RegenerateSecret = false);
public record ScheduledReq(string Type, string? Title, string? Unit, string? Description, int? UnitNumber, string? OperationNumber, string? Keyword, DateTime EventTime, int MinutesBefore);
public record AuthLoginRequest(string? Username, string? Password);
public record AuthQrRequest(string? Code, string? Pin);
public record ChangePwRequest(string? OldPassword, string? NewPassword);
public record FeedbackRequest(int OperationId, string? Text, string? SubmitterName, string? SubmitterNumber);
public record CreateAttendanceRequest(string Title, string Unit, string? Description, int? UnitNumber);
public record CreateOperationRequest(string OperationNumber, string Keyword, DateTime AlertTime, string? Address, bool Force = false);
public record AttendanceAddRequest(string? Code, int? MemberId, int? TargetListId);
public record OperationResolveRequest(string? Code);
public record ExcuseReq(string? Code);
public record ExcuseToggleReq(int MemberId, bool Excused);
public record OpCloseReq(string? Address);
public record OperationAddRequest(int MemberId, int? VehicleId, bool NoVehicle, bool BreathingApparatus, List<int>? FunctionIds);
public record MergeRequest(int SourceId);
public record AbsenceRequest(int MemberId, DateTime From, DateTime To, string? Note);
public record ReportSaveRequest(OperationReport Report, List<ExtForceReq>? ExternalForces, List<MittelReq>? Mittel, List<VsReq>? VehicleStrengths,
    bool ClearIukSignature = false, bool ClearElSignature = false);
public record ExtForceReq(string? Rufname, string? Staerke);
public record MittelReq(string? Name, int Anzahl, string? Dauer, bool IsCustom);
public record VsReq(string? VehicleName, string? Staerke);
public record FswRegisterRequest(int RequirementId, string? Code, int? MemberId);
public record FswReqItem(int FunctionDefId, int Amount, int? VehicleId);
public record FswCreateRequest(string Name, string Location, DateTime EventTime, List<FswReqItem>? Requirements, DateTime? EventEndTime = null);
/// <summary>Aenderung einer Wache. Id je Anforderung: 0 = neu, sonst bestehende Zeile.</summary>
public record FswUpdateRequest(string Name, string Location, DateTime EventTime, DateTime? EventEndTime, List<FswUpdateReqItem>? Requirements);
public record FswUpdateReqItem(int Id, int FunctionDefId, int Amount, int? VehicleId);
public record DefectReportRequest(string Description, int? VehicleId, string? CustomVehicle, string? ReporterNumber);
public record DefectStatusRequest(string NewStatus, string? Comment, string? MemberNumber);
// B4: Nextcloud-Verbindungstest. Alle Felder optional -> null testet die gespeicherten Settings.
public record NextcloudTestReq(string? Url, string? User, string? Pass);
// B8: Live-Neuberechnung der Gesamtstaerke aus noch ungespeicherten externen Kraeften + Fahrzeug-Staerken.
public record ReportStrengthReq(List<ExtForceReq>? ExternalForces, List<VsReq>? VehicleStrengths);

public partial class Program { }

/// <summary>App-Version aus Directory.Build.props (ohne Git-Hash).</summary>
public static class AppVersion
{
    public static readonly string Value =
        (System.Reflection.Assembly.GetExecutingAssembly()
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .FirstOrDefault() as System.Reflection.AssemblyInformationalVersionAttribute)?.InformationalVersion?.Split('+')[0] ?? "?";
}

/// <summary>
/// Bilder fuer Einsatzbericht und Maengel. Hochgeladen wird nur, was nach Endung UND
/// Dateisignatur ein Bild ist; ausgeliefert wird nur ein solcher Bildtyp inline, alles
/// andere als Download. Sonst liesse sich eine HTML-/SVG-Datei hochladen, die beim Oeffnen
/// im Kontext der App Skript ausfuehrt (gespeichertes XSS).
/// </summary>
public static class UploadImages
{
    public const int MaxFiles = 30;
    public const long MaxBytes = 20L * 1024 * 1024;

    private static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".png"] = "image/png", [".gif"] = "image/gif",
        [".webp"] = "image/webp", [".heic"] = "image/heic", [".heif"] = "image/heif"
    };

    public static async Task<(byte[] Data, string ContentType)?> ReadAsync(IFormFile f)
    {
        if (f.Length <= 0 || f.Length > MaxBytes) return null;
        if (!Types.TryGetValue(Path.GetExtension(f.FileName ?? ""), out var type)) return null;
        using var ms = new MemoryStream();
        await f.CopyToAsync(ms);
        var data = ms.ToArray();
        return MatchesSignature(data, type) ? (data, type) : null;
    }

    private static bool MatchesSignature(byte[] d, string type)
    {
        bool At(int offset, params byte[] sig) => d.Length >= offset + sig.Length && sig.Select((b, i) => d[offset + i] == b).All(x => x);
        return type switch
        {
            "image/jpeg" => At(0, 0xFF, 0xD8, 0xFF),
            "image/png" => At(0, 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A),
            "image/gif" => At(0, (byte)'G', (byte)'I', (byte)'F', (byte)'8'),
            "image/webp" => At(0, (byte)'R', (byte)'I', (byte)'F', (byte)'F') && At(8, (byte)'W', (byte)'E', (byte)'B', (byte)'P'),
            "image/heic" or "image/heif" => At(4, (byte)'f', (byte)'t', (byte)'y', (byte)'p'),
            _ => false
        };
    }

    /// <summary>Bild ausliefern: bekannte Bildtypen inline, sonst als Download. Immer mit
    /// Sandbox-CSP, damit selbst eine falsch erkannte Datei kein Skript ausfuehren kann.</summary>
    public static IResult Serve(HttpContext http, byte[] data, string name, bool isThumbnail)
    {
        http.Response.Headers["Content-Security-Policy"] = "sandbox; default-src 'none'; img-src 'self' data:; style-src 'unsafe-inline'";
        http.Response.Headers["X-Content-Type-Options"] = "nosniff";
        if (isThumbnail) return Results.File(data, "image/png");
        if (Types.TryGetValue(Path.GetExtension(name), out var type) && MatchesSignature(data, type))
            return Results.File(data, type);
        return Results.File(data, "application/octet-stream", "datei" + Path.GetExtension(name).Where(char.IsLetterOrDigit).Aggregate(".", (a, c) => a + c));
    }
}

/// <summary>
/// Zugriff auf einzelne Listen per Id. Offene Listen: wie bisher (Modul-/Netzschranke).
/// Abgeschlossene Listen bleiben 48 Stunden nach dem Abschluss so erreichbar (Einsatzbericht
/// am Kiosk nachtragen). Danach und fuer archivierte Listen nur Verwaltungskonten mit
/// Vollzugang - sonst liessen sich alte Einsaetze samt Berichten per fortlaufender Nummer
/// abrufen und ueberschreiben.
/// </summary>
public static class ListGate
{
    public static readonly TimeSpan GracePeriod = TimeSpan.FromHours(48);

    public static bool Allowed(HttpContext http, ListStatus status, DateTime? closedAt, bool isArchived)
    {
        if (status == ListStatus.Open && !isArchived) return true;
        if (!isArchived && closedAt is DateTime c && DateTime.Now - c < GracePeriod) return true;
        var info = http.RequestServices.GetRequiredService<UserAccessService>().Get(http);
        return info is { IsFull: true } && (http.User.IsInRole("Admin") || http.User.IsInRole("User"));
    }

    public static bool Allowed(HttpContext http, OperationList? l) => l != null && Allowed(http, l.Status, l.ClosedAt, l.IsArchived);
    public static bool Allowed(HttpContext http, AttendanceList? l) => l != null && Allowed(http, l.Status, l.ClosedAt, l.IsArchived);

    /// <summary>Nachtragen in abgeschlossene Listen: nur Verwaltungskonten (Admin/Benutzer).</summary>
    public static bool MayEditClosed(HttpContext http) => http.User.IsInRole("Admin") || http.User.IsInRole("User");
}

/// <summary>Pruefung digital gezeichneter Unterschriften (PNG-Data-URL vom Canvas).</summary>
public static class SignatureImage
{
    private const int MaxBytes = 400 * 1024;
    private const int MaxWidth = 4000, MaxHeight = 2000;

    /// <summary>Leer ist erlaubt. Sonst: PNG-Data-URL, begrenzte Groesse, Abmessungen laut IHDR.</summary>
    public static bool IsAcceptable(string? dataUrl)
    {
        if (string.IsNullOrEmpty(dataUrl)) return true;
        const string prefix = "data:image/png;base64,";
        if (!dataUrl.StartsWith(prefix, StringComparison.Ordinal) || dataUrl.Length > prefix.Length + MaxBytes * 4 / 3 + 4) return false;
        byte[] d;
        try { d = Convert.FromBase64String(dataUrl[prefix.Length..]); } catch (FormatException) { return false; }
        // PNG-Signatur + IHDR (Breite/Hoehe big-endian an Offset 16/20).
        if (d.Length < 24 || d[0] != 0x89 || d[1] != 0x50 || d[2] != 0x4E || d[3] != 0x47) return false;
        var w = (d[16] << 24) | (d[17] << 16) | (d[18] << 8) | d[19];
        var h = (d[20] << 24) | (d[21] << 16) | (d[22] << 8) | d[23];
        return w > 0 && h > 0 && w <= MaxWidth && h <= MaxHeight;
    }
}

/// <summary>Einstellungen mit Geheimnissen: maskiert (Passwoerter) bzw. nie ausgeliefert/schreibbar (Push-Schluessel).</summary>
public static class SecretSettings
{
    public const string Mask = "********";
    public static bool IsMasked(string key) => key is SettingKeys.SmtpPassword or SettingKeys.NextcloudAppPassword;
    public static bool IsHidden(string key) => key.StartsWith("Push.Vapid", StringComparison.OrdinalIgnoreCase);
}
