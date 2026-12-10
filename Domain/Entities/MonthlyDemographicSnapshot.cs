using SQLite;
namespace ACS_View.Domain.Entities;
public sealed class MonthlyDemographicSnapshot
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    public int UserId { get; set; }
    public int SnapshotId { get; set; }
    public string DimensionKey { get; set; } = "";
    public string CategoryKey { get; set; } = "";
    public int Value { get; set; }
}
