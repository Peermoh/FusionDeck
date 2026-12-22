using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using PCOptimizer.Services;
using PCOptimizer.Windows;
using PCOptimizer.Controls;
using Microsoft.Win32;
using PCOptimizer.Helpers;
namespace PCOptimizer.Views;
internal sealed class AppearanceView:UserControl
{
    static AppSettings S=>AppSettings.Current;
    Appearance draft=S.Look with{};
    string theme=S.Skin;
    int motion=S.MotionMode;
    readonly StackPanel edit=new(), preview=new();
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap};
    readonly DispatcherTimer debounce=new(){Interval=TimeSpan.FromMilliseconds(160)};
    readonly AuroraScene scene=new();
    readonly LightWave wave=new(){Height=72};
    readonly Border sample=new(){Padding=new Thickness(12),Margin=new Thickness(16)};
    readonly TextBlock title=new(){FontSize=18,FontWeight=FontWeights.SemiBold};
    readonly StackPanel choices=new();
    readonly Grid background=new(){Height=275};
    readonly DockPanel model=new(){IsHitTestVisible=false};
    readonly Border previewNav=new(){Padding=new Thickness(5),Margin=new Thickness(4)};
    readonly StackPanel navIcons=new();
    readonly Grid previewMetrics=new();
    readonly TextBlock settingsSummary=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,6)};
    readonly WrapPanel controls=new();
    readonly Border changesBar=new(){Padding=new Thickness(14,8,10,8),Margin=new Thickness(0,8,0,0),BorderThickness=new Thickness(1.5),Visibility=Visibility.Collapsed};
    bool Changed=>!Equals(draft,S.Look)||theme!=S.Skin||motion!=S.MotionMode;
    void ShowPending()=>changesBar.Visibility=Changed?Visibility.Visible:Visibility.Collapsed;
    int generation;
    public AppearanceView()
    {
        SetResourceReference(ForegroundProperty,"TextBrush");
        var dock=new DockPanel{Margin=new Thickness(0,0,10,0)};Content=dock;
        var top=new DockPanel{Margin=new Thickness(0,0,0,8)};
        DockPanel.SetDock(top,Dock.Top);dock.Children.Add(top);
        top.Children.Add(new PageHeader{Title="Appearance",Glyph="\uE790"});
        // "Apply changes · Cancel" in a bar along the bottom, shown only while something differs from what is saved
        var apply=Button("Apply changes",Apply);apply.SetResourceReference(StyleProperty,"Primary");apply.Margin=new Thickness(8,0,0,0);
        var cancel=Button("Cancel",()=>{draft=S.Look with{};theme=S.Skin;motion=S.MotionMode;Build();});cancel.Margin=new Thickness(8,0,0,0);
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        buttons.Children.Add(cancel);buttons.Children.Add(apply);
        DockPanel.SetDock(buttons,Dock.Right);
        var bar=new DockPanel{LastChildFill=true};
        bar.Children.Add(buttons);
        var dot=new TextBlock{Text="\u25CF",FontSize=11,Margin=new Thickness(0,0,8,0),VerticalAlignment=VerticalAlignment.Center};
        dot.SetResourceReference(ForegroundProperty,"WarnBrush");
        var pending=new TextBlock{Text="Unsaved appearance changes \u2013 the preview shows them; Apply keeps them.",TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center,FontWeight=FontWeights.SemiBold};
        pending.SetResourceReference(ForegroundProperty,"TextBrush");
        var words=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        words.Children.Add(dot);words.Children.Add(pending);
        bar.Children.Add(words);
        changesBar.Child=bar;
        changesBar.SetResourceReference(Border.BackgroundProperty,"PopupBrush");
        changesBar.SetResourceReference(Border.BorderBrushProperty,"AccentBrush");
        changesBar.SetResourceReference(Border.CornerRadiusProperty,"PanelRadius");
        DockPanel.SetDock(changesBar,Dock.Bottom);dock.Children.Add(changesBar);
        DockPanel.SetDock(status,Dock.Bottom);dock.Children.Add(status);
        var grid=new Grid();grid.ColumnDefinitions.Add(new());grid.ColumnDefinitions.Add(new(){Width=new GridLength(325)});dock.Children.Add(grid);
        var left=new ScrollViewer{Content=edit,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Margin=new Thickness(0,0,10,0)};
        var right=new ScrollViewer{Content=preview,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        Grid.SetColumn(right,1);grid.Children.Add(left);grid.Children.Add(right);
        SizeChanged+=(_,_)=>grid.ColumnDefinitions[1].Width=new GridLength(Math.Clamp(ActualWidth*.37,205,405));
        preview.Children.Add(Heading("Dashboard preview"));preview.Children.Add(background);
        background.Children.Add(scene);background.Children.Add(model);
        previewNav.Child=navIcons;model.Children.Add(previewNav);model.Children.Add(sample);
        foreach(string glyph in new[]{"\uE80F","\uEC4A","\uE7F8","\uE774"}){
            var mark=new TextBlock{Text=glyph,FontSize=17,Margin=new Thickness(6),HorizontalAlignment=HorizontalAlignment.Center};
            mark.SetResourceReference(FontFamilyProperty,"IconFont");navIcons.Children.Add(mark);
        }
        var panel=new StackPanel();sample.Child=panel;panel.Children.Add(title);
        previewMetrics.ColumnDefinitions.Add(new());previewMetrics.ColumnDefinitions.Add(new());
        foreach(var (name,col) in new[]{("CPU\n18%",0),("RAM\n42%",1)}){
            var tile=new Border{Margin=new Thickness(1,9,2,4),Padding=new Thickness(4,6,4,6),Child=new TextBlock{Text=name,TextAlignment=TextAlignment.Center,FontWeight=FontWeights.SemiBold}};
            tile.SetResourceReference(Border.BackgroundProperty,"ButtonBrush");
            tile.Child.SetValue(TextBlock.ForegroundProperty,Brushes.White);
            ((TextBlock)tile.Child).SetResourceReference(ForegroundProperty,"TextBrush");
            Grid.SetColumn(tile,col);previewMetrics.Children.Add(tile);
        }
        panel.Children.Add(previewMetrics);panel.Children.Add(wave);
        var b=new Border{Padding=new Thickness(6),Child=new TextBlock{Text="Smart scan",TextAlignment=TextAlignment.Center}};
        b.SetResourceReference(Border.BackgroundProperty,"AccentBrush");((TextBlock)b.Child).SetResourceReference(ForegroundProperty,"OnAccentBrush");
        b.SetResourceReference(Border.CornerRadiusProperty,"ButtonRadius");panel.Children.Add(b);
        preview.Children.Add(settingsSummary);
        preview.Children.Add(new TextBlock{Text="Sample readings only. Appearance leaves power and fan settings unchanged.",TextWrapping=TextWrapping.Wrap,FontSize=12});
        preview.Children.Add(choices);
        debounce.Tick+=(_,_)=>{debounce.Stop();_=Render();};
        Unloaded+=(_,_)=>debounce.Stop();
        Loaded+=(_,_)=>{draft=S.Look with{};theme=S.Skin;motion=S.MotionMode;Build();};
        Build();
    }
    static TextBlock Heading(string text)=>new(){Text=text,FontSize=16,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,12,0,9)};
    Button Button(string name,Action action)
    {
        var b=new Button{Content=name,Margin=new Thickness(0,3,5,3),Padding=new Thickness(10,7,10,7)};
        b.Click+=(_,_)=>{try{status.SetResourceReference(ForegroundProperty,"TextBrush");action();}catch(Exception ex){status.Text=ex.Message;status.SetResourceReference(ForegroundProperty,"BadBrush");}};
        return b;
    }
    void Update(){debounce.Stop();debounce.Start();ShowPending();}
    void Option(Panel host,string label,string[] items,string current,Action<string> changed)
    {
        host.Children.Add(new TextBlock{Text=label,Margin=new Thickness(0,9,0,4)});
        var box=new ComboBox{ItemsSource=items,SelectedItem=current};
        box.SelectionChanged+=(_,_)=>{if(box.SelectedItem is string x){changed(x);Update();}};
        host.Children.Add(box);
    }
    void Range(string label,double value,double min,double max,Action<double> changed,double step=1)
    {
        var t=new TextBlock{Text=$"{label}   {value:0.##}",Margin=new Thickness(0,10,0,2)};
        var slider=new Slider{Minimum=min,Maximum=max,TickFrequency=step,IsSnapToTickEnabled=true,Value=value};
        slider.ValueChanged+=(_,_)=>{changed(slider.Value);t.Text=$"{label}   {slider.Value:0.##}";Update();};
        choices.Children.Add(t);choices.Children.Add(slider);
    }
    void Toggle(Panel host,string label,bool value,Action<bool> apply)
    {
        var b=new CheckBox{Content=label,IsChecked=value,Margin=new Thickness(0,9,0,3)};
        b.Click+=(_,_)=>{apply(b.IsChecked==true);Update();};host.Children.Add(b);
    }
    void Build()
    {
        edit.Children.Clear();choices.Children.Clear();controls.Children.Clear();
        edit.Children.Add(Heading("Themes"));
        var tiles=new WrapPanel();
        foreach(var name in Aurora.Names)
        {
            var d=SkinService.BuildResources(SkinService.Find(name),S.Theme,S.Accent);
            var inner=new StackPanel();
            var card=new Border{Background=(Brush)d["BgBrush"],Width=120,Height=56,CornerRadius=new CornerRadius(7),Padding=new Thickness(9)};
            var shapes=new StackPanel();
            shapes.Children.Add(new Border{Height=9,CornerRadius=new CornerRadius(4),Background=(Brush)d["MeterBrush"],Margin=new Thickness(1,0,25,7)});
            var boxes=new UniformGrid{Columns=3};
            foreach(var key in new[]{"CardBrush","ButtonBrush","NavSelectedBrush"})boxes.Children.Add(new Border{Height=19,Background=(Brush)d[key],Margin=new Thickness(1),CornerRadius=new CornerRadius(4)});
            shapes.Children.Add(boxes);card.Child=shapes;inner.Children.Add(card);
            var chosen=theme==name&&!draft.Auto;
            var caption=new TextBlock{Text=chosen?"\u2713 "+name:name,FontSize=12,Margin=new Thickness(1,6,0,0),FontWeight=chosen?FontWeights.SemiBold:FontWeights.Normal};
            if(chosen)caption.SetResourceReference(ForegroundProperty,"GoodBrush");
            inner.Children.Add(caption);
            var button=Button(name,()=>{theme=name;draft.Auto=false;
                draft.Layout=name switch{"Cyberpunk" or "Titanium" or "OLED Black"=>"Dense","Crystal" or "Sakura" or "Arctic" or "Nebula"=>"Spacious",_=>"Balanced"};
                draft.Radius=draft.Layout=="Dense"?5:draft.Layout=="Spacious"?26:15;
                draft.Glass=draft.Layout=="Spacious"?36:draft.Layout=="Dense"?0:18;draft.Accent="";draft.SampleAccent=false;Build();});
            button.Content=inner;button.Padding=new Thickness(6);button.BorderThickness=new Thickness(1.5);
            if(chosen){button.SetResourceReference(BorderBrushProperty,"GoodBrush");button.BorderThickness=new Thickness(2);}
            System.Windows.Automation.AutomationProperties.SetName(button,chosen?name+" (chosen)":name);
            tiles.Children.Add(button);
        }
        edit.Children.Add(tiles);
        edit.Children.Add(Heading("Wallpaper"));
        Option(edit,"Background",Aurora.Backgrounds,draft.Background,v=>draft.Background=v);
        edit.Children.Add(Button($"Choose local pictures  ({draft.Pictures.Length})",()=>{
            var files=new OpenFileDialog{Multiselect=true,Filter="Pictures|*.png;*.jpg;*.jpeg;*.webp;*.bmp"};
            if(files.ShowDialog()!=true)return;
            if(files.FileNames.Length>60||files.FileNames.Any(x=>!Aurora.Local(x)))throw new IOException("Choose up to 60 local pictures.");
            draft.Pictures=files.FileNames;draft.Background=files.FileNames.Length>1?"Slideshow":"Photo";Build();
        }));
        Option(edit,"Slideshow interval (minutes)",["1","5","15","30","60","120"],draft.Minutes.ToString(),x=>draft.Minutes=int.Parse(x));
        Toggle(edit,"Match accent to wallpaper",draft.SampleAccent,x=>draft.SampleAccent=x);
        edit.Children.Add(Heading("Accent"));
        var swatches=new WrapPanel();
        foreach(string color in new[]{"","#52E6D8","#AB93FF","#70B4FF","#FF9170","#6DDF86","#FD82B6","#FFD266"}){
            var btn=Button(color==""?"Theme":"  ",()=>{draft.Accent=color;draft.SampleAccent=false;Build();});
            if(color!=""){btn.Background=new SolidColorBrush(SkinService.C(color));btn.ToolTip=color;System.Windows.Automation.AutomationProperties.SetName(btn,"Accent "+color);}
            if(draft.Accent==color&&!draft.SampleAccent)
            {   // the accent in use: a tick and a green ring
                btn.SetResourceReference(BorderBrushProperty,"GoodBrush");btn.BorderThickness=new Thickness(2);
                if(color!=""){btn.Content="\u2713";btn.Foreground=Aurora.Light(SkinService.C(color))?new SolidColorBrush(Color.FromRgb(7,17,27)):Brushes.White;btn.FontWeight=FontWeights.Bold;}
                else btn.Content="\u2713 Theme";
            }
            swatches.Children.Add(btn);
        }
        edit.Children.Add(swatches);
        Option(edit,"Icon colors",["Theme","Accent","Neutral"],draft.Icons,x=>draft.Icons=x);
        Option(edit,"Layout",["Dense","Balanced","Spacious"],draft.Layout,x=>draft.Layout=x);
        Option(edit,"Sidebar icon size",["Compact","Medium","Large"],draft.SidebarIcons,x=>draft.SidebarIcons=x);
        Option(edit,"Navigation position",Aurora.Nav,draft.Nav,x=>draft.Nav=x);
        Option(edit,"Font",new[]{"Theme default"}.Concat(Fonts.SystemFontFamilies.Select(f=>f.Source).Where(n=>n.Length<80&&!n.Contains('#')).Order()).ToArray(),draft.Font==""?"Theme default":draft.Font,x=>draft.Font=x=="Theme default"?"":x);
        Toggle(edit,"Automatic day and night themes",draft.Auto,x=>draft.Auto=x);
        Option(edit,"Day from 07:00",Aurora.Names,draft.Day,x=>draft.Day=x);
        Option(edit,"Night from 19:00",Aurora.Names,draft.Night,x=>draft.Night=x);
        edit.Children.Add(Heading("Share appearance"));
        controls.Children.Add(Button("Import",Import));controls.Children.Add(Button("Export",Export));
        controls.Children.Add(Button("Reset preview",()=>{theme="Aurora";draft=new();motion=4;Build();}));
        edit.Children.Add(controls);
        edit.Children.Add(new TextBlock{Text="Theme files contain appearance preferences only. Personal photos and their paths stay on this PC.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,25)});
        Option(choices,"Animation",Aurora.Motions,Aurora.Motions[Math.Clamp(motion,0,4)],x=>motion=Array.IndexOf(Aurora.Motions,x));
        choices.Children.Add(new TextBlock{Text="Used across the whole app after Apply: page changes, cards and list rows appearing, hover and press effects, opening sections and the background. Off and Low resource mode: no motion. Minimal: short fades only. Cinematic: everything.",
            TextWrapping=TextWrapping.Wrap,FontSize=11.5,Margin=new Thickness(0,4,0,2),Opacity=.9});
        ((TextBlock)choices.Children[^1]).SetResourceReference(ForegroundProperty,"SubTextBrush");
        Toggle(choices,"Low resource mode",draft.Economy,x=>draft.Economy=x);
        Range("Motion speed",draft.Speed,.5,2,x=>draft.Speed=x,.1);
        Range("Blur",draft.Blur,0,60,x=>draft.Blur=(int)x);
        Range("Wallpaper brightness",draft.Brightness,0,100,x=>draft.Brightness=(int)x);
        Range("Card transparency",draft.Glass,0,100,x=>draft.Glass=(int)x);
        Range("Sidebar transparency",draft.Sidebar,0,100,x=>draft.Sidebar=(int)x);
        Range("Glow",draft.Glow,0,100,x=>draft.Glow=(int)x);
        Range("Corner radius",draft.Radius,0,28,x=>draft.Radius=(int)x);
        choices.Children.Add(new TextBlock{Text="Adaptive reduces motion on battery, during focus and game recording, and under heavy CPU load.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,12)});
        Update();
    }
    async Task Render()
    {
        int id=++generation;
        try{
            var name=draft.Auto?(DateTime.Now.Hour is >=7 and <19?draft.Day:draft.Night):theme;
            var d=SkinService.BuildResources(SkinService.Find(name),S.Theme,S.Accent);
            int level=motion==0?0:motion==3||draft.Economy?1:motion==2?3:2;
            await scene.Display(draft,0,level);if(id!=generation)return;
            Aurora.Apply(d,draft,scene.Sample);
            background.Resources=d;background.Background=(Brush)d["BgBrush"];
            sample.Background=(Brush)d["CardBrush"];sample.CornerRadius=new CornerRadius(draft.Radius);
            title.FontFamily=(FontFamily)d["AppFont"];title.Foreground=(Brush)d["TextBrush"];title.Text="Overview";
            sample.Margin=new Thickness(draft.Layout=="Dense"?4:draft.Layout=="Spacious"?16:10);
            sample.Padding=new Thickness(draft.Layout=="Dense"?6:draft.Layout=="Spacious"?14:10);
            previewNav.Background=(Brush)d["SidebarBrush"];previewNav.CornerRadius=new CornerRadius(draft.Radius*.5);
            DockPanel.SetDock(previewNav,draft.Nav switch{"Top"=>Dock.Top,"Floating"=>Dock.Bottom,"Right"=>Dock.Right,_=>Dock.Left});
            navIcons.Orientation=draft.Nav is "Top" or "Floating"?Orientation.Horizontal:Orientation.Vertical;
            var tints=new[]{"AccentBrush","WarnBrush","LabelBrush","AccentLightBrush"};
            int n=0;
            foreach(TextBlock icon in navIcons.Children)icon.Foreground=(Brush)d[draft.Icons=="Neutral"?"TextBrush":draft.Icons=="Accent"?"AccentBrush":tints[n++]];
            foreach(Border tile in previewMetrics.Children)tile.CornerRadius=new CornerRadius(draft.Radius*.45);
            wave.Height=40;
            settingsSummary.Text=$"{name}   ·   {draft.Layout}   ·   {draft.Nav} navigation";
            wave.Preview=draft;wave.PreviewLevel=level;wave.InvalidateVisual();
            status.Text=scene.Error;
            status.SetResourceReference(ForegroundProperty,string.IsNullOrEmpty(scene.Error)?"TextBrush":"WarnBrush");
        }catch(Exception ex){status.Text=ex.Message;}
    }
    void Apply()
    {
        draft.Validate();
        if(SkinDialog.Show(Window.GetWindow(this),"Save this appearance? Navigation layout and some legacy controls update after reopening FusionDeck.","Apply appearance",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        var old=(S.Look,S.Skin,S.MotionMode);
        S.Look=draft with{};S.Skin=theme;S.MotionMode=motion;
        if(!S.TrySave()){(S.Look,S.Skin,S.MotionMode)=old;status.Text="Could not save preferences.";return;}
        if(Window.GetWindow(this) is MainWindow mw)_=mw.Paint();
        status.Text="\u2713 Appearance saved. Reopen FusionDeck for navigation changes.";
        status.SetResourceReference(ForegroundProperty,"GoodBrush");
        ShowPending();
    }
    record StyleFile(string Theme,Appearance Style,int Motion);
    void Export()
    {
        var save=new SaveFileDialog{Filter="FusionDeck appearance|*.fdstyle",FileName="FusionDeck "+theme};
        if(save.ShowDialog()!=true)return;
        var copy=draft with{Pictures=[],Background=draft.Background is "Photo" or "Slideshow" or "Windows wallpaper"?"Aurora":draft.Background};
        File.WriteAllText(save.FileName,JsonSerializer.Serialize(new StyleFile(theme,copy,motion)));
        status.Text="Theme exported without wallpaper paths.";
    }
    void Import()
    {
        var pick=new OpenFileDialog{Filter="FusionDeck appearance|*.fdstyle"};
        if(pick.ShowDialog()!=true)return;
        if(new FileInfo(pick.FileName).Length>65536)throw new IOException("File too large.");
        var data=JsonSerializer.Deserialize<StyleFile>(File.ReadAllText(pick.FileName));
        if(data?.Style==null||data.Motion is <0 or >4||!SkinService.Available.Any(s=>s.Name==data.Theme))throw new IOException("Unrecognized theme.");
        var copy=data.Style with{Pictures=[]};copy.Validate();
        draft=copy;theme=data.Theme;motion=data.Motion;Build();
    }
}
