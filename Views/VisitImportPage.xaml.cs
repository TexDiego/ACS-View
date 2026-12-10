using ACS_View.ViewModels;

namespace ACS_View.Views;

public partial class VisitImportPage : ContentPage
{
    public VisitImportPage(VisitImportViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
    }
}
