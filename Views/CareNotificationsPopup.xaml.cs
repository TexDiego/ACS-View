using ACS_View.ViewModels;
using CommunityToolkit.Maui.Views;

namespace ACS_View.Views;

public partial class CareNotificationsPopup : Popup
{
    public CareNotificationsPopup(CareNotificationsPopupViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
        Closed += (_, _) => viewModel.MarkClosed();
    }

    private async void OnCloseClicked(object? sender, EventArgs e)
    {
        await CloseAsync();
    }
}
