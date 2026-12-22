using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using PCOptimizer.Helpers;
using PCOptimizer.Services;

namespace PCOptimizer.Views;

/// <summary>
/// Look only: glass pictures, the fan-control-method and speed-limit choice cards, the fan-curve point chips,
/// status pills and the stress-test readouts. Every change still goes through the existing click handlers,
/// which ask first; nothing here touches the hardware.
/// </summary>
public partial class ThermalView
{
    static ControlTemplate? plainRadio;
    readonly Dictionary<RadioButton,(Border Frame,Border Badge,TextBlock Sub)> methodCards=new();

    /// <summary>Run once after InitializeComponent.</summary>
    void SetupLook()
    {
        FillGlass(this);
        BuildMethodCards();
        BuildLimitCards();
        BuildCurveFloors();
        Editor.EditingChanged+=RenderPoints;
        ShowLastStress();
    }

    /// <summary>Images tagged "glass:name" in the XAML get their glass picture (see GlassArt).</summary>
    static void FillGlass(DependencyObject root)
    {
        foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if(child is Image{Tag:string tag} img&&tag.StartsWith("glass:"))
            {
                img.Source=ListUi.Glass(tag[6..],img.Width>0?img.Width:36).Source;
                img.Stretch=Stretch.Uniform;
            }
            FillGlass(child);
        }
    }

    /// <summary>Black or white, whichever reads better on <paramref name="bg"/> (WCAG contrast; at least 4.58:1 for any colour).</summary>
    static Color ReadableOn(Color bg)
    {
        static double Lin(byte v){double c=v/255.0;return c<=0.03928?c/12.92:Math.Pow((c+0.055)/1.055,2.4);}
        double l=0.2126*Lin(bg.R)+0.7152*Lin(bg.G)+0.0722*Lin(bg.B);
        double onBlack=(l+0.05)/0.05, onWhite=1.05/(l+0.05);
        return onBlack>=onWhite?Colors.Black:Colors.White;
    }

    /// <summary>The "✓ Active" badge on a fan-mode / method / preset card: solid green with black or white text, picked by contrast in every skin.</summary>
    void PaintBadge(Border badge)
    {
        var c=TryFindResource("GoodBrush") is SolidColorBrush b?b.Color:Color.FromRgb(0x4A,0xDE,0x80);
        badge.Background=new SolidColorBrush(c);
        if(badge.Child is TextBlock t)t.Foreground=new SolidColorBrush(ReadableOn(c));
    }

    // ---------- fan control method as cards ----------

    void BuildMethodCards()
    {
        plainRadio??=(ControlTemplate)System.Windows.Markup.XamlReader.Parse(
            "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='RadioButton'><ContentPresenter/></ControlTemplate>");
        var words=new Dictionary<string,(string Picture,string Title,string Sub,string About)>
        {
            ["modes"]=("fan","Laptop decides","Modes only · safest","The BIOS runs the fans in the fan mode you pick (Silent, Balanced or Turbo)."),
            ["bios"]=("curve","BIOS fan curve","Your curve, run by the BIOS","FusionDeck sends your curve to the BIOS, which then runs the fans by it. Some models ignore it."),
            ["direct"]=("sliders","Direct control","Experimental","FusionDeck sets the fan speed every second from your curve. Fans go back to automatic if it closes."),
        };
        foreach(var rb in new[]{MModes,MBios,MDirect})
        {
            if(rb.Tag is not string tag||!words.TryGetValue(tag,out var w))continue;
            var ring=ActiveBadge();ring.Margin=new Thickness(10,0,0,0);
            var top=new DockPanel();
            DockPanel.SetDock(ring,Dock.Right);top.Children.Add(ring);
            var pic=ListUi.Glass(w.Picture,44);pic.Margin=new Thickness(0,0,12,0);
            top.Children.Add(pic);
            var names=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
            var title=new TextBlock{Text=w.Title,FontSize=16,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap};
            title.SetResourceReference(TextBlock.ForegroundProperty,"TextBrush");
            var sub=new TextBlock{Text=w.Sub,FontSize=12.5,TextWrapping=TextWrapping.Wrap};
            sub.SetResourceReference(TextBlock.ForegroundProperty,"SubTextBrush");
            names.Children.Add(title);names.Children.Add(sub);top.Children.Add(names);
            var about=new TextBlock{Text=w.About,TextWrapping=TextWrapping.Wrap,FontSize=13,Margin=new Thickness(0,10,0,0)};
            about.SetResourceReference(TextBlock.ForegroundProperty,"SubTextBrush");
            var stack=new StackPanel();stack.Children.Add(top);stack.Children.Add(about);
            var frame=new Border{Child=stack,Padding=new Thickness(16,14,16,14),CornerRadius=new CornerRadius(14),BorderThickness=new Thickness(1)};
            rb.Content=frame;rb.Template=plainRadio;rb.Margin=new Thickness(0,0,12,10);rb.Cursor=System.Windows.Input.Cursors.Hand;
            rb.HorizontalContentAlignment=HorizontalAlignment.Stretch;rb.VerticalContentAlignment=VerticalAlignment.Stretch;
            AutomationProperties.SetName(rb,w.Title+" – "+w.Sub);
            rb.ToolTip=w.About;
            rb.Checked+=(_,_)=>MarkMethods();rb.Unchecked+=(_,_)=>MarkMethods();
            rb.MouseEnter+=(_,_)=>frame.Opacity=.92;rb.MouseLeave+=(_,_)=>frame.Opacity=1;
            methodCards[rb]=(frame,ring,sub);
        }
        MarkMethods();
    }

    void MarkMethods()
    {
        foreach(var (rb,(frame,badge,_)) in methodCards)
        {
            bool on=rb.IsChecked==true;   // the checked card is the method in use: a refused or cancelled switch puts the check back
            frame.SetResourceReference(Border.BorderBrushProperty,on?"GoodBrush":"BorderBrush");
            frame.BorderThickness=new Thickness(on?2:1);
            frame.SetResourceReference(Border.BackgroundProperty,on?"SelectedBrush":"CardBrush");
            badge.Visibility=on?Visibility.Visible:Visibility.Hidden;
            if(on)PaintBadge(badge);
        }
    }

    /// <summary>Direct control's card says plainly when it can't be used here (clicking it explains why).</summary>
    void SetDirectAvailable(bool ok)
    {
        if(!methodCards.TryGetValue(MDirect,out var card))return;
        card.Sub.Text=ok?"Experimental":"Unavailable here – click for why";
        card.Sub.SetResourceReference(TextBlock.ForegroundProperty,ok?"SubTextBrush":"WarnBrush");
        AutomationProperties.SetName(MDirect,"Direct control – "+card.Sub.Text);
    }

    // ---------- CPU & GPU speed limit preview cards ----------

    /// <summary>A small solid "✓ Active" badge (green, readable text in every skin).</summary>
    Border ActiveBadge()
    {
        var badge=new Border{Child=new TextBlock{Text="\u2713 Active",FontWeight=FontWeights.SemiBold,FontSize=12.5},CornerRadius=new CornerRadius(11),
            Padding=new Thickness(10,3,10,3),VerticalAlignment=VerticalAlignment.Top,HorizontalAlignment=HorizontalAlignment.Right};
        PaintBadge(badge);
        return badge;
    }

    /// <summary>Preset cards of the speed-limit tool: the frame, the dashed "preview" outline, and the Active / Preview badges.</summary>
    readonly Dictionary<string,(Border Frame,Rectangle Dash,Border Active,Border Preview)> limitCards=new();

    void BuildLimitCards()
    {
        var plain=(ControlTemplate)System.Windows.Markup.XamlReader.Parse(
            "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Button'><ContentPresenter/></ControlTemplate>");
        var words=new Dictionary<string,(string Picture,string Title,string Sub)>
        {
            ["cool"]=("moon","Cool & quiet","up to 2.5 GHz · boost off"),
            ["balanced"]=("gauge","Balanced","base speed · boost off"),
            ["fast"]=("bolt","Full speed","no limit · boost on"),
            ["gcool"]=("moon","Cool & quiet","1200 MHz top clock · coolest targets"),
            ["gbal"]=("gauge","Balanced","1600 MHz top clock · middle targets"),
            ["gfull"]=("bolt","Full speed","no clock limit · laptop defaults"),
        };
        foreach(var b in LimitPresets.Children.OfType<Button>().Concat(GpuPresets.Children.OfType<Button>()))
        {
            if(b.Tag is not string tag||!words.TryGetValue(tag,out var w))continue;
            var stack=new StackPanel();
            var top=new Grid();
            var pic=ListUi.Glass(w.Picture,44);pic.HorizontalAlignment=HorizontalAlignment.Left;top.Children.Add(pic);
            var active=ActiveBadge();active.Visibility=Visibility.Collapsed;top.Children.Add(active);
            var preview=ListUi.Pill("Preview",ListUi.Tone.Accent,12);preview.HorizontalAlignment=HorizontalAlignment.Right;preview.VerticalAlignment=VerticalAlignment.Top;
            preview.Visibility=Visibility.Collapsed;top.Children.Add(preview);
            stack.Children.Add(top);
            var title=new TextBlock{Text=w.Title,FontSize=16,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,10,0,2),TextWrapping=TextWrapping.Wrap};
            title.SetResourceReference(TextBlock.ForegroundProperty,"TextBrush");
            var sub=new TextBlock{Text=w.Sub,FontSize=12.5,TextWrapping=TextWrapping.Wrap};
            sub.SetResourceReference(TextBlock.ForegroundProperty,"SubTextBrush");
            stack.Children.Add(title);stack.Children.Add(sub);
            var frame=new Border{Child=stack,Padding=new Thickness(16,14,16,14),CornerRadius=new CornerRadius(14),BorderThickness=new Thickness(1)};
            frame.SetResourceReference(Border.BackgroundProperty,"CardBrush");
            frame.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");
            // dashed accent outline while a card is only previewed (Border can't draw dashes)
            var dash=new Rectangle{RadiusX=14,RadiusY=14,StrokeThickness=2,StrokeDashArray=new DoubleCollection{4,3},Visibility=Visibility.Collapsed,IsHitTestVisible=false};
            dash.SetResourceReference(Shape.StrokeProperty,"AccentLightBrush");
            var holder=new Grid();holder.Children.Add(frame);holder.Children.Add(dash);
            b.Content=holder;b.Template=plain;b.Margin=new Thickness(0,0,12,10);b.Cursor=System.Windows.Input.Cursors.Hand;
            b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            AutomationProperties.SetName(b,"Preview "+w.Title+": "+w.Sub);
            b.MouseEnter+=(_,_)=>frame.Opacity=.9;
            b.MouseLeave+=(_,_)=>frame.Opacity=1;
            limitCards[tag]=(frame,dash,active,preview);
        }
    }

    /// <summary>Marks one preset card: green border and "✓ Active" when it is what's applied, dashed accent "Preview" when only filled in.</summary>
    void MarkPreset(string tag,bool active,bool preview)
    {
        if(!limitCards.TryGetValue(tag,out var c))return;
        c.Frame.SetResourceReference(Border.BorderBrushProperty,active?"GoodBrush":"BorderBrush");
        c.Frame.BorderThickness=new Thickness(active?2:1);
        c.Frame.SetResourceReference(Border.BackgroundProperty,active?"SelectedBrush":"CardBrush");
        c.Active.Visibility=active?Visibility.Visible:Visibility.Collapsed;
        if(active)PaintBadge(c.Active);
        c.Dash.Visibility=preview&&!active?Visibility.Visible:Visibility.Collapsed;
        c.Preview.Visibility=preview&&!active?Visibility.Visible:Visibility.Collapsed;
        if(c.Frame.Parent is Grid gg&&gg.Parent is Button bb)
            AutomationProperties.SetItemStatus(bb,active?"Active":preview?"Preview, not applied":"");
    }

    /// <summary>Status pill in the speed-limit card, from the plan values just read (no guessing).</summary>
    void SetLimitPill(int maxMhz,bool? boostOn)
    {
        LimitPillHost.Child=boostOn==false?ListUi.Pill(maxMhz>0?$"Boost off · max {maxMhz/1000.0:0.0} GHz":"CPU boost off",ListUi.Tone.Warn)
            :maxMhz>0?ListUi.Pill($"CPU capped at {maxMhz/1000.0:0.0} GHz",ListUi.Tone.Accent)
            :boostOn==null?ListUi.Pill("Boost state unknown",ListUi.Tone.Neutral)
            :ListUi.Pill("No CPU limit",ListUi.Tone.Good);
    }

    // ---------- fan curve ----------

    void BuildCurveFloors()
    {
        CurveFloors.Children.Clear();
        var head=new TextBlock{Text="SAFETY MINIMUM",FontSize=11.5,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,10,4)};
        head.SetResourceReference(TextBlock.ForegroundProperty,"SubTextBrush");
        CurveFloors.Children.Add(head);
        foreach(var text in new[]{"≥ 40 % at 70 °C","≥ 60 % at 80 °C","100 % from 90 °C","last point ≥ 80 %"})
        {
            var pill=ListUi.Pill(text,ListUi.Tone.Bad,12);pill.Margin=new Thickness(0,0,6,4);
            CurveFloors.Children.Add(pill);
        }
    }

    /// <summary>The edited fan's eight points as chips under the chart.</summary>
    void RenderPoints()
    {
        if(CurvePoints==null||Editor==null)return;
        bool gpu=Editor.EditGpu;
        var c=gpu?Editor.Gpu:Editor.Cpu;
        CurvePointsTitle.Text=gpu?"GPU FAN POINTS":"CPU FAN POINTS";
        CurvePoints.Children.Clear();
        if(c==null||c.Length<16)return;
        for(int i=0;i<8;i++)
        {
            var t=new TextBlock{Text=$"{c[i]} °C",FontWeight=FontWeights.SemiBold,FontSize=14,HorizontalAlignment=HorizontalAlignment.Center};
            t.SetResourceReference(TextBlock.ForegroundProperty,"TextBrush");
            var p=new TextBlock{Text=$"{c[8+i]} % fan",FontSize=12,HorizontalAlignment=HorizontalAlignment.Center};
            p.SetResourceReference(TextBlock.ForegroundProperty,"SubTextBrush");
            var s=new StackPanel();s.Children.Add(t);s.Children.Add(p);
            var chip=new Border{Child=s,Padding=new Thickness(6,8,6,8),Margin=new Thickness(0,0,8,0),CornerRadius=new CornerRadius(10),BorderThickness=new Thickness(1)};
            chip.SetResourceReference(Border.BackgroundProperty,"InputBrush");
            chip.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");
            CurvePoints.Children.Add(chip);
        }
    }

    // ---------- temperature limit ----------

    /// <summary>Status pill of the temperature guard: watching, limiting, or off (not recommended).</summary>
    void UpdateGuardPill()
    {
        if(GuardPillHost==null)return;
        bool on=S.ThermalGuardEnabled;
        var said=ThermalGuard.Describe??"";
        bool trouble=said.StartsWith("Temperature unavailable")||said.StartsWith("Limit unverified")||said.StartsWith("Guard check failed");
        GuardPillHost.Child=!on?ListUi.Pill("Guard off – not recommended",ListUi.Tone.Bad)
            :trouble?ListUi.Pill(said.Length>60?said[..60]+"…":said,ListUi.Tone.Warn)
            :ThermalGuard.Active?ListUi.Pill("Guard is limiting the CPU",ListUi.Tone.Warn)
            :ListUi.Pill($"Guard is watching · {S.ThermalThreshold} °C",ListUi.Tone.Good);
        GuardState.SetResourceReference(TextBlock.ForegroundProperty,!on?"BadBrush":ThermalGuard.Active?"WarnBrush":"GoodBrush");
    }

    // ---------- live sensor notes ----------

    static string ToneKey(int? celsius)=>celsius switch{null=>"SubTextBrush",>=90=>"BadBrush",>=80=>"BadBrush",>=60=>"WarnBrush",_=>"GoodBrush"};

    static void FanNote(TextBlock note,int? rpm)
    {
        note.Text=rpm switch{null=>"No reading from this PC",0=>"RPM · reported 0 (stopped)",_=>"RPM · live"};
        note.SetResourceReference(TextBlock.ForegroundProperty,rpm is null?"WarnBrush":"SubTextBrush");
    }

    // ---------- stress test readouts ----------

    void ClearStressTiles()
    {
        foreach(var t in new[]{StressTime,StressLoad,StressClock,StressTemp,StressPerf})t.Text="—";
        StressPeak.Text="temperature";
        StressTemp.SetResourceReference(TextBlock.ForegroundProperty,"TextBrush");
        StressPerf.SetResourceReference(TextBlock.ForegroundProperty,"TextBrush");
        StressTimeLbl.Text="elapsed";StressLoadLbl.Text="CPU load";StressClockLbl.Text="clock speed";StressPerfLbl.Text="performance limit";
        StressTilesNote.Text="RUNNING NOW · live readings";
        StressPillHost.Child=ListUi.Pill("● Live",ListUi.Tone.Accent,12);
    }

    void ShowStressSample(StressSample smp)
    {
        StressTime.Text=$"{smp.Second/60}:{smp.Second%60:00}";
        StressLoad.Text=$"{smp.Load:0} %";
        StressClock.Text=$"{smp.Mhz/1000:0.00} GHz";
        StressPerf.Text=$"{smp.PerfLimit:0} %";
        StressTemp.Text=smp.TempC is {} t?$"{t:0} °C":"no reading";
        StressTemp.SetResourceReference(TextBlock.ForegroundProperty,ToneKey(smp.TempC is {} tc?(int)Math.Round(tc):null));
        var peak=_stress.Where(s=>s.TempC!=null).Select(s=>s.TempC!.Value).DefaultIfEmpty(double.NaN).Max();
        StressPeak.Text=double.IsNaN(peak)?"temperature":$"temperature · highest {peak:0} °C";
    }
}
