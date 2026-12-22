using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using PCOptimizer.Helpers;
using PCOptimizer.Services;

namespace PCOptimizer.Views;

/// <summary>
/// The "Last run" card of the undervolt tool and two small look helpers (a faint colour wash and a one-time
/// attention pulse). Everything here is read from the saved run history (UndervoltHistory); nothing is measured
/// or changed on the hardware.
/// </summary>
public partial class ThermalView
{
    /// <summary>A faint wash of a theme colour (for tinted cards and pills).</summary>
    Brush? Wash(string key,byte alpha)=>TryFindResource(key) is SolidColorBrush c?new SolidColorBrush(Color.FromArgb(alpha,c.Color.R,c.Color.G,c.Color.B)):null;

    readonly HashSet<string> pulsed=new();
    /// <summary>
    /// A gentle "look here" for something worth checking: the element fades twice, once per thing per visit of the page.
    /// Skipped when animations are off (Settings › motion off, or Windows' own animation setting).
    /// </summary>
    void Attention(UIElement e,string key)
    {
        if(!pulsed.Add(key))return;
        if(AppSettings.Current.MotionMode==0||!SystemParameters.ClientAreaAnimation)return;
        var a=new DoubleAnimation(1,0.45,TimeSpan.FromMilliseconds(420)){AutoReverse=true,RepeatBehavior=new RepeatBehavior(2),
            EasingFunction=new SineEase{EasingMode=EasingMode.EaseInOut},BeginTime=TimeSpan.FromMilliseconds(250),FillBehavior=FillBehavior.Stop};
        e.BeginAnimation(OpacityProperty,a);
    }

    record RunFacts(string Kind,string Offsets,string Result,ListUi.Tone Tone,string Took,string Detail);

    static readonly Regex TestedRx=new(@"tested\s+([-−]?\d+)\s+to\s+([-−]?\d+)",RegexOptions.Compiled);
    static readonly Regex TrialOffsetRx=new(@"^Offset\s+([-−]?\d+)\s+curve steps",RegexOptions.Compiled|RegexOptions.Multiline);

    /// <summary>What a saved run says, in plain words: which offsets, the result, and how long the load lasted.</summary>
    static RunFacts Facts(UndervoltHistory.Entry e)
    {
        string report=e.Report.Replace("\r","");
        if(e.Kind=="Automatic finder")
        {
            var sum=UndervoltSummary.Parse(report,e.At);
            bool unfinished=report.Contains("did not finish");
            if(sum==null)
            {
                var m=TestedRx.Match(e.Title);
                return new("Find best offset",m.Success?$"{m.Groups[1].Value} to {m.Groups[2].Value}":"—",
                    e.Title.Split("   ·   ")[0],unfinished?ListUi.Tone.Warn:ListUi.Tone.Neutral,"—",FirstSentence(report));
            }
            var steps=sum.Steps;
            var passed=steps.Where(x=>x.Passed).ToList();
            var failed=steps.FirstOrDefault(x=>!x.Passed);
            string offsets=steps.Count==0?"none":steps.Count==1?steps[0].Offset.ToString():$"{steps.Max(x=>x.Offset)} to {steps.Min(x=>x.Offset)}";
            string result;ListUi.Tone tone;
            if(unfinished){result="Did not finish";tone=ListUi.Tone.Warn;}
            else if(passed.Count==0){result=failed!=null?$"Not stable even at {failed.Offset}":"No offset passed";tone=ListUi.Tone.Warn;}
            else
            {
                result=$"Stable down to {passed.Min(x=>x.Offset)}";
                result+=sum.Recommended is int r&&r<0?$" · recommended {r}":" · keep stock";
                tone=ListUi.Tone.Good;
            }
            if(failed!=null&&!unfinished)result+=$" · stopped at {failed.Offset}"+(ResultOf(report,failed.Offset) is string why&&why.Length>0?$" ({why})":"");
            // 60 seconds of full load for the baseline and for every step that has readings; cool-downs come on top.
            int measured=1+steps.Count(x=>x.Peak!=null||x.Watts!=null);
            string took=$"≈ {measured} min of load";
            return new("Find best offset",offsets,result,tone,took,FirstSentence(report));
        }
        else
        {
            var m=TrialOffsetRx.Match(report);
            string offset=m.Success?m.Groups[1].Value:"—";
            bool gain=e.Title.Contains("measurable gain");
            string result=gain?"Measurable gain":e.Title.Contains("no measurable change")?"No measurable change":e.Title.Split("   ·   ").Skip(1).FirstOrDefault()??"—";
            var line=report.Split('\n').FirstOrDefault(l=>l.StartsWith("Test result:"));
            string detail=line!=null?line["Test result:".Length..].Trim():"";
            return new("Manual trial",offset,result,gain?ListUi.Tone.Good:ListUi.Tone.Neutral,"60 s trial + baseline",detail);
        }
    }

    /// <summary>The Result cell of one offset in a finder report's table (for example "Unstable: …").</summary>
    static string? ResultOf(string report,int offset)
    {
        foreach(var raw in report.Split('\n'))
        {
            var c=raw.Split('\t');
            if(c.Length<2)continue;
            if(int.TryParse(c[0].Trim().Replace('−','-'),NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int o)&&o==offset)
            {
                var r=c[1].Trim();
                return r.Length>70?r[..70]+"…":r;
            }
        }
        return null;
    }

    /// <summary>The finder's one-line headline (the first line after the header block).</summary>
    static string FirstSentence(string report)
    {
        var lines=report.Split('\n');
        int i=Array.FindIndex(lines,l=>l.StartsWith("CPU "));
        return i>=0&&i+2<lines.Length?lines[i+2].Trim():"";
    }

