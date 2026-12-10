using ACS_View.ViewModels;
using System.Globalization;
namespace ACS_View.Views;
public partial class MonthlyConsolidationPage:ContentPage,IQueryAttributable
{
    private readonly MonthlyConsolidationViewModel vm;
    private DateTime? month;
    private bool loaded;
    public MonthlyConsolidationPage(MonthlyConsolidationViewModel vm){InitializeComponent();BindingContext=this.vm=vm;}
    public void ApplyQueryAttributes(IDictionary<string,object> query){if(query.TryGetValue("month",out var value)&&DateTime.TryParseExact(value.ToString(),"yyyy-MM",CultureInfo.InvariantCulture,DateTimeStyles.None,out var parsed))month=parsed;loaded=false;}
    protected override async void OnAppearing(){base.OnAppearing();if(!loaded){loaded=true;await vm.InitializeAsync(month);}else await vm.RefreshAsync();}
}
