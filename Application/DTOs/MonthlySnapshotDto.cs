using ACS_View.Domain.Entities;
namespace ACS_View.Application.DTOs;
public sealed record MonthlySnapshotDto(MonthlySnapshot Snapshot, List<MonthlyMetricSnapshot> Metrics, List<MonthlyVisitSnapshot> Visits, List<MonthlyDemographicSnapshot> Demographics)
{
    public ExternalVisitTotalsDto? ExternalVisits { get; init; }
    public bool VisitsFromHistory { get; init; }
    public bool VisitsUpdatedAfterClosing { get; init; }
    public DateTime? VisitsReadAt { get; init; }
}
public sealed record ExternalVisitTotalsDto(int Completed, int Absent, int Refused)
{
    public int Total => Completed + Absent + Refused;
}
public sealed record MonthlyClosingResult(List<MonthlySnapshot> PendingNotifications);
