using FluentMigrator;

namespace FeuerwehrListen.Migrations;

/// <summary>API-Keys werden nur noch gehasht gespeichert. Zum Wiedererkennen in der Verwaltung
/// bleibt der Anfang des Keys (KeyPrefix) im Klartext. Das Umstellen der Bestands-Keys
/// passiert beim Start (Program.cs), damit es fuer SQLite und MySQL gleich laeuft.</summary>
[Migration(45)]
public class Migration_045_ApiKeyPrefix : Migration
{
    public override void Up()
    {
        Alter.Table("ApiKey").AddColumn("KeyPrefix").AsString(16).Nullable();
    }

    public override void Down()
    {
        Delete.Column("KeyPrefix").FromTable("ApiKey");
    }
}
