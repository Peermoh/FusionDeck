using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using PCOptimizer.Services;
using PCOptimizer.Controls;
using PCOptimizer.Helpers;

namespace PCOptimizer;
public partial class MainWindow
{
    static readonly Dictionary<string,(string Title,string Glyph,string[] Pages)> Sections=new()
    {
        ["speed"]=("Performance","\uEC4A",["performance","startup"]),
        ["cooling"]=("Cooling","\uE7F8",["thermal"]),
        ["gaming"]=("Gaming","\uE7FC",["kitgame"]),
        ["battery"]=("Battery & Power","\uE83F",["kitpower"]),
        ["care"]=("Maintenance","\uE90F",["kitapps","cleaner","tools"]),
        ["protect"]=("Security & Privacy","\uEA18",["privacy","kitwatch","firewall","vault","passwords"]),
        ["connections"]=("Network","\uE774",["network","kitwifi","torvpn"]),
        ["hardware"]=("Hardware","\uE950",["asus","kithealth","sysinfo"]),
        ["insight"]=("Reports","\uE9D2",["kitreports","log","selftest"])
    };
    /// <summary>Every page for "Capture every screen": each menu entry, then every page inside each section.</summary>
    public IEnumerable<string> AllPageTags()
    {
        var seen=new List<string>();
        foreach(var tag in PageTags())
        {
            if(!seen.Contains(tag))seen.Add(tag);
            if(Sections.TryGetValue(tag,out var section))
                foreach(var page in section.Pages)if(!seen.Contains(page))seen.Add(page);
        }
        return seen;
    }
    string parent="dashboard",showing="dashboard";
    readonly DispatcherTimer themeClock=new(){Interval=TimeSpan.FromSeconds(30)};
    DateTime nextWallpaper;
    int slide;
    string lastSchedule="";
    /// <summary>Menu groups (header, then its sections), in menu order.</summary>
    static readonly (string Header,string[] Keys)[] MenuGroups=
    [
        ("MAKE IT BETTER",["speed","cooling","gaming","battery"]),
        ("LOOK AFTER",["care","protect","connections"]),
        ("KNOW",["hardware","insight"]),
    ];
    RadioButton? insightsNav;
    void PrepareGroups()
    {
        Nav.Children.Insert(0,GroupHeader("MY PC"));
        int index=2;   // after the header and Home
        insightsNav=new RadioButton{Content="Insights",Tag="insights",GroupName="nav",ToolTip="Things FusionDeck noticed on this PC"};
        Helpers.Icon.SetGlyph(insightsNav,"\uEA80");insightsNav.Checked+=Nav_Checked;
        Nav.Children.Insert(index++,insightsNav);
        foreach(var (header,keys) in MenuGroups)
        {
            Nav.Children.Insert(index++,GroupHeader(header));
            foreach(var key in keys)
            {
                var section=Sections[key];
                var b=new RadioButton{Content=section.Title,Tag=key,GroupName="nav"};
                Helpers.Icon.SetGlyph(b,section.Glyph);b.Checked+=Nav_Checked;
                Nav.Children.Insert(index++,b);
            }
        }
    }
    static TextBlock GroupHeader(string text)
    {
        var t=new TextBlock{Text=text,Uid="menu-group",Margin=new Thickness(22,9,0,3),FontSize=11,FontWeight=FontWeights.SemiBold,IsHitTestVisible=false};
        t.SetResourceReference(ForegroundProperty,"SubTextBrush");
        return t;
    }
    bool CompactNavigation()
    {
        bool wide=(!HasPane||_paneOpen)&&SkinService.Current.Nav is SkinService.NavKind.Sidebar or SkinService.NavKind.Text;
        foreach(var t in NavPanel.Children.OfType<TextBlock>())
            t.Visibility=t.Uid=="menu-group"&&wide?Visibility.Visible:Visibility.Collapsed;
        foreach(var b in NavPanel.Children.OfType<RadioButton>())
            b.Visibility=Sections.ContainsKey((string)b.Tag)||(string)b.Tag is "dashboard" or "insights"?Visibility.Visible:Visibility.Collapsed;
        return true;
    }
    /// <summary>Shows how many notes the Insights page has (in the menu entry's name).</summary>
    internal void ShowInsightCount(int count)
    {
        if(insightsNav==null)return;
        insightsNav.Uid=count>0?$"{count} new":"";
        // the "N new" pill is part of the side-menu row; other menu styles show the count in the name
        insightsNav.ApplyTemplate();
        bool pill=insightsNav.Template?.FindName("pill",insightsNav) is not null;
        insightsNav.Content=pill||count==0?"Insights":$"Insights  ·  {count}";
        insightsNav.ToolTip=count>0?$"{count} thing{(count==1?"":"s")} FusionDeck noticed":"Nothing new FusionDeck noticed";
    }
    /// <summary>Opens a tool by its name in a menu section (used by Insights notes); falls back to the section page.</summary>
    internal void OpenTool(string group,string tool)
    {
        if(tool.StartsWith("page:")){Navigate(tool[5..]);return;}
        if(Sections.ContainsKey(group)&&Entries(group).FirstOrDefault(i=>i.Label==tool) is {} item)OpenEntry(group,item);
        else Navigate(Sections.ContainsKey(group)?group:"dashboard");
    }
    readonly List<(string Page,string Group,LaunchItem? Tool)> trail=new();
    LaunchItem? currentTool;
    bool returning;
    void TrackPage(string tag){
        if(!returning && (tag!=showing || openingTool!=currentTool)){
            if(tag is "dashboard" or "insights" || Sections.ContainsKey(tag))trail.Clear();
            else {
                trail.Add((showing,parent,currentTool));
                if(trail.Count>24)trail.RemoveAt(0);
            }
        }
        currentTool=openingTool;
    }
    void BackCaption(){
        if(trail.Count==0)return;
        var last=trail[^1];
        BackButton.Content=last.Tool?.Label??PageTitle(last.Page);
    }
    /// <summary>The name the menu uses for a page, so the back button always says where it goes (never a bare "Back").</summary>
    string PageTitle(string tag)
    {
        if(Sections.TryGetValue(tag,out var section))return section.Title;
        if(tag=="dashboard")return "Home";
        if(tag=="insights")return "Insights";
        if(tag=="settings")return "Settings";
        var rb=NavButtons.FirstOrDefault(b=>(string)b.Tag==tag);
        if(rb?.Content is string name&&name.Length>0)return name;
        var owner=Sections.FirstOrDefault(p=>p.Value.Pages.Contains(tag));
        return owner.Key!=null?owner.Value.Title:"Home";
    }
    void UpdateBack(string tag)
    {
        showing=tag;
        parent=Sections.FirstOrDefault(p=>p.Value.Pages.Contains(tag)).Key??"dashboard";
        BackButton.Content=Sections.TryGetValue(parent,out var s)?s.Title:"Home";
        // the breadcrumb replaces the back button (approved layout); Back stays on Alt+Left and the mouse back button
        BackButton.Visibility=Visibility.Collapsed;
        foreach(var rb in NavPanel.Children.OfType<RadioButton>().Where(x=>Sections.ContainsKey((string)x.Tag)))
        {
            bool on=(string)rb.Tag==parent&&rb.IsChecked!=true;
            if(on)rb.SetResourceReference(ForegroundProperty,"TextBrush");
            else rb.ClearValue(ForegroundProperty);
            MarkSection(rb,on);
        }
        Dispatcher.BeginInvoke(ShowCurrentInNav,System.Windows.Threading.DispatcherPriority.Loaded);
    }
    void SetupAurora()
    {
        if(Aurora.Style.Nav=="Right")
        {
            Root.ColumnDefinitions[0].Width=new GridLength(1,GridUnitType.Star);
            Root.ColumnDefinitions[1].Width=GridLength.Auto;
            Grid.SetColumn(SideBar,1);Grid.SetColumn(Workspace,0);Grid.SetColumn(DragStrip,0);
            SideDock.Margin=new Thickness(0,32,0,0);
        }
        RefreshViewMode();
        NavScroll.SizeChanged+=(_,_)=>FitNav();
        ToolSelection.SettingsDetailChanged+=SettingsBack;
        Loaded+=async (_,_)=>{await Paint();themeClock.Start();};
        Closed+=(_,_)=>themeClock.Stop();
        themeClock.Tick+=async (_,_)=>{
            if(!IsVisible||WindowState==WindowState.Minimized)return;
            if(Aurora.Style.Auto&&lastSchedule!=Aurora.Scheduled(DateTime.Now))await Paint();
            else if(Aurora.Style.Background=="Slideshow"&&DateTime.Now>=nextWallpaper){slide++;await Paint();}
        };
        PreviewKeyDown+=(_,e)=>{if(e.Key==System.Windows.Input.Key.Escape&&DrawerLayer.IsVisible){HideDrawer();e.Handled=true;}};
    }
    internal async Task Paint()
    {
        var look=Aurora.Style;
        lastSchedule=Aurora.Scheduled(DateTime.Now);
        nextWallpaper=DateTime.Now.AddMinutes(look.Minutes);
        await Backdrop.Display(look,slide);
        var s=AppSettings.Current;
        var palette=look.Auto?SkinService.Find(lastSchedule):SkinService.Find(s.Skin);
        var d=SkinService.BuildResources(palette,s.Theme,s.Accent);
        Aurora.Apply(d,look,Backdrop.Sample);
        foreach(var key in d.Keys)Resources[key]=d[key];
        // dialogs and other windows read the application resources: give them the same colours
        SkinService.ShareWithAllWindows(d);
        FitNav();
        Background=(Brush)d["BgBrush"];
        SideBar.SetResourceReference(BackgroundProperty,"SidebarBrush");
        foreach(var rb in NavButtons)
        {
            NavIcons.Apply(rb);
            if(look.Icons=="Accent")rb.SetResourceReference(ForegroundProperty,"AccentLightBrush");
            else if(look.Icons=="Neutral")rb.SetResourceReference(ForegroundProperty,"TextBrush");
        }
    }
    /// <summary>
    /// Shrinks the menu pictures (never above the size chosen in Appearance) so every menu entry fits without
    /// scrolling – otherwise Home and the current page end up scrolled out of sight on smaller screens.
    /// </summary>
    internal void FitNav()
    {
        double h=NavScroll.ActualHeight;
        if(h<120)return;
        var items=NavPanel.Children.OfType<RadioButton>().Where(b=>b.Visibility==Visibility.Visible).ToList();
        if(items.Count==0)return;
        double headers=NavPanel.Children.OfType<TextBlock>().Where(t=>t.Visibility==Visibility.Visible).Sum(t=>t.ActualHeight+t.Margin.Top+t.Margin.Bottom);
        double want=Aurora.Style.SidebarIcons switch{"Compact"=>38,"Large"=>84,_=>56};
        double chrome=_paneOpen?40:36; // label, padding and margin around each picture
        double fit=Math.Floor((h-headers)/items.Count-chrome);
        double size=Math.Clamp(fit,26,want);
        if(Resources["SidebarArtSize"] is double old&&Math.Abs(old-size)<1)return;
        Resources["SidebarArtSize"]=size;
        Resources["RailArtSize"]=Math.Min(64,size);
        Dispatcher.BeginInvoke(ShowCurrentInNav,System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>Scrolls the menu so the entry for the page on screen (or its section) is visible.</summary>
    void ShowCurrentInNav()
    {
        var rb=NavPanel.Children.OfType<RadioButton>().FirstOrDefault(x=>x.Visibility==Visibility.Visible&&((string)x.Tag==parent&&Sections.ContainsKey(parent)||x.IsChecked==true));
        rb?.BringIntoView();
    }

    /// <summary>The menu entry of the section the current tool belongs to looks selected too (same highlight and bar).</summary>
    void MarkSection(RadioButton rb,bool on)
    {
        rb.ApplyTemplate();
        if(rb.Template?.FindName("b",rb) is Border b){if(on)b.SetResourceReference(Border.BackgroundProperty,"NavSelectedBrush");else b.ClearValue(Border.BackgroundProperty);}
        if(rb.Template?.FindName("bar",rb) is Border bar){if(on)bar.Visibility=Visibility.Visible;else bar.ClearValue(VisibilityProperty);}
    }

    void StudioClick(object sender,RoutedEventArgs e)=>Navigate("studio");
    void GoBack(object sender,RoutedEventArgs e)
    {
        // Inside one Settings tool, back goes to the Settings list first, then to the page's parent.
        if(PageHost.Content is PCOptimizer.Views.SettingsView sv&&ToolSelection.For(sv) is {InSettingsDetail:true} tools){tools.ShowHome();return;}
        while(trail.Count>0){
            var last=trail[^1];trail.RemoveAt(trail.Count-1);
            if(last.Page is "vault" or "passwords" && !AppSettings.Current.VaultMenuVisible)continue;
            returning=true;
            try{
                if(last.Tool!=null)OpenEntry(last.Group,last.Tool);
                else Navigate(last.Page);
            }finally{returning=false;}
            return;
        }
        Navigate(parent);
    }
    void SettingsBack(bool inDetail)
    {
        if(showing!="settings")return;
        if(inDetail){BackButton.Content="Settings";BackButton.Visibility=Visibility.Visible;}
        else {UpdateBack(showing);BackCaption();}
    }
    void RefreshViewMode(){
        var name=AppSettings.Current.Dashboard;
        bool advanced=name=="Expert";
        foreach(RadioButton choice in DashboardModes.Children)choice.IsChecked=(string)choice.Tag==name;
        Application.Current.Resources["AdvancedDetails"]=advanced?Visibility.Visible:Visibility.Collapsed;
        statusView.Text=$"{name} view  \u2304";
        Application.Current.Resources["ToolHeight"] =advanced?204d:156d;
    }
    void ModeClick(object sender,RoutedEventArgs e)
    {
        if(sender is not RadioButton {Tag:string next})return;
        var settings=AppSettings.Current;
        var previous=settings.Dashboard;
        settings.ChooseDashboard(next);
        if(!settings.TrySave()){
            settings.ChooseDashboard(previous);RefreshViewMode();
            Drawer("Dashboard",new TextBlock{Text="Could not save your selection. The previous dashboard is still active.",TextWrapping=TextWrapping.Wrap});
            return;
        }
        RefreshViewMode();
        if(PageHost.Content is Views.DashboardView v)v.ShowDashboard();
        if(PageHost.Content is Views.ThermalView t)t.UpdateMode();
        if(PageHost.Content is Views.ToolkitView toolkit)toolkit.UpdateMode();
    }
    internal void Drawer(string title,object content)
    {
        DrawerTitle.Text=title;DrawerContent.Content=content;
        DrawerLayer.Visibility=Visibility.Visible;Motion.Enter(DrawerContent);
    }
    void HideDrawer(){DrawerLayer.Visibility=Visibility.Collapsed;DrawerContent.Content=null;}
    void DismissDrawer(object sender,RoutedEventArgs e)
    {
        if(sender!=DrawerLayer||e.OriginalSource==DrawerLayer)HideDrawer();
    }
}
