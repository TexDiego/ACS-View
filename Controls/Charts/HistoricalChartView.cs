using ACS_View.Application.DTOs;
namespace ACS_View.Controls.Charts;

internal static class HistoricalChartColors
{
    private static readonly Color[] Palette=[Color.FromArgb("0084B1"),Color.FromArgb("D98916"),Color.FromArgb("C74956"),Color.FromArgb("7F6DB0"),Color.FromArgb("45966D")];
    internal static Color For(StatisticsChartDto model,int index)
    {
        if(model.Title.StartsWith("Resultados",StringComparison.Ordinal))
            return index switch {0=>ThemeColors.Success,1=>ThemeColors.Warning,2=>ThemeColors.Danger,_=>Colors.Gray};
        if(model.Kind!="donut")
            return model.Series.ElementAtOrDefault(index)?.Name switch {"Realizadas"=>ThemeColors.Success,"Ausentes"=>ThemeColors.Warning,"Recusadas"=>ThemeColors.Danger,_=>Palette[index%Palette.Length]};
        return Palette[index%Palette.Length];
    }
}

// Only the chart drawing/tooltip is programmatic. The card, legend and details are XAML.
public sealed class HistoricalChartView : GraphicsView, IDrawable
{
    public static readonly BindableProperty ModelProperty=BindableProperty.Create(nameof(Model),typeof(StatisticsChartDto),typeof(HistoricalChartView),null,propertyChanged:(b,o,n)=>((HistoricalChartView)b).Refresh());
    public StatisticsChartDto? Model {get=>(StatisticsChartDto?)GetValue(ModelProperty);set=>SetValue(ModelProperty,value);}
    private HistoricalChartLayout? layout;
    private (int Series,int Point)? selected;
    private float layoutWidth,layoutHeight;
    private PointF? touchStart;
    private bool dragged;
    private PointF tooltipAnchor;
    private string tooltip="";

