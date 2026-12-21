using ACS_View.Application.DTOs;
using ACS_View.Application.Interfaces;
using ACS_View.UseCases.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Globalization;
namespace ACS_View.ViewModels;

public partial class StatisticsViewModel(IMonthlySnapshotService snapshots, IStatisticsService statistics, TimeProvider clock) : BaseViewModel
{
    private List<MonthlySnapshotDto> history = [];
    public List<string> Categories { get; } = ["População", "Saúde", "Visitas"];
    public List<int> Periods { get; } = [3, 6, 12];
    [ObservableProperty] public partial string Category { get; set; } = "População";
    [ObservableProperty] public partial int Period { get; set; } = 6;
    [ObservableProperty] public partial List<string> Months { get; set; } = [];
    [ObservableProperty] public partial string? ReferenceMonth { get; set; }
    [ObservableProperty] public partial List<HistoricalMetricOption> MetricOptions { get; set; } = [];
    [ObservableProperty] public partial List<HistoricalMetricOption> ComparisonOptions { get; set; } = [];
    [ObservableProperty] public partial HistoricalMetricOption? Metric { get; set; }
    [ObservableProperty] public partial HistoricalMetricOption? Comparison { get; set; }
    [ObservableProperty] public partial List<StatisticsChartDto> Charts { get; set; } = [];
    [ObservableProperty] public partial string Summary { get; set; } = "";
    private readonly Dictionary<string, (string? Metric, string? Comparison)> selections = [];
    private readonly Dictionary<(string Category, int Period, string? Month, string? Metric, string? Comparison), StatisticsResultDto> cache = [];
    private const int CacheCapacity = 8;
    private int version;
    private bool updatingOptions;
    private void SaveSelection() => selections[Category] = (Metric?.Key, Comparison?.Key);
    partial void OnCategoryChanging(string value) { SaveSelection(); }
    partial void OnCategoryChanged(string value) { ConfigureOptions(); Calculate(); }
    partial void OnPeriodChanged(int value) => Calculate();
    partial void OnReferenceMonthChanged(string? value) => Calculate();
    partial void OnMetricChanged(HistoricalMetricOption? value) { if (!updatingOptions) { SaveSelection(); Calculate(); } }
    partial void OnComparisonChanged(HistoricalMetricOption? value) { if (!updatingOptions) { SaveSelection(); Calculate(); } }
    public async Task InitializeAsync(DateTime? requested = null)
    {
        var load = ++version; IsLoading = true;
        try
        {
            var data = await snapshots.ReadAvailableAsync(includeExternalVisits: true); if (load != version) return;
            history = data; cache.Clear();
            var now = clock.GetLocalNow(); var current = new DateTime(now.Year, now.Month, 1);
            Months = Enumerable.Range(0, 13).Select(i => current.AddMonths(-i).ToString("yyyy-MM", CultureInfo.InvariantCulture)).ToList();
            var preferred = requested?.ToString("yyyy-MM", CultureInfo.InvariantCulture); ReferenceMonth = preferred != null && Months.Contains(preferred) ? preferred : Months[0];
            ConfigureOptions(); Calculate();
        }
        catch (OperationCanceledException) { }
        catch { Summary = "Não foi possível carregar as estatísticas. Tente novamente."; Charts = []; }
        finally { if (load == version) IsLoading = false; }
    }
    public Task RefreshAsync()
    {
        SaveSelection();
        return InitializeAsync(DateTime.TryParseExact(ReferenceMonth,"yyyy-MM",CultureInfo.InvariantCulture,DateTimeStyles.None,out var selected)?selected:null);
    }
    [RelayCommand] private Task RetryAsync() => RefreshAsync();
    private void ConfigureOptions()
    {
        var saved = selections.GetValueOrDefault(Category);
        var options = Category == "Visitas"
            ? history.SelectMany(h => h.Visits).Where(v => v.CategoryKey != "unclassified").GroupBy(v => v.CategoryKey).Select(g => new HistoricalMetricOption(g.Key, StatisticsService.Label(g.Key))).OrderBy(x => x.Name).ToList()
            : StatisticsService.MetricOptions(history, Category == "Saúde" ? "health" : "general");
        // Replacing ItemsSource can synchronously clear a native Picker's SelectedItem.
        // Restore both selections by key only after both option collections have been replaced.
        updatingOptions = true;
        try
        {
            MetricOptions = [new("", Category == "Saúde" ? "Todos os indicadores" : "Sem seleção"), .. options];
            ComparisonOptions = [new("", "Sem comparação"), .. options];
            Metric = MetricOptions.FirstOrDefault(x => x.Key == saved.Metric) ?? MetricOptions[0];
            Comparison = ComparisonOptions.FirstOrDefault(x => x.Key == saved.Comparison) ?? ComparisonOptions[0];
        }
        finally { updatingOptions = false; }
        SaveSelection();
    }

    private void Calculate()
    {
        if (updatingOptions || !DateTime.TryParseExact(ReferenceMonth, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var reference)) return;
        var key = (Category, Period, ReferenceMonth, Metric?.Key, Comparison?.Key);
        if (!cache.TryGetValue(key, out var result))
        {
            result = statistics.Calculate(history, new(reference, Period, Category,
                string.IsNullOrWhiteSpace(Metric?.Key) ? null : Metric.Key,
                string.IsNullOrWhiteSpace(Comparison?.Key) ? null : Comparison.Key));
            if (cache.Count == CacheCapacity) cache.Clear();
            cache.Add(key, result);
        }
        Charts = result.Charts; Summary = result.Summary;
    }
}
