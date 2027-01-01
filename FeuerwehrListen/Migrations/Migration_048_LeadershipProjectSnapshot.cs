using FluentMigrator;

namespace FeuerwehrListen.Migrations;

/// <summary>Projektstand eines Punkts, festgehalten beim Abschluss der Sitzung.</summary>
[Migration(48)]
public class Migration_048_LeadershipProjectSnapshot : Migration
{
    public override void Up() => Alter.Table("LeadershipItem").AddColumn("ProjectSnapshot").AsString(1000).Nullable();

    public override void Down() => Delete.Column("ProjectSnapshot").FromTable("LeadershipItem");
}
