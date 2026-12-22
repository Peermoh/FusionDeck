using System.Windows.Controls;
using PCOptimizer.Services;
using System.Reflection;
using System.Collections;
var catalog=(IDictionary)typeof(PCOptimizer.MainWindow).GetProperty("Catalog",BindingFlags.NonPublic|BindingFlags.Static).GetValue(null);
var tools=new HashSet<string>();
if(catalog.Count!=9)throw new Exception("Category count");
foreach(DictionaryEntry section in catalog){
 var items=(IList)section.Value;
 Console.WriteLine($"{section.Key} {items.Count}");
 foreach(var tool in items){
  string label=(string)tool.GetType().GetProperty("Label").GetValue(tool);
  if(!tools.Add(label))throw new Exception("Duplicate "+label);
  if(!FeatureIndex.All.Any(f=>f.DisplayTitle==label))throw new Exception("Missing "+label);
  if(label is not ("Vault" or "Passwords")&&DeviceCaps.ToolVisible(label)&&!FeatureIndex.Search(label).Any(f=>f.DisplayTitle==label))throw new Exception("Search "+label);
 }
}
foreach(var (q,group) in new[]{("CPU undervolt","Performance"),("Stress test","Cooling"),("Crash analysis","Reports"),("Live connections","Network"),("Battery health","Battery & Power"),("Shader caches","Gaming"),("System Restore","Maintenance")})
 if(DeviceCaps.ToolVisible(q)&&!FeatureIndex.Search(q).Any(x=>x.Where==group&&x.DisplayTitle==q))throw new Exception(q);
