using ACS_View.ViewModels;

namespace ACS_View.Views;

public partial class HousesPage : ContentPage, ACS_View.Application.Interfaces.ITabReselectionAware, IQueryAttributable
{
    public async Task OnTabReselectedAsync(Func<bool> isStillActive)
    {
        await _viewModel.ResetTabAsync();
        if (isStillActive()) ScrollToTopButtonController.ScrollToTop(HousesCollectionView, BackToTopButton);
    }

    private readonly HousesPageViewModel _viewModel;
    private string? _lastMetricNavigationId;
    private bool _hasAppeared;
#if WINDOWS
    private string? _lastLegacyFilterKey;
#endif

    public HousesPage(HousesPageViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    private void SearchBar_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_viewModel.IsResettingTab) _viewModel.LoadHousesCommand.Execute(e.NewTextValue);
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (!query.TryGetValue("filterKey", out var filterKey))
        {
            return;
        }

        var incomingNavigationId = query.TryGetValue("metricNavigationId", out var navigationId)
            ? navigationId?.ToString()
            : null;

        if (!string.IsNullOrWhiteSpace(incomingNavigationId) &&
            string.Equals(_lastMetricNavigationId, incomingNavigationId, StringComparison.Ordinal))
        {
            return;
        }

#if WINDOWS
        if (string.IsNullOrWhiteSpace(incomingNavigationId))
        {
            var incomingKey = filterKey?.ToString();
            if (string.Equals(_lastLegacyFilterKey, incomingKey, StringComparison.Ordinal)) return;
            _lastLegacyFilterKey = incomingKey;
        }
#endif
        _lastMetricNavigationId = incomingNavigationId;
        _viewModel.SetFilter(filterKey?.ToString());

        if (_hasAppeared)
        {
            _ = _viewModel.LoadInitialHousesAsync();
        }
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
#if WINDOWS
        if (Shell.Current is AppShell { IsRestoringTab: true }) return;
#endif
        InputFocusGuard.ClearTextInputFocus(this);
        _hasAppeared = true;
        _ = _viewModel.LoadInitialHousesAsync();
    }

    protected override void OnDisappearing()
    {
        InputFocusGuard.ClearTextInputFocus(this);
        base.OnDisappearing();
    }

    private void CollectionView_Scrolled(object sender, ItemsViewScrolledEventArgs e)
    {
        ScrollToTopButtonController.UpdateVisibility(BackToTopButton, e);
    }

    private void BackToTopButton_Clicked(object sender, EventArgs e)
    {
        ScrollToTopButtonController.ScrollToTop(HousesCollectionView, BackToTopButton);
    }
}
