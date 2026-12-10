using SQLite;
namespace ACS_View.Domain.Entities;
public sealed class MonthlyVisitSnapshot
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    public int UserId { get; set; }
    public int SnapshotId { get; set; }
    public string CategoryKey { get; set; } = "";
    public int Value { get; set; }
}
