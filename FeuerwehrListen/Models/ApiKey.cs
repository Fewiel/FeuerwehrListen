using LinqToDB.Mapping;

namespace FeuerwehrListen.Models;

[Table("ApiKey")]
public class ApiKey
{
    [PrimaryKey, Identity]
    [Column("Id")]
    public int Id { get; set; }
    
    /// <summary>SHA-256 des Keys ("sha256:..."), nie der Klartext.</summary>
    [Column("Key")]
    public string Key { get; set; } = string.Empty;

    /// <summary>Anfang des Keys zum Wiedererkennen in der Verwaltung.</summary>
    [Column("KeyPrefix")]
    public string? KeyPrefix { get; set; }
    
    [Column("Description")]
    public string Description { get; set; } = string.Empty;
    
    [Column("CreatedAt")]
    public DateTime CreatedAt { get; set; }
    
    [Column("IsActive")]
    public bool IsActive { get; set; }
}

