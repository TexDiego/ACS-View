using ACS_View.Application.Interfaces;
using ACS_View.Domain.Entities;
using ACS_View.Domain.Enums;
using ACS_View.Domain.ValueObjects;
using ACS_View.UseCases.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ACS_View.ViewModels;

public partial class ExternalVisitViewModel(VisitImportService service, ICurrentUserContext user) : ObservableObject
{
    private List<Patient> patients = [];
    private int? owner;
    private int session;

    [ObservableProperty] private bool busy;
    [ObservableProperty] private bool creating;
    [ObservableProperty] private Patient? selected;
    [ObservableProperty] private string search = "";
    [ObservableProperty] private string message = "";
    [ObservableProperty] private IReadOnlyList<Patient> results = [];
    [ObservableProperty] private Patient draft = new();
    [ObservableProperty] private DateTime? draftBirth;
    [ObservableProperty] private DateTime date = DateTime.Today;
    [ObservableProperty] private string notes = "";
    [ObservableProperty] private string outcome = "Realizada";

    public string[] SexOptions { get; } = ["Indeterminado", "Feminino", "Masculino"];
    public string[] Outcomes { get; } = ["Realizada", "Ausente", "Recusada"];
    public DateTime Today => DateTime.Today;
    public DateTime EarliestDate => VisitHistoryPeriod.Start(Today);
    public bool HasSelected => Selected != null;

    internal Task LoadAsync() => RunAsync(async () =>
    {
        if (!owner.HasValue)
        {
            owner = user.RequireCurrentUserId();
            session = DataChangeTracker.SessionVersion;
        }
        var selectedId = Selected?.Id;
        patients = await service.GetPatientsAsync(owner.Value, session);
        Filter();
        Selected = patients.FirstOrDefault(p => p.Id == selectedId);
    });

    partial void OnSearchChanged(string value) => Filter();
    partial void OnSelectedChanged(Patient? value) => OnPropertyChanged(nameof(HasSelected));

    private void Filter()
    {
        var name = VisitImportService.IdentityName(Search);
        var digits = string.Concat((Search ?? "").Where(char.IsDigit));
        var matches = patients.Where(p => name == "" ? p.IsNonTerritorial :
            VisitImportService.IdentityName(p.Name).Contains(name) || (digits.Length >= 3 && p.SusNumbers.Any(n => n.Contains(digits))));
        Results = matches.OrderBy(p => p.Name).Take(100).ToArray();
    }

    [RelayCommand]
    private void New()
    {
        Draft = new Patient();
        DraftBirth = null;
        Creating = true;
    }

    [RelayCommand]
    private void CancelCreation() => Creating = false;

    [RelayCommand]
    private Task CreateAsync() => RunAsync(async () =>
    {
        if (!owner.HasValue) return;
        Draft.BirthDate = DraftBirth ?? throw new InvalidOperationException("Informe a data de nascimento.");
        if (!await Shell.Current.DisplayAlertAsync("Confirmar cadastro",
            $"Cadastrar {Draft.Name} como fora de área, com nascimento em {Draft.BirthDate:dd/MM/yyyy}?", "Cadastrar", "Voltar")) return;
        var id = await service.CreateExternalPatientAsync(Draft, owner.Value, session);
        Creating = false;
        Search = Draft.Name;
        patients = await service.GetPatientsAsync(owner.Value, session);
        Filter();
        Selected = patients.Single(p => p.Id == id);
        Message = "Cadastro criado. Você pode editar a saúde antes de registrar a visita.";
    });

    [RelayCommand]
    private Task EditAsync() => RunAsync(async () =>
    {
        if (Selected == null || user.CurrentUserId != owner || DataChangeTracker.SessionVersion != session) return;
        await Shell.Current.GoToAsync($"addregister?patientId={Selected.Id}");
    });

    [RelayCommand]
    private Task RegisterAsync() => RunAsync(async () =>
    {
        var patient = Selected;
        if (patient == null || !owner.HasValue) return;
        var status = Outcome switch
        {
            "Realizada" => VisitStatus.Completed,
            "Ausente" => VisitStatus.Absent,
            "Recusada" => VisitStatus.Refused,
            _ => VisitStatus.NoVisit
        };
        if (!await Shell.Current.DisplayAlertAsync("Registrar visita", $"{patient.Name} · {Date:dd/MM/yyyy} · {Outcome}", "Registrar", "Voltar")) return;
        await service.RegisterExternalAsync(patient.Id, Date, status, Notes, owner.Value, session);
        Notes = "";
        Message = "Visita registrada.";
    });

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
