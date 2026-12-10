using ACS_View.Application.DTOs;
using ACS_View.Domain.ValueObjects;
namespace ACS_View.Application.Interfaces;
public sealed record ResolvedDashboardMetrics(List<Dashboard> General, List<Dashboard> Health, List<Dashboard> RemovedGeneral, List<Dashboard> RemovedHealth);
public interface IDashboardMetricResolver
{
    Task<ResolvedDashboardMetrics> ResolveAsync(DashboardMetricPreferencesDto preferences, DateTime? referenceDate = null);
}
