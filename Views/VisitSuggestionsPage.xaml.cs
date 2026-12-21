using ACS_View.ViewModels;

namespace ACS_View.Views;

public partial class VisitSuggestionsPage : ContentPage
{
    private readonly VisitSuggestionsViewModel viewModel;

    public VisitSuggestionsPage(VisitSuggestionsViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = this.viewModel = viewModel;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _ = viewModel.LoadAsync();
    }

    protected override void OnDisappearing()
    {
        viewModel.CancelLoading();
        base.OnDisappearing();
    }

    private void CollectionView_RemainingItemsThresholdReached(object sender, EventArgs e)
    {
        viewModel.LoadMore();
    }

    private void CollectionView_Scrolled(object sender, ItemsViewScrolledEventArgs e)
    {
        ScrollToTopButtonController.UpdateVisibility(BackToTopButton, e);
    }

    private void BackToTopButton_Clicked(object sender, EventArgs e)
    {
        ScrollToTopButtonController.ScrollToTop(SuggestionsCollectionView, BackToTopButton);
    }
}
