using ACS_View.Application.Interfaces;
using ACS_View.Domain.Entities;
using ACS_View.Domain.Enums;
using ACS_View.Domain.ValueObjects;
using ACS_View.UseCases.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ACS_View.ViewModels;

public partial class ExternalVisitViewModel(ExternalVisitService service, ICurrentUserContext user) : ObservableObject
{
    private IReadOnlyList<ExternalVisit> records = [];
    private int? owner;
    private int session;

    [ObservableProperty] private bool busy;
    [ObservableProperty] private bool creating;
    [ObservableProperty] private string search = "";
    [ObservableProperty] private string message = "";
    [ObservableProperty] private string summary = "";
    [ObservableProperty] private IReadOnlyList<ExternalVisitListItem> results = [];
    [ObservableProperty] private ExternalVisit draft = new();
    [ObservableProperty] private DateTime? visitDate;
    [ObservableProperty] private string outcome = "Realizada";

    public string[] Outcomes { get; } = ["Realizada", "Ausente", "Recusada"];
    public DateTime Today => DateTime.Today;
    public DateTime EarliestDate => VisitHistoryPeriod.Start(Today);
    public bool ShowingList => !Creating;

    internal Task LoadAsync() => RunAsync(async () =>
    {
        if (!owner.HasValue)
        {
            owner = user.RequireCurrentUserId();
            session = DataChangeTracker.SessionVersion;
        }
        await RefreshAsync();
    });

    private async Task RefreshAsync()
    {
        records = await service.ListAsync(owner!.Value, session);
        var completed = records.Where(v => v.Outcome == VisitStatus.Completed).ToArray();
        Summary = $"Último ano · {records.Count} registros · {completed.Length} realizadas\n" +
            $"Hipertensão {completed.Count(v => v.Hypertension)} · Diabetes {completed.Count(v => v.Diabetes)} · Gestação {completed.Count(v => v.Pregnancy)}\n" +
            $"Puerpério {completed.Count(v => v.Postpartum)} · Bolsa Família {completed.Count(v => v.BolsaFamilia)} · BPC {completed.Count(v => v.Bpc)}\n" +
            $"Menores de 2 anos {completed.Count(v => v.AgeAtVisit is < 2)} · 60 anos ou mais {completed.Count(v => v.AgeAtVisit is >= 60)}";
        Filter();
    }

    partial void OnSearchChanged(string value) => Filter();
    partial void OnCreatingChanged(bool value) => OnPropertyChanged(nameof(ShowingList));

    private void Filter()
    {
        var term = SearchTextNormalizer.Normalize(Search);
        Results = records.Where(v => SearchTextNormalizer.Normalize(v.Name).Contains(term) ||
                SearchTextNormalizer.Normalize(v.Address).Contains(term))
            .Select(v => new ExternalVisitListItem(v)).ToArray();
    }

    [RelayCommand]
    private void New()
    {
        if (Busy || !owner.HasValue) return;
        Draft = new ExternalVisit();
        VisitDate = null;
        Outcome = "Realizada";
        Message = "";
        Creating = true;
    }

    [RelayCommand]
    private void CancelCreation()
    {
        if (Busy) return;
        Message = "";
        Creating = false;
    }

    [RelayCommand]
    private Task RegisterAsync() => RunAsync(async () =>
    {
        if (!Creating || !owner.HasValue) return;
        Draft.VisitDate = VisitDate ?? throw new InvalidOperationException("Informe a data da visita.");
        Draft.Outcome = Outcome switch
        {
            "Realizada" => VisitStatus.Completed,
            "Ausente" => VisitStatus.Absent,
            "Recusada" => VisitStatus.Refused,
            _ => VisitStatus.NoVisit
        };
        await service.RegisterAsync(Draft, owner.Value, session);
        Creating = false;
        Search = "";
        await RefreshAsync();
        Message = "Visita externa registrada.";
    });

    [RelayCommand]
    private Task ShowDetailsAsync(ExternalVisitListItem? item)
    {
        if (item == null || user.CurrentUserId != owner || DataChangeTracker.SessionVersion != session)
            return Task.CompletedTask;
        var visit = item.Visit;
        var indicators = new List<string>();
        if (visit.Hypertension) indicators.Add("Hipertensão");
        if (visit.Diabetes) indicators.Add("Diabetes");
        if (visit.Pregnancy) indicators.Add("Gestação");
        if (visit.Postpartum) indicators.Add("Puerpério");
        if (visit.BolsaFamilia) indicators.Add("Bolsa Família");
        if (visit.Bpc) indicators.Add("BPC");
        var details = new List<string> { item.Subtitle };
        if (!string.IsNullOrWhiteSpace(visit.Address)) details.Add(visit.Address);
        if (visit.BirthDate.HasValue) details.Add($"Nascimento em {visit.BirthDate:dd/MM/yyyy}");
        if (indicators.Count > 0) details.Add(string.Join(" · ", indicators));
        if (!string.IsNullOrWhiteSpace(visit.Notes)) details.Add(visit.Notes);
        return Shell.Current.DisplayAlertAsync(item.Name, string.Join("\n", details), "Fechar");
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (Busy) return;
        Busy = true;
        try { await action(); }
        catch (InvalidOperationException ex) { Message = ex.Message; }
        catch (Exception) { Message = "Não foi possível concluir a operação."; }
        finally { Busy = false; }
    }
}

public sealed record ExternalVisitListItem(ExternalVisit Visit)
{
    public string Name => string.IsNullOrWhiteSpace(Visit.Name) ? "Nome não informado" : Visit.Name;
    public string Subtitle => $"{Visit.VisitDate:dd/MM/yyyy} · {VisitsService.GetStatusLabel(Visit.Outcome.ToString())}" +
        (Visit.AgeAtVisit is { } age ? $" · {age} anos na visita" : "");
}
