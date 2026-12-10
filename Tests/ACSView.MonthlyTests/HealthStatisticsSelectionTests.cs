using ACS_View.Application.DTOs;
using ACS_View.Controls.Charts;
using ACS_View.Domain.Entities;
using ACS_View.Domain.Enums;
using ACS_View.UseCases.Services;
using ACS_View.ViewModels;

internal static class HealthStatisticsSelectionTests
{
    public static async Task Run(Action<bool,string> check)
    {
        const string a="condition:a",b="condition:b",modified="condition:a||sex:female";
        MonthlyMetricSnapshot Metric(string key,string name,int? value,int? denominator=20,string group="health") => new(){MetricKey=key,MetricName=name,Value=value,Denominator=denominator,MetricGroup=group};
        MonthlySnapshotDto Month(int month,params MonthlyMetricSnapshot[] metrics) => new(new(){Year=2026,Month=month,HasPopulation=true,Status=SnapshotStatus.Closed},metrics.ToList(),[],[]);
        var january=Month(1,Metric(b,"B antigo",4),Metric(a,"A antigo",1),Metric(modified,"A",0));
        var february=Month(2,Metric(b,"B renomeado",7),Metric(a,"A renomeado",3),Metric(modified,"A",0),Metric(a,"Outra categoria",99,100,"general"));
        List<MonthlySnapshotDto> history=[february,january]; // Deliberately newest first and opposite to selected metric order.
        var service=new StatisticsService();
        StatisticsResultDto Calculate(string? first,string? second,int month=2)=>service.Calculate(history,new(new(2026,month,1),3,"Saúde",first,second));
        var options=StatisticsService.MetricOptions(history,"health");
        check(options.Single(x=>x.Key==a).Name=="A renomeado","health selection: latest name independent of history order");
        var comparison=Calculate(a,b).Charts[0];
        check(comparison.Kind=="grouped"&&comparison.Series.Select(s=>s.Key).SequenceEqual(new[]{a,b}),"health selection: comparison preserves selected semantic keys and order");
        check(comparison.Series.Select(s=>s.Name).SequenceEqual(new[]{"A renomeado","B renomeado"}),"health selection: comparison labels match picker options");
        check(comparison.Series.Select(s=>s.Points[0].Value).SequenceEqual(new double?[]{3,7}),"health selection: values follow selected keys instead of stored display order");
        var trend=Calculate(a,b).Charts.Single(c=>c.Kind=="line");
        check(trend.Series.Select(s=>s.Key).SequenceEqual(new[]{a,b})&&trend.Series[0].Points.Select(p=>p.Value).SequenceEqual(new double?[]{null,1,3}),"health selection: evolution uses same identities with historical gaps");
        check(trend.Series[0].Name==comparison.Series[0].Name,"health selection: trend and comparison use identical labels");
        var swapped=Calculate(b,a).Charts[0];
        check(swapped.Series.Select(s=>s.Key).SequenceEqual(new[]{b,a})&&swapped.Series[0].Points[0].Value==7,"health selection: swapping selectors swaps series and values");
        var onlyComparison=Calculate(null,b).Charts[0];
        check(onlyComparison.Series[0].Points.Count==1&&onlyComparison.Series[0].Points[0].Value==7,"health selection: comparison alone filters instead of showing every metric");
        check(Calculate(a,a).Charts[0].Series[0].Points.Count==1,"health selection: same metric is not duplicated");
        var missing=Calculate(a,"missing").Charts[0];
        check(missing.Series[1].Key=="missing"&&missing.Series[1].Points[0].Value==null,"health selection: unavailable selection never falls back to a different indicator");
        var zero=Calculate(a,modified).Charts[0];
        check(zero.Series[1].Key==modified&&zero.Series[1].Points[0].Value==0,"health selection: modifier identity and known zero remain distinct");
        check(Calculate(null,null).Charts[0].Series[0].Points.Count==3,"health selection: clearing both selectors restores all health metrics only");
        check(HistoricalChartLayout.PointText(comparison,0,0).Contains("15% de 20"),"health selection: selected metric retains its own denominator");
        foreach(var width in new[]{320,900})
        {
            var layout=HistoricalChartLayout.Create(comparison,width,260);
            check(layout.Marks.Count==2&&layout.Marks[0].Bounds.Width<layout.Marks[1].Bounds.Width,"health selection: both comparison bars render at proportional lengths");
            foreach(var mark in layout.Marks)
                check(layout.HitTest(mark.AnchorX,mark.AnchorY)?.Series==mark.Series,"health selection: comparison hover/touch identifies the correct selected series");
        }
        var vm=new StatisticsViewModel(new HistoricalStore(history),service,new Clock(new(2026,3,1)));
        await vm.InitializeAsync(new(2026,2,1));vm.Category="Saúde";
        vm.Metric=vm.MetricOptions.Single(x=>x.Key==a);vm.Comparison=vm.ComparisonOptions.Single(x=>x.Key==b);
        check(vm.Charts[0].Series.Select(s=>s.Key).SequenceEqual(new[]{a,b}),"health selection: ViewModel applies both Picker selections");
        vm.Category="Visitas";vm.Category="Saúde";
        check(vm.Metric?.Key==a&&vm.Comparison?.Key==b,"health selection: category round trip retains both keys");
        // Simulate native Picker resets caused by replacing ItemsSource during refresh.
        vm.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(vm.MetricOptions))vm.Metric=null;if(e.PropertyName==nameof(vm.ComparisonOptions))vm.Comparison=null;};
        february.Metrics.Single(m=>m.MetricGroup=="health"&&m.MetricKey==a).MetricName="A atualizado";
        await vm.RefreshAsync();
        check(vm.Metric?.Key==a&&vm.Comparison?.Key==b&&vm.Metric.Name=="A atualizado","health selection: refresh restores keys after native Picker reset and rename");
        check(vm.Charts[0].Series[0].Name==vm.Metric?.Name&&vm.Charts[0].Series[1].Name==vm.Comparison?.Name,"health selection: refreshed labels correspond exactly to visible selections");
        vm.ReferenceMonth="2026-01";
        check(vm.Charts[0].Series[0].Points[0].Value==1&&vm.Charts[0].Series[0].Name==vm.Metric?.Name,"health selection: reference month changes values while keeping selected identity and label");
        vm.Comparison=vm.ComparisonOptions[0];
        check(vm.Charts[0].Kind=="bar"&&vm.Charts[0].Series[0].Points.Single().Value==1,"health selection: clearing comparison leaves the primary selected indicator");
        vm.Metric=vm.MetricOptions[0];
        check(vm.Charts[0].Series[0].Points.Count==3,"health selection: clearing all restores complete distribution");
    }
}
