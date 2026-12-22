using System.Windows;
using System.Windows.Controls;
using PCOptimizer.Helpers;
using PCOptimizer.Services;
using Tone=PCOptimizer.Helpers.ListUi.Tone;

namespace PCOptimizer.Views;

/// <summary>"Camera & microphone": who used them, plus blocking either one for all apps (or one desktop app)
/// for an hour or until turned back on, through the Windows privacy setting. Every change asks first.</summary>
internal sealed partial class ToolkitView
{
    static bool startupDone;
    /// <summary>
    /// Call once at app start (UI thread): lifts camera/microphone blocks whose time ran out while FusionDeck was
    /// closed, then starts the timers that lift timed blocks on time and run the opt-in idle app-update check.
    /// Safe to call more than once. ToolkitView also calls it when first constructed.
    /// </summary>
    internal static void RestoreExpired()
    {
        var dispatcher=Application.Current?.Dispatcher;
        if(dispatcher!=null&&!dispatcher.CheckAccess()){dispatcher.BeginInvoke(RestoreExpired);return;}
        try{AccessBlock.RestoreExpired();}catch{}
        if(startupDone)return;
        startupDone=true;
        try{AccessBlock.StartTimer();}catch{}
        try{UpdateWatch.Start();}catch{}
    }

    static readonly string[] Durations=["for 1 hour","until I turn it back on"];
    readonly StackPanel accessLive=new(),accessState=new();
    string accessSignature="";
    ComboBox? blockFor;

