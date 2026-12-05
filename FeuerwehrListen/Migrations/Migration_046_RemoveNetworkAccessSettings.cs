using FluentMigrator;

namespace FeuerwehrListen.Migrations;

/// <summary>Login ist jetzt immer Pflicht, unabhaengig vom Netz. Die Einstellungen fuer
/// IP-Whitelist, vertrauenswuerdige Netze, Reverse-Proxys und die Netz-Schranke entfallen.</summary>
[Migration(46)]
public class Migration_046_RemoveNetworkAccessSettings : Migration
{
    private static readonly string[] Keys =
    {
        "Security.LoginRequired", "Security.LoginWhitelist", "Security.TrustedNetworks",
        "Security.TrustedProxies", "Security.RestrictExternal", "Security.ExternalModules"
    };

    public override void Up()
    {
        foreach (var key in Keys)
            Delete.FromTable("app_settings").Row(new { Key = key });
    }

    public override void Down() { }
}
