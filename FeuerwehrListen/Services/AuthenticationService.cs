using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using FeuerwehrListen.Models;
using Microsoft.AspNetCore.Components.Authorization;

namespace FeuerwehrListen.Services;

public enum QrLoginResult
{
    Success,
    InvalidCode,
    PinRequired,
    InvalidPin
}

public class AuthenticationService : AuthenticationStateProvider, IHostEnvironmentAuthenticationStateProvider
{
    private User? _currentUser;

    // Vom Framework beim (Pre-)Rendern mit der HttpContext-Identitaet (Cookie) gesetzt.
    private Task<AuthenticationState>? _hostAuthStateTask;

    // Frueher gab es hier einen eigenen Login mit Wiederherstellung aus dem Browser-Speicher
    // (Passwort-Hash im localStorage). Angemeldet wird heute nur noch per Cookie
    // (/client-api/auth/*); dieser Provider spiegelt die Cookie-Identitaet fuer Server-Komponenten.

    public User? CurrentUser => _currentUser;
    public bool IsAuthenticated => _currentUser != null;
    public bool IsAdmin => _currentUser?.Role == UserRole.Admin;

    // IHostEnvironmentAuthenticationStateProvider: Cookie-Login (WASM /client-api/auth/*)
    // wird so auch fuer die (noch) serverseitig gerenderten Admin-Seiten sichtbar.
    public void SetAuthenticationState(Task<AuthenticationState> authenticationStateTask)
    {
        _hostAuthStateTask = authenticationStateTask ?? throw new ArgumentNullException(nameof(authenticationStateTask));
    }

    public override async Task<AuthenticationState> GetAuthenticationStateAsync()
    {
        if (_currentUser == null && _hostAuthStateTask != null)
        {
            try
            {
                var hostState = await _hostAuthStateTask;
                if (hostState.User.Identity?.IsAuthenticated == true)
                    SeedFromPrincipal(hostState.User);
            }
            catch { }
        }
        return BuildAuthState();
    }

    private bool _isMemberPrincipal;

    private void SeedFromPrincipal(ClaimsPrincipal principal)
    {
        var roleStr = principal.FindFirst(ClaimTypes.Role)?.Value;
        // Mitglieder-Konto (Rolle "Member" ist keine UserRole): Rolle fuer die Self-Calls erhalten,
        // sonst kaeme im Server-Modus "User" an und die Mitglieder-Schranken griffen nicht.
        _isMemberPrincipal = roleStr == "Member";
        _currentUser = new User
        {
            Username = principal.Identity?.Name ?? string.Empty,
            Role = Enum.TryParse<UserRole>(roleStr, out var role) ? role : UserRole.User,
            FirstName = principal.FindFirst("FirstName")?.Value ?? string.Empty,
            LastName = principal.FindFirst("LastName")?.Value ?? string.Empty,
            // Listen-Recht uebernehmen - sonst fehlen im Server-Modus die Listen-Links im Menue.
            HasListAccess = principal.FindFirst("ListAccess")?.Value == "true"
        };
    }

    private AuthenticationState BuildAuthState()
    {
        if (_currentUser == null)
        {
            return new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity()));
        }

        var claims = new[]
        {
            new Claim(ClaimTypes.Name, _currentUser.Username),
            new Claim(ClaimTypes.Role, _isMemberPrincipal ? "Member" : _currentUser.Role.ToString()),
            // Vor-/Nachname mitgeben, damit das NavMenu im Server-Modus die richtigen
            // Initialen zeigt (konsistent zu /client-api/auth/me und SeedFromPrincipal).
            new Claim("FirstName", _currentUser.FirstName ?? string.Empty),
            new Claim("LastName", _currentUser.LastName ?? string.Empty),
            new Claim("ListAccess", _currentUser.HasListAccess ? "true" : "false")
        };
        var identity = new ClaimsIdentity(claims, "apiauth");
        return new AuthenticationState(new ClaimsPrincipal(identity));
    }

    /// <summary>
    /// Ungesalzenes SHA-256 (Base64). NICHT fuer Passwoerter verwenden - dafuer gibt es
    /// <see cref="PasswordHasher"/> (PBKDF2). Bleibt fuer Altbestand (VerifyPassword) und
    /// fuer zufaellig erzeugte 256-Bit-Geheimnisse wie SSO-Client-Secrets.
    /// </summary>
    public static string HashPassword(string password)
    {
        using var sha256 = SHA256.Create();
        var bytes = Encoding.UTF8.GetBytes(password);
        var hash = sha256.ComputeHash(bytes);
        return Convert.ToBase64String(hash);
    }

    /// <summary>
    /// Prueft ein Klartext-Passwort gegen einen gespeicherten Hash. Erkennt sowohl das
    /// (aktuelle) Legacy-SHA256-Format als auch ein zukuenftiges PBKDF2-Format
    /// ("pbkdf2$&lt;iter&gt;$&lt;salt-b64&gt;$&lt;hash-b64&gt;"). Vorwaerts-kompatibel, damit
    /// alle Vergleichsstellen bereits jetzt einheitlich VerifyPassword nutzen koennen.
    /// </summary>
    public static bool VerifyPassword(string? storedHash, string? inputPassword)
    {
        if (string.IsNullOrEmpty(storedHash)) return false;
        inputPassword ??= string.Empty;

        if (storedHash.StartsWith("pbkdf2$", StringComparison.Ordinal))
        {
            var parts = storedHash.Split('$');
            if (parts.Length != 4) return false;
            if (!int.TryParse(parts[1], out var iterations) || iterations <= 0) return false;
            byte[] salt, expected;
            try { salt = Convert.FromBase64String(parts[2]); expected = Convert.FromBase64String(parts[3]); }
            catch (FormatException) { return false; }
            using var pbkdf2 = new Rfc2898DeriveBytes(inputPassword, salt, iterations, HashAlgorithmName.SHA256);
            var actual = pbkdf2.GetBytes(expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }

        // Legacy: ungesalzenes SHA256 (Base64). Zeitkonstanter Vergleich.
        var a = Encoding.UTF8.GetBytes(HashPassword(inputPassword));
        var b = Encoding.UTF8.GetBytes(storedHash);
        return CryptographicOperations.FixedTimeEquals(a, b);
    }
}
