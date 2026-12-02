using ACS_View.Application.Interfaces;
using ACS_View.ViewModels;

namespace ACS_View.Views;

public partial class Registers : ContentPage, ACS_View.Application.Interfaces.ITabReselectionAware, IQueryAttributable
{
    public async Task OnTabReselectedAsync(Func<bool> isStillActive)
    {
        Interlocked.Increment(ref _loadVersion);
        // Keep consumed metric IDs/legacy condition so cached Shell queries stay consumed.
        await _viewModel.ResetTabAsync();
        if (!isStillActive()) return;
#if WINDOWS
        ((Desktop.DesktopRegisters)Content).ScrollToTop();
#endif
    }

    private readonly AddRegisterViewModel _addRegisterViewModel;
    private readonly IDialogService _dialogService;
    private readonly RegistersViewModel _viewModel;

    private string _condition = "ALL";
    private string? _lastMetricNavigationId;
    private bool _hasAppliedLegacyMetricFilter;
    private bool _hasAppeared;
    private int _loadVersion;

    public Registers(
        IPatientService patientService,
        ICidRepository cidRepo,
        IPatientCidRepository patientCid,
        ISQLiteConditionsRepository conditionsRepository,
        IPatientBolsaFamiliaRepository bolsaFamiliaRepository,
        IPatientInsulinDependencyRepository insulinDependencyRepository,
        IPregnancyService pregnancyService,
        ICareNotificationService careNotificationService,
        IPopupService popupService,
        IDialogService dialogService,
        RegistersViewModel viewModel,
        IPatientPhoneService phoneService)
    {
        InitializeComponent();
#if WINDOWS
        Content = new Desktop.DesktopRegisters();
#endif
        _dialogService = dialogService;
        _addRegisterViewModel = new(patientService, cidRepo, patientCid, conditionsRepository, bolsaFamiliaRepository, insulinDependencyRepository, pregnancyService, careNotificationService, popupService, phoneService);
        BindingContext = _viewModel = viewModel;
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue("condition", out var condition))
        {
            var incomingCondition = condition?.ToString() ?? "ALL";
            var incomingNavigationId = query.TryGetValue("metricNavigationId", out var navigationId)
                ? navigationId?.ToString()
                : null;

            if (ShouldIgnoreMetricFilter(incomingCondition, incomingNavigationId))
            {
                return;
            }

            _condition = incomingCondition;
            _lastMetricNavigationId = incomingNavigationId;
            _hasAppliedLegacyMetricFilter = string.IsNullOrWhiteSpace(incomingNavigationId);
            _viewModel.SetFilter(_condition);

            if (_hasAppeared)
            {
                _ = LoadDataOnAppearAsync();
            }
        }
    }

    private bool ShouldIgnoreMetricFilter(string incomingCondition, string? incomingNavigationId)
    {
        if (string.IsNullOrWhiteSpace(incomingNavigationId))
        {
            return _hasAppliedLegacyMetricFilter &&
                   string.Equals(_condition, incomingCondition, StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(_lastMetricNavigationId, incomingNavigationId, StringComparison.Ordinal);
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
#if WINDOWS
        if (Shell.Current is AppShell { IsRestoringTab: true }) return;
#endif
        InputFocusGuard.ClearTextInputFocus(this);
        _hasAppeared = true;

        if (_viewModel.ShouldSkipTransientReload())
        {
            return;
        }

        _ = LoadDataOnAppearAsync();
    }

    protected override void OnDisappearing()
    {
        InputFocusGuard.ClearTextInputFocus(this);
        base.OnDisappearing();
    }

    private async Task LoadDataOnAppearAsync()
    {
        var loadVersion = Interlocked.Increment(ref _loadVersion);

        try
        {
            _addRegisterViewModel.IsLoading = true;

            await _viewModel.LoadPatients();
            if (loadVersion != _loadVersion)
            {
                return;
            }

            await ScrollToTargetIfNeeded();
        }
        catch (Exception ex)
        {
            await _dialogService.ShowAlertAsync("Erro", ex.Message, "Voltar");
        }
        finally
        {
            if (loadVersion == _loadVersion)
            {
                _addRegisterViewModel.IsLoading = false;
            }
        }
    }

    private async Task ScrollToTargetIfNeeded()
    {
        if (_viewModel.ScrollToId > 0)
        {
            var item = _viewModel.Patients.FirstOrDefault(r => r.Id == _viewModel.ScrollToId);
            if (item != null)
            {
                var version = _loadVersion;
                await Task.Delay(100);
                if (version != _loadVersion || _viewModel.ScrollToId == 0) return;
#if WINDOWS
                ((Desktop.DesktopRegisters)Content).ScrollToPatient(item);
#else
                collectionView.ScrollTo(item, position: ScrollToPosition.Center, animate: true);
#endif
                _viewModel.ScrollToId = 0;
            }
        }
    }

    private void SB_TextChanged(object sender, TextChangedEventArgs e)
    {
        _viewModel.SearchPatientsCommand.Execute(e.NewTextValue);
    }

    private void CollectionView_Scrolled(object sender, ItemsViewScrolledEventArgs e)
    {
        ScrollToTopButtonController.UpdateVisibility(BackToTopButton, e);
    }

    private void BackToTopButton_Clicked(object sender, EventArgs e)
    {
        ScrollToTopButtonController.ScrollToTop(collectionView, BackToTopButton);
    }
}
