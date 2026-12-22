namespace PCOptimizer.Helpers;

/// <summary>
/// Plain words for every page and tool: one line under the title (header band) and a few "Good to know" tips
/// for the side column. Names are the tool names from the menus, the page titles and the in-page choices.
/// </summary>
internal static class ToolText
{
    internal record Text(string Description,string[] Tips);
    static Text T(string d,params string[] tips)=>new(d,tips);

    static readonly Dictionary<string,Text> All=new(StringComparer.OrdinalIgnoreCase)
    {
        // sections
        ["Performance"]=T("Make the PC faster: power plans, start-up apps, memory and Windows tweaks.","Every change asks first.","Start-up apps make the biggest difference to how fast Windows is ready."),
        ["Cooling"]=T("Keep the laptop cool and quiet: fan presets, your own fan curve, a temperature limit and a tested undervolt.","Switching fan mode always asks first.","Keeping the temperature guard on is recommended."),
        ["Gaming"]=T("Per-game settings, a frame counter and saved game sessions.","A game profile switches mode when the game starts and back when it closes."),
        ["Battery & Power"]=T("Charge limit, battery health, sleep and what wakes the PC.","An 80 % charge limit is kinder to a battery that mostly stays plugged in."),
        ["Maintenance"]=T("Free space and tidy up: junk files, apps you don't use, big and duplicate files.","You see the list and are asked before anything is removed.","The Junk cleaner deletes for good – it does not use the Recycle Bin."),
        ["Security & Privacy"]=T("Who may use the internet, what Windows collects, and your encrypted vault and passwords.","Every switch shows what it changes and can be turned back."),
        ["Network"]=T("Internet speed, Wi-Fi problems, DNS, VPNs and Tor.","Quick fixes only reset network settings Windows itself would reset."),
        ["Hardware"]=T("What's inside this PC, its drivers, screen, keyboard and device health.","Driver updates only come from Windows Update or the maker's own site."),
        ["Reports"]=T("Your PC's history: performance timeline, boot times, crashes and everything FusionDeck changed."),
        ["Insights"]=T("Things FusionDeck noticed on this PC, with the readings behind each one."),
        // Performance
        ["Power plan"]=T("Choose how the PC balances speed, heat and battery.","Balanced is right for most work.","Best performance uses more power and makes more heat."),
        ["CPU power limits"]=T("How many watts the processor may use.","Lower limits mean less heat and noise, a little less speed."),
        ["Speed limits"]=T("Cap CPU and GPU clock speed.","Turning boost off keeps the laptop much cooler for light work."),
        ["CPU & GPU speed limits"]=T("Cap CPU and GPU clock speed.","Turning boost off keeps the laptop much cooler for light work."),
        ["CPU undervolt"]=T("Less voltage for the same speed: less heat. Each value is tested before it's kept.","If the PC is unstable, FusionDeck goes back to the last safe value.","A restart undoes an untested value."),
        ["CPU efficiency tuning"]=T("Less voltage for the same speed: less heat. Each value is tested before it's kept.","If the PC is unstable, FusionDeck goes back to the last safe value."),
        ["Memory usage"]=T("Which apps use the most memory right now.","Closing an app frees its memory; FusionDeck never empties memory by force."),
        ["Top memory users"]=T("Which apps use the most memory right now.","Closing an app frees its memory; FusionDeck never empties memory by force."),
        ["Windows tweaks"]=T("Small Windows settings that make it feel quicker.","Each tweak shows what it changes and can be switched back."),
        ["Startup apps"]=T("Apps that open by themselves when Windows starts.","Turning one off never uninstalls it.","Turn on the start-up watch to hear when a new app adds itself."),
        ["Disk & Tools"]=T("Remove programs, find big and duplicate files, and tidy your drives.","Uninstall runs the program's own uninstaller, the same as Windows Settings.","Files you remove go to the Recycle Bin unless the page says otherwise."),
        ["Startup services"]=T("Background parts of Windows and apps that start automatically.","Services Windows or your laptop need are kept as they are.","Only change one if you know what it does."),
        ["System Restore"]=T("Restore points let Windows go back to an earlier state.","FusionDeck makes one before big changes when Windows allows it."),
        // Cooling
        ["Live sensors"]=T("CPU, GPU and fan readings, every second.","Laptop CPUs often sit at 50–65 °C at light load – that's normal."),
        ["Hardware overview"]=T("CPU, GPU and fan readings, every second.","Laptop CPUs often sit at 50–65 °C at light load – that's normal."),
        ["Fan mode"]=T("Pick how hard the fan works. The laptop does the rest.","Turbo only works on the charger; on battery the laptop drops back to Balanced.","Want your own speeds? Use Fan curve.","Switching mode always asks first."),
        ["Fan control"]=T("Who drives the fans: the laptop's own presets, its BIOS curve or FusionDeck.","Direct control only runs while FusionDeck runs; the laptop takes over when it closes."),
        ["Fan control method"]=T("Who drives the fans: the laptop's own presets, its BIOS curve or FusionDeck.","Direct control only runs while FusionDeck runs; the laptop takes over when it closes."),
        ["Fan curve"]=T("Your own fan speed for each temperature.","FusionDeck keeps a safe minimum: at least 60 % from 80 °C and full speed from 90 °C, whatever the curve says."),
        ["Temperature limit"]=T("Lowers CPU power above a temperature you choose.","Above the trigger it switches CPU boost off and lowers power until the CPU cools.","Turning it off asks first; keeping it on is recommended."),
        ["Temperature threshold"]=T("Lowers CPU power above a temperature you choose.","Above the trigger it switches CPU boost off and lowers power until the CPU cools.","Turning it off asks first; keeping it on is recommended."),
        ["Stress test"]=T("Loads the CPU to check that cooling holds up.","It stops by itself if the CPU gets too hot.","Close games and heavy apps first."),
        ["CPU stress test"]=T("Loads the CPU to check that cooling holds up.","It stops by itself if the CPU gets too hot."),
        ["Cooling health"]=T("Dust and fan-wear check from past readings.","Needs a few weeks of PC history to compare."),
        // Gaming
        ["Game profiles"]=T("Each game gets its own mode, and FusionDeck switches when it starts.","Everything goes back when the game closes."),
        ["Smart gaming mode"]=T("Each game gets its own mode, and FusionDeck switches when it starts.","Everything goes back when the game closes."),
        ["Game FPS"]=T("A frame counter for the game in front.","It reads Windows' own frame timing; no game files are touched."),
        ["Game history"]=T("Saved frame-rate charts from past game sessions."),
        ["Session reports"]=T("Record a session and export it.","Recording stops when you close the game."),
        // Battery
        ["Battery controls"]=T("Charge limit and battery settings.","80 % is kinder to a battery that mostly stays plugged in."),
        ["Battery health"]=T("How much your battery holds now compared with new.","Below about 80 % you'll notice shorter battery life."),
        ["Battery history"]=T("Charge and capacity over time."),
        ["Shutdown timer"]=T("Shut down, restart or sleep at a time you choose.","You can cancel any time before it runs."),
        ["What woke my PC?"]=T("Why the PC woke up by itself.","Devices allowed to wake the PC are listed with a switch."),
        ["Sleep options"]=T("How and when the PC sleeps."),
        ["Charger detective"]=T("Checks the charger and how fast it charges."),
        // Hardware
        ["System report"]=T("Everything inside this PC, in plain words.","Copy or save it when someone asks what PC you have."),
        ["Full report"]=T("Everything inside this PC, in plain words.","Copy or save it when someone asks what PC you have."),
        ["GPU mode"]=T("Choose when the graphics card is used.","Eco saves battery; changing mode may need a restart."),
        ["Display"]=T("Refresh rate and screen settings.","60 Hz on battery saves power; 144 Hz feels smoother."),
        ["Screen"]=T("Refresh rate and screen settings.","60 Hz on battery saves power; 144 Hz feels smoother."),
        ["Keyboard light"]=T("Keyboard backlight brightness."),
        ["RGB effects"]=T("Keyboard colours and patterns."),
        ["Firmware"]=T("The laptop maker's own controls and their versions."),
        ["Driver updates"]=T("Checks for newer drivers.","Only from Windows Update or the maker's own site."),
        ["Compatibility"]=T("Which FusionDeck features work on this PC."),
        ["SSD health"]=T("Drive wear and health from the drive's own report."),
        ["USB monitor"]=T("USB devices as they connect and disconnect."),
        // Network
        ["Live traffic"]=T("Which apps use the internet right now."),
        ["Live connections"]=T("Where your apps are connected right now."),
        ["Connection log"]=T("Past connections, with countries."),
        ["App bandwidth"]=T("Upload and download limits per app."),
        ["Downloads"]=T("Download with a speed limit so other apps stay fast."),
        ["App focus"]=T("Give one app priority on the network."),
        ["Network repair"]=T("Fixes for a connection that stopped working.","Each fix says what it resets before it runs."),
        ["Quick fixes"]=T("Fixes for a connection that stopped working.","Each fix says what it resets before it runs."),
        ["Ping & jitter"]=T("How quick and steady your connection is.","Under 50 ms ping is good for games."),
        ["DNS switcher"]=T("Compare DNS providers and pick a faster one."),
        ["Tor"]=T("Route traffic through the Tor network."),
        ["WireGuard"]=T("Your WireGuard VPN tunnels."),
        ["Psiphon"]=T("Psiphon connection controls."),
        ["Windows VPN"]=T("VPNs saved in Windows."),
        ["Wi-Fi doctor"]=T("Finds why Wi-Fi is slow or drops."),
        ["Bluetooth diagnostics"]=T("Finds why Bluetooth devices drop or stutter."),
        // Maintenance
        ["Junk cleaner"]=T("Only files that are safe to remove are listed – nothing personal.","You'll see the list once more before anything is deleted.","Browser caches are cleaned without signing you out."),
        ["Uninstaller"]=T("Remove apps you don't use – and the leftovers they leave behind.","Leftovers are shown after the app's own uninstaller finishes; you pick what goes."),
        ["Large files"]=T("See what fills your drive.","Nothing is deleted until you choose and confirm."),
        ["Duplicate files"]=T("Files that are exact copies of each other.","Contents are compared, not just names."),
        ["Optimize drives"]=T("Windows' own drive maintenance (TRIM for SSDs).","SSDs are never defragmented."),
        ["Right-click menu"]=T("Tidy the right-click menu in File Explorer.","Hidden entries can be shown again."),
        ["App updates"]=T("Apps that have a newer version."),
        ["Built-in apps"]=T("Apps that came with Windows."),
        ["Shader caches"]=T("Game shader caches; games rebuild them when needed."),
        // Security & Privacy
        ["Privacy eraser"]=T("Traces apps leave on this PC, like recent-file lists.","You see the list first."),
        ["Privacy switches"]=T("What Windows and apps may collect. Each switch shows what it changes.","All switches are normal Windows settings – you can change them back here."),
        ["File shredder"]=T("Delete files so they can't be recovered.","This can't be undone – the file is gone for good."),
        ["Password generator"]=T("Create strong passwords."),
        ["App firewall"]=T("Choose which apps may use the internet. New apps ask first.","Windows Update and Defender are never blocked."),
        ["Windows apps"]=T("Internet access for Windows' own apps."),
        ["Camera & microphone"]=T("Which apps used the camera or microphone, and when."),
        ["Vault"]=T("Encrypted storage for private files."),
        ["Passwords"]=T("Your passwords, encrypted on this PC."),
        // Reports
        ["Performance timeline"]=T("CPU, memory, temperature and fan over the last day."),
        ["Boot tracker"]=T("How long each start took."),
        ["Crash detective"]=T("Why apps or Windows crashed, in plain words."),
        ["Crash analysis"]=T("Why apps or Windows crashed, in plain words."),
        ["Change history"]=T("What changed on this PC and when."),
        ["Activity log"]=T("Everything FusionDeck has changed, with times."),
        ["Self-test"]=T("Checks that every part of FusionDeck works on this PC."),
        ["Performance comparison"]=T("CPU and memory before and after a change."),
        ["CPU and RAM before and after"]=T("CPU and memory before and after a change."),
        // other pages
        ["Settings"]=T("Look, gadget, hotkeys, app lock and more."),
        ["Appearance"]=T("Colours, background and how the menu looks."),
    };

    internal static Text? For(string? name)=>name!=null&&All.TryGetValue(name,out var t)?t:null;
}
