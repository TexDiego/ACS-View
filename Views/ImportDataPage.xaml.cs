using ACS_View.ViewModels;

namespace ACS_View.Views;

public partial class ImportDataPage : ContentPage, ACS_View.Application.Interfaces.ITabReselectionGuard
{
    public bool CanLeaveForTabReselection => BindingContext is not ImportDataViewModel vm || !vm.IsImporting;
    public bool RequiresTabReselectionConfirmation => false;

    public ImportDataPage(ImportDataViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        InputFocusGuard.ClearTextInputFocus(this);
    }

    protected override void OnDisappearing()
    {
        InputFocusGuard.ClearTextInputFocus(this);
        base.OnDisappearing();
    }
}
