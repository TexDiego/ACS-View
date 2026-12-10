using SQLite;
namespace ACS_View.Domain.Entities;
public sealed class MonthlyMetricSnapshot
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    public int UserId { get; set; }
    public int SnapshotId { get; set; }
    public string MetricKey { get; set; } = "";
    public string MetricName { get; set; } = "";
    public string MetricSummary { get; set; } = "";
    [Ignore] public string DisplayName => MetricKey.Contains("||",StringComparison.Ordinal) && MetricSummary.Length>0 ? $"{MetricName} ({MetricSummary})" : MetricName;
    public string MetricGroup { get; set; } = "";
    public int DisplayOrder { get; set; }
    public int? Value { get; set; }
    public int? Denominator { get; set; }
}
