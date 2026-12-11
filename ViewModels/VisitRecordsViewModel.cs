using ACS_View.Application.DTOs;
using ACS_View.Application.Interfaces;
using ACS_View.Domain.Enums;
using ACS_View.Domain.ValueObjects;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Diagnostics;
using System.Windows.Input;

namespace ACS_View.ViewModels;

public partial class VisitRecordsViewModel : BaseViewModel
{
    private readonly IVisitsService visitsService;
    private readonly IPatientService patientService;
    private readonly IPersonsInfoPopupService personsInfoPopupService;
    private readonly ISnackbarService snackbarService;
    private readonly DateTime currentMonth = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    private readonly DateTime minimumMonth = VisitHistoryPeriod.FirstVisibleMonth(DateTime.Today);
    private int loadedVersion = -1;
    private bool hasLoaded;
    private bool isPersonPopupOpen;
    private VisitStatus? selectedStatus;
    private DateTime selectedMonth = new(DateTime.Today.Year, DateTime.Today.Month, 1);

    [ObservableProperty] private ObservableCollection<VisitRecordDayGroupDto> visitGroups = [];
    [ObservableProperty] private ObservableCollection<VisitStatusFilterOption> statusFilters = [];
    [ObservableProperty] private string footerText = string.Empty;
    [ObservableProperty] private string monthTitle = string.Empty;
    [ObservableProperty] private bool canGoPreviousMonth;
    [ObservableProperty] private bool canGoNextMonth;
    [ObservableProperty] private bool hasRecords;

    public ICommand SelectStatusCommand { get; }
    public ICommand DeleteVisitCommand { get; }
    public ICommand GoToFamilyCommand { get; }
    public ICommand PreviousMonthCommand { get; }
    public ICommand NextMonthCommand { get; }

    public VisitRecordsViewModel(
        IVisitsService visitsService,
        IPatientService patientService,
        IPersonsInfoPopupService personsInfoPopupService,
        ISnackbarService snackbarService)
    {
        this.visitsService = visitsService;
        this.patientService = patientService;
        this.personsInfoPopupService = personsInfoPopupService;
        this.snackbarService = snackbarService;
        StatusFilters = new ObservableCollection<VisitStatusFilterOption>(
        [
            new("Todos", null, true),
            new("Realizadas", VisitStatus.Completed, false),
            new("Ausentes", VisitStatus.Absent, false),
            new("Recusadas", VisitStatus.Refused, false)
        ]);
        HasRecords = VisitGroups.Sum(group => group.VisitCount) > 0;

        SelectStatusCommand = new Command<VisitStatusFilterOption>(async option => await SelectStatusAsync(option));
        DeleteVisitCommand = new Command<int>(async id => await DeleteVisitAsync(id));
        GoToFamilyCommand = new Command<VisitRecordFamilyGroupDto>(async group => await GoToFamilyAsync(group));
        PreviousMonthCommand = new Command(async () => await ChangeMonthAsync(-1));
        NextMonthCommand = new Command(async () => await ChangeMonthAsync(1));
        UpdateMonthState();
    }

    [RelayCommand]
    private Task ImportVisitsAsync() => Shell.Current.GoToAsync("visitimport");

    [RelayCommand]
    private Task ExternalVisitAsync() => Shell.Current.GoToAsync("externalvisit");

    internal async Task LoadAsync(bool force = false)
    {
        var currentVersion = DataChangeTracker.VisitsVersion + DataChangeTracker.PatientsVersion + DataChangeTracker.HousesVersion;
        if (!force && (isPersonPopupOpen || (hasLoaded && loadedVersion == currentVersion)))
        {
            return;
        }

        try
        {
            await ExecuteWithLoadingAsync(async () =>
            {
                await visitsService.PurgeExpiredVisitsAsync(DateTime.Today);
                var groups = await visitsService.GetVisitRecordGroupsAsync(selectedMonth, selectedStatus);
                VisitGroups = new ObservableCollection<VisitRecordDayGroupDto>(VisitRecordDayGroupDto.FromFamilies(groups));
                var total = groups.Sum(group => group.Visits.Count);
                HasRecords = total > 0;
                FooterText = BuildFooterText(total);
                UpdateMonthState();
                loadedVersion = currentVersion;
                hasLoaded = true;
            });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Erro ao carregar registros de visitas: {ex.Message}");
            await DisplayAlertAsync("Erro", "Nao foi possivel carregar os registros de visitas.");
        }
    }

