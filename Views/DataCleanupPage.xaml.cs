using ACS_View.ViewModels;

namespace ACS_View.Views;

public partial class DataCleanupPage : ContentPage, ACS_View.Application.Interfaces.ITabReselectionGuard
{
    public bool CanLeaveForTabReselection => BindingContext is not DataCleanupViewModel vm || (!vm.IsRunning && !vm.IsBusy);
    public bool RequiresTabReselectionConfirmation => false;

    public DataCleanupPage(DataCleanupViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
    }
}
