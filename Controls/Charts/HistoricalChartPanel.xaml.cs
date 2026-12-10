using ACS_View.Application.DTOs;
namespace ACS_View.Controls.Charts;
public sealed record ChartLegendEntry(string Name,Color Color,int Series,int? Point=null);
public partial class HistoricalChartPanel:ContentView
{
    public static readonly BindableProperty ModelProperty=BindableProperty.Create(nameof(Model),typeof(StatisticsChartDto),typeof(HistoricalChartPanel),null,propertyChanged:(b,o,n)=>((HistoricalChartPanel)b).Refresh());
    public StatisticsChartDto? Model {get=>(StatisticsChartDto?)GetValue(ModelProperty);set=>SetValue(ModelProperty,value);}
    public static readonly BindableProperty LegendProperty=BindableProperty.Create(nameof(Legend),typeof(List<ChartLegendEntry>),typeof(HistoricalChartPanel),null);
    public List<ChartLegendEntry> Legend {get=>(List<ChartLegendEntry>)GetValue(LegendProperty);private set=>SetValue(LegendProperty,value);}
    private bool detailsPinned;
    public HistoricalChartPanel()
    {
        InitializeComponent();Legend=[];
        Loaded+=(_,_)=>{if(Microsoft.Maui.Controls.Application.Current is {} app)app.RequestedThemeChanged+=ThemeChanged;};
        Unloaded+=(_,_)=>{if(Microsoft.Maui.Controls.Application.Current is {} app)app.RequestedThemeChanged-=ThemeChanged;};
    }
    private void ThemeChanged(object? sender,AppThemeChangedEventArgs e)=>RefreshLegend();
    private void Refresh(){detailsPinned=false;if(DetailsPanel!=null)DetailsPanel.IsVisible=false;RefreshLegend();}
    private void RefreshLegend()
    {
        if(Model is not {} model){Legend=[];return;}
        if(model.Kind=="donut")Legend=model.Series.FirstOrDefault()?.Points.Select((p,i)=>new ChartLegendEntry(p.Label,HistoricalChartColors.For(model,i),0,i)).ToList()??[];
        else if(model.Kind=="heatmap")Legend=[new("Zero / menor volume",Color.FromRgba(0,.52,.70,.12),-1),new("Maior volume",Color.FromArgb("0084B1"),-1),new("Sem dados",Colors.Gray,-1)];
        else Legend=model.Series.Count>1?model.Series.Select((s,i)=>new ChartLegendEntry(s.Name,HistoricalChartColors.For(model,i),i)).ToList():[];
    }
    private void InfoClicked(object sender,EventArgs e){detailsPinned=!detailsPinned;DetailsPanel.IsVisible=detailsPinned;}
    private void InfoEntered(object sender,PointerEventArgs e)=>DetailsPanel.IsVisible=true;
    private void InfoExited(object sender,PointerEventArgs e)=>DetailsPanel.IsVisible=detailsPinned;
    private void LegendTapped(object sender,TappedEventArgs e){if(sender is BindableObject {BindingContext:ChartLegendEntry entry})Chart.ShowLegendDetail(entry.Series,entry.Point,true);}
    private void LegendEntered(object sender,PointerEventArgs e){if(sender is BindableObject {BindingContext:ChartLegendEntry entry})Chart.ShowLegendDetail(entry.Series,entry.Point);}
    private void LegendExited(object sender,PointerEventArgs e)=>Chart.ClearSelection();
}
