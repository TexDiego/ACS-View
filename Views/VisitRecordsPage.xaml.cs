using ACS_View.ViewModels;

namespace ACS_View.Views;

public partial class VisitRecordsPage : ContentPage
{
    private readonly VisitRecordsViewModel viewModel;

    public VisitRecordsPage(VisitRecordsViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = this.viewModel = viewModel;
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(VisitRecordsViewModel.VisitGroups)) UpdateContext(0);
        };
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _ = viewModel.LoadAsync();
    }

    private void CollectionView_Scrolled(object sender, ItemsViewScrolledEventArgs e)
    {
        UpdateContext(e.FirstVisibleItemIndex);
        ScrollToTopButtonController.UpdateVisibility(BackToTopButton, e);
    }

    private void UpdateContext(int index)
    {
        var groups = viewModel.VisitGroups;
        CurrentDateLabel.Text = groups.Count == 0 ? "" : groups[Math.Clamp(index, 0, groups.Count - 1)].Date.ToString("dd/MM/yyyy");
    }

    private void BackToTopButton_Clicked(object sender, EventArgs e)
    {
        ScrollToTopButtonController.ScrollToTop(RecordsCollectionView, BackToTopButton);
    }
}
