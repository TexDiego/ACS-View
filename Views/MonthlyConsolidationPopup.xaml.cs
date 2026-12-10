using ACS_View.ViewModels;
using CommunityToolkit.Maui.Views;
namespace ACS_View.Views;
public partial class MonthlyConsolidationPopup:Popup<bool>
{
    public MonthlyConsolidationPopup(string message){InitializeComponent();BindingContext=new MonthlyClosingPopupViewModel(message);}
    private async void ViewClicked(object sender,EventArgs e)=>await CloseAsync(true);
    private async void LaterClicked(object sender,EventArgs e)=>await CloseAsync(false);
}
