using ACS_View.ViewModels;

namespace ACS_View.Views;

public partial class BackupPage : ContentPage, ACS_View.Application.Interfaces.ITabReselectionGuard
{
    public bool CanLeaveForTabReselection => !model.IsBusy && !model.RestartRequired;
    public bool RequiresTabReselectionConfirmation => model.HasSummary || !string.IsNullOrEmpty(model.AccountPassword) || !string.IsNullOrEmpty(model.BackupPassword) || !string.IsNullOrEmpty(model.ConfirmPassword) || !string.IsNullOrEmpty(model.RestorePassword);

    private readonly BackupViewModel model;
    public BackupPage(BackupViewModel model)
    {
        InitializeComponent();this.model=model;BindingContext=model;
    }
    protected override async void OnAppearing()
    {
        base.OnAppearing();await model.LoadAsync();
    }
    protected override void OnDisappearing()
    {
#if WINDOWS
        var section = Parent as ShellSection;
        // The root's Parent chain differs from pages pushed on a Shell stack.
        section ??= Shell.Current?.CurrentItem?.CurrentItem;
        Dispatcher.Dispatch(() =>
        {
            var owner = section?.Parent?.Parent as Shell;
            if (section is null || owner?.Window?.Page != owner || !section.Navigation.NavigationStack.Contains(this)) model.Leave();
        });
#else
        model.Leave();
#endif
        base.OnDisappearing();
    }
    protected override bool OnBackButtonPressed()=>model.IsBusy || model.RestartRequired || base.OnBackButtonPressed();
}
