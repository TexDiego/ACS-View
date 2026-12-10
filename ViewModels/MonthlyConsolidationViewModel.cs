using ACS_View.Application.Interfaces;
using ACS_View.Application.DTOs;
using ACS_View.Domain.Entities;
using ACS_View.UseCases.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Globalization;
namespace ACS_View.ViewModels;

public sealed record ConsolidationRow(string Name, string Value, string Status = "");
public partial class MonthlyConsolidationViewModel(IMonthlySnapshotService service, TimeProvider clock) : BaseViewModel
{
    private DateTime selected;
    private int loadVersion;
    private DateTime CurrentMonth => new(clock.GetLocalNow().Year, clock.GetLocalNow().Month, 1);
    [ObservableProperty] public partial string MonthTitle { get; set; } = "";
    [ObservableProperty] public partial string StatusText { get; set; } = "";
    [ObservableProperty] public partial List<ConsolidationRow> General { get; set; } = [];
    [ObservableProperty] public partial List<ConsolidationRow> Health { get; set; } = [];
    [ObservableProperty] public partial List<ConsolidationRow> VisitResults { get; set; } = [];
    [ObservableProperty] public partial List<ConsolidationRow> Visits { get; set; } = [];
    [ObservableProperty] public partial bool CanGoPreviousMonth { get; set; }
    [ObservableProperty] public partial bool CanGoNextMonth { get; set; }
    public async Task InitializeAsync(DateTime? requested = null)
    {
        selected = requested ?? CurrentMonth;
        if (selected > CurrentMonth) selected = CurrentMonth;
        if (selected < CurrentMonth.AddMonths(-12)) selected = CurrentMonth.AddMonths(-12);
        await LoadAsync();
    }
    [RelayCommand] private async Task PreviousMonthAsync() { if (CanGoPreviousMonth) { selected = selected.AddMonths(-1); await LoadAsync(); } }
    [RelayCommand] private async Task NextMonthAsync() { if (CanGoNextMonth) { selected = selected.AddMonths(1); await LoadAsync(); } }
    public Task RefreshAsync() => LoadAsync();
    [RelayCommand] private Task RetryAsync() => LoadAsync();
    [RelayCommand] private Task StatisticsAsync() => NavigateToAsync("statistics?month=" + selected.ToString("yyyy-MM", CultureInfo.InvariantCulture));
    private async Task LoadAsync()
    {
        var version = ++loadVersion; IsLoading = true;
        selected = selected < CurrentMonth.AddMonths(-12) ? CurrentMonth.AddMonths(-12) : selected > CurrentMonth ? CurrentMonth : selected;
        MonthTitle = selected.ToString("MMMM 'de' yyyy", CultureInfo.GetCultureInfo("pt-BR"));
        CanGoPreviousMonth = selected > CurrentMonth.AddMonths(-12); CanGoNextMonth = selected < CurrentMonth;
        General = []; Health = []; Visits = []; VisitResults = [];
        try
        {
            var list = await service.ReadAvailableAsync(); if (version != loadVersion) return;
            var dto = list.FirstOrDefault(h => h.Snapshot.Year == selected.Year && h.Snapshot.Month == selected.Month);
            if (dto == null) { StatusText = "Competência sem dados disponíveis."; return; }
            var s = dto.Snapshot;
            StatusText = s.Id==0 ? "Competência sem consolidado arquivado. "
                : s.Status==ACS_View.Domain.Enums.SnapshotStatus.Provisional
                    ? (selected==CurrentMonth ? "Mês vigente — resultado parcial e provisório. " : "Competência pendente de fechamento. ")
                    : "Consolidado encerrado. ";
            StatusText += s.HasPopulation ? $"População na captura de {s.CapturedAt:g}. " : "Dados populacionais indisponíveis. ";
            if(s.ClosedAt.HasValue) StatusText += $"Fechamento: {s.ClosedAt:g}. ";
            if(s.HasPopulation && s.Status==ACS_View.Domain.Enums.SnapshotStatus.Closed && s.IsPartial)
                StatusText += "A população corresponde à última fotografia observada, sem reconstrução presumida do fim do mês. ";
            if(s.HasPopulation && s.CapturedVersion!=s.DirtyVersion) StatusText += "Havia alterações pendentes na captura populacional. ";
            if(s.RetentionBlocked) StatusText += "Retenção suspensa por salto de data. Confira o relógio. ";
            if(dto.VisitsFromHistory) StatusText += s.Id>0 && s.Status==ACS_View.Domain.Enums.SnapshotStatus.Closed ? $"Visitas: fechamento preservado e importações posteriores, consultadas em {dto.VisitsReadAt:g}. " : $"Visitas atualizadas do histórico em {dto.VisitsReadAt:g}. ";
            if(dto.VisitsUpdatedAfterClosing) StatusText += "Inclui visitas importadas após o fechamento; os valores arquivados foram preservados. ";
            General = dto.Metrics.Where(m => m.MetricGroup == "general").Select(Row).ToList(); Health = dto.Metrics.Where(m => m.MetricGroup == "health").Select(Row).ToList();
            VisitResults = dto.Visits.Where(v => !v.CategoryKey.StartsWith("line:")).Select(VisitRow).ToList();
            Visits = dto.Visits.Where(v => v.CategoryKey.StartsWith("line:")).Select(VisitRow).ToList();
            await service.MarkViewedAsync(s.Id);
        }
        catch (OperationCanceledException) { }
        catch { if (version == loadVersion) StatusText = "Não foi possível carregar. Tente novamente."; }
        finally { if (version == loadVersion) IsLoading = false; }
    }
    private static ConsolidationRow VisitRow(MonthlyVisitSnapshot v) => new(v.CategoryKey switch { "total" => "Total de registros", "unclassified" => "Realizadas sem classificação histórica", _ => StatisticsService.Label(v.CategoryKey) }, v.Value.ToString(), v.CategoryKey switch { "Completed" => "Realizada", "Absent" => "Ausente", "Refused" => "Recusada", _ => "" });
    private static ConsolidationRow Row(MonthlyMetricSnapshot m) => new(m.DisplayName, m.Value?.ToString() ?? "Indisponível");
}
