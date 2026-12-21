using ACS_View.Application.DTOs;
using ACS_View.Application.Interfaces;
using ACS_View.Domain.ValueObjects;
using CommunityToolkit.Mvvm.ComponentModel;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Input;

namespace ACS_View.ViewModels;

public partial class VisitSuggestionsViewModel : BaseViewModel
{
    private const int PageSize = 40;
    private readonly IVisitsService visitsService;
    private List<VisitSuggestionDto> rankedCards = [];
    private CancellationTokenSource? loading;
    private DateTime loadedDay;
    private int loadedVersion = -1;
    private int loadedSession = -1;

    [ObservableProperty] private ObservableCollection<VisitSuggestionDto> suggestions = [];
    [ObservableProperty] private string footerText = string.Empty;
    [ObservableProperty] private bool showEmptyView = false;

    private ICommand? goToHouseCommand;
    public ICommand GoToHouseCommand => goToHouseCommand ??= new Command<int>(async id => await GoToHouseAsync(id));
    private ICommand? refresh;
    public ICommand Refresh => refresh ??= new Command(async () => await LoadAsync(true));

    public VisitSuggestionsViewModel(IVisitsService visitsService)
    {
        this.visitsService = visitsService;
    }

    internal async Task LoadAsync(bool force = false)
    {
        var day = DateTime.Today;
        var version = DataChangeTracker.MetricsVersion;
        var session = DataChangeTracker.SessionVersion;
        if (loading is not null || (!force && loadedDay == day && loadedVersion == version && loadedSession == session))
            return;

        using var request = new CancellationTokenSource();
        loading = request;
        IsLoading = true;
        ShowEmptyView = false;
        try
        {
            await visitsService.PurgeExpiredVisitsAsync(day);
            request.Token.ThrowIfCancellationRequested();
            var cards = await visitsService.GetVisitSuggestionCardsAsync(day, request.Token);
            if (request.IsCancellationRequested || session != DataChangeTracker.SessionVersion) return;

            rankedCards = cards;
            Suggestions = new ObservableCollection<VisitSuggestionDto>(cards.Take(PageSize));
            FooterText = cards.Count == 1 ? "1 sugestão pendente" : $"{cards.Count} sugestões pendentes";
            loadedDay = day;
            loadedVersion = version;
            loadedSession = session;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Debug.WriteLine($"Erro ao carregar sugestões de visita: {ex.GetType().Name}");
            if (!request.IsCancellationRequested && session == DataChangeTracker.SessionVersion)
                await DisplayAlertAsync("Erro", "Não foi possível carregar as sugestões de visita.");
        }
        finally
        {
            if (ReferenceEquals(loading, request))
            {
                loading = null;
                IsLoading = false;
                ShowEmptyView = Suggestions.Count == 0;
            }
        }
    }

    internal void CancelLoading()
    {
        var request = loading;
        loading = null;
        request?.Cancel();
        IsLoading = false;
    }

    internal void LoadMore()
    {
        if (loading is not null || loadedSession != DataChangeTracker.SessionVersion) return;
        var end = Math.Min(Suggestions.Count + PageSize, rankedCards.Count);
        for (var index = Suggestions.Count; index < end; index++)
            Suggestions.Add(rankedCards[index]);
    }

    private async Task GoToHouseAsync(int id)
    {
        if (id <= 0)
        {
            await DisplayAlertAsync("Residência não vinculada", "Esta pessoa ainda não possui residência vinculada para abrir a página de famílias.");
            return;
        }

        await NavigateToAsync("families", new Dictionary<string, object> { { "id", id } });
    }
}
