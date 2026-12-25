using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using FeuerwehrListen.Models;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace FeuerwehrListen.Services;

/// <summary>Oeffentliche Basis-URL als letzter Rueckfall fuer absolute Links (Ausweis-QR, Mails),
/// wenn weder App.BaseUrl noch AppSettings:BaseUrl gesetzt sind. Wird NUR aus Requests
/// angemeldeter Benutzer uebernommen - ein anonymer Besucher kann mit einem gefaelschten
/// Host-Header sonst die Links in Mails auf seinen eigenen Server umbiegen.</summary>
public sealed class AppBaseUrlProvider
{
    public string? BaseUrl { get; set; }
}

/// <summary>
/// Feste Zieladresse fuer server-interne Self-Calls (Server-Modus/Prerender).
///
/// Sicherheit: Das Ziel darf NIE aus dem Request (Host-Header) abgeleitet werden. Sonst
/// schickt der Server seine Self-Calls - samt prozess-geheimem X-Fw-Internal und dem
/// Cookie des Besuchers - an einen beliebigen fremden Host, der nur im Host-Header steht.
/// Reihenfolge: Einstellung App.InternalBaseUrl &gt; eigene Kestrel-Adresse (Loopback).
/// </summary>
public sealed class SelfCallTarget
{
    private readonly IServer _server;
    private readonly SettingsService _settings;
    private Uri? _listen;

    public SelfCallTarget(IServer server, SettingsService settings)
    {
        _server = server;
        _settings = settings;
    }

    /// <summary>Vom Admin gesetzte interne Adresse (App.InternalBaseUrl), sonst null.</summary>
    public Uri? Configured
    {
        get
        {
            var raw = _settings.GetSetting(SettingKeys.AppInternalBaseUrl);
            return !string.IsNullOrWhiteSpace(raw) && Uri.TryCreate(raw.Trim().TrimEnd('/') + "/", UriKind.Absolute, out var u)
                && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps) ? u : null;
        }
    }

    /// <summary>Ziel der Self-Calls (mit abschliessendem /), oder null, wenn unbekannt.</summary>
    public Uri? Get() => Configured ?? (_listen ??= FromServerAddresses());

    private Uri? FromServerAddresses()
    {
        var addresses = _server.Features.Get<IServerAddressesFeature>()?.Addresses;
        if (addresses == null || addresses.Count == 0) return null;
        Uri? https = null;
        foreach (var a in addresses)
        {
            var m = Regex.Match(a.Trim(), @"^(https?)://(.+):(\d+)/?$", RegexOptions.IgnoreCase);
            if (!m.Success) continue;
            var host = m.Groups[2].Value;
            // Wildcard-Bindungen (+, *, 0.0.0.0, [::]) -> ueber Loopback ansprechen.
            if (host is "+" or "*" or "0.0.0.0" or "[::]" or "::" || host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
                host = "127.0.0.1";
            if (!Uri.TryCreate($"{m.Groups[1].Value.ToLowerInvariant()}://{host}:{m.Groups[3].Value}/", UriKind.Absolute, out var u)) continue;
            if (u.Scheme == Uri.UriSchemeHttp) return u;   // http bevorzugen (kein Zertifikat noetig)
            https ??= u;
        }
        return https;
    }

    /// <summary>Ist das Ziel genau die Self-Call-Adresse (Schema, Host, Port)?</summary>
    public bool IsSelf(Uri? target)
    {
        var self = Get();
        return target != null && self != null
            && string.Equals(target.Scheme, self.Scheme, StringComparison.OrdinalIgnoreCase)
            && string.Equals(target.Host, self.Host, StringComparison.OrdinalIgnoreCase)
            && target.Port == self.Port;
    }
}

/// <summary>Prozess-geheimer Schluessel (nur im Server-Speicher, verlaesst die App nie).
/// Legitimiert interne Self-Calls, die im Server-Modus die Nutzer-Identitaet per Header
/// weiterreichen (weil im Circuit kein Auth-Cookie verfuegbar ist).</summary>
public sealed class InternalAuthSecret
{
    private readonly SettingsService _settings;

    public InternalAuthSecret(SettingsService settings) => _settings = settings;

    public string Value { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    /// <summary>
    /// Echter Self-Call: Header passt (zeitkonstant verglichen) UND der Aufruf kommt von
    /// Loopback. Nur wenn der Admin eine abweichende interne Adresse eingetragen hat
    /// (App.InternalBaseUrl, z. B. ueber einen Proxy), entfaellt die Loopback-Pruefung.
    /// </summary>
    public bool IsInternalRequest(HttpContext ctx)
    {
        var header = ctx.Request.Headers["X-Fw-Internal"].ToString();
        if (string.IsNullOrEmpty(header)
            || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(header), Encoding.UTF8.GetBytes(Value)))
            return false;
        var remote = ctx.Connection.RemoteIpAddress;
        if (remote != null && IPAddress.IsLoopback(remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote)) return true;
        return !string.IsNullOrWhiteSpace(_settings.GetSetting(SettingKeys.AppInternalBaseUrl));
    }
}

