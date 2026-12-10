using ACS_View.Application.DTOs;
namespace ACS_View.Application.Interfaces;
public interface IStatisticsService
{
    StatisticsResultDto Calculate(IReadOnlyList<MonthlySnapshotDto> history, StatisticsFilterDto filter);
}