    private async Task SelectStatusAsync(VisitStatusFilterOption? option)
    {
        if (option is null)
        {
            return;
        }

        selectedStatus = option.Status;
        foreach (var filter in StatusFilters)
        {
            filter.IsSelected = ReferenceEquals(filter, option);
        }

        await LoadAsync(force: true);
    }

    private async Task ChangeMonthAsync(int offset)
    {
        var targetMonth = selectedMonth.AddMonths(offset);
        if (targetMonth < minimumMonth || targetMonth > currentMonth)
        {
            return;
        }

        selectedMonth = targetMonth;
        UpdateMonthState();
        await LoadAsync(force: true);
    }

    private async Task DeleteVisitAsync(int id)
    {
        if (id <= 0)
        {
            return;
        }

        var confirm = await DisplayConfirmationAsync("Excluir visita", "Deseja excluir este registro de visita?", "Excluir");
        if (!confirm)
        {
            return;
        }

        await visitsService.DeleteVisitAsync(id);
        await LoadAsync(force: true);
    }

    private async Task GoToFamilyAsync(VisitRecordFamilyGroupDto? group)
    {
        if (group is null)
        {
            return;
        }

        if (group.FamilyId <= 0)
        {
            await snackbarService.ShowAsync("Este registro de visita não tem uma família vinculada.", SnackbarStyle.Error);
            return;
        }

        if (group.HouseId <= 0)
        {
            await snackbarService.ShowAsync("A família deste registro não tem uma residência vinculada.", SnackbarStyle.Error);
            return;
        }

        await NavigateToAsync("families", new Dictionary<string, object> { { "id", group.HouseId } });
    }

    private static bool CanOpenPerson(VisitRecordDto? visit) => visit is { PatientId: > 0 };

    [RelayCommand(CanExecute = nameof(CanOpenPerson))]
    private async Task OpenPersonAsync(VisitRecordDto? visit)
    {
        if (visit is not { PatientId: > 0 })
        {
            return;
        }

        try
        {
            var patient = await patientService.GetPatientById(visit.PatientId);
            if (patient is null)
            {
                await snackbarService.ShowAsync("O cadastro da pessoa deste registro não foi encontrado.", SnackbarStyle.Error);
                return;
            }

            var visitsVersion = DataChangeTracker.VisitsVersion;
            isPersonPopupOpen = true;
            try
            {
                await personsInfoPopupService.ShowAsync(patient);
            }
            finally
            {
                isPersonPopupOpen = false;
                if (visitsVersion != DataChangeTracker.VisitsVersion)
                {
                    await LoadAsync();
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Erro ao abrir o cadastro da pessoa: {ex.Message}");
            await snackbarService.ShowAsync("Não foi possível abrir o cadastro da pessoa.", SnackbarStyle.Error);
        }
    }

    private string BuildFooterText(int total)
    {
        return selectedStatus switch
        {
            VisitStatus.Completed => total == 1 ? "1 visita realizada" : $"{total} visitas realizadas",
            VisitStatus.Absent => total == 1 ? "1 ausente encontrado" : $"{total} ausentes encontrados",
            VisitStatus.Refused => total == 1 ? "1 recusa encontrada" : $"{total} recusas encontradas",
            _ => total == 1 ? "1 registro encontrado" : $"{total} registros encontrados"
        };
    }

    private void UpdateMonthState()
    {
        var culture = new CultureInfo("pt-BR");
        var title = selectedMonth.ToString("MMMM yyyy", culture);
        MonthTitle = char.ToUpper(title[0], culture) + title[1..];
        CanGoPreviousMonth = selectedMonth > minimumMonth;
        CanGoNextMonth = selectedMonth < currentMonth;
    }
}

public partial class VisitStatusFilterOption : ObservableObject
{
    [ObservableProperty] private bool isSelected;

    public VisitStatusFilterOption(string label, VisitStatus? status, bool isSelected)
    {
        Label = label;
        Status = status;
        this.isSelected = isSelected;
    }

    public string Label { get; }
    public VisitStatus? Status { get; }
}
