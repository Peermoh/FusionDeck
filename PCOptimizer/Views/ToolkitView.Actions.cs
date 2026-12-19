using System.Windows;
using System.Windows.Controls;
using PCOptimizer.Services;
using PCOptimizer.Controls;
using PCOptimizer.Helpers;
using static PCOptimizer.Services.WindowsReadings;

namespace PCOptimizer.Views;
internal sealed partial class ToolkitView
{
    async Task Updates()
    {
        var packages=await Maintenance.Updates();
        if(packages.Count==0){Card("No applicable updates reported","Only applications matched by the WinGet source were checked.");return;}
        var choices=new Dictionary<Maintenance.Package,CheckBox>();
        var commands=new WrapPanel();
        var silent=new CheckBox{Content="Request silent install",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(8)};
        var result=Label("");
        ButtonFor(commands,"Update selected",async ()=>{
            var selected=choices.Where(x=>x.Value.IsChecked==true).Select(x=>x.Key).ToList();
            if(selected.Count==0){status.Text="Select one or more apps.";return;}
            bool quiet=silent.IsChecked==true;
            if(!Ask($"Update {selected.Count} apps in {(quiet?"silent":"interactive")} mode? Save work first. Installers can close apps or require a restart.\n\n"+string.Join("\n",selected.Take(12).Select(x=>x.Id+"   "+x.Available))+(selected.Count>12?"\nAnd the other selected apps.":"")))return;
            progress.IsIndeterminate=false;progress.Value=0;
            var lines=new List<string>();
            foreach(var p in selected)
            {
                status.Text=$"Installing {lines.Count+1} of {selected.Count}   /   {p.Id}";
                string detail;
                try{detail=await Maintenance.Upgrade(p,quiet);}catch(Exception e){detail=e.Message;}
                lines.Add(p.Id+"   /   "+detail);
                if(detail=="Updated"){choices[p].IsChecked=false;choices[p].IsEnabled=false;}
                result.Text=string.Join("\n",lines);
                ActivityLog.Add("App updates",lines[^1]);
                progress.Value=(double)lines.Count/selected.Count;
            }
            status.Text="Finished. Review the results below.";
        },"\uE896");
        commands.Children.Add(silent);
        var box=new StackPanel();box.Children.Add(commands);box.Children.Add(result);
        Card($"{packages.Count} available updates","Installers requiring additional agreements may need manual attention.",box);
        foreach(var p in packages)
        {
            var check=new CheckBox{Content="Include this update"};choices[p]=check;
            var versions=new StackPanel();
            versions.Children.Add(ReportTable(["Installed","Available"],[1,1],[new[]{p.Installed,p.Available}]));
            versions.Children.Add(check);Card(p.Id,control:versions);
        }
    }
    async Task StoreApps()
    {
        var installed=await Maintenance.Installed();
        var list=new Dictionary<string,CheckBox>();
        var commands=new WrapPanel();
        ButtonFor(commands,"Review selected",async ()=>{
            var selected=list.Where(x=>x.Value.IsChecked==true).Select(x=>x.Key).ToList();
            if(selected.Count==0){status.Text="Select apps first.";return;}
            foreach(var id in selected)
            {
                var item=Maintenance.Optional[id];
                if(!Ask($"Remove {item.Name} from this Windows account?\n\n{item.Warning} App data can be permanently deleted. Store reinstallation may be unavailable."))continue;
                var result=await Maintenance.Remove(id);ActivityLog.Add("Store apps",item.Name+"   "+result);
            }
            await Refresh();
        },"\uE74D");
        Card("Current user only","Each removal requires its own confirmation. Store buttons open the listing for a possible reinstall.",commands);
        foreach(var (id,item) in Maintenance.Optional)
        {
            var row=new WrapPanel();
            if(installed.Contains(id))
            {
                var check=new CheckBox{Content="Select for removal"};list[id]=check;row.Children.Add(check);
            }
            else ButtonFor(row,"View in Store",()=>{
                if(Ask("Open the Microsoft Store listing for "+item.Name+"?"))UserLaunch.Url("https://apps.microsoft.com/detail/"+item.Product);
                return Task.CompletedTask;
            },"\uE8A7");
            Card(item.Name,installed.Contains(id)?item.Warning:"Not available for removal.",row);
        }
    }
    async Task Shaders()
    {
        var groups=JunkCleaner.BuildCategories().Single(x=>x.Name=="DirectX / GPU shader cache").Folders
            .Select(f=>new JunkCategory{Name=System.IO.Path.GetFileName(f),Description=f,Folders=[f],IsSelected=false}).ToArray();
        await Task.Run(()=>{foreach(var item in groups)JunkCleaner.Scan(item,true);});
        var list=new Dictionary<JunkCategory,CheckBox>();
        var row=new WrapPanel();
        ButtonFor(row,"Clear reviewed caches",async ()=>{
            var items=list.Where(x=>x.Value.IsChecked==true).Select(x=>x.Key).ToArray();
            if(items.Length==0){status.Text="Select at least one cache.";return;}
            if(!Ask("Permanently delete these reviewed shader files? Close games first. Games may stutter while rebuilding shaders.\n\n"+string.Join("\n",items.Select(x=>x.Description+"   "+x.SizeText))))return;
            var results=await Task.Run(()=>items.Select(JunkCleaner.Clean).ToArray());
            status.Text=$"{results.Sum(x=>x.FilesDeleted)} cleared, {results.Sum(x=>x.FilesSkipped)} skipped.";
            ActivityLog.Add("Cleaner","Shaders   "+status.Text);await Refresh();
        },"\uE74D");
        Card("Shader files only","Changed, new or locked files are skipped.",row);
        foreach(var item in groups)
        {
            var panel=new StackPanel();
            var check=new CheckBox{Content="Include this cache",IsEnabled=item.FileCount>0};list[item]=check;panel.Children.Add(check);
            if(item.Preview is {Count:>0} entries)panel.Children.Add(new Expander{Header="Review paths",Content=new ListBox{ItemsSource=entries.Select(x=>x.Path).ToArray(),MaxHeight=160}});
            Card(item.Name+"    "+item.SizeText,item.Description,panel);
        }
    }
    async Task SleepOptions()
    {
        var power=await PerformanceService.GetPowerPlansAsync();
        var row=new WrapPanel();
        foreach(bool enable in new[]{true,false})
            ButtonFor(row,enable?"Enable hibernation":"Disable hibernation",async ()=>{
                if(!Ask(enable?"Enable hibernation and allocate disk space for the hibernation file?":"Disable hibernation and remove the hibernation file? Fast Startup and hybrid sleep may become unavailable. Check lid actions first."))return;
                await Power(enable?"/hibernate on":"/hibernate off");ActivityLog.Add("Power settings","Hibernate "+enable);await Refresh();
            },"\uE708");
        Card(Hibernate(),await Power("/a"),row);
        if(power.FirstOrDefault(x=>x.IsActive) is not {} plan)return;
        foreach(bool ac in new[]{false,true})foreach(bool lid in new[]{true,false})
        {
            var value=Read(plan.Id,ac,lid);
            string title=(ac?"Plugged in":"Battery")+"   /   "+(lid?"Close lid":"Sleep after");
            if(value==null){Card(title,"Unavailable for this plan.");continue;}
            var choices=lid?new Dictionary<uint,string>{{0,"Do nothing"},{1,"Sleep"},{2,"Hibernate"},{3,"Shut down"}}:
              new Dictionary<uint,string>{{0,"Never"},{60,"1 minute"},{300,"5 minutes"},{600,"10 minutes"},{900,"15 minutes"},{1800,"30 minutes"},{3600,"1 hour"}};
            choices.TryAdd(value.Value,value+" seconds");
            var pick=new ComboBox{ItemsSource=choices.Values,SelectedItem=choices[value.Value],MinWidth=155,Margin=new Thickness(0,0,6,0)};
            var panel=new WrapPanel();panel.Children.Add(pick);
            ButtonFor(panel,"Apply",async ()=>{
                uint chosen=choices.Single(x=>x.Value==(string)pick.SelectedItem).Key;
                if(chosen==value)return;
                if(!Ask($"Change {title} on {plan.Name} from {choices[value.Value]} to {pick.SelectedItem}?"+(chosen==0?" The PC may remain awake and overheat in a bag.":"")+(lid&&chosen==3?" Closing the lid could interrupt work.":"")))return;
                status.Text=await Change(plan.Id,ac,lid,value.Value,chosen);
                ActivityLog.Add("Power settings",title+"   "+pick.SelectedItem);await Refresh();
            },"\uE73E");
            Card(title,plan.Name+"   /   Current preference   "+choices[value.Value],panel);
        }
    }
    async Task Games()
    {
        var games=await Task.Run(FocusSession.Apps);
        var app=new ComboBox{ItemsSource=games,Width=205,Margin=new Thickness(0,2,5,2)};
        var mode=new ComboBox{ItemsSource=PerformanceService.PowerModes.Select(x=>x.Name),SelectedIndex=2,Width=205,Margin=new Thickness(0,2,5,2)};
        var row=new WrapPanel();row.Children.Add(app);row.Children.Add(mode);
        ButtonFor(row,"Save profile",async ()=>{
            if(app.SelectedItem is not string name||mode.SelectedItem is not string target){status.Text="Choose a running game.";return;}
            var old=LaunchProfiles.Rules.FirstOrDefault(x=>x.App.Equals(name,StringComparison.OrdinalIgnoreCase));
            if(!Ask($"Automatically apply {target} while {name} runs? This enables all saved launch profiles. Processes with the same name match. Existing network limits are retained. High performance can increase heat and battery use."))return;
            LaunchProfiles.Save(new(name,old?.Other??"",old?.Mbps??2,target));await Refresh();
        },"\uE74E");
        Card("Power mode by process","One focus session can run at a time. Unsupported power plans may reject a change.",row);
        var buttons=new WrapPanel();
        ButtonFor(buttons,S.LaunchProfilesEnabled?"Disable automatic profiles":"Enable automatic profiles",async ()=>{
            if(!Ask(S.LaunchProfilesEnabled?"Disable automatic launch profiles and stop the active focus session?":"Enable all saved game and network profiles?"))return;
            if(S.LaunchProfilesEnabled){LaunchProfiles.Disable();await FocusSession.Stop();}
            else{S.LaunchProfilesEnabled=true;LaunchProfiles.Update();}
            await Refresh();
        });
        Card("Shared launch profiles",FocusSession.Status,buttons);
        foreach(var entry in LaunchProfiles.Rules.ToArray())
        {
            var line=new WrapPanel();
            ButtonFor(line,"Remove profile",async ()=>{
                if(!Ask("Remove the saved power and network profile for "+entry.App+"? This will not end an active session."))return;
                LaunchProfiles.Rules.Remove(entry);LaunchProfiles.Update();await Refresh();
            },"\uE74D");
            Card(entry.Label,"",line);
        }
    }
    void Changes()
    {
        foreach(var item in WindowsTweaks.UndoList())
        {
            var row=new WrapPanel();
            ButtonFor(row,"Restore original",async ()=>{
                if(!Ask($"Restore the original setting for {item.Title}? This may replace later edits and resume automatic cleanup if Storage Sense was previously enabled."))return;
                item.Undo();ActivityLog.Add("Changes","Restored "+item.Title);await Refresh();
            },"\uE7A7");
            Card(item.Title,"Saved Windows preference",row);
        }
        var changes=ActivityLog.RecentChanges().Split('\n').Select(line=>line.Split('\t',3)).Where(x=>x.Length==3).Select(x=>{
            var advice=x[1] switch{
                "Fans" or "Thermals"=>"Check RPM and temperature in Hardware. Restore the affected limit if needed.",
                "Startup"=>"Review sign-in apps if startup slowed.",
                "Windows tweaks"=>"Check the setting in Windows Tweaks. Use Undo if needed.",
                "Performance" or "Power settings"=>"Review the active plan if speed or battery life changed.",
                "Cleaner"=>"Check the vault for recoverable items.",
                "App updates" or "Store apps"=>"If an app now fails, check its update history.",
                _=>"Review if unexpected."
            };
            bool failed=x[2].Contains("failed",StringComparison.OrdinalIgnoreCase)||x[2].Contains("error",StringComparison.OrdinalIgnoreCase);
            return new[]{x[0],x[1],x[2],failed?"Review failure · "+advice:advice};
        });
        Card("Recent changes","Newest first  ·  Routine changes need no action unless unexpected.",ReportTable(["Local time","Area","What changed","When to review"],[18,15,34,33],changes,"No recent changes."));
    }
}