    static bool Suspicious(string app)
    {
        var a=app.ToLowerInvariant();
        return a.Contains("rundll32")||a.Contains("svchost")||a.Contains("powershell")||a.Contains("cmd.exe")||a.Contains("wscript")||a.Contains("cscript")||a.Contains("mshta")||a.Contains("regsvr32")||a.Contains(@"\temp\")||a.Contains("#temp#");
    }
    static string CapGlyph(string cap)=>cap=="webcam"?"\uE714":"\uE720";

    async Task AccessReport()
    {
        body.Children.Clear();
        accessSignature="";
        var apps=await Task.Run(AccessBlock.Apps);
        status.Text="Last check   "+DateTime.Now.ToShortTimeString();

        // ---- block controls ------------------------------------------------------------------------------------
        var controls=new StackPanel();
        var pick=new WrapPanel{Margin=new Thickness(0,6,0,4)};
        pick.Children.Add(Secondary("Block for  "));
        blockFor=new ComboBox{ItemsSource=Durations,SelectedIndex=0,MinWidth=190,Margin=new Thickness(4,0,0,0)};
        pick.Children.Add(blockFor);
        controls.Children.Add(pick);
        Detach(accessState);Detach(accessLive);
        controls.Children.Add(accessState);
        controls.Children.Add(Secondary("Apps already using a device may need restarting before a block applies."));
        Card("Block the camera or microphone",control:controls,help:"Uses the Windows privacy setting for your account (the same switch as Settings › Privacy & security). The previous setting is saved and put back exactly when you allow the device again. Apps already using the camera or microphone may keep access until they are restarted. Some apps, drivers or a group policy can override this. A timed block is lifted on time, or the next time FusionDeck starts if it was closed.");
        await AccessStateUpdate(apps);

        // ---- live ------------------------------------------------------------------------------------------------
        Card("Possibly active now",control:accessLive);
        AccessLiveFill(apps);

        // ---- history with per-app block ---------------------------------------------------------------------------
        var used=apps.Where(a=>a.LastStart!=null).OrderByDescending(a=>a.LastStart).Take(60).ToList();
        var savedBlocks=AccessBlock.Blocks().Select(b=>b.Key).ToHashSet();
        if(used.Count==0)Card("Latest recorded use per app","Windows has no recorded camera or microphone use for this account.");
        else Card("Latest recorded use per app","Highlighted rows are worth a look.",help:"Highlighted: a Windows helper or script host (rundll32, svchost, PowerShell …) used a device, or a device was used between midnight and 6 am. This can be normal, for example a microphone test in Settings. Per-app blocks are offered for desktop apps that already have their own Windows privacy entry.",control:
            FlagTable(["Application","Device","Last used","State"],[34,16,26,24],used.Select(a=>{
                bool odd=Suspicious(a.Key)||Suspicious(a.Name);
                bool night=a.LastStart is {} s&&s.Hour<6;
                string length=a.LastStart is {} st&&a.LastStop is {} sp&&sp>=st?Span(sp-st):a.LastStop==null?"In use or not closed":"";
                var state=new StackPanel();
                bool denied=string.Equals(a.Value,"Deny",StringComparison.OrdinalIgnoreCase);
                state.Children.Add(denied?StatePill(GlyphLock,"Blocked",Tone.Bad,11.5):StatePill(GlyphCheck,"Allowed",Tone.Good,11.5));
                if(a.Desktop)
                {
                    var b=new Button{Content=denied?"Allow this app":"Block this app",Margin=new Thickness(0,6,0,0),HorizontalAlignment=HorizontalAlignment.Left,FontSize=12};
                    Icon.SetGlyph(b,denied?"\uE785":GlyphLock);
                    var label=$"{AccessBlock.CapName(a.Cap).ToLowerInvariant()} for {a.Name}";
                    b.Click+=async (_,_)=>await Run(async ()=>{
                        if(denied){
                            bool ours=savedBlocks.Contains(a.Key);
                            if(!AskQuestion($"Allow {label} again?\n\n"+(ours?"FusionDeck puts back the setting it saved before the block.":"FusionDeck did not set this block. Windows will be set to allow this app.")))return;
                            try{AccessBlock.Unblock(a.Key,label);status.Text="Allowed "+label+".";}catch(Exception ex){status.Text="Not changed. "+ex.Message;}
                        }else{
                            var span=blockFor?.SelectedIndex==0?TimeSpan.FromHours(1):(TimeSpan?)null;
                            if(!AskQuestion($"Block the {label} {(span!=null?"for 1 hour":"until you turn it back on")}?\n\nWindows may not enforce per-app blocks for every desktop app. Restart the app, then check it can no longer use the device. You can undo this here."))return;
                            try{AccessBlock.Block(a.Key,a.Cap,label,span);status.Text="Blocked "+label+".";}catch(Exception ex){status.Text="Not changed. "+ex.Message;}
                        }
                        await AccessReport();
                    });
                    state.Children.Add(b);
                }
                var who=Stacked(a.Name,a.Desktop?a.Key.Split('\\').Last().Replace('#','\\'):"Store app");
                string tip=odd?"A Windows helper or script host used this device. This can be normal (for example a Settings test), but check it if you did not expect it."
                    :night?"Used between midnight and 6 am.":"";
                return (new object[]{who,AccessBlock.CapName(a.Cap),Stacked(a.LastStart is {} t?t.ToString("ddd d MMM  HH:mm"):"—",length),state},odd||night?(Tone?)Tone.Warn:null,tip);
            })));
        Card("Local alert history",control:HistoryTable(["Time","Event","Application"],Reports.Read("AccessEvents").Take(60)));
    }

    /// <summary>Camera and microphone rows with their current state and a block or allow button.</summary>
    async Task AccessStateUpdate(List<AccessBlock.AppEntry>? apps=null)
    {
        var states=AccessBlock.Caps.Select(c=>(Cap:c,State:AccessBlock.State(c))).ToList();
        var blocks=AccessBlock.Blocks();
        apps??=await Task.Run(AccessBlock.Apps);
        var active=apps.Where(a=>a.LastStart!=null&&a.LastStop==null).Select(a=>a.Cap).ToHashSet();
        string signature=string.Join("|",states.Select(s=>s.Cap+s.State.Value))+string.Join("|",blocks.Select(b=>b.Key+b.UntilUtc))+string.Join(",",active);
        if(signature==accessSignature)return;
        accessSignature=signature;
        accessState.Children.Clear();
        var rows=states.Select(s=>{
            var (cap,state)=s;
            var block=blocks.FirstOrDefault(b=>b.Key==AccessBlock.CapKey(cap));
            var who=new DockPanel();
            var icon=new TextBlock{Text=CapGlyph(cap),FontSize=20,Margin=new Thickness(0,0,12,0),VerticalAlignment=VerticalAlignment.Center};
            icon.SetResourceReference(TextBlock.FontFamilyProperty,"IconFont");icon.SetResourceReference(TextBlock.ForegroundProperty,"AccentLightBrush");
            DockPanel.SetDock(icon,Dock.Left);who.Children.Add(icon);
            var name=new TextBlock{Text=AccessBlock.CapName(cap),FontSize=16,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center};
            name.SetResourceReference(TextBlock.ForegroundProperty,"TextBrush");who.Children.Add(name);
            var pills=new WrapPanel();
            pills.Children.Add(state.Blocked?StatePill(GlyphLock,"Blocked",Tone.Bad):StatePill(GlyphCheck,"Allowed",Tone.Good));
            if(state.Blocked&&block?.UntilUtc is {} until)pills.Children.Add(StatePill(GlyphClock,"until "+until.ToLocalTime().ToString("t"),Tone.Accent,11.5));
            else if(state.Blocked&&block!=null)pills.Children.Add(StatePill(GlyphLock,"until you turn it back on",Tone.Neutral,11.5));
            if(active.Contains(cap))pills.Children.Add(StatePill("\uE7F4","In use now",Tone.Warn,11.5));
            var details=new StackPanel();details.Children.Add(pills);
            foreach(var note in state.Overrides)details.Children.Add(Secondary(note));
            var act=new WrapPanel();
            string label=AccessBlock.CapName(cap).ToLowerInvariant();
            if(state.Blocked)
                ButtonFor(act,"Allow again",async ()=>{
                    if(!AskQuestion($"Allow apps to use the {label} again?\n\n"+(block!=null?"FusionDeck puts back the setting saved before the block.":"FusionDeck did not set this block. Windows will be set to allow apps.")))return;
                    try{AccessBlock.Unblock(AccessBlock.CapKey(cap),label+" for all apps");status.Text=$"The {label} is allowed again.";}catch(Exception ex){status.Text="Not changed. "+ex.Message;}
                    accessSignature="";await AccessStateUpdate();
                },"\uE785");
            else
                ButtonFor(act,"Block "+label,async ()=>{
                    var span=blockFor?.SelectedIndex==0?TimeSpan.FromHours(1):(TimeSpan?)null;
                    if(!AskQuestion($"Block the {label} for all apps {(span!=null?"for 1 hour":"until you turn it back on")}?\n\nApps that are using it now may keep access until they are restarted. You can allow it again here at any time."))return;
                    try{AccessBlock.Block(AccessBlock.CapKey(cap),cap,label+" for all apps",span);status.Text=$"The {label} is blocked"+(span!=null?$" until {DateTime.Now.AddHours(1):t}.":".");}
                    catch(Exception ex){status.Text="Not changed. "+ex.Message;}
                    accessSignature="";await AccessStateUpdate();
                },GlyphLock);
            return (new object[]{who,details,act},state.Blocked?(Tone?)Tone.Bad:active.Contains(cap)?Tone.Warn:null,"");
        });
        accessState.Children.Add(FlagTable(["Device","State","Action"],[28,44,28],rows));
    }

    static void Detach(FrameworkElement e){if(e.Parent is Panel p)p.Children.Remove(e);}
    void AccessLiveFill(List<AccessBlock.AppEntry> apps)
    {
        accessLive.Children.Clear();
        var active=apps.Where(a=>a.LastStart!=null&&a.LastStop==null).OrderByDescending(a=>a.LastStart).ToList();
        if(active.Count==0){accessLive.Children.Add(Secondary("No app is using the camera or microphone right now, according to Windows."));return;}
        accessLive.Children.Add(FlagTable(["Application","Device","Since"],[50,20,30],active.Select(a=>
            (new object[]{a.Name,StatePill(CapGlyph(a.Cap),AccessBlock.CapName(a.Cap),Tone.Warn,11.5),a.LastStart!.Value.ToString("ddd d MMM  HH:mm")},(Tone?)Tone.Warn,"Windows reports this app as using the device now."))));
    }
    /// <summary>The 5-second live tick: refreshes only the state rows and the "active now" list, so a drop-down
    /// choice or scroll position is not lost.</summary>
    async Task AccessLiveTick()
    {
        if(blockFor==null||(accessLive.Parent as FrameworkElement)?.Parent is not UIElement card||!body.Children.Contains(card)){await AccessReport();return;}
        var apps=await Task.Run(AccessBlock.Apps);
        AccessLiveFill(apps);
        await AccessStateUpdate(apps);
        status.Text="Last check   "+DateTime.Now.ToShortTimeString();
    }
}
