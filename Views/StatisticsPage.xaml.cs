using ACS_View.ViewModels;
using System.Globalization;
namespace ACS_View.Views;
public partial class StatisticsPage:ContentPage,IQueryAttributable
{
    private readonly StatisticsViewModel vm;
    private DateTime? month;
    private bool loaded;
    public StatisticsPage(StatisticsViewModel vm){InitializeComponent();BindingContext=this.vm=vm;vm.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(vm.Category))ShowCategory();};ShowCategory();}
    private void ShowCategory(){var key=vm.Category switch{"Saúde"=>"HealthView","Visitas"=>"VisitView",_=>"PopulationView"};CategoryHost.Content=(View)((DataTemplate)Resources[key]).CreateContent();}
    public void ApplyQueryAttributes(IDictionary<string,object> query){if(query.TryGetValue("month",out var value)&&DateTime.TryParseExact(value.ToString(),"yyyy-MM",CultureInfo.InvariantCulture,DateTimeStyles.None,out var parsed))month=parsed;loaded=false;}
    protected override async void OnAppearing(){base.OnAppearing();if(!loaded){loaded=true;await vm.InitializeAsync(month);}else await vm.RefreshAsync();}
}
