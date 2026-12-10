using ACS_View.Application.DTOs;
using ACS_View.Controls.Charts;

internal static class ChartInteractionTests
{
    public static void Run(Action<bool,string> check,string root)
    {
        var female=new ChartSeriesDto("Feminino",[new("20-29",4,10),new("30-39",0,10)]);
        var male=new ChartSeriesDto("Masculino",[new("20-29",6,10),new("30-39",null,10)]);
        var pyramid=new StatisticsChartDto("Pirâmide populacional","pyramid",[female,male]);
        foreach(var width in new[]{280d,420d,900d})
        {
            var layout=HistoricalChartLayout.Create(pyramid,width,260);
            foreach(var mark in layout.Marks)
                check(layout.HitTest(mark.AnchorX,mark.AnchorY,mark.Series)?.Point==mark.Point,
                    $"chart interaction: pyramid target for {mark.Series}/{mark.Point} at width {width}");
            check(layout.Marks[0].AnchorX<layout.Marks[1].AnchorX,"chart interaction: female and male occupy distinct sides");
        }
        check(HistoricalChartLayout.PointText(pyramid,0,0).Contains("40% de 10"),"chart interaction: population proportion appears in point tooltip");
        check(HistoricalChartLayout.PointText(pyramid,0,1).Contains("Quantidade: 0"),"chart interaction: zero remains inspectable");
        check(HistoricalChartLayout.PointText(pyramid,1,1).Contains("Sem dados"),"chart interaction: missing point is not zero");
        var donut=new StatisticsChartDto("Sexo","donut",[new("Pessoas",[new("Feminino",4),new("Masculino",6)])]);
        var pie=HistoricalChartLayout.Create(donut,300,260);
        check(pie.HitTest(150,20)?.Point==0,"chart interaction: donut sector hit testing");
        check(pie.HitTest(150,130)==null,"chart interaction: donut hole does not select a sector");
        check(pie.HitTest(0,0)==null,"chart interaction: outside donut has no tooltip");
        check(HistoricalChartLayout.PointText(donut,0,1).Contains("60% de 10"),"chart interaction: donut tooltip computes percentage");
        var zero=new StatisticsChartDto("Zero","donut",[new("Pessoas",[new("Categoria",0)])]);
        check(!HistoricalChartLayout.PointText(zero,0,0).Contains('%'),"chart interaction: undefined zero-total percentage is omitted");
        check(HistoricalChartLayout.Create(zero,300,260).TotalText=="0","chart interaction: known empty total remains zero");
        var line=new StatisticsChartDto("Evolução","line",[new("População",[new("01/26",1),new("02/26",null),new("03/26",3)])]);
        var evolution=HistoricalChartLayout.Create(line,320,260);
        check(evolution.Lines.Count==0,"chart interaction: missing months never receive interpolated segments");
        foreach(var mark in evolution.Marks)
            check(evolution.HitTest(mark.AnchorX,mark.AnchorY)!=null,"chart interaction: line values and gaps can be inspected");
        var heat=new StatisticsChartDto("Mapa","heatmap",[female,male]);
        var grid=HistoricalChartLayout.Create(heat,320,260);
        foreach(var mark in grid.Marks)
            check(grid.HitTest(mark.AnchorX,mark.AnchorY)?.Series==mark.Series,"chart interaction: heat map cells map to correct series");
        var stacked=new StatisticsChartDto("Resultados","stacked",[female,male]);
        var stack=HistoricalChartLayout.Create(stacked,320,260);
        foreach(var mark in stack.Marks)
            check(stack.HitTest(mark.AnchorX,mark.AnchorY,mark.Series)?.Point==mark.Point,"chart interaction: stacked values and zeros support selected-series inspection");
        var shared=HistoricalChartLayout.TooltipText(stacked,0,1);
        check(shared.Contains("Feminino: 0")&&shared.Contains("Masculino: sem dados"),"chart interaction: shared monthly tooltip distinguishes zero from unavailable series");
        var summary=HistoricalChartLayout.Create(new("Regularidade","barline",[female,male]),320,260);
        check(summary.Marks.Count==4&&summary.Lines.Count==0,"chart interaction: bars and reference line retain separate inspection targets");
        var bar=new StatisticsChartDto("Saúde","bar",[new("Pessoas",[new("Indicador",3,12)])]);
        var bars=HistoricalChartLayout.Create(bar,320,260);
        check(bars.HitTest(bars.Marks[0].AnchorX,bars.Marks[0].AnchorY)?.Point==0,"chart interaction: horizontal bar maps to indicator");
        check(HistoricalChartLayout.PointText(bar,0,0).Contains("25% de 12"),"chart interaction: health tooltip preserves specific denominator");
        check(HistoricalChartLayout.Create(bar,20,20).Marks.Count==0,"chart interaction: collapsed layout safely has no targets");
        var template=File.ReadAllText(Path.Combine(root,"Resources/Styles/MonthlyStatistics.xaml"));
        check(!template.Contains("Text=\"{Binding AlternativeText}\""),"chart interaction: verbose value list is not rendered below charts");
        var panel=File.ReadAllText(Path.Combine(root,"Controls/Charts/HistoricalChartPanel.xaml"));
        check(panel.Contains("BindableLayout.ItemsSource=\"{Binding Legend}\"")&&panel.Contains("BoxView Color=\"{Binding Color}\""),"chart interaction: XAML legend displays color swatch and series name");
        check(panel.Contains("IsVisible=\"False\"")&&panel.Contains("InfoClicked"),"chart interaction: extra context is hidden until requested");
    }
}
