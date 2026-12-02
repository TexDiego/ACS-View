using ACS_View.ViewModels;

namespace ACS_View.Views;

public partial class AllVisits : ContentPage, ACS_View.Application.Interfaces.ITabReselectionAware
{
    public async Task OnTabReselectedAsync(Func<bool> isStillActive)
    {
        if (isStillActive()) ScrollToTopButtonController.ScrollToTop(VisitsCollectionView, BackToTopButton);
        await Task.CompletedTask;
    }

    private readonly AllVisitsViewModel _viewModel;

    public AllVisits(AllVisitsViewModel _viewModel)
	{
		InitializeComponent();
        BindingContext = this._viewModel = _viewModel;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
#if WINDOWS
        if (Shell.Current is AppShell { IsRestoringTab: true }) return;
#endif
#if WINDOWS
        _ = _viewModel.LoadVisitsAsync();
#else
        _ = _viewModel.LoadVisitsAsync(force: true);
#endif
    }

    private void CollectionView_Scrolled(object sender, ItemsViewScrolledEventArgs e)
    {
        ScrollToTopButtonController.UpdateVisibility(BackToTopButton, e);
    }

    private void BackToTopButton_Clicked(object sender, EventArgs e)
    {
        ScrollToTopButtonController.ScrollToTop(VisitsCollectionView, BackToTopButton);
    }
}