    public HistoricalChartView()
    {
        Drawable=this;HeightRequest=260;
        Loaded+=OnLoaded;Unloaded+=OnUnloaded;
        StartHoverInteraction+=(_,e)=>Hover(e.Touches);
        MoveHoverInteraction+=(_,e)=>Hover(e.Touches);
        EndHoverInteraction+=(_,_)=>ClearSelection();
        StartInteraction+=(_,e)=>{touchStart=e.Touches.Length>0?e.Touches[0]:null;dragged=false;};
        DragInteraction+=(_,e)=>{
            if(touchStart is {} start && e.Touches.Length>0 && (Math.Abs(start.X-e.Touches[0].X)>10||Math.Abs(start.Y-e.Touches[0].Y)>10))
            {dragged=true;ClearSelection();}
        };
        EndInteraction+=(_,e)=>{
            if(!dragged&&e.IsInsideBounds&&touchStart is {} point)SelectAt(point,true);
            touchStart=null;
        };
        CancelInteraction+=(_,_)=>{touchStart=null;ClearSelection();};
    }
    private void Hover(PointF[] touches){if(touches.Length>0)SelectAt(touches[0],false);}
    private void OnLoaded(object? sender,EventArgs e){if(Microsoft.Maui.Controls.Application.Current is {} app)app.RequestedThemeChanged+=ThemeChanged;}
    private void OnUnloaded(object? sender,EventArgs e){if(Microsoft.Maui.Controls.Application.Current is {} app)app.RequestedThemeChanged-=ThemeChanged;ClearSelection();}
    private void ThemeChanged(object? sender,AppThemeChangedEventArgs e)=>Invalidate();
    private void Refresh()
    {
        selected=null;tooltip="";layout=null;
        HeightRequest=Model is {Series.Count:>0} && Model.Kind is "bar" or "pyramid" or "heatmap" or "grouped"
            ? Math.Max(260,(Model.Kind=="heatmap"?Model.Series.Count:Model.Series.Max(s=>s.Points.Count))*32+32):260;
        Invalidate();
    }
    private void SelectAt(PointF point,bool announce)
    {
        if(Model==null||layout==null)return;
        var hit=layout.HitTest(point.X,point.Y);
        if(hit==null){ClearSelection();return;}
        if(announce&&selected==(hit.Series,hit.Point)){ClearSelection();return;}
        selected=(hit.Series,hit.Point);tooltipAnchor=point;
        tooltip=HistoricalChartLayout.TooltipText(Model,hit.Series,hit.Point);
        if(announce&&tooltip.Length>0)SemanticScreenReader.Default.Announce(tooltip);
        Invalidate();
    }
    public void ShowLegendDetail(int series,int? point,bool focus=false)
    {
        if(Model==null||series<0||series>=Model.Series.Count)return;
        var index=point??Model.Series[series].Points.Count-1;
        if(index<0)return;
        selected=(series,index);
        var mark=layout?.Marks.FirstOrDefault(m=>m.Series==series&&m.Point==index);
        tooltipAnchor=mark is {Shape:not "sector"}?new((float)mark.AnchorX,(float)mark.AnchorY):new((float)Math.Max(20,Width/2),(float)Math.Max(20,Height/2));
        tooltip=HistoricalChartLayout.TooltipText(Model,series,index);
        if(focus&&tooltip.Length>0)SemanticScreenReader.Default.Announce(tooltip);
        Invalidate();
    }
    public void ClearSelection(){if(selected==null&&tooltip.Length==0)return;selected=null;tooltip="";Invalidate();}
    public void Draw(ICanvas c,RectF rect)
    {
        var model=Model;if(model==null||rect.Width<40||rect.Height<40)return;
        if(layout==null||layoutWidth!=rect.Width||layoutHeight!=rect.Height)
        {
            layout=HistoricalChartLayout.Create(model,rect.Width,rect.Height);
            layoutWidth=rect.Width;layoutHeight=rect.Height;
        }
        c.FontColor=ThemeColors.TextPrimary;c.FontSize=11;
        foreach(var label in layout.Labels)
            c.DrawString(label.Text,(float)label.Bounds.X,(float)label.Bounds.Y,(float)label.Bounds.Width,(float)label.Bounds.Height,HorizontalAlignment.Left,VerticalAlignment.Center);
        void Line(ChartLine line,Color color){c.StrokeColor=color;c.StrokeSize=1;c.DrawLine((float)line.X1,(float)line.Y1,(float)line.X2,(float)line.Y2);}
        if(layout.HorizontalAxis is {} horizontal)Line(horizontal,ThemeColors.BorderStrong);
        if(layout.VerticalAxis is {} vertical)Line(vertical,ThemeColors.BorderStrong);
        foreach(var line in layout.Lines){c.StrokeSize=2;Line(line,HistoricalChartColors.For(model,line.Series));}
        foreach(var mark in layout.Marks)
        {
            var p=model.Series[mark.Series].Points.ElementAtOrDefault(mark.Point);
            if(p==null)continue;
            var box=mark.Bounds;
            var color=HistoricalChartColors.For(model,model.Kind=="donut"?mark.Point:mark.Series);
            c.FillColor=color;c.StrokeColor=color;c.StrokeSize=1;
            if(mark.Shape=="sector"&&mark.Sweep>0)
            {
                var path=new PathF();path.MoveTo((float)mark.AnchorX,(float)mark.AnchorY);
                void Edge(double angle)=>path.LineTo((float)(mark.AnchorX+box.Width/2*Math.Cos(angle*Math.PI/180)),(float)(mark.AnchorY+box.Width/2*Math.Sin(angle*Math.PI/180)));
                for(var a=mark.Start;a<mark.Start+mark.Sweep;a+=2)Edge(a);
                Edge(mark.Start+mark.Sweep);path.Close();c.FillPath(path);
            }
            else if(mark.Shape=="cell")
            {
                c.FillColor=p.Value.HasValue?Color.FromRgba(0,.52,.70,.12+.88*p.Value.Value/layout.Maximum):Colors.Gray;
                c.FillRectangle((float)box.X,(float)box.Y,(float)box.Width,(float)box.Height);
            }
            else if(mark.Shape=="bar")
            {
                if(p.Value>0)c.FillRectangle((float)box.X,(float)box.Y,(float)box.Width,(float)box.Height);
                else if(p.Value.HasValue)c.DrawCircle((float)mark.AnchorX,(float)mark.AnchorY,3);
                else {c.StrokeColor=ThemeColors.BorderStrong;c.DrawLine((float)mark.AnchorX-3,(float)mark.AnchorY,(float)mark.AnchorX+3,(float)mark.AnchorY);}
            }
            else if(mark.Shape=="point"&&p.Value.HasValue)c.FillCircle((float)mark.AnchorX,(float)mark.AnchorY,3);
            if(selected==(mark.Series,mark.Point)&&mark.Shape!="sector")
            {
                c.StrokeColor=ThemeColors.TextPrimary;c.StrokeSize=2;
                c.DrawRectangle((float)mark.HitBox.X,(float)mark.HitBox.Y,(float)mark.HitBox.Width,(float)mark.HitBox.Height);
            }
        }
        if(layout.DonutHole is {} hole)
        {
            c.FillColor=ThemeColors.Surface;c.FillEllipse((float)hole.X,(float)hole.Y,(float)hole.Width,(float)hole.Height);
            c.FontColor=ThemeColors.TextPrimary;c.FontSize=18;
            c.DrawString(layout.TotalText??"",(float)hole.X,(float)hole.Y,(float)hole.Width,(float)hole.Height,HorizontalAlignment.Center,VerticalAlignment.Center);
        }
        if(!model.Series.SelectMany(s=>s.Points).Any(p=>p.Value.HasValue))
        {
            c.FontColor=ThemeColors.TextPrimary;c.FontSize=12;
            c.DrawString("Sem dados disponíveis",0,0,rect.Width,rect.Height,HorizontalAlignment.Center,VerticalAlignment.Center);
        }
        DrawTooltip(c,rect);
    }
    private void DrawTooltip(ICanvas c,RectF rect)
    {
        if(tooltip.Length==0)return;
        var width=Math.Min(rect.Width-12,Math.Max(180,Math.Min(300,tooltip.Split('\n').Max(l=>l.Length)*7+24)));
        var limit=Math.Max(10,(int)((width-20)/7));var lines=new List<string>();
        foreach(var paragraph in tooltip.Split('\n'))
        {
            var remaining=paragraph;
            while(remaining.Length>limit)
            {
                var cut=remaining.LastIndexOf(' ',limit);
                if(cut<=0)cut=limit;
                lines.Add(remaining[..cut]);remaining=remaining[cut..].TrimStart();
            }
            lines.Add(remaining);
        }
        var maxLines=Math.Max(1,(int)((rect.Height-24)/18));
        if(lines.Count>maxLines){lines=lines.Take(maxLines).ToList();lines[^1]+="…";}
        var height=lines.Count*18+16;
        var x=Math.Clamp(tooltipAnchor.X+12,6,Math.Max(6,rect.Width-width-6));
        var y=tooltipAnchor.Y-height-12;
        if(y<6)y=Math.Min(rect.Height-height-6,tooltipAnchor.Y+12);
        y=Math.Max(6,y);
        c.FillColor=ThemeColors.Surface;c.StrokeColor=ThemeColors.BorderStrong;c.StrokeSize=1;
        c.FillRoundedRectangle(x,y,width,height,6);c.DrawRoundedRectangle(x,y,width,height,6);
        c.FontColor=ThemeColors.TextPrimary;c.FontSize=12;
        for(var i=0;i<lines.Count;i++)c.DrawString(lines[i],x+10,y+8+i*18,width-20,18,HorizontalAlignment.Left,VerticalAlignment.Center);
    }
}
