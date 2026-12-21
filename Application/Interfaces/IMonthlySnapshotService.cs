using ACS_View.Application.DTOs;
namespace ACS_View.Application.Interfaces;
public interface IMonthlySnapshotService
{
    Task<MonthlyClosingResult> CheckpointAsync(bool authenticatedLogin = false, CancellationToken cancellationToken = default);
    Task<List<MonthlySnapshotDto>> ReadClosedAsync(CancellationToken cancellationToken = default);
    // Consultation includes the current provisional month and current visit records.
    // ReadClosedAsync remains the immutable archived view used for auditing.
    Task<List<MonthlySnapshotDto>> ReadAvailableAsync(CancellationToken cancellationToken = default, bool includeExternalVisits = false);
    Task MarkNotificationShownAsync(int snapshotId);
    Task MarkViewedAsync(int snapshotId);
}
