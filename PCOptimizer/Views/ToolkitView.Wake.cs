using System.Windows;
using System.Windows.Controls;
using PCOptimizer.Helpers;
using PCOptimizer.Services;
using PCOptimizer.Windows;
using Tone=PCOptimizer.Helpers.ListUi.Tone;
using Frame=PCOptimizer.Services.Observations.Frame;

namespace PCOptimizer.Views;

/// <summary>"What woke my PC?": resume and modern-standby history with the recorded cause, devices that may wake
/// the PC (with an undoable "stop it waking the PC"), wake timers, clock changes and the last-wake record.</summary>
internal sealed partial class ToolkitView
{
    bool AskQuestion(string message)=>SkinDialog.Show(Window.GetWindow(this),message,current,MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;

    static bool Night(DateTime t)=>t.Hour<6;
    static bool UserLike(string source)
    {
        var s=source.ToLowerInvariant();
        return s.Contains("power button")||s.Contains("lid")||s.Contains("keyboard")||s.Contains("mouse")||s.Contains("touchpad")||s.Contains("input")||s.Contains("pen")||s.Contains("fingerprint")||s.Contains("unlock");
    }
    static string Span(TimeSpan? t)=>t is not {} v?"Not recorded":v.TotalMinutes<1?$"{v.TotalSeconds:0} s":v.TotalHours<1?$"{v.Minutes} min":v.TotalDays<2?$"{(int)v.TotalHours} h {v.Minutes} min":$"{(int)v.TotalDays} days {v.Hours} h";
    static (string Glyph,string Kind,string Hint,bool Common) DeviceKind(string name)
    {
        var n=name.ToLowerInvariant();
        if(n.Contains("ethernet")||n.Contains("gbe")||n.Contains("lan")||n.Contains("realtek pcie")||n.Contains("network connection")||n.Contains("killer e"))
            return ("\uE839","Network adapter","Wake on LAN: network traffic can wake the PC. A frequent cause of unexpected wakes.",true);
        if(n.Contains("wi-fi")||n.Contains("wifi")||n.Contains("wireless")||n.Contains("802.11")||n.Contains("wlan"))
            return ("\uE701","Wi-Fi adapter","Wake on wireless LAN. Can wake the PC from network activity.",true);
        if(n.Contains("mouse"))return ("\uE962","Mouse","Any bump of the mouse wakes the PC. A frequent cause of unexpected wakes.",true);
        if(n.Contains("keyboard"))return ("\uE765","Keyboard","A key press wakes the PC. Usually wanted.",false);
        if(n.Contains("bluetooth"))return ("\uE702","Bluetooth","Bluetooth devices nearby can wake the PC.",true);
        if(n.Contains("hid")||n.Contains("touch")||n.Contains("precision"))return ("\uE7F8","Input device","Input from this device wakes the PC.",false);
        if(n.Contains("usb")||n.Contains("xhci")||n.Contains("hub"))return ("\uE88E","USB controller","Anything plugged into it may wake the PC.",false);
        return ("\uE7F8","Device","Windows allows this device to wake the PC.",false);
    }

    async Task WakeReportPage()
    {
        var r=await WakeReport.Read();
        var cutoff=DateTime.Now.AddDays(-14);
        var recent=r.Wakes.Where(w=>w.At>=cutoff).ToList();
        int night=recent.Count(w=>Night(w.At)&&!UserLike(w.Source));
        int known=recent.Count(w=>w.SourceKnown);
        int shortSleeps=recent.Count(w=>w.Asleep is {} a&&a<TimeSpan.FromMinutes(1));

        // ---- summary -----------------------------------------------------------------------------------------
        var summary=new StackPanel();
        summary.Children.Add(Tiles(
            ("Wakes, last 14 days",recent.Count.ToString(),Tone.Neutral,"Resumes from sleep, hibernate or modern standby recorded by Windows."),
            ("At night (0–6 am)",night.ToString(),night>0?Tone.Warn:Tone.Good,"Wakes between midnight and 6 am not caused by the power button, lid or input."),
            ("Cause recorded",recent.Count==0?"—":$"{known} of {recent.Count}",recent.Count>0&&known==0?Tone.Warn:Tone.Neutral,"How many wakes Windows recorded a cause for."),
            ("Wake timers now",r.TimersError!=null?"—":r.Timers.Count.ToString(),r.Timers.Count>0?Tone.Warn:Tone.Good,"Programs that have asked Windows to wake the PC at a set time."),
            ("Devices that can wake it",r.ArmedError!=null?"—":r.Armed.Count.ToString(),Tone.Neutral,"Devices Windows currently allows to wake the PC.")));
        var days=recent.GroupBy(w=>w.At.Date).OrderByDescending(g=>g.Key).Take(7).ToList();
        if(days.Count>0)
        {
            var strip=new WrapPanel{Margin=new Thickness(0,2,0,0)};
            foreach(var d in days)
            {
                int n=d.Count(w=>Night(w.At)&&!UserLike(w.Source));
                string label=(d.Key==DateTime.Today?"Today":d.Key==DateTime.Today.AddDays(-1)?"Yesterday":d.Key.ToString("ddd d MMM"))+$" · {d.Count()} wake{(d.Count()==1?"":"s")}"+(n>0?$" · {n} at night":"");
                var pill=StatePill(n>0?GlyphWarn:"",label,n>0?Tone.Warn:Tone.Neutral);pill.Margin=new Thickness(0,0,8,8);
                strip.Children.Add(pill);
            }
            summary.Children.Add(Secondary("Wakes per day"));summary.Children.Add(strip);
        }
        string lead=recent.Count==0?"Windows recorded no wakes in the last 14 days."
            :night>0?"Some wakes happened at night without the power button or input. Check the highlighted rows, wake timers and devices below."
            :"Rows worth a look are highlighted.";
        Card("Summary",lead,summary);

        // ---- the last-wake record ------------------------------------------------------------------------------
        if(r.LastError!=null)Card("Most recent wake","Windows did not provide its last-wake record: "+r.LastError);
        else if(r.Last is {Count:>0} last&&(last.Name.Length>0||last.Type.Length>0))
        {
            var p=new StackPanel();
            var row=new WrapPanel();
            row.Children.Add(StatePill("\uE7E8",last.Type.Length>0?last.Type:"Source",Tone.Accent));
            row.Children.Add(Value(last.Name.Length>0?last.Name:"Name not recorded"));
            p.Children.Add(row);
            if(last.Detail.Length>0&&last.Detail!=last.Name)p.Children.Add(Secondary(last.Detail));
            if(r.Armed.Any(a=>a.Equals(last.Name,StringComparison.OrdinalIgnoreCase)))
                p.Children.Add(Secondary("This device is in the list below. You can stop it waking the PC there."));
            Card("Most recent wake","What Windows recorded for the very last wake.",p);
        }
        else Card("Most recent wake",r.ModernStandby
            ?"Windows keeps only the very last wake here and it is empty. This PC uses modern standby, which records wakes as standby exits instead. Those are listed below with the reason Windows gave."
            :"Windows keeps only the very last wake here and it is empty. This is normal after a restart or when the PC was woken by the power button. Refresh right after the next unexpected wake.");

        // ---- history -------------------------------------------------------------------------------------------
        if(r.WakesError!=null&&r.Wakes.Count==0)
            Card("Resume history","The Windows System event log could not be read: "+r.WakesError);
        else if(r.Wakes.Count==0)
            Card("Resume history","Windows has no resume records in its event log. Logs may have been cleared, or the PC has not slept recently.");
        else
        {
            bool repeatedShort=shortSleeps>=2;
            var rows=r.Wakes.Take(40).Select(w=>{
                bool nightly=Night(w.At)&&!UserLike(w.Source);
                bool blip=repeatedShort&&w.Asleep is {} a&&a<TimeSpan.FromMinutes(1);
                var notes=new WrapPanel();
                if(nightly)notes.Children.Add(StatePill(GlyphWarn,"At night",Tone.Warn,11.5));
                if(blip)notes.Children.Add(StatePill(GlyphWarn,"Very short sleep",Tone.Warn,11.5));
                if(w.Kind=="Hibernate")notes.Children.Add(StatePill("","Hibernate",Tone.Accent,11.5));
                object source=w.Source.Length>0?Stacked(w.Source,w.SleepReason.Length>0?"Went to sleep: "+w.SleepReason:"")
                    :Stacked("Not recorded",w.Kind=="Modern standby"?"Windows gave no exit reason":"Windows left the wake source empty","SubTextBrush");
                string tip=nightly?"A wake between midnight and 6 am that was not the power button, lid or input. Check wake timers and devices below."
                    :blip?"The PC went back to sleep or woke within a minute, more than once. A device, timer or app may be waking it straight away.":"";
                return (new object[]{Stacked(w.At.ToString("ddd d MMM  HH:mm"),w.Kind),Span(w.Asleep),source,notes},nightly||blip?(Tone?)Tone.Warn:null,tip);
            });
            string note=known==0&&recent.Count>0?"Windows did not record a cause for these wakes.":"Newest first. Highlighted rows are worth a look.";
            Card("Resume history",note,FlagTable(["Woke","Asleep for","Woken by","Worth a look"],[24,14,40,22],rows),
                help:"Sleep, hibernate and modern standby wakes from the Windows System log, newest first. “Woken by” is the source Windows recorded. When it is empty, the power button or lid often woke the PC, or the firmware did not pass the source on; devices and timers below are the usual suspects. Highlighted: wakes between midnight and 6 am not caused by the power button, lid or input, and repeated sleeps shorter than a minute.");
        }

        // ---- devices -------------------------------------------------------------------------------------------
        var devices=new StackPanel();
        if(r.ArmedError!=null)devices.Children.Add(Secondary("Windows did not list wake devices: "+r.ArmedError));
        else if(r.Armed.Count==0)devices.Children.Add(Secondary("No device is allowed to wake this PC. Only the power button, lid or timers can."));
        else devices.Children.Add(FlagTable(["Device","Why it matters",""],[38,42,20],r.Armed.Select(name=>{
            var (glyph,kind,hint,common)=DeviceKind(name);
            var who=new DockPanel();
            var icon=new TextBlock{Text=glyph,FontSize=18,Margin=new Thickness(0,0,10,0),VerticalAlignment=VerticalAlignment.Center};
            icon.SetResourceReference(TextBlock.FontFamilyProperty,"IconFont");icon.SetResourceReference(TextBlock.ForegroundProperty,"AccentLightBrush");
            DockPanel.SetDock(icon,Dock.Left);who.Children.Add(icon);who.Children.Add(Stacked(name,kind));
            var why=new StackPanel();
            if(common)why.Children.Add(StatePill(GlyphWarn,"Common cause",Tone.Warn,11.5));
            why.Children.Add(Secondary(hint));
            var act=new WrapPanel();
            ButtonFor(act,"Stop it waking the PC",async ()=>{
                if(!AskQuestion($"Stop “{name}” from waking the PC?\n\nWindows will no longer let this device wake the PC from sleep. You can allow it again on this page at any time."))return;
                try{await WakeReport.StopWaking(name);ActivityLog.Add("Power settings","Stopped wake: "+name);status.Text=$"“{name}” can no longer wake the PC.";}
                catch(Exception ex){status.Text="Not changed. "+ex.Message;return;}
                await Refresh();
            },"\uE708");
            return (new object[]{who,why,act},common?(Tone?)Tone.Warn:null,"");
        })));
        var stopped=WakeReport.DisabledByUs().Where(d=>!r.Armed.Contains(d,StringComparer.OrdinalIgnoreCase)).ToList();
        if(stopped.Count>0)
        {
            devices.Children.Add(Secondary("Stopped by FusionDeck"));
            devices.Children.Add(FlagTable(["Device","State",""],[45,25,30],stopped.Select(name=>{
                var act=new WrapPanel();
                ButtonFor(act,"Allow waking again",async ()=>{
                    if(!AskQuestion($"Allow “{name}” to wake the PC again?"))return;
                    try{await WakeReport.AllowWaking(name);ActivityLog.Add("Power settings","Allowed wake: "+name);status.Text=$"“{name}” can wake the PC again.";}
                    catch(Exception ex){
                        // Forget the entry only when Windows answered the device query and the device really isn't in it.
                        if(r.ProgrammableError==null&&!r.Programmable.Contains(name,StringComparer.OrdinalIgnoreCase)){WakeReport.Forget(name);status.Text="This device is no longer present. Removed from the list.";}
                        else status.Text="Not changed. "+ex.Message+(r.ProgrammableError!=null?" (Windows did not list wake-capable devices: "+r.ProgrammableError+")":"");
                    }
                    await Refresh();
                },"\uE7A7");
                return (new object[]{Stacked(name,DeviceKind(name).Kind),StatePill(GlyphOff,"Can't wake the PC",Tone.Neutral,11.5),act},(Tone?)null,"");
            })));
        }
        Card("Devices that can wake this PC","Network adapters and mice cause most unexpected wakes.",devices,help:"The list comes from powercfg /devicequery wake_armed. “Stop it waking the PC” runs powercfg /devicedisablewake for that device after asking you. Devices stopped here are listed underneath with “Allow waking again” to undo it.");

        // ---- timers --------------------------------------------------------------------------------------------
        var timers=new StackPanel();
        var allowed=new WrapPanel{Margin=new Thickness(0,4,0,4)};
        allowed.Children.Add(Secondary("Wake timers in the active plan:  "));
        foreach(var (label,v) in new[]{("Plugged in",r.WakeTimersAllowed.Ac),("Battery",r.WakeTimersAllowed.Dc)})
        {
            var text=WakeReport.WakeTimerSetting(v);
            allowed.Children.Add(StatePill(v==1?GlyphCheck:v==0?GlyphOff:GlyphInfo,$"{label}: {text}",v==1?Tone.Warn:v==0?Tone.Good:Tone.Accent,11.5));
        }
        timers.Children.Add(allowed);
        if(r.TimersError!=null)timers.Children.Add(Secondary("Windows did not list wake timers: "+r.TimersError+(r.TimersError.Contains("administrator",StringComparison.OrdinalIgnoreCase)?" This list needs administrator rights.":"")));
        else if(r.Timers.Count==0)timers.Children.Add(Secondary("No program has a wake timer set right now. Timers that already fired are not kept by Windows."));
        else timers.Children.Add(FlagTable(["Set by","Wakes the PC at","Reason Windows gave"],[32,20,48],r.Timers.Select(t=>
            (new object[]{t.Owner,t.Expires,Secondary(t.Reason.Length>0?t.Reason:"Not recorded")},
             DateTime.TryParse(t.Expires.Replace(" on "," "),out var at)&&Night(at)?(Tone?)Tone.Warn:null,""))));
        Card("Scheduled wake timers","Programs that will wake the PC at a set time.",timers,help:"From powercfg /waketimers. Windows Update and maintenance tasks often set these. Whether timers may wake the PC is a setting of the active power plan, shown above the list. Timers that already fired are not kept by Windows.");

        // ---- clock changes ------------------------------------------------------------------------------------
        if(r.TimeChanges.Count>0)
            Card("Clock changes","A clock change can make sleep durations look wrong. Large jumps are highlighted.",
                FlagTable(["When","Shift","Reason"],[28,18,54],r.TimeChanges.Take(12).Select(c=>{
                    var abs=c.Shift.Duration();
                    string shift=(c.Shift<TimeSpan.Zero?"−":"+")+(abs.TotalHours>=1?$"{(int)abs.TotalHours} h {abs.Minutes} min":abs.TotalMinutes>=1?$"{(int)abs.TotalMinutes} min":$"{abs.Seconds} s");
                    return (new object[]{c.At.ToString("ddd d MMM  HH:mm"),shift,Secondary(c.Reason)},abs>TimeSpan.FromMinutes(30)?(Tone?)Tone.Warn:null,"");
                })));

        // ---- overnight battery and blockers ----------------------------------------------------------------------
        Card("Overnight battery change   /   22:00 to 08:00",Observations.Overnight(Observations.Load<Frame>("PcTimeline"),DateTime.Now));
        if(r.RequestsError==null&&r.Requests.Length>0)
            Card("Current sleep blockers","Apps and drivers that are keeping the PC awake right now.",Details("Show what Windows reports",r.Requests));
        else if(r.RequestsError!=null)
            Card("Current sleep blockers","Windows did not provide this list: "+r.RequestsError);
    }
}