Console.WriteLine($"PASS {tools.Count} unique tools and routes");
var ui=new Thread(()=>{
 var app=new PCOptimizer.App();
 app.InitializeComponent();
 var lib=typeof(PCOptimizer.MainWindow).Assembly;
 {
var kit=lib.GetType("PCOptimizer.Views.ToolkitView",true);
var grade=kit.GetMethod("SignalGrade",BindingFlags.Static|BindingFlags.NonPublic);
foreach(var (level,expected) in new[]{(-1,"Unavailable"),(0,"Weak"),(59,"Weak"),(60,"Fair"),(83,"Strong"),(101,"Unavailable")})
 if((string)grade.Invoke(null,[level])!=expected)throw new Exception("Signal "+level);
var modes=(List<string[]>)kit.GetMethod("SleepRows",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,["The following sleep states are available on this system:\n Hibernate\nThe following sleep states are not available on this system:\n Hybrid Sleep\n Standby (S3) is not available."]);
if(modes.Count!=2||modes[0][1]!="Available"||!modes[1][2].Contains("S3"))throw new Exception("Sleep parser");
Console.WriteLine("PASS hibernation state, hybrid sleep reason and signal boundaries");
}
var driveLayout=lib.GetType("PCOptimizer.Views.ToolkitView",true).GetMethod("DriveReadings",BindingFlags.Static|BindingFlags.NonPublic);
 var drives=new List<StackPanel>();
 foreach(var (name,temp) in new[]{("CT1000P3SSD8","43 °C"),("SAMSUNG MZVLQ512HBLU-00B00","52 °C")})
 {
    var data=new Dictionary<string,string>{{"Temperature",temp},{"Wear","0%"},{"Power cycles","127"},{"Capacity","930 GiB"},{"Power-on time","88 h"}};
    var layout=(Grid)driveLayout.Invoke(null,new object[]{new[]{name,"SSD","Healthy","OK"},data,new List<string>()});
    var card=new StackPanel();
    card.Children.Add(new TextBlock{Text=name,TextWrapping=System.Windows.TextWrapping.Wrap,FontSize=16});
    card.Children.Add(layout);
    drives.Add(card);
 }
 foreach(var (width,columns) in new[]{(1450,5),(750,5),(520,3),(360,2),(275,1),(900,5)})
 {
    var seen=new List<double[]>();
    foreach(var card in drives){
        var grid=(Grid)card.Children[1];
        for(int n=0;n<3;n++){
            card.Measure(new System.Windows.Size(width,double.PositiveInfinity));
            card.Arrange(new System.Windows.Rect(0,0,width,card.DesiredSize.Height));
            card.UpdateLayout();
        }
        if(grid.ColumnDefinitions.Count!=columns)throw new Exception("Drive columns "+width);
        var xs=new List<double>();
        for(int n=0;n<5;n++){
            var tile=(StackPanel)grid.Children[n];
            var title=(TextBlock)tile.Children[0];
            var line=(DockPanel)tile.Children[1];
            var x=title.TranslatePoint(new System.Windows.Point(),grid).X;
            if(Math.Abs(x-line.TranslatePoint(new System.Windows.Point(),grid).X)>1||x+line.ActualWidth>width+1||line.ActualHeight<1)throw new Exception("Drive alignment");
            xs.Add(x);
        }
        seen.Add(xs.ToArray());
    }
    if(!seen[0].SequenceEqual(seen[1]))throw new Exception("Drive mismatch");
 }
 Console.WriteLine("PASS SSD labels, values and matching drive columns across six widths");
 if(tools.Contains("Battery wear")||tools.Contains("Performance Mode")||
    FeatureIndex.ByTitle("Battery wear")?.DisplayTitle!="Battery health"||
    FeatureIndex.ByTitle("Battery charge limit")?.DisplayTitle!="Battery controls")
     throw new Exception("Duplicate route");
 foreach(string query in new[]{"battery","fan","power","clock","startup","traffic","driver","apps","cooling"}){
    var found=FeatureIndex.Search(query);
    if(found.Select(f=>f.DisplayTitle).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=found.Count)throw new Exception("Duplicate result");
 }
 var smart=lib.GetType("PCOptimizer.Services.DriveCounters",true).GetMethod("Decode",BindingFlags.NonPublic|BindingFlags.Static);
 var bytes=new byte[560];
 Buffer.BlockCopy(new int[]{48,48,3,2,2,0,40,512},0,bytes,0,32);
 string[] Decode()=> (string[])smart.Invoke(null,new object[]{bytes,bytes.Length});
 if(Decode().Length!=0)throw new Exception("Empty response");
 bytes[48+112]=127;bytes[48+128]=88;bytes[48+144]=3;
 if(!Decode().Contains("Power cycles   127")||!Decode().Contains("Power-on time   88 h")||!Decode().Contains("Unsafe shutdowns   3"))throw new Exception("NVMe counters");
 bytes[24]=41;
 if(Decode().Length!=0)throw new Exception("Out of bounds");
 var fans=new[]{new PCOptimizer.Controls.FanIcon(14),new PCOptimizer.Controls.FanIcon(14)};
 var rotor=typeof(PCOptimizer.Controls.FanIcon).GetField("_rotor",BindingFlags.Instance|BindingFlags.NonPublic);
 bool Rotates(int n)=>((Canvas)rotor.GetValue(fans[n])).RenderTransform.HasAnimatedProperties;
 fans[0].SetRpm(2100);fans[1].SetRpm(0);
 if(Rotates(1)||Rotates(0)!=PCOptimizer.Helpers.Motion.Enabled)throw new Exception("CPU rotor");
 fans[0].SetRpm(null);fans[1].SetRpm(3100);
 if(Rotates(0)||Rotates(1)!=PCOptimizer.Helpers.Motion.Enabled)throw new Exception("GPU rotor");
 Console.WriteLine("PASS pin aliases, search, NVMe decoder and independent fan states. Motion enabled "+PCOptimizer.Helpers.Motion.Enabled);
 var service=lib.GetType("PCOptimizer.Services.ArmouryService",true);
 var decode=service.GetMethod("Decode",BindingFlags.Static|BindingFlags.NonPublic);
 foreach(var (state,accepted,start,stop) in new[]{(1,0,true,false),(2,0,false,false),(3,0,false,false),(4,1,false,true),(4,0,false,false),(7,0,false,false),(0,0,false,false)}){
    var snapshot=decode.Invoke(null,new object[]{(uint)state,(uint)accepted});
    if((bool)snapshot.GetType().GetProperty("CanStart").GetValue(snapshot)!=start||
       (bool)snapshot.GetType().GetProperty("CanStop").GetValue(snapshot)!=stop)
       throw new Exception("Wrong service controls for "+state);
 }
 var observed=service.GetMethod("Inspect",BindingFlags.NonPublic|BindingFlags.Static).Invoke(null,null);
 Console.WriteLine("PASS service button states. Read-only service probe: "+observed);
 var rowType=lib.GetType("PCOptimizer.Services.WindowsReadings+Drop",true);
 var rows=(IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(rowType));
 var render=lib.GetType("PCOptimizer.Views.ToolkitView",true).GetMethod("DropRows",BindingFlags.Static|BindingFlags.NonPublic);
 foreach(int count in new[]{0,1,5}){
  while(rows.Count<count)rows.Add(Activator.CreateInstance(rowType,DateTime.Now,"The network is disconnected by the driver.",TimeSpan.FromSeconds(18)));
  var panel=(System.Windows.Controls.StackPanel)render.Invoke(null,new object[]{rows});
  panel.Measure(new System.Windows.Size(440,900));
  if(panel.Children.Count!=count+1+(count>=2?1:0))throw new Exception("Wi-Fi rows");
 }
 var traffic=new PCOptimizer.Controls.TrafficPanel();
 var compare=(System.Windows.Controls.ListBox)traffic.FindName("Compare");
 compare.ItemsSource=new[]{"Alpha · 123","Beta · 456"};
 compare.SelectAll();
 if(compare.SelectedItems.Count!=2||compare.ItemContainerStyle==null)throw new Exception("Multi-select");
 Console.WriteLine("PASS Wi-Fi event layout, repeated disconnect guidance and traffic multi-selection");
 app.Resources["IconFont"]=new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
 var filter=(TextBox)traffic.FindName("ProcessFilter");
 filter.Text="Alpha";
 if(compare.SelectedItems.Count!=2)throw new Exception("Search lost selected processes");
 filter.Clear();
 var reportTable=lib.GetType("PCOptimizer.Views.ToolkitView",true).GetMethod("ReportTable",BindingFlags.Static|BindingFlags.NonPublic);
 var reportRows=Enumerable.Range(1,24).Select(i=>new[]{"Program "+i,i.ToString()}).ToArray();
 var output=(StackPanel)reportTable.Invoke(null,new object[]{new[]{"Process","Reading"},new double[]{60,40},reportRows,"Empty"});
 var toggle=(Button)output.Children[1];
 foreach(int n in new[]{25,21}){
    toggle.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
    var table=(Grid)output.Children[0];
    if(table.RowDefinitions.Count!=n)throw new Exception("Table length");
    if(table.Children.OfType<TextBlock>().Any(t=>Grid.GetColumn(t)==1 && t.TextAlignment!=System.Windows.TextAlignment.Right))throw new Exception("Reading alignment");
 }
 var matchGame=lib.GetType("PCOptimizer.Services.GamePicker",true).GetMethod("Match",BindingFlags.NonPublic|BindingFlags.Static);
 bool Recognized(string path,params string[] added)=>(bool)matchGame.Invoke(null,new object[]{path,added});
 foreach(var tool in new[]{"AcPowerNotification","AppActions","AsusOSD","ApplicationFrameHost","chrome","ArmouryCrate","Steam","EpicGamesLauncher"})
    if(Recognized(tool+".exe"))throw new Exception("Not a game "+tool);
 if(!Recognized("cs2.exe")||!Recognized("Special.exe","Special.exe")||Recognized("Special.exe"))throw new Exception("Game recognition");
 var guidance=lib.GetType("PCOptimizer.Views.ToolkitView",true).GetMethod("DriveGuidance",BindingFlags.Static|BindingFlags.NonPublic);
 string Guide(string wear,string errors)=>(string)guidance.Invoke(null,new object[]{"Healthy",new Dictionary<string,string>{{"Wear",wear},{"Media errors",errors}}});
 if(!Guide("92%","0").Contains("replacement")||!Guide("0%","1").Contains("Back up")||!Guide("","0").Contains("No usable"))throw new Exception("Drive guidance");
 Console.WriteLine("PASS game filtering and SSD replacement guidance");
 foreach(string name in new[]{"Views.SystemInfoView","Views.ToolsView","Controls.Insights","Views.CleanerView","Views.FirewallView","Views.NetworkView","Controls.WindowsTweaks"}){
    var page=(UserControl)Activator.CreateInstance(lib.GetType("PCOptimizer."+name,true));
    foreach(var w in new[]{440,760,1220}){
        page.Measure(new System.Windows.Size(w,690));
        page.Arrange(new System.Windows.Rect(0,0,w,690));
        page.UpdateLayout();
    }
 }
 Console.WriteLine("PASS search selection, numeric alignment, report expansion and WPF page layout smoke tests");
 var make=typeof(PCOptimizer.MainWindow).GetMethod("MakeLauncher",BindingFlags.Static|BindingFlags.NonPublic);
 foreach(DictionaryEntry entry in catalog)
 {
  var list=(IList)entry.Value;
  var items=Array.CreateInstance(list[0].GetType(),list.Count);
  list.CopyTo(items,0);
  var page=(System.Windows.Controls.UserControl)make.Invoke(null,new object[]{entry.Key,items,null,entry.Key});
  var hub=(StackPanel)((ScrollViewer)page.Content).Content;
  var grid=hub.Children.OfType<System.Windows.Controls.Primitives.UniformGrid>().Single();
  foreach(double width in new double[]{470,900,1550})
  {
   page.Measure(new System.Windows.Size(width,690));page.Arrange(new System.Windows.Rect(0,0,width,690));page.UpdateLayout();
   if(grid.Children.Count!=list.Count)throw new Exception("Missing icons");
   foreach(System.Windows.Controls.Button b in grid.Children){
    var panel=(DockPanel)b.Content;
    var art=(Image)((DockPanel)panel.Children[0]).Children[0];
    if(art.Source==null||b.Tag==null||string.IsNullOrEmpty(System.Windows.Automation.AutomationProperties.GetName(b)))throw new Exception("Missing tool details");
    if(b.ActualWidth<105)throw new Exception("Narrow icon "+b.ActualWidth);
   }
  }
 }
 {
SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
var window=new PCOptimizer.MainWindow();
var flags=BindingFlags.Instance|BindingFlags.NonPublic;
void Launch(string section,string label){
 var tool=((IList)catalog[section]).Cast<object>().Single(o=>(string)o.GetType().GetProperty("Label").GetValue(o)==label);
 window.GetType().GetMethod("OpenEntry",flags).Invoke(window,[section,tool]);
 var header=(PCOptimizer.Controls.PageHeader)((UserControl)window.PageRoot).FindName("ToolPageHeading");
 if(!header.Title.Equals(label,StringComparison.OrdinalIgnoreCase))throw new Exception("Title "+header.Title);
}
void ReturnTo(string where){
 window.GetType().GetMethod("GoBack",flags).Invoke(window,[null,null]);
 if(window.CurrentTag!=where)throw new Exception("Back expected "+where+" got "+window.CurrentTag);
}
window.Navigate("battery");Launch("battery","Battery history");Launch("speed","Startup services");
ReturnTo("performance");ReturnTo("battery");
window.Navigate("connections");Launch("connections","Live connections");ReturnTo("connections");
Console.WriteLine("PASS shared headings and nested Back, Battery History, Startup Services and Live Connections");
}
Console.WriteLine("PASS launcher layout, labels and icons at 470, 900 and 1550 pixels");
});
ui.SetApartmentState(ApartmentState.STA);ui.Start();ui.Join();
