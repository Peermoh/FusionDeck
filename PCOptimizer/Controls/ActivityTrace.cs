using System.Windows;
using System.Windows.Media;

namespace PCOptimizer.Controls;

/// <summary>Dashboard history using existing samples only. Missing readings break the line.</summary>
public sealed class ActivityTrace : FrameworkElement
{
    const int Capacity = 40;
    readonly Queue<double?> values = new();
    public static readonly DependencyProperty InkProperty = DependencyProperty.Register(
        nameof(Ink), typeof(Brush), typeof(ActivityTrace), new FrameworkPropertyMetadata(Brushes.SteelBlue, FrameworkPropertyMetadataOptions.AffectsRender));
    public Brush Ink { get => (Brush)GetValue(InkProperty); set => SetValue(InkProperty,value); }
    public bool AutoScale {get;set;}
    public void Push(double? value)
    {
        if(values.Count==Capacity)values.Dequeue();
        values.Enqueue(value is double v && double.IsFinite(v)?Math.Max(v,0):null);
        InvalidateVisual();
    }
    public void Clear(){values.Clear();InvalidateVisual();}
    protected override void OnRender(DrawingContext dc)
    {
        var w=ActualWidth-10;
        var h=ActualHeight-10;
        if(w<=0||h<=0)return;
        dc.PushOpacity(.18);
        var guide=new Pen(Ink,1){DashStyle=DashStyles.Dot};
        for(int i=0;i<=2;i++)dc.DrawLine(guide,new Point(5,5+i*h/2),new Point(w+5,5+i*h/2));
        dc.Pop();
        var line=new Pen(Ink,1.9){LineJoin=PenLineJoin.Round};
        var ceiling=AutoScale?Math.Max(1,values.Max()??0):100;
        var path=new StreamGeometry();
        Point? last=null;
        using(var ctx=path.Open())
        {
            int i=Capacity-values.Count;
            foreach(var item in values)
            {
                double x=5+w*i++/(Capacity-1);
                if(item==null){last=null;continue;}
                var point=new Point(x,5+h*(1-Math.Min(1,item.Value/ceiling)));
                if(last==null)ctx.BeginFigure(point,false,false);
                else ctx.LineTo(point,true,true);
                last=point;
            }
        }
        dc.DrawGeometry(null,line,path);
        if(last is Point p)
        {
            dc.PushOpacity(.2);
            dc.DrawEllipse(Ink,null,p,5,5);
            dc.Pop();
            dc.DrawEllipse(Ink,null,p,2.6,2.6);
        }
    }
}
