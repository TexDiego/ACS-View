using ACS_View.Application.DTOs;

namespace ACS_View.Application.Interfaces
{
    public interface IDashboardMetricsService
    {
        Task<DashboardMetricsDto> GetMetricsAsync(DateTime? referenceDate = null);
        Task<List<DashboardCidsDTO>> GetCidMetricsAsync(IEnumerable<string>? includeCodes = null);
        Task<List<ConditionsDTO>> GetConditionsAsync();
        Task<int> CountPatientsByFilterAsync(string filterKey, DateTime? referenceDate = null);
    }
}
