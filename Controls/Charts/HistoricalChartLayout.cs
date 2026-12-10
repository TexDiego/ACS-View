using ACS_View.Application.DTOs;
using System.Globalization;

namespace ACS_View.Controls.Charts;

// Shared geometry for drawing and hit-testing; no MAUI or platform dependency.
internal readonly record struct ChartBox(double X, double Y, double Width, double Height)
{
    public bool Contains(double x,double y) => x>=X && x<=X+Width && y>=Y && y<=Y+Height;
}
internal sealed record ChartMark(int Series,int Point,string Shape,ChartBox Bounds,ChartBox HitBox,
    double AnchorX,double AnchorY,double Start=0,double Sweep=0,double InnerRadius=0)
{
    public bool Contains(double x,double y)
    {
        if(Shape!="sector") return HitBox.Contains(x,y);
        var dx=x-AnchorX;var dy=y-AnchorY;var radius=Math.Sqrt(dx*dx+dy*dy);
        var angle=(Math.Atan2(dy,dx)*180/Math.PI-Start+720)%360;
        return radius>=InnerRadius && radius<=Bounds.Width/2 && angle<=Sweep && Sweep>0;
    }
}
internal sealed record ChartLine(double X1,double Y1,double X2,double Y2,int Series);
internal sealed record ChartAxisLabel(string Text,ChartBox Bounds);
internal sealed class HistoricalChartLayout
{
    public List<ChartMark> Marks { get; }=[];
    public List<ChartLine> Lines { get; }=[];
    public List<ChartAxisLabel> Labels { get; }=[];
    public ChartLine? HorizontalAxis { get; private set; }
    public ChartLine? VerticalAxis { get; private set; }
    public double Maximum { get; private set; }
    public ChartBox? DonutHole { get; private set; }
    public string? TotalText { get; private set; }

    public ChartMark? HitTest(double x,double y,int? focusedSeries=null) => Marks
        .Where(m=>(focusedSeries==null||m.Series==focusedSeries) && m.Contains(x,y))
        .OrderBy(m=>(m.AnchorX-x)*(m.AnchorX-x)+(m.AnchorY-y)*(m.AnchorY-y))
        .ThenByDescending(m=>m.Series).FirstOrDefault();

