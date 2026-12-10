namespace ACS_View.ViewModels;
public sealed class MonthlyClosingPopupViewModel(string message):BaseViewModel
{
    public string Message { get; }=message;
}
