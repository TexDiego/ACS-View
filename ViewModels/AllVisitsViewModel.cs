using ACS_View.Application.DTOs;
using ACS_View.Application.Interfaces;
using ACS_View.Domain.ValueObjects;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Input;

namespace ACS_View.ViewModels;

public partial class AllVisitsViewModel : BaseViewModel
{
    private readonly IVisitsService visitsService;

    [ObservableProperty] private ObservableCollection<VisitOverviewMetricCard> metrics = [];
    [ObservableProperty] private ObservableCollection<VisitSuggestionDto> suggestionsPreview = [];
    [ObservableProperty] private bool hasSuggestions;

    private ICommand? openRecordsCommand;
    public ICommand OpenRecordsCommand => openRecordsCommand ??= new Command(async () => await NavigateToAsync("visitrecords"));
    private ICommand? openSuggestionsCommand;
    public ICommand OpenSuggestionsCommand => openSuggestionsCommand ??= new Command(async () => await NavigateToAsync("visitsuggestions"));
    private ICommand? goToHouseCommand;
    public ICommand GoToHouseCommand => goToHouseCommand ??= new Command<int>(async id => await GoToHouse(id));
    private ICommand? refresh;
    public ICommand Refresh => refresh ??= new Command(async () => await LoadVisitsAsync(force: true));

    [RelayCommand]
    private Task ImportVisitsAsync() => NavigateToAsync("visitimport");

    [RelayCommand]
    private Task ExternalVisitAsync() => NavigateToAsync("externalvisit");

    public AllVisitsViewModel(IVisitsService visitsService)
    {
        this.visitsService = visitsService;
    }

    private DateTime loadedDay;
    private int loadedVersion = -1;
    private int loadedSession = -1;
    private bool refreshing;
    internal async Task LoadVisitsAsync(bool force = false)
    {
        var day = DateTime.Today;
        var version = DataChangeTracker.MetricsVersion;
        var session = DataChangeTracker.SessionVersion;
        if (refreshing || (!force && loadedDay == day && loadedVersion == version && loadedSession == session)) return;
        refreshing = true;
        IsLoading = true;

        try
        {
            await ExecuteWithLoadingAsync(async () =>
            {
                await visitsService.PurgeExpiredVisitsAsync(day);
                var overview = await visitsService.GetMonthlyOverviewAsync(day);
                if (session != DataChangeTracker.SessionVersion) return;
                var suggestions = await visitsService.GetVisitSuggestionsPreviewAsync(day);
                if (session != DataChangeTracker.SessionVersion) return;
                Metrics = new ObservableCollection<VisitOverviewMetricCard>(BuildMetrics(overview));
                SuggestionsPreview = new ObservableCollection<VisitSuggestionDto>(suggestions);
                HasSuggestions = SuggestionsPreview.Count > 0;
                loadedDay = day;
                loadedVersion = version;
                loadedSession = session;

            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Debug.WriteLine($"Erro ao carregar visitas: {ex.Message}");
            if (session == DataChangeTracker.SessionVersion) await DisplayAlertAsync("Erro", "Não foi possível carregar as visitas.");
        }
        finally
        {
            refreshing = false;
            IsLoading = false;
        }
    }

    private async Task GoToHouse(int id)
    {
        if (id <= 0)
        {
            return;
        }

        await NavigateToAsync("families", new Dictionary<string, object> { { "id", id } });
    }

    private static IEnumerable<VisitOverviewMetricCard> BuildMetrics(VisitMonthlyOverviewDto overview)
    {
        yield return new("Total", overview.TotalVisits.ToString());
        yield return new("Realizadas", overview.CompletedVisits.ToString());
        yield return new("Ausentes", overview.AbsentVisits.ToString());
        yield return new("Recusadas", overview.RefusedVisits.ToString());
        yield return new("Registros: Crianças", overview.ChildVisits.ToString());
        yield return new("Registros: Gestantes/puerperas", overview.PregnancyPostpartumVisits.ToString());
        yield return new("Registros: Hipertensão", overview.HypertensionVisits.ToString());
        yield return new("Registros: Diabetes", overview.DiabetesVisits.ToString());
        yield return new("Registros: Idosos", overview.ElderlyVisits.ToString());
        yield return new("Registros: Benefícios", overview.BenefitVisits.ToString());
    }
}

public sealed record VisitOverviewMetricCard(string Title, string Value);
