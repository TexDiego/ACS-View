using ACS_View.ViewModels;

namespace ACS_View.Views;

public partial class OverallView : ContentPage, ACS_View.Application.Interfaces.ITabReselectionAware
{
    public async Task OnTabReselectedAsync(Func<bool> isStillActive)
    {
        if (!isStillActive()) return;
        if (!_viewModel.GeneralTabSelected) _viewModel.SwitchView.Execute("0");
        foreach (var scroll in this.GetVisualTreeDescendants().OfType<ScrollView>())
        {
            if (!isStillActive()) return;
            if (scroll.ScrollY > 0) await scroll.ScrollToAsync(0, 0, false);
        }
        foreach (var list in this.GetVisualTreeDescendants().OfType<CollectionView>())
            if (isStillActive()) list.ScrollTo(0, position: ScrollToPosition.Start, animate: false);
    }

    private readonly OverallViewModel _viewModel;

    public OverallView(OverallViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
#if WINDOWS
        if (Shell.Current is AppShell { IsRestoringTab: true }) return;
#endif

        if (_viewModel.LoadSummaryCommand.CanExecute(null))
            _viewModel.LoadSummaryCommand.Execute(null);
    }
}
