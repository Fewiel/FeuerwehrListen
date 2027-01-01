using FluentMigrator;

namespace FeuerwehrListen.Migrations;

/// <summary>Projekte im Fuehrungskreis (ueber mehrere Sitzungen, mit Status, Verantwortlichem und Frist).
/// Punkte im Protokoll und Aufgaben koennen einem Projekt zugeordnet werden.</summary>
[Migration(47)]
public class Migration_047_LeadershipProjects : Migration
{
    public override void Up()
    {
        Create.Table("LeadershipProject")
            .WithColumn("Id").AsInt32().PrimaryKey().Identity()
            .WithColumn("Circle").AsInt32().NotNullable()
            .WithColumn("Title").AsString(300).NotNullable()
            .WithColumn("Description").AsString(int.MaxValue).NotNullable().WithDefaultValue("")
            .WithColumn("Status").AsInt32().NotNullable().WithDefaultValue(1)
            .WithColumn("OwnerMemberId").AsInt32().Nullable()
            .WithColumn("DueDate").AsDateTime().Nullable()
            .WithColumn("CreatedBy").AsString(200).NotNullable().WithDefaultValue("")
            .WithColumn("CreatedAt").AsDateTime().NotNullable()
            .WithColumn("CompletedAt").AsDateTime().Nullable();
        Alter.Table("LeadershipItem").AddColumn("ProjectId").AsInt32().Nullable();
        Alter.Table("LeadershipTask").AddColumn("ProjectId").AsInt32().Nullable();
    }

    public override void Down()
    {
        Delete.Column("ProjectId").FromTable("LeadershipTask");
        Delete.Column("ProjectId").FromTable("LeadershipItem");
        Delete.Table("LeadershipProject");
    }
}
