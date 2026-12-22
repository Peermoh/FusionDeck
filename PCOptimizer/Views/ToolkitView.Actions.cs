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
        UpdateWatch.Remember(packages,false);
        updatesShown=UpdateWatch.Current.LastCheckUtc;
        body.Children.Clear();
        UpdatesIntro();
        UpdateList(packages,"Checked just now");
    }
    /// <summary>The opt-in idle check: a switch with its current state and what it is waiting for.</summary>
    void UpdatesIntro()
    {
        Detach(updatesIntro);
        Card("Background check",control:updatesIntro,help:"When the PC has had no keyboard or mouse input for 10 minutes, is plugged in and the processor is quiet, FusionDeck runs the same WinGet check in the background, at most once every 6 hours, and shows the list here with the time it was checked. Nothing is ever installed automatically.");
        FillUpdatesIntro();
    }
    readonly StackPanel updatesIntro=new();
    DateTime updatesShown;
    void FillUpdatesIntro()
    {
        var w=UpdateWatch.Current;
        var panel=updatesIntro;panel.Children.Clear();
        var line=new DockPanel();
        var toggle=new CheckBox{Content="Check for updates when the PC is idle",IsChecked=w.Enabled,VerticalAlignment=VerticalAlignment.Center,FontSize=13.5,FontWeight=FontWeights.SemiBold};
        var pill=w.Enabled?StatePill(GlyphCheck,UpdateWatch.Running?"Checking now…":"On",ListUi.Tone.Good):StatePill(GlyphOff,"Off",ListUi.Tone.Neutral);
        DockPanel.SetDock(pill,Dock.Right);line.Children.Add(pill);line.Children.Add(toggle);
        panel.Children.Add(line);
        panel.Children.Add(Secondary("Nothing is ever installed automatically."));
        if(w.Enabled&&!UpdateWatch.Running&&UpdateWatch.Waiting() is {} wait&&wait!="Off")panel.Children.Add(StatePill(GlyphClock,wait,ListUi.Tone.Accent,11.5));
        if(w.Error is {Length:>0} err)panel.Children.Add(Label("Last background check failed: "+err,"WarnBrush"));
        toggle.Click+=(_,_)=>{
            bool on=toggle.IsChecked==true;
            if(on&&!AskQuestion("Check for app updates in the background when the PC is idle and plugged in?\n\nFusionDeck runs WinGet at most once every 6 hours and shows the list here. Nothing is installed without you choosing it."))
            {toggle.IsChecked=false;return;}
            UpdateWatch.SetEnabled(on);
            status.Text=on?"Idle update check on.":"Idle update check off.";
        };
    }
    /// <summary>Shows the last saved result when the page opens, so an idle check's findings are visible at once.</summary>
    void UpdatesCached()
    {
        UpdatesIntro();
        var w=UpdateWatch.Current;
        updatesShown=w.LastCheckUtc;
        if(w.LastCheckUtc==default||w.Error!=null&&w.Packages.Count==0)
        {
            Card("Ready when you are","Press “Check for updates” to list apps that have a newer version. Nothing is installed until you choose.");
            return;
        }
        string when=$"Checked at {w.LastCheckUtc.ToLocalTime():ddd d MMM HH:mm}"+(w.LastCheckWasIdle?" while the PC was idle":"")+". Press “Check for updates” for the latest list.";
        if(w.Packages.Count==0){Card("No applicable updates reported",when);return;}
        UpdateList(w.Packages,when);
    }
    void UpdateList(List<Maintenance.Package> packages,string checkedText)
    {
        if(packages.Count==0){Card("No applicable updates reported",checkedText+" Only applications matched by the WinGet source were checked.");return;}
        var choices=new Dictionary<Maintenance.Package,CheckBox>();
        var commands=new WrapPanel();
        var silent=new CheckBox{Content="Request silent install",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(8)};
        var result=new ContentControl{HorizontalContentAlignment=HorizontalAlignment.Stretch};
        ButtonFor(commands,"Update selected",async ()=>{
            var selected=choices.Where(x=>x.Value.IsChecked==true).Select(x=>x.Key).ToList();
            if(selected.Count==0){status.Text="Select one or more apps.";return;}
            bool quiet=silent.IsChecked==true;
            if(!Ask($"Update {selected.Count} apps in {(quiet?"silent":"interactive")} mode? Save work first. Installers can close apps or require a restart.\n\n"+string.Join("\n",selected.Take(12).Select(x=>x.Label+"   "+x.Available))+(selected.Count>12?"\nAnd the other selected apps.":"")))return;
            progress.IsIndeterminate=false;progress.Value=0;
            var lines=new List<string>();
            foreach(var p in selected)
            {
                status.Text=$"Installing {lines.Count+1} of {selected.Count}   /   {p.Label}";
                string detail;
                try{detail=await Maintenance.Upgrade(p,quiet);}catch(Exception e){detail=e.Message;}
                lines.Add(p.Label+"   /   "+detail);
                if(detail=="Updated"){choices[p].IsChecked=false;choices[p].IsEnabled=false;}
                result.Content=HistoryTable(["Application","Result"],lines,"   /   ");
                ActivityLog.Add("App updates",lines[^1]);
                progress.Value=(double)lines.Count/selected.Count;
            }
            status.Text="Finished. Review the results below.";
        },"\uE896");
        commands.Children.Add(silent);
        var box=new StackPanel();box.Children.Add(commands);
        // One compact row per app: tick it, see its name, installed → new version and WinGet ID.
        foreach(var p in packages)
        {
            var name=new TextBlock{Text=p.Label,FontWeight=FontWeights.SemiBold,TextTrimming=TextTrimming.CharacterEllipsis};
            var info=new TextBlock{Text=$"{p.Installed}  →  {p.Available}"+(p.Name.Length>0?$"     ·     {p.Id}":""),FontSize=12,TextTrimming=TextTrimming.CharacterEllipsis};
            info.SetResourceReference(TextBlock.ForegroundProperty,"SubTextBrush");
            var text=new StackPanel();text.Children.Add(name);text.Children.Add(info);
            var check=new CheckBox{Content=text,Margin=new Thickness(0,6,0,6),ToolTip=p.Id};choices[p]=check;
            box.Children.Add(check);
        }
        box.Children.Add(result);
        Card($"{packages.Count} available update{(packages.Count==1?"":"s")}",checkedText+"\nTick the apps to update, then choose how to install. Installers requiring additional agreements may need manual attention.",box);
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
            if(item.Preview is {Count:>0} entries)panel.Children.Add(new Expander{Header="Review paths",Content=new ScrollViewer{MaxHeight=180,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=ReportTable(["#","File path"],[1,12],entries.Select((x,i)=>new[]{(i+1).ToString(),x.Path}))}});
            Card(item.Name+"    "+item.SizeText,item.Description,panel);
        }
    }
    internal static List<string[]> SleepRows(string states){
        var modes=new List<string[]>();
        string availability="";
        foreach(var raw in states.Replace("\r","").Split('\n')){
            var t=raw.Trim();
            if(t.Length==0)continue;
            if(t.Contains("not available on this system",StringComparison.OrdinalIgnoreCase)){availability="Unavailable";continue;}
            if(t.Contains("available on this system",StringComparison.OrdinalIgnoreCase)){availability="Available";continue;}
            if(availability=="")continue;
            if((t.StartsWith("Standby (")&&!t.EndsWith("."))||t is "Hibernate" or "Hybrid Sleep" or "Fast Startup")
                modes.Add([t,availability,availability=="Available"?"Supported":""]);
            else if(modes.Count>0)modes[^1][2]=(modes[^1][2]+" "+t).Trim();
        }
        return modes;
    }
    async Task SleepOptions()
    {
        var power=await PerformanceService.GetPowerPlansAsync();
        var states=await Power("/a");
        var modes=SleepRows(states);
        var mode=modes.FirstOrDefault(x=>x[0]=="Hibernate");
        string state=mode==null?"Status unavailable":mode[1]=="Available"?"On":mode[2].Contains("not been enabled",StringComparison.OrdinalIgnoreCase)?"Off":"Unavailable";
        // ---- hibernation: coloured state, and only the button that would change something is enabled ----------
        var hib=new StackPanel();
        var head=new WrapPanel{Margin=new Thickness(0,4,0,6)};
        head.Children.Add(state switch{
            "On"=>StatePill(GlyphCheck,"On",ListUi.Tone.Good),
            "Off"=>StatePill(GlyphOff,"Off",ListUi.Tone.Neutral),
            "Unavailable"=>StatePill(GlyphWarn,"Unavailable",ListUi.Tone.Warn),
            _=>StatePill(GlyphInfo,"Status unavailable",ListUi.Tone.Neutral)});
        head.Children.Add(Value(Hibernate()));
        hib.Children.Add(head);
        hib.Children.Add(Secondary(state=="Unavailable"?mode?[2]??"":"Disabling hibernation can also disable Fast Startup."));
        var row=new WrapPanel{Margin=new Thickness(0,6,0,0)};
        foreach(bool enable in new[]{true,false})
        {
            var b=ButtonFor(row,enable?"Enable hibernation":"Disable hibernation",async ()=>{
                if(!Ask(enable?"Enable hibernation and allocate disk space for the hibernation file?":"Disable hibernation and remove the hibernation file? Fast Startup and hybrid sleep may become unavailable. Check lid actions first."))return;
                await Power(enable?"/hibernate on":"/hibernate off");ActivityLog.Add("Power settings","Hibernate "+enable);await Refresh();
            },"\uE708");
            bool already=enable?state=="On":state=="Off";
            if(already){b.IsEnabled=false;ToolTipService.SetShowOnDisabled(b,true);b.ToolTip=enable?"Hibernation is already on.":"Hibernation is already off.";}
        }
        hib.Children.Add(row);
        Card("Hibernation",control:hib);
        // ---- sleep states -------------------------------------------------------------------------------------
        if(modes.Count>0)Card("Sleep support","Which sleep states this PC's firmware and Windows allow.",FlagTable(["Sleep state","Availability","Details"],[32,20,48],modes.Select(m=>{
            bool ok=m[1]=="Available";
            return (new object[]{m[0],ok?StatePill(GlyphCheck,"Available",ListUi.Tone.Good,11.5):StatePill(GlyphOff,"Unavailable",ListUi.Tone.Neutral,11.5),Secondary(m[2])},(ListUi.Tone?)null,"");
        })));
        else Card("Sleep support",states);
        if(power.FirstOrDefault(x=>x.IsActive) is not {} plan)return;
        // ---- sleep after / close lid: current value as an active pill, Apply only when the choice differs ------------
        var rows=new List<(object[] Cells,ListUi.Tone? Flag,string Tip)>();
        foreach(bool ac in new[]{false,true})foreach(bool lid in new[]{true,false})
        {
            var value=Read(plan.Id,ac,lid);
            string title=(ac?"Plugged in":"Battery")+"   /   "+(lid?"Close lid":"Sleep after");
            var who=new DockPanel();
            var art=ListUi.Glass(ac?"plug":"battery",26);art.Margin=new Thickness(0,0,10,0);DockPanel.SetDock(art,Dock.Left);
            who.Children.Add(art);who.Children.Add(Stacked(lid?"When I close the lid":"Sleep after",ac?"Plugged in":"On battery"));
            if(value==null){rows.Add((new object[]{who,Secondary("Unavailable for this plan."),"",""},null,""));continue;}
            var choices=lid?new Dictionary<uint,string>{{0,"Do nothing"},{1,"Sleep"},{2,"Hibernate"},{3,"Shut down"}}:
              new Dictionary<uint,string>{{0,"Never"},{60,"1 minute"},{300,"5 minutes"},{600,"10 minutes"},{900,"15 minutes"},{1800,"30 minutes"},{3600,"1 hour"}};
            choices.TryAdd(value.Value,value+" seconds");
            var pick=new ComboBox{ItemsSource=choices.Values,SelectedItem=choices[value.Value],MinWidth=150,Margin=new Thickness(0,0,6,0),VerticalAlignment=VerticalAlignment.Center};
            var panel=new WrapPanel();panel.Children.Add(pick);
            var apply=ButtonFor(panel,"Apply",async ()=>{
                uint chosen=choices.Single(x=>x.Value==(string)pick.SelectedItem).Key;
                if(chosen==value)return;
                if(!Ask($"Change {title} on {plan.Name} from {choices[value.Value]} to {pick.SelectedItem}?"+(chosen==0?" The PC may remain awake and overheat in a bag.":"")+(lid&&chosen==3?" Closing the lid could interrupt work.":"")))return;
                status.Text=await Change(plan.Id,ac,lid,value.Value,chosen);
                ActivityLog.Add("Power settings",title+"   "+pick.SelectedItem);await Refresh();
            },"\uE73E");
            apply.IsEnabled=false;apply.ToolTip="Choose a different value first.";ToolTipService.SetShowOnDisabled(apply,true);
            pick.SelectionChanged+=(_,_)=>{bool changed=pick.SelectedItem is string chosen&&chosen!=choices[value.Value];apply.IsEnabled=changed;if(changed)apply.SetResourceReference(StyleProperty,"Primary");else apply.ClearValue(StyleProperty);};
            bool risky=value==0&&(lid||!ac);
            rows.Add((new object[]{who,StatePill(GlyphCheck,choices[value.Value],risky?ListUi.Tone.Warn:ListUi.Tone.Accent),panel},risky?ListUi.Tone.Warn:null,
                risky?(lid?"The PC stays on when the lid is closed. It can overheat or drain in a bag.":"The PC never sleeps on battery. The battery can run flat."):""));
        }
        Card("Sleep and lid   /   "+plan.Name,"“Now active” is what this plan uses.",
            FlagTable(["Setting","Now active","Change to"],[34,26,40],rows),help:"Apply is enabled once you pick a value different from the active one, and asks first. Highlighted rows keep the PC awake on battery or with the lid closed, which can drain the battery or overheat it in a bag.");
    }
    async Task Games()
    {
        var added=S.KnownGamePaths.ToArray();
        var games=await Task.Run(()=>GamePicker.Running(added));
        var app=new ComboBox{ItemsSource=games,SelectedIndex=games.Length>0?0:-1,IsEnabled=games.Length>0,Width=240,Margin=new Thickness(0,2,5,2)};
        var mode=new ComboBox{ItemsSource=PerformanceService.PowerModes.Select(x=>x.Name),SelectedIndex=2,Width=205,Margin=new Thickness(0,2,5,2)};
        var row=new WrapPanel();
        if(games.Length>0){
            app.SelectedIndex=games.Length==1?0:-1;
            foreach(var pair in new[]{("Running game",app),("Power mode",mode)}){
                var group=new StackPanel();group.Children.Add(Label(pair.Item1,"SubTextBrush"));group.Children.Add(pair.Item2);row.Children.Add(group);
            }
        }
        if(games.Length>0)ButtonFor(row,"Save profile",async ()=>{
            if(app.SelectedItem is not string name||mode.SelectedItem is not string target){status.Text="Choose a running game.";return;}
            var old=LaunchProfiles.Rules.FirstOrDefault(x=>x.App.Equals(name,StringComparison.OrdinalIgnoreCase));
            if(!Ask($"Automatically apply {target} while {name} runs? This enables all saved launch profiles. Processes with the same name match. Existing network limits are retained. High performance can increase heat and battery use."))return;
            LaunchProfiles.Save(new(name,old?.Other??"",old?.Mbps??2,target));await Refresh();
        },"\uE74E");
        ButtonFor(row,"Add game",async ()=>{
            var pick=new Microsoft.Win32.OpenFileDialog{Title="Select the game executable",Filter="Game executable|*.exe",CheckFileExists=true};
            if(pick.ShowDialog()!=true)return;
            if(!S.KnownGamePaths.Contains(pick.FileName,StringComparer.OrdinalIgnoreCase)){S.KnownGamePaths.Add(pick.FileName);S.Save();}
            await Refresh();
        });
        foreach(var button in row.Children.OfType<Button>())button.VerticalAlignment=VerticalAlignment.Bottom;
        Card(games.Length==0?"No running games detected":"Running game   /   Windows power mode",
            "Start your game and refresh. For a missing game, add its .exe. Only running games with a window appear.",row);
        foreach(var file in added){
            var remove=new WrapPanel();
            ButtonFor(remove,"Forget game",async ()=>{S.KnownGamePaths.Remove(file);S.Save();await Refresh();});
            Card(System.IO.Path.GetFileNameWithoutExtension(file),"Manually recognized game. Forgetting it keeps saved profiles.",remove);
        }
        var buttons=new WrapPanel();
        ButtonFor(buttons,S.LaunchProfilesEnabled?"Disable automatic profiles":"Enable automatic profiles",async ()=>{
            if(!Ask(S.LaunchProfilesEnabled?"Disable automatic launch profiles and stop the active focus session?":"Enable all saved game and network profiles?"))return;
            if(S.LaunchProfilesEnabled){LaunchProfiles.Disable();await FocusSession.Stop();}
            else{S.LaunchProfilesEnabled=true;LaunchProfiles.Update();}
            await Refresh();
        });
        Card("Shared launch profiles",FocusSession.Status,buttons);
        foreach(var entry in LaunchProfiles.Rules.Where(x=>games.Contains(x.App,StringComparer.OrdinalIgnoreCase)||added.Any(f=>string.Equals(System.IO.Path.GetFileNameWithoutExtension(f),x.App,StringComparison.OrdinalIgnoreCase))||GamePicker.Match(x.App+".exe",Array.Empty<string>())).ToArray())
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
        }).ToList();
        if(changes.Count==0){Card("Recent changes","Routine changes need no action unless unexpected.",ReportTable(["Local time","Area","What changed","When to review"],[18,15,34,33],changes,"No recent changes."));return;}
        // One card per day, newest first, with a one-line count per area so a busy day reads at a glance.
        foreach(var day in changes.GroupBy(c=>DateTime.TryParse(c[0],out var t)?t.Date:DateTime.MinValue))
        {
            var today=DateTime.Today;
            string title=day.Key==today?"Today":day.Key==today.AddDays(-1)?"Yesterday":day.Key==DateTime.MinValue?"Earlier":day.Key.ToString("dddd d MMMM");
            int count=day.Count(),failures=day.Count(c=>c[3].StartsWith("Review failure"));
            string summary=string.Join("  ·  ",day.GroupBy(c=>c[1]).OrderByDescending(g=>g.Count()).Select(g=>g.Count()>1?$"{g.Key} ×{g.Count()}":g.Key));
            string detail=$"{count} change{(count==1?"":"s")}: {summary}"+(failures>0?$"  ·  ⚠ {failures} failed":"");
            var rows=day.Select(c=>new[]{DateTime.TryParse(c[0],out var t)?t.ToString("t"):c[0],c[1],c[2],c[3]});
            Card(title,detail,ReportTable(["Time","Area","What changed","When to review"],[12,16,37,35],rows,"No changes."));
        }
    }
}
