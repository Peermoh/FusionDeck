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
        ["speed"]=("Performance","\uEC4A",["performance","startup","kitgame"]),
        ["hardware"]=("Hardware","\uE7F8",["thermal","asus","kithealth","kitpower","sysinfo"]),
        ["connections"]=("Network","\uE774",["network","kitwifi","torvpn"]),
        ["care"]=("Maintenance","\uE90F",["kitapps","cleaner","tools"]),
        ["protect"]=("Security","\uEA18",["privacy","kitwatch","firewall","vault","passwords"]),
        ["insight"]=("Insights","\uE9D2",["kitreports","log","selftest"])
    };
    string parent="dashboard",showing="dashboard";
    readonly DispatcherTimer themeClock=new(){Interval=TimeSpan.FromSeconds(30)};
    DateTime nextWallpaper;
    int slide;
    string lastSchedule="";
    void PrepareGroups()
    {
        int index=1;
        foreach(var pair in Sections)
        {
            var b=new RadioButton{Content=pair.Value.Title,Tag=pair.Key,GroupName="nav"};
            Helpers.Icon.SetGlyph(b,pair.Value.Glyph);b.Checked+=Nav_Checked;
            Nav.Children.Insert(index++,b);
        }
    }
    bool CompactNavigation()
    {
        foreach(var t in NavPanel.Children.OfType<TextBlock>())t.Visibility=Visibility.Collapsed;
        foreach(var b in NavPanel.Children.OfType<RadioButton>())
            b.Visibility=Sections.ContainsKey((string)b.Tag)||(string)b.Tag=="dashboard"?Visibility.Visible:Visibility.Collapsed;
        return true;
    }
    void UpdateBack(string tag)
    {
        showing=tag;
        parent=Sections.FirstOrDefault(p=>p.Value.Pages.Contains(tag)).Key??"dashboard";
        BackButton.Content=Sections.TryGetValue(parent,out var s)?s.Title:"Home";
        BackButton.Visibility=tag=="dashboard"?Visibility.Hidden:Visibility.Visible;
        foreach(var rb in NavPanel.Children.OfType<RadioButton>().Where(x=>Sections.ContainsKey((string)x.Tag)))
        {
            if((string)rb.Tag==parent)rb.SetResourceReference(ForegroundProperty,"AccentLightBrush");
            else rb.ClearValue(ForegroundProperty);
        }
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
        Background=(Brush)d["BgBrush"];
        SideBar.SetResourceReference(BackgroundProperty,"SidebarBrush");
        foreach(var rb in NavButtons)
        {
            NavIcons.Apply(rb);
            if(look.Icons=="Accent")rb.SetResourceReference(ForegroundProperty,"AccentLightBrush");
            else if(look.Icons=="Neutral")rb.SetResourceReference(ForegroundProperty,"TextBrush");
        }
    }
    void StudioClick(object sender,RoutedEventArgs e)=>Navigate("studio");
    void GoBack(object sender,RoutedEventArgs e)=>Navigate(parent);
    void RefreshViewMode(){
        var name=AppSettings.Current.Dashboard;
        bool advanced=name=="Expert";
        foreach(RadioButton choice in DashboardModes.Children)choice.IsChecked=(string)choice.Tag==name;
        Application.Current.Resources["AdvancedDetails"]=advanced?Visibility.Visible:Visibility.Collapsed;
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
