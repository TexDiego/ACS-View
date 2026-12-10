namespace ACS_View.Application.DTOs;
public sealed record StatisticsFilterDto(DateTime ReferenceMonth, int Months, string Category, string? MetricKey = null, string? ComparisonKey = null);
public sealed record ChartDataPointDto(string Label, double? Value, double? Denominator = null, string Detail = "");
public sealed record ChartSeriesDto(string Name, List<ChartDataPointDto> Points, string Key = "");
public sealed record StatisticsChartDto(string Title, string Kind, List<ChartSeriesDto> Series, string Description = "", string Caption = "")
{
    public string AlternativeText => string.Join("; ",Series.Select(s=>s.Name+": "+string.Join(", ",s.Points.Select(p=>p.Label+" "+(p.Value?.ToString("0.##")??"sem dados")))));
}
public sealed record HistoricalMetricOption(string Key,string Name) { public override string ToString()=>Name; }
public sealed record StatisticsResultDto(List<StatisticsChartDto> Charts,string Summary,int AvailableMonths);