    public static HistoricalChartLayout Create(StatisticsChartDto model,double width,double height)
    {
        var result=new HistoricalChartLayout();
        if(width<40||height<40||model.Series.Count==0)return result;
        var count=model.Series.Max(s=>s.Points.Count);
        if(count==0)return result;
        result.Maximum=Math.Max(1,model.Series.SelectMany(s=>s.Points).Max(p=>Math.Abs(p.Value??0)));
        string LabelAt(int index)=>model.Series.Select(s=>s.Points.ElementAtOrDefault(index)?.Label).FirstOrDefault(x=>x!=null)??"";
        void Add(int series,int point,string shape,ChartBox bounds,double x,double y,ChartBox? hit=null)
            =>result.Marks.Add(new(series,point,shape,bounds,hit??new(x-12,y-12,24,24),x,y));
        if(model.Kind=="donut")
        {
            var data=model.Series[0].Points;
            var total=data.Sum(p=>p.Value??0);
            var size=Math.Min(width-32,height-24);var cx=width/2;var cy=height/2;
            var hole=size*.27;double angle=-90;
            for(var i=0;i<data.Count;i++)
            {
                var sweep=total>0?(data[i].Value??0)/total*360:0;
                var bounds=new ChartBox(cx-size/2,cy-size/2,size,size);
                result.Marks.Add(new(0,i,"sector",bounds,bounds,cx,cy,angle,sweep,hole));
                angle+=sweep;
            }
            result.DonutHole=new(cx-hole,cy-hole,hole*2,hole*2);
            result.TotalText=data.All(p=>p.Value.HasValue)?total.ToString("0.##",CultureInfo.GetCultureInfo("pt-BR")):"—";
            return result;
        }
        if(model.Kind=="heatmap")
        {
            var left=Math.Min(150,width*.36);var cell=(width-left)/count;
            var row=(height-28)/model.Series.Count;
            for(var s=0;s<model.Series.Count;s++)
            {
                result.Labels.Add(new(model.Series[s].Name,new(0,28+s*row,left-5,row)));
                for(var p=0;p<model.Series[s].Points.Count;p++)
                {
                    var box=new ChartBox(left+p*cell,28+s*row,Math.Max(1,cell-2),Math.Max(1,row-2));
                    Add(s,p,"cell",box,box.X+box.Width/2,box.Y+box.Height/2,box);
                }
            }
            for(var p=0;p<count;p+=Math.Max(1,(int)Math.Ceiling(40/cell)))result.Labels.Add(new(LabelAt(p),new(left+p*cell,0,42,24)));
            return result;
        }
        if(model.Kind == "grouped")
        {
            var left=Math.Min(110,width*.25);var plot=width-left-10;
            var row=height/count;var barHeight=row/model.Series.Count;
            for(var p=0;p<count;p++)
            {
                result.Labels.Add(new(LabelAt(p),new(0,p*row,left-6,row)));
                for(var s=0;s<model.Series.Count;s++)
                {
                    var value=model.Series[s].Points.ElementAtOrDefault(p)?.Value;
                    var extent=(value??0)/result.Maximum*plot;
                    var top=p*row+s*barHeight;
                    var box=new ChartBox(left,top+4,extent,Math.Max(3,barHeight-8));
                    Add(s,p,"bar",box,left+extent,top+barHeight/2,new(left,top,Math.Max(10,extent),barHeight));
                }
            }
            return result;
        }
        if(model.Kind is "bar" or "pyramid")
        {
            var left=Math.Min(170,width*(model.Kind=="pyramid"?.30:.42));var plot=width-left-10;
            var row=height/count;
            for(var p=0;p<count;p++)
            {
                result.Labels.Add(new(LabelAt(p),new(0,p*row,left-6,row)));
                for(var s=0;s<(model.Kind=="pyramid"?Math.Min(2,model.Series.Count):1);s++)
                {
                    var value=model.Series[s].Points.ElementAtOrDefault(p)?.Value;
                    var middle=left+plot/2;var extent=(value??0)/result.Maximum*(model.Kind=="pyramid"?plot/2-5:plot);
                    var baseline=model.Kind=="pyramid"?middle+(s==0?-3:3):left;
                    var box=new ChartBox(model.Kind=="pyramid"&&s==0?baseline-extent:baseline,p*row+4,extent,Math.Max(3,row-8));
                    var anchorX=value>0?(s==0&&model.Kind=="pyramid"?box.X:box.X+box.Width):baseline+(model.Kind=="pyramid"?(s==0?-5:5):0);
                    var hit=new ChartBox(box.Width>0?box.X:anchorX-5,p*row,Math.Max(10,box.Width),row);
                    Add(s,p,"bar",box,anchorX,p*row+row/2,hit);
                }
            }
            if(model.Kind=="pyramid")result.VerticalAxis=new(left+plot/2,0,left+plot/2,height,-1);
            return result;
        }
        const double pad=36;var bottom=height-28;var plotHeight=bottom-20;var step=(width-pad-8)/count;
        if(model.Kind=="stacked")result.Maximum=Math.Max(1,Enumerable.Range(0,count).Max(p=>model.Series.Sum(s=>s.Points.ElementAtOrDefault(p)?.Value??0)));
        for(var s=0;s<model.Series.Count;s++)
        {
            (double X,double Y)? previous=null;
            for(var p=0;p<model.Series[s].Points.Count;p++)
            {
                var value=model.Series[s].Points[p].Value;var x=pad+(p+.5)*step;
                var y=bottom-(value??0)/result.Maximum*plotHeight;
                if(model.Kind=="stacked")
                {
                    var below=model.Series.Take(s).Sum(serie=>serie.Points.ElementAtOrDefault(p)?.Value??0);
                    y=bottom-(below+(value??0))/result.Maximum*plotHeight;
                    var box=new ChartBox(x-step*.33,y,step*.66,(value??0)/result.Maximum*plotHeight);
                    Add(s,p,"bar",box,x,box.Y+box.Height/2,new(box.X,box.Height>0?box.Y:box.Y-4,box.Width,Math.Max(8,box.Height)));
                }
                else if(model.Kind=="barline"&&s==0)
                {
                    var box=new ChartBox(x-step*.33,y,step*.66,bottom-y);
                    Add(s,p,"bar",box,x,y,new(box.X,box.Height>0?box.Y:box.Y-4,box.Width,Math.Max(8,box.Height)));
                }
                else
                {
                    Add(s,p,"point",new(x-3,y-3,6,6),x,y);
                    if(value.HasValue&&previous.HasValue)result.Lines.Add(new(previous.Value.X,previous.Value.Y,x,y,s));
                    previous=value.HasValue?(x,y):null;
                }
            }
        }
        result.HorizontalAxis=new(pad,bottom,width-5,bottom,-1);
        result.VerticalAxis=new(pad,14,pad,bottom,-1);
        result.Labels.Add(new(result.Maximum.ToString("0.##",CultureInfo.GetCultureInfo("pt-BR")),new(0,4,pad-3,24)));
        result.Labels.Add(new("0",new(0,bottom-12,pad-3,24)));
        for(var p=0;p<count;p+=Math.Max(1,(int)Math.Ceiling(40/step)))result.Labels.Add(new(LabelAt(p),new(pad+p*step,bottom,45,26)));
        return result;
    }

    public static string TooltipText(StatisticsChartDto model,int series,int point)
    {
        if(model.Kind is not ("line" or "stacked" or "barline"))return PointText(model,series,point);
        var label=model.Series.ElementAtOrDefault(series)?.Points.ElementAtOrDefault(point)?.Label??"";
        var culture=CultureInfo.GetCultureInfo("pt-BR");
        var lines=new List<string>{label};
        foreach(var item in model.Series)
        {
            var value=item.Points.ElementAtOrDefault(point)?.Value;
            lines.Add(item.Name+": "+(value.HasValue?value.Value.ToString("0.##",culture):"sem dados"));
        }
        return string.Join("\n",lines);
    }

    public static string PointText(StatisticsChartDto model,int series,int point)
    {
        var s=model.Series.ElementAtOrDefault(series);var p=s?.Points.ElementAtOrDefault(point);
        if(s==null||p==null)return "";
        var culture=CultureInfo.GetCultureInfo("pt-BR");
        var lines=new List<string>{s.Name,p.Label,p.Value.HasValue?$"Quantidade: {p.Value.Value.ToString("0.##",culture)}":"Sem dados disponíveis"};
        var denominator=p.Denominator;
        if(denominator==null&&model.Kind=="donut"&&s.Points.All(x=>x.Value.HasValue))denominator=s.Points.Sum(x=>x.Value??0);
        if(p.Value.HasValue&&denominator>0&&p.Value<=denominator)
            lines.Add($"{(p.Value.Value/denominator.Value*100).ToString("0.#",culture)}% de {denominator.Value.ToString("0.##",culture)}");
        if(!string.IsNullOrWhiteSpace(p.Detail))lines.Add(p.Detail);
        return string.Join("\n",lines.Where(x=>x.Length>0).Distinct());
    }
}
