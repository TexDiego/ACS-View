using SQLite;
using ACS_View.Domain.Enums;
namespace ACS_View.Domain.Entities;
public sealed class MonthlySnapshot
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    public int UserId { get; set; }
    public int Year { get; set; }
    public int Month { get; set; }
    public DateTime CapturedAt { get; set; }
    public DateTime? ClosedAt { get; set; }
    public DateTime? NotificationShownAt { get; set; }
    public DateTime? ViewedAt { get; set; }
    public SnapshotStatus Status { get; set; }
    public int SchemaVersion { get; set; } = 1;
    public bool RetentionBlocked { get; set; }
    public bool HasPopulation { get; set; }
    public bool HasVisits { get; set; }
    public bool IsPartial { get; set; } = true;
    public string Origin { get; set; } = "checkpoint";
    public long DirtyVersion { get; set; }
    public long CapturedVersion { get; set; } = -1;
    public string PreferencesFingerprint { get; set; } = "";
}
