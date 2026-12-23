using ACS_View.ViewModels;

namespace ACS_View.Views;

public partial class ImportReportPage : ContentPage
{
    public ImportReportPage(ImportReportViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
    }
}
