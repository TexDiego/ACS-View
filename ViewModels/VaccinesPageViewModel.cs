using ACS_View.Application.DTOs;
using ACS_View.Application.Interfaces;
using ACS_View.Domain.Entities;
using ACS_View.Domain.Enums;
using ACS_View.Domain.ValueObjects;
using ACS_View.Views;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Collections.ObjectModel;
using System.Windows.Input;

namespace ACS_View.ViewModels
{
    public partial class VaccinesPageViewModel : BaseViewModel
    {
        private readonly IPatientService _patientService;
        private readonly IVaccineService _vaccineService;
        private readonly IPopupService _popupService;
        private int? _loadedPatientId;
        private int _loadVersion;
        private bool _refreshOnReturn;

        [ObservableProperty] private Patient? healthRecord;
        [ObservableProperty] private bool hasPatient;
        [ObservableProperty] private bool showOnlyLate;
        [ObservableProperty] private int appliedCount;
        [ObservableProperty] private int pendingCount;
        [ObservableProperty] private int lateCount;
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasOverdueDoses))]
        private IReadOnlyList<PatientVaccineDoseDto> overdueBatchDoses = [];

        public ObservableCollection<VaccineDoseCardViewModel> Doses { get; } = [];
        public ObservableCollection<VaccineDoseCardViewModel> FilteredDoses { get; } = [];

        public ICommand RegisterApplicationCommand { get; }
        public ICommand EditApplicationCommand { get; }
        public ICommand RegisterNewDoseCommand { get; }
        public ICommand RemoveApplicationCommand { get; }
        public ICommand OpenVaccineInfoCommand { get; }
        public ICommand ToggleLateFilterCommand { get; }
        public ICommand OpenVaccineCalendar { get; }

        public string LateFilterText => ShowOnlyLate ? "Mostrar todas" : "Apenas atrasadas";
        public string ScheduleNotice => VaccineDoseCatalog.ScheduleNotice;
        public bool HasOverdueDoses => OverdueBatchDoses.Count > 0;

        public VaccinesPageViewModel(IPatientService patientService, IVaccineService vaccineService, IPopupService popupService)
        {
            _patientService = patientService;
            _vaccineService = vaccineService;
            _popupService = popupService;

            RegisterApplicationCommand = new Command<VaccineDoseCardViewModel>(async dose => await OpenApplicationPopupAsync(dose));
            EditApplicationCommand = new Command<VaccineDoseCardViewModel>(async dose => await OpenApplicationPopupAsync(dose));
            RegisterNewDoseCommand = new Command<VaccineDoseCardViewModel>(async dose => await OpenApplicationPopupAsync(dose, true));
            RemoveApplicationCommand = new Command<VaccineDoseCardViewModel>(async dose => await RemoveApplicationAsync(dose));
            OpenVaccineInfoCommand = new Command<VaccineDoseCardViewModel>(async dose => await OpenVaccineInfoAsync(dose));
            ToggleLateFilterCommand = new Command(() => ShowOnlyLate = !ShowOnlyLate);
            OpenVaccineCalendar = new Command(async () => await Shell.Current.GoToAsync(nameof(VaccineCalendarPage)));
        }

        public async Task LoadPatientAsync(int patientId)
        {
            if (patientId < 0)
            {
                await DisplayAlertAsync("Erro", "Paciente invalido.", "Voltar");
                return;
            }

            if (!_refreshOnReturn && _loadedPatientId == patientId && HealthRecord is not null && Doses.Count > 0)
            {
                return;
            }

            _refreshOnReturn = false;
            var loadVersion = Interlocked.Increment(ref _loadVersion);
            HealthRecord = null;
            HasPatient = false;
            IsLoading = true;
            OverdueBatchDoses = [];
            Doses.Clear();
            FilteredDoses.Clear();
            RefreshSummaries();

            try
            {
                var patient = await _patientService.GetPatientById(patientId);

                if (loadVersion != _loadVersion)
                {
                    return;
                }

                if (patient is null)
                {
                    await DisplayAlertAsync("Erro", "Paciente nao encontrado.", "Voltar");
                    return;
                }

                var schedule = await _vaccineService.GetScheduleForPatientAsync(patientId);

                if (loadVersion != _loadVersion)
                {
                    return;
                }

                if (schedule is null)
                {
                    await DisplayAlertAsync("Erro", "Cartao vacinal nao encontrado.", "Voltar");
                    return;
                }

                OverdueBatchDoses = schedule.OverdueBatchDoses;
                HealthRecord = patient;
                foreach (var dose in SortDoses(schedule.Doses))
                {
                    Doses.Add(new VaccineDoseCardViewModel(dose));
                }

                HasPatient = true;
                _loadedPatientId = patientId;
                RefreshSummaries();
                RefreshFilteredDoses();
            }
            finally
            {
                if (loadVersion == _loadVersion)
                {
                    IsLoading = false;
                }
            }
        }

        partial void OnShowOnlyLateChanged(bool value)
        {
            OnPropertyChanged(nameof(LateFilterText));
            RefreshFilteredDoses();
        }

        [RelayCommand]
        private async Task OpenOverdueBatchAsync()
        {
            if (HealthRecord is not { } patient || _loadedPatientId != patient.Id || !HasOverdueDoses)
            {
                return;
            }

            var viewModel = new VaccineBatchViewModel(_vaccineService, patient, SortDoses(OverdueBatchDoses));
            try
            {
                _refreshOnReturn = true;
                await Shell.Current.Navigation.PushModalAsync(new VaccineBatchPage(viewModel));
            }
            catch (Exception ex)
            {
                await DisplayAlertAsync("Erro", ex.Message, "Voltar");
            }
        }

        private async Task OpenApplicationPopupAsync(VaccineDoseCardViewModel? card, bool newPeriodicDose = false)
        {
            if (card is null || _loadedPatientId is not int patientId || HealthRecord is null)
            {
                return;
            }

            var result = await _popupService.ShowAsync<VaccineApplicationRequestDto>(
                new VaccineApplicationPopup(patientId, card.Dose, newPeriodicDose));

            if (result.WasDismissed || result.Result is not VaccineApplicationRequestDto request)
            {
                return;
            }

            if (request.IsNewPeriodicApplication)
            {
                try { await _vaccineService.ApplyDoseAsync(request); }
                catch (Exception ex) { await DisplayAlertAsync("Erro", ex.Message, "Voltar"); return; }
                await RefreshAfterChangeAsync(patientId);
                return;
            }
            await ApplyApplicationOptimisticallyAsync(card, request);
        }

        private async Task OpenVaccineInfoAsync(VaccineDoseCardViewModel? card)
        {
            if (card is null)
            {
                return;
            }

            await _popupService.ShowAsync(new VaccinesInfo(card.Dose));
        }

        private async Task ApplyApplicationOptimisticallyAsync(VaccineDoseCardViewModel card, VaccineApplicationRequestDto request)
        {
            if (HealthRecord is null)
            {
                return;
            }

            var previous = card.Dose;
            var optimistic = CreateDoseDto(previous, request.ApplicationDate, request.LotNumber, request.Notes,true);
            UpdateCard(card, optimistic);

            try
            {
                await _vaccineService.ApplyDoseAsync(request);
            }
            catch (Exception ex)
            {
                UpdateCard(card, previous);
                await DisplayAlertAsync("Erro", ex.Message, "Voltar");
                return;
            }
            await RefreshAfterChangeAsync(request.PatientId);
        }

        private async Task RemoveApplicationAsync(VaccineDoseCardViewModel? card)
        {
            if (card is null || _loadedPatientId is not int patientId || !card.IsApplied)
            {
                return;
            }

            var shouldRemove = await DisplayConfirmationAsync(
                "Remover registro",
                "Deseja remover a aplicacao registrada para esta dose?",
                "Remover");

            if (!shouldRemove)
            {
                return;
            }

            var previous = card.Dose;
            var optimistic = CreateDoseDto(previous, null, string.Empty, string.Empty);
            UpdateCard(card, optimistic);

            try
            {
                await _vaccineService.RemoveDoseApplicationAsync(patientId, previous.Definition.DoseKey);
            }
            catch (Exception ex)
            {
                UpdateCard(card, previous);
                await DisplayAlertAsync("Erro", ex.Message, "Voltar");
                return;
            }
            await RefreshAfterChangeAsync(patientId);
        }

        private async Task RefreshAfterChangeAsync(int patientId)
        {
            _refreshOnReturn = true;
            try
            {
                await LoadPatientAsync(patientId);
            }
            catch (Exception ex)
            {
                _refreshOnReturn = true;
                await DisplayAlertAsync("Registro atualizado", $"A alteração foi salva, mas o cartão não pôde ser recarregado. Abra-o novamente. {ex.Message}", "Voltar");
            }
        }

        private PatientVaccineDoseDto CreateDoseDto(
            PatientVaccineDoseDto previous,
            DateTime? applicationDate,
            string lotNumber,
            string notes,bool isApplied=false)
        {
            var status = VaccineStatusCalculator.Calculate(
                HealthRecord!.BirthDate,
                DateTime.Today,
                previous.Definition,
                applicationDate);
            if(isApplied && applicationDate==null)status=VaccineStatus.Applied;

            return previous with
            {
                ApplicationDate = applicationDate?.Date,
                LotNumber = lotNumber.Trim(),
                Notes = notes.Trim(),
                Status = status
            };
        }

        private void UpdateCard(VaccineDoseCardViewModel card, PatientVaccineDoseDto dose)
        {
            card.Dose = dose;
            RefreshSummaries();
            RefreshFilteredDoses();
        }

        private void RefreshSummaries()
        {
            var totals = VaccineScheduleTotals.From(Doses.Select(card => card.Dose));
            AppliedCount = totals.Applied;
            PendingCount = totals.Pending;
            LateCount = totals.Late;
        }

        private void RefreshFilteredDoses()
        {
            FilteredDoses.Clear();
            var source = ShowOnlyLate
                ? Doses.Where(dose => dose.Status == VaccineStatus.Late)
                : Doses;

            foreach (var dose in source.OrderBy(dose => GetStatusSort(dose.Status)).ThenBy(dose => dose.RecommendedDate))
            {
                FilteredDoses.Add(dose);
            }
        }

        internal static IEnumerable<PatientVaccineDoseDto> SortDoses(IEnumerable<PatientVaccineDoseDto> doses)
        {
            return doses
                .OrderBy(dose => GetStatusSort(dose.Status))
                .ThenBy(dose => dose.RecommendedDate)
                .ThenBy(dose => dose.Definition.VaccineName)
                .ThenBy(dose => dose.Definition.DoseLabel);
        }

        private static int GetStatusSort(VaccineStatus status)
        {
            return status switch
            {
                VaccineStatus.Late => 0,
                VaccineStatus.Due => 1,
                VaccineStatus.NotYetDue => 2,
                VaccineStatus.AppliedLate => 3,
                VaccineStatus.Applied => 4,
                _ => 5
            };
        }
    }

    public partial class VaccineDoseCardViewModel : ObservableObject
    {
        [ObservableProperty] private PatientVaccineDoseDto dose;

        public VaccineDoseCardViewModel(PatientVaccineDoseDto dose)
        {
            this.dose = dose;
        }

        public VaccineStatus Status => Dose.Status;
        public string VaccineName => Dose.Definition.VaccineName;
        public string DoseName => Dose.Definition.DoseLabel;
        public string AgeLabel => Dose.Definition.AgeLabel ?? FormatRecommendedAge(Dose.Definition.MinAgeMonths);
        public string Guidance => Dose.Definition.Guidance ?? string.Empty;
        public DateTime RecommendedDate => Dose.RecommendedDate;
        public bool IsApplied => Dose.IsApplied;
        public bool CanRemove => Dose.IsApplied;
        public bool CanRegisterNewDose => Dose.IsApplied && Dose.Definition.AllowsPeriodicApplications;
        public string PrimaryActionText => Dose.IsApplied ? "Editar aplicacao" : "Registrar aplicacao";
        public string StatusText => Dose.Status switch
        {
            VaccineStatus.NotYetDue => "Ainda nao indicada",
            VaccineStatus.Due => "Pendente",
            VaccineStatus.Late => "Atrasada",
            VaccineStatus.Applied => "Aplicada",
            VaccineStatus.AppliedLate => "Aplicada com atraso",
            VaccineStatus.RequiresAssessment => "Conferir indicação / histórico",
            VaccineStatus.OutsideRoutine => "Fora da rotina atual",
            _ => "Indefinida"
        };
        public string ApplicationDateText => Dose.ApplicationDate.HasValue
            ? $"Aplicada em {Dose.ApplicationDate.Value:dd/MM/yyyy}"
            : Dose.IsApplied ? "Aplicada; data não informada" : "Sem registro de aplicacao";
        public string DeadlineText => !Dose.HasAgeBasedSchedule ? "Aprazamento conforme avaliação do esquema"
            : Dose.Status == VaccineStatus.OutsideRoutine ? "Limite de idade da rotina ultrapassado; avaliar resgate"
            : Dose.MaximumDate.HasValue
            ? $"Janela recomendada até: {Dose.MaximumDate.Value:dd/MM/yyyy}"
            : $"Recomendada em: {Dose.RecommendedDate:dd/MM/yyyy}";
        public string NotesText => string.IsNullOrWhiteSpace(Dose.Notes) ? string.Empty : Dose.Notes;
        public bool HasNotes => !string.IsNullOrWhiteSpace(Dose.Notes);
        public Color StatusColor => Dose.Status switch
        {
            VaccineStatus.Late => Colors.Red,
            VaccineStatus.AppliedLate => Colors.Orange,
            VaccineStatus.Applied => Colors.Green,
            VaccineStatus.Due => Colors.Goldenrod,
            _ => Colors.Gray
        };

        partial void OnDoseChanged(PatientVaccineDoseDto value)
        {
            OnPropertyChanged(nameof(Status));
            OnPropertyChanged(nameof(VaccineName));
            OnPropertyChanged(nameof(DoseName));
            OnPropertyChanged(nameof(AgeLabel));
            OnPropertyChanged(nameof(Guidance));
            OnPropertyChanged(nameof(RecommendedDate));
            OnPropertyChanged(nameof(IsApplied));
            OnPropertyChanged(nameof(CanRemove));
            OnPropertyChanged(nameof(CanRegisterNewDose));
            OnPropertyChanged(nameof(PrimaryActionText));
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(ApplicationDateText));
            OnPropertyChanged(nameof(DeadlineText));
            OnPropertyChanged(nameof(NotesText));
            OnPropertyChanged(nameof(HasNotes));
            OnPropertyChanged(nameof(StatusColor));
        }

        private static string FormatRecommendedAge(int? months)
        {
            if (!months.HasValue)
            {
                return "Qualquer idade";
            }

            if (months.Value == 0)
            {
                return "Ao nascer";
            }

            if (months.Value < 12)
            {
                return $"{months.Value} meses";
            }

            return months.Value % 12 == 0
                ? $"{months.Value / 12} anos"
                : $"{months.Value} meses";
        }
    }
}