/// <summary>
/// HttpClient-Handler fuer server-gerenderte Client-Komponenten (Server-Modus / Alt-Geraete,
/// [[ios12-legacy-ui]]). Die Komponenten holen ihre Daten per HttpClient von den eigenen
/// /client-api-Endpoints:
/// - Beim Prerender ist ein HttpContext da -> echtes Auth-Cookie weiterreichen.
/// - Im laufenden Circuit gibt es keinen HttpContext -> Identitaet des angemeldeten Nutzers
///   (aus dem AuthenticationStateProvider) per internem, prozess-geheimem Header uebergeben;
///   die InternalIdentityMiddleware macht daraus serverseitig wieder eine Identity.
/// Auth wird NUR an die feste Self-Call-Adresse (<see cref="SelfCallTarget"/>) angehaengt.
/// </summary>
public sealed class SelfCookieHandler : DelegatingHandler
{
    private readonly IHttpContextAccessor _accessor;
    private readonly AuthenticationStateProvider _auth;
    private readonly InternalAuthSecret _secret;
    private readonly SelfCallTarget _target;
    private readonly string? _originHost;
    private readonly string? _clientIp;
    private readonly CircuitClientInfo? _circuit;

    /// <param name="originHost">Host, den der Nutzer tatsaechlich aufgerufen hat. Wird als
    /// X-Fw-Host mitgegeben, damit host-abhaengige Regeln (Host-Profile) auch fuer Self-Calls
    /// greifen, die technisch an die interne Adresse gehen.</param>
    public SelfCookieHandler(IHttpContextAccessor accessor, AuthenticationStateProvider auth, InternalAuthSecret secret, SelfCallTarget target,
        string? originHost = null, string? clientIp = null, CircuitClientInfo? circuit = null)
    {
        _clientIp = clientIp;
        _circuit = circuit;
        _accessor = accessor;
        _auth = auth;
        _secret = secret;
        _target = target;
        _originHost = originHost;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // Nur fuer die feste Self-Call-Adresse Auth weiterreichen - bei Fremdhosts NICHTS anhaengen.
        if (!_target.IsSelf(request.RequestUri))
            return await base.SendAsync(request, cancellationToken);

        // Das prozess-geheime X-Fw-Internal wird bei JEDEM Self-Call gesetzt - auch beim
        // Prerender und auch fuer nicht angemeldete Besucher. Daran erkennt der Server
        // einen echten Self-Call und darf dem mitgeschickten X-Fw-Host vertrauen.
        request.Headers.TryAddWithoutValidation("X-Fw-Internal", _secret.Value);
        if (!string.IsNullOrEmpty(_originHost))
            request.Headers.TryAddWithoutValidation("X-Fw-Host", _originHost);
        // Echte Nutzer-IP (Login-Bremse, "zuletzt gesehen") - sonst saehe der Server nur sich selbst.
        // Im Circuit (kein HttpContext) kommt die IP aus dem versiegelten Token - erst zur
        // Sendezeit lesen, weil der HttpClient vor der Entsiegelung erzeugt sein kann.
        var clientIp = _clientIp ?? _circuit?.ClientIp;
        if (!string.IsNullOrEmpty(clientIp))
            request.Headers.TryAddWithoutValidation("X-Fw-Client-Ip", clientIp);

        var ctx = _accessor.HttpContext;
        if (ctx != null)
        {
            if (!request.Headers.Contains("Cookie") && ctx.Request.Headers.TryGetValue("Cookie", out var cookie))
                request.Headers.TryAddWithoutValidation("Cookie", cookie.ToString());
        }
        else
        {
            // Circuit: Geraete-Cookie (Geraetekonto) aus dem versiegelten Token weiterreichen.
            if (!string.IsNullOrEmpty(_circuit?.DeviceToken))
                request.Headers.TryAddWithoutValidation(DeviceSessionService.ForwardHeader, _circuit.DeviceToken);
            // Circuit: kein HttpContext - Identitaet per Header weiterreichen.
            try
            {
                var user = (await _auth.GetAuthenticationStateAsync()).User;
                var roleList = string.Join(",", user.FindAll(ClaimTypes.Role).Select(c => c.Value)
                    .Concat(user.FindAll("role").Select(c => c.Value)));
                if (user.Identity?.IsAuthenticated == true)
                {
                    request.Headers.TryAddWithoutValidation("X-Fw-User", user.Identity.Name ?? "");
                    request.Headers.TryAddWithoutValidation("X-Fw-Role", roleList);
                }
            }
            catch { /* nicht angemeldet / kein Auth-Kontext */ }
        }
        return await base.SendAsync(request, cancellationToken);
    }
}
