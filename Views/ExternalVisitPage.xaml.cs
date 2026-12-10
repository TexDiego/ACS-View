using ACS_View.ViewModels;

namespace ACS_View.Views;

public partial class ExternalVisitPage : ContentPage
{
    private readonly ExternalVisitViewModel viewModel;

    public ExternalVisitPage(ExternalVisitViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = this.viewModel = viewModel;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _ = viewModel.LoadAsync();
    }
}