    static string When(DateTime at)
    {
        string day=at.Date==DateTime.Today?"Today":at.Date==DateTime.Today.AddDays(-1)?"Yesterday":at.ToString("d MMM yyyy");
        return $"{day} {at:HH:mm}";
    }

    TextBlock Small(string text,string brush="SubTextBrush",double size=12.5,bool bold=false)
    {
        var t=new TextBlock{Text=text,FontSize=size,TextWrapping=TextWrapping.Wrap,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal};
        t.SetResourceReference(TextBlock.ForegroundProperty,brush);
        return t;
    }

    static string ToneBrush(ListUi.Tone t)=>t switch{ListUi.Tone.Good=>"GoodBrush",ListUi.Tone.Warn=>"WarnBrush",ListUi.Tone.Bad=>"BadBrush",ListUi.Tone.Accent=>"AccentLightBrush",_=>"TextBrush"};

    /// <summary>Fills the "Last run" card from the saved history.</summary>
    void RenderLastRun()
    {
        if(UvLastRun==null)return;
        UvLastRun.Children.Clear();
        List<UndervoltHistory.Entry> list;
        try{list=UndervoltHistory.Load();}catch{list=[];}
        if(list.Count==0)
        {
            UvLastPillHost.Child=ListUi.Pill("No run yet",ListUi.Tone.Neutral);
            UvLastRun.Children.Add(Small("No run yet. After “Find best offset” or a manual trial, the date, the offset tested, the result and how long it took appear here – with an Export for each run.",size:13));
            return;
        }
        var last=list[0];
        var f=Facts(last);
        UvLastPillHost.Child=ListUi.Pill(f.Tone==ListUi.Tone.Good?"✓ "+(f.Kind=="Manual trial"?"gain measured":"stable"):f.Tone==ListUi.Tone.Warn?"⚠ check result":f.Kind,f.Tone);

        // four facts, label small and value large
        var facts=new UniformGrid{Columns=4,Margin=new Thickness(0,0,-10,0)};
        void Fact(string label,string value,string brush="TextBrush",string? under=null)
        {
            var s=new StackPanel();
            s.Children.Add(Small(label.ToUpperInvariant(),size:11.5,bold:true));
            var v=Small(value,brush,17,true);v.Margin=new Thickness(0,3,0,0);v.Typography.NumeralAlignment=FontNumeralAlignment.Tabular;
            s.Children.Add(v);
            if(under!=null){var u=Small(under,size:12);u.Margin=new Thickness(0,2,0,0);s.Children.Add(u);}
            var b=new Border{Child=s,Padding=new Thickness(12,10,12,10),Margin=new Thickness(0,0,10,0),CornerRadius=new CornerRadius(10),BorderThickness=new Thickness(1)};
            b.SetResourceReference(Border.BackgroundProperty,"CardBrush");b.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");
            facts.Children.Add(b);
        }
        var age=DateTime.Now-last.At;
        Fact("When",When(last.At),under:f.Kind+(age.TotalDays>=14?" · over two weeks old":""));
        Fact("Offset tested",f.Offsets);
        Fact("Result",f.Result,ToneBrush(f.Tone));
        Fact("How long",f.Took,under:f.Kind=="Find best offset"?"60 s per step, plus cool-downs":null);
        UvLastRun.Children.Add(facts);
        if(f.Detail.Length>0){var d=Small(f.Detail,size:13);d.Margin=new Thickness(2,10,0,0);UvLastRun.Children.Add(d);}

        // earlier runs, newest first, each with its own Export
        var head=Small(list.Count>1?"RECENT RUNS":"THIS RUN",size:11.5,bold:true);head.Margin=new Thickness(2,14,0,4);
        UvLastRun.Children.Add(head);
        foreach(var e in list.Take(6))
        {
            var rf=Facts(e);
            var row=new DockPanel{Margin=new Thickness(0,0,0,0),MinHeight=38};
            var export=new Button{Content="Export",Padding=new Thickness(10,3,10,3),MinHeight=28,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(10,0,0,0)};
            Helpers.Icon.SetGlyph(export,"\uEDE1");
            System.Windows.Automation.AutomationProperties.SetName(export,$"Export the run of {When(e.At)}");
            var entry=e;
            export.Click+=(_,_)=>{lastTrialReport=entry.Report;ExportTrial();};
            DockPanel.SetDock(export,Dock.Right);row.Children.Add(export);
            var res=Small(rf.Result,ToneBrush(rf.Tone),13,true);
            res.VerticalAlignment=VerticalAlignment.Center;res.TextAlignment=TextAlignment.Right;res.MaxWidth=360;
            DockPanel.SetDock(res,Dock.Right);row.Children.Add(res);
            var left=new TextBlock{VerticalAlignment=VerticalAlignment.Center,FontSize=13,TextWrapping=TextWrapping.Wrap};
            left.SetResourceReference(TextBlock.ForegroundProperty,"SubTextBrush");
            left.Inlines.Add(new System.Windows.Documents.Run(When(e.At)+" · "+rf.Kind+" · offset "));
            var off=new System.Windows.Documents.Run(rf.Offsets){FontWeight=FontWeights.SemiBold};
            off.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty,"TextBrush");
            left.Inlines.Add(off);
            row.Children.Add(left);
            var line=new Border{Child=row,BorderThickness=new Thickness(0,1,0,0),Padding=new Thickness(2,4,0,4)};
            line.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");
            UvLastRun.Children.Add(line);
        }
        if(list.Count>6){var more=Small($"{list.Count-6} older run(s) – open “History of runs and per-offset chart” below for every full report.",size:12);more.Margin=new Thickness(2,6,0,0);UvLastRun.Children.Add(more);}
    }
}
