# FusionDeck 1.4.0

*Monitor. Optimize. Control.*

## 1.4.0 | Three dashboards

Exit the previous tray app, extract the full Windows x64 ZIP into a new folder and launch FusionDeck.exe. Check Settings > About for v1.4.0.

Choose a dashboard in the top bar. The choice is saved locally. On a tool page, the current tool stays open. Select Home to see the dashboard. Former Simple users start in Everyday and Advanced users in Expert.

- Everyday refreshes every two seconds and shows CPU load, memory, storage use, temperature and system health. Jump to power plans, startup apps, battery history or large files.
- Gaming prioritizes the frame rate, GPU load, temperature and CPU load. Start live FPS collects frame timing from supported games. Switch to your game to generate readings. The dashboard releases its counter when you leave. A separate FPS overlay or session recording can continue independently. Sessions, game history, FPS settings and app focus are available directly.
- Expert shows six charts, hardware details, recent activity and expanded diagnostics. Check the performance timeline, live app traffic, crash records and self-test. N/A means a fan reading is unavailable. A reported zero is shown as zero RPM.

Dashboard selection never changes your power plan, cooling profile or clock settings. Drag widgets to reorder them independently for each dashboard. Arrange restores the current order. Pinned shortcuts remain shared across dashboards.

## 1.3.1 | Dashboard profiles and diagnostics

- The profile card labels its source. ASUS presets appear when the firmware returns a known mode. Turbo requires AC power. Otherwise Windows modes are offered when supported. Windows efficiency and performance control the OS power overlay only. If the plan prevents a change, review Power plans. Games opens the profile editor. Changes require confirmation and a separate readback.
- Settings is a compact gear next to search. Advanced adds hardware details above larger charts and opens technical diagnostic details. Simple keeps the summary and smaller charts.
- Appearance previews a sample dashboard with the selected navigation, colors, layout and spacing. No power settings are applied by previewing a theme.
- Diagnose PC shows separate CPU, memory, storage and observed TCP results with aligned process readings. Use Run again during a slowdown.

## 1.3.0 | Navigation, live monitoring and recovery

- Exit the previous tray instance before launching. Settings > About should show v1.4.0.
- Sidebar icons have captions in both widths. In Appearance select Dense, Balanced or Spacious. Different palettes suggest different spacing, transparency and corners. Apply changes and reopen the app for navigation position changes.
- Hardware > Clock Limits has independent Restore CPU defaults (original saved plan values) and Restore GPU defaults (device defaults). A GPU clock cap can reduce performance. Driver support varies. A zero RPM report differs from unavailable telemetry. Stop heavy workloads if temperatures climb without cooling.
- Hardware > CPU Efficiency checks support, requests permission for a baseline and offers one optional minus-one-step trial. Save work first. The test requests a reset but a crash can prevent recovery. Leave the voltage curve unchanged if unsure.
- Windows Tweaks uses a single set of shortcuts. Fan controls are in Hardware. Driver selection switches have their own column.
- In Network > Live Traffic, start monitoring, then choose Compare processes to toggle multiple IDs. The graph follows one ID. Inspect recorded traffic by local time shows up to 64 process readings per sample. History is limited to the latest 1,200 monitored TCP samples. IDs can be reused.
- Large Files and Duplicate Files sort by file size. Enable automatic AC review on either page to scan the user folder once per app session, including while active. It pauses on battery. The separate weekly idle option remains available. No files are automatically deleted.
- Performance timeline shows a rolling 60-sample live view every two seconds while visible. The saved minute history is separate. Crash detective groups Windows records and suggests next steps. Event counts can include multiple records for a single incident. Change history includes guidance.

## 1.2.1 | Clock verification and layout

- Hardware > Clock Limits shows the active power plan, power source, requested speed, processor state range and turbo setting. Check speed samples Windows counters without changing the plan.
- If the clock exceeds a below-base request, optionally enable Also limit maximum processor state. FusionDeck estimates a percentage from the base speed, preserves a lower maximum and lowers the minimum when necessary. Apply requests confirmation for both AC and battery. A percentage cannot guarantee an exact clock. Undo all speed limits also resets GPU limits. For settings saved before 1.3.0, select the original plan before applying or undoing changes because older backups lack a plan ID.
- Wider sidebar, animated tool icons, Advanced captions and selected menu indicators. Right-click the gadget and choose Transparency to preview and apply a tint level.
- USB and other diagnostic reports now use aligned columns and wrapping.

## 1.2.0 | Icon navigation

Choose a category in the sidebar and click a large icon to open its tool. The back button returns to the category. Performance includes all 15 shortcuts on one screen at wide sizes. Narrow windows reflow into fewer columns. Use Tab and Enter for keyboard navigation. Turn off motion in Appearance to disable animated transitions. Settings uses the same icon layout. This private build keeps existing settings and vault locations.

## 1.1.1 | Focused views

Select a tool in Performance, Network, Device Control, Fans & Thermals or Settings. The selector shows an icon and a description. Switching tools leaves background work running. The shortcuts, search and dashboard links open the matching view directly. Under Performance, Gaming opens session recording and export. Game history and Battery history have separate charts.

## 1.1.0 | Previous changes

Exit the old tray app first. Extract the entire Windows x64 app ZIP to a new folder, run FusionDeck.exe and check Settings > About FusionDeck for 1.4.0. Settings and vault locations are shared across versions. Keep the previous folder for rollback. To return, exit from the tray and launch the older copy.

### What to try

1. Home now puts four direct links and the live readings above system health and power. Resize the window and try Power plans, Game history, Battery and App traffic. The background animation pauses briefly when maximizing.
2. On the gadget edge tab, pull the grip inward at least 56 display units and release. Drag mostly vertically to reposition it. Clicking the arrow still works.
3. In Performance, open Power plan and expand Create a custom or gaming plan. The Gaming preset fills the editor. Review CPU percentages and timeouts, then confirm creation. Activation requires a separate confirmation. To undo, activate your previous plan and remove the selected FusionDeck copy. Custom plans persist across application exit and reset.
4. Under Network, choose the background executable to slow down and optionally a priority executable. The new UDP option includes QUIC and is experimental. Try it only with a nonessential download. Stop the rule if latency rises. This limits selected applications and cannot guarantee a reserved share of the internet connection.
5. Check the browser extension pairing dialog and the Edge import page. If Edge redirects, use its Passwords menu. Any exported CSV contains readable passwords.

No automatic hardware tuning is enabled. CPU curve trials remain restricted to the supported board, CPU and runtime. Never use a successful simulated test as evidence that a particular offset is stable.

## 1.0.1 | Live indicators

Dashboard icons respond to activity when motion is enabled. In the gadget quick menu, choose Off, Border, Panel or Both under Load colors. Confirm the change to save it. Thermal warnings take priority.

## 1.0.0 | Aurora

FusionDeck starts a new version series after 2.52.0. Exit the previous copy from the tray, extract the app ZIP to its own folder and run FusionDeck.exe on Windows x64. Existing settings, local history and vault locations are reused. Re-pin the new executable if a shortcut still opens the previous build.

- Home brings health, power, CPU, GPU, memory and temperature together. Drag a metric to reorder it or use Arrange. Open Diagnose PC for a 10-second snapshot. Classic dashboard remains available.
- Use the grouped navigation or Ctrl+K. Select Everyday, Gaming or Expert in the top bar. Look under Hardware for CPU efficiency tuning. A stopped trial gives no stability verdict. Temperature and performance sampling now run concurrently with separate timeout messages.
- Open Appearance to preview 16 themes, accent colors, local photos, the Windows wallpaper or a slideshow. Adjust blur, transparency and motion. Apply changes saves your choices. Reopen the app for navigation changes. Theme exports omit personal wallpaper paths.
- Adaptive reduces ambient motion on battery and during demanding sessions. Minimal keeps brief transitions. Off disables the Aurora animation. Monitoring still refreshes.
- Wi-Fi permission guidance, grouped USB results and collapsible wake history replace long reports in the default view.

## Previous series | 2.52.0

Use Ctrl+K to find any tool below. The Dashboard remains the home page. The other six groups can be collapsed in the side menu.

| Group | Where to look | What it does |
| --- | --- | --- |
| Performance | Gaming profiles | Choose a running game and a power mode. Uses the same saved launch rules as Network. Enabling them can activate existing network rules. |
| Hardware | Device health | Battery wear and monthly capacity, cooling trends, storage reliability counters and USB connections. |
| Hardware | Sleep & power | Last wake, wake timers, current sleep blockers, overnight charge change, lid actions, hibernation, AC and battery sleep timers and charger history. |
| Network | Wi-Fi doctor | Signal, band, nearby channel counts and Windows disconnect events. The optional ten-ping test contacts your router and 1.1.1.1 after confirmation. |
| Maintenance | Apps & cleanup | WinGet updates, optional Store apps and DirectX, NVIDIA and AMD shader caches. |
| Privacy & Security | Access watch | Windows camera and microphone activity, recent use and optional tray alerts. |
| Insights | PC history | Performance timeline, startup chart, Windows startup warnings, crash reports and change history with supported Windows tweak undo. |

### Getting started

1. Exit the old version from the tray, extract the new ZIP and run FusionDeck.exe. Check version 1.4.0 under Settings.
2. Choose **Enable device history** from Performance timeline or a hardware history page to start collecting local readings. This is optional and shared across those pages. Keep FusionDeck running. Devices without sensors or accessible event logs show limited results.
3. Enable camera and microphone alerts separately in Access watch. Windows can omit apps or retain stale use records. No camera images, microphone audio or network payloads are recorded. App names may appear in tray notifications.
4. Use App updates to check the WinGet community source, tick exact packages, review versions and confirm installation. Requests use the installed Microsoft App Installer. WinGet may omit pinned, unrecognized or truncated entries. Agreements, unavailable versions and interactive installers can require manual attention. Save work and stay in FusionDeck during updates.
5. Built-in app removal is limited to six optional Microsoft Store apps in the current account. Each removal asks separately. Back up data first. A Store listing does not guarantee recovery. Shader cleanup requires a separate selection and review. Let games rebuild caches on their next launch.

### Reading the results

- Device history retains 1,440 one-minute samples and about 14 weeks of matched cooling data. Weekly comparisons need at least ten samples per week in the same load, temperature, AC and fan-mode bands. Room temperature, workloads and fan settings can change the result. No automatic stress testing or diagnosis of thermal paste.
- The overnight report compares available readings between 22:00 and 08:00 local time. It includes awake intervals. USB sampling every 20 seconds can miss brief events. Power management flags depend on Windows reporting. No per-port wattage is inferred.
- Battery capacity uses firmware reports and a monthly snapshot for up to 24 months. Battery replacement can affect trends. Wi-Fi advice uses English netsh fields where available. Location restrictions can prevent scanning. Nearby network counts do not establish congestion.
- Windows event logs may be unavailable or lack individual app timings. The boot chart uses Diagnostics-Performance events 100 and 101. Crash summaries are clues only. Undo applies to saved basic and advanced Windows preferences. Activity and history files remain local under %LocalAppData%\PCOptimizer. Pausing observation retains existing history.
- Changing lid actions or disabling hibernation can affect sleep safety, Fast Startup and disk space. Verify power behavior before putting a laptop in a bag. Automatic profiles reset stops the two new observers and keeps their local history. Reset does not reinstall removed apps, reverse installations or restore deleted files.

## Changelog for 2.51.0

Open Dashboard for all five additions. Automatic actions and history collection start off. Closing FusionDeck completely stops monitoring.

- **Why is my PC slow right now?** samples for ten seconds. It ranks visible applications by CPU time, working set, disk transfer where Windows provides per-process disk counters, and measured TCP traffic. General I/O includes network and device operations. Protected or short-lived processes can be missing. Network sampling temporarily enables TCP statistics on supported connections and excludes UDP and QUIC. The report shows available temperatures and the Windows power mode. It cannot identify the contents of a transfer.
- **Bag mode** requests Windows sleep once per lid closure after three consecutive readings at or above 85 degrees C, checked every five seconds. It needs Windows lid events and a readable CPU or thermal-zone sensor. This also applies when docked. A resume event triggers a tray message and an Activity Log entry. Windows can deny sleep, wake again or suspend the app. Shut the laptop down and verify it is off before packing it.
- **Quiet hours** uses local time, initially 22:00 to 07:00. On supported equipment it requests ASUS Silent mode, a temporary 60 Hz primary screen mode and Eco for an idle NVIDIA GPU. It skips conflicting utilities, custom fan control, existing automatic display or GPU rules, unsupported modes and unsafe conditions. A GPU sample cannot guarantee that every app has released the GPU. Save work first. Changes still under schedule control are restored at the end or on normal exit. Check the status line for deferred restoration. Restarting with an outstanding restore record preserves it for the next scheduled end.
- **Before & after** stores the last 40 comparisons locally in %LocalAppData%\PCOptimizer\impact.json. Enable it and wait ten seconds before optimizing. It compares three samples on each side of selected Activity Log events, including cleanup, power plans, fan settings, Windows tweaks and startup changes. History may include action names. This is an observational comparison around the log timestamp. Unlogged changes and changes during warm-up are missed. Overlapping tasks can affect the results. Temperatures are compared only if all samples on both sides are at or below 15% CPU load. Boot time needs a later boot recorded by Windows Diagnostics-Performance.
- **Mood ring** colors the gadget border from blue through green to red using the highest of CPU load, memory pressure and sensor heat. The existing hot warning takes priority. Toggle it in Dashboard or the gadget quick controls.

The source package includes ComfortTests. Run dotnet run --project ComfortTests on Windows with .NET 8 to check timing, sleep eligibility, restore and overrides against simulated hardware. The test never starts the power listener or sends a sleep request.

## Changelog for 2.50.0

Fans & Thermals > Undervolt check adds a temporary all-core curve trial for ASUS TUF A15 FA506QM with Ryzen 9 5900HX. Hardware behavior remains unverified. Other models retain the manual comparison.

1. Save your work, connect AC, restore a known zero curve and close other tuners. Skip this feature if the starting offset is unknown. Instability can cause crashes and data loss.
2. Choose Check support. With permission, FusionDeck downloads a pinned RyzenSMU module into memory from G-Helper on GitHub. It requires the supported installed PawnIO runtime and verifies both SHA-256 digests. No driver is installed. An accessible interface does not guarantee firmware support.
3. Record a 60-second baseline, then allow the CPU to cool below 75 degrees C. Keep fan and power settings identical. Choose -1 to -5 curve steps and confirm Test offset. These units are not millivolts. Each run ramps from 20% to full target load over 40 seconds. The trial stops on a sampled temperature of 90 degrees C, loss of temperature data or AC, or cancellation. Compare peak temperature, average clock and load. A completed test cannot establish stability.
4. Stop / reset to zero ends a trial early. FusionDeck also requests zero at test end, on exit and during thermal reset, with an in-process 75-second watchdog. Firmware acknowledgement cannot verify live voltage. The previous offset cannot be read or restored. No offset persists in FusionDeck settings. If reset fails or the process crashes, restart Windows and verify the configuration before further tuning.

## Changelog for 2.49.1

Pulse is the default icon for the executable, window, tray, new shortcuts and packaged browser extension. The optional Prism icon changes a Windows shortcut only. No settings or vault files need to change.

### Use Prism for a desktop shortcut

Extract the complete app ZIP to a permanent folder. Create a shortcut in Settings. Right-click the shortcut, choose Properties > Shortcut > Change Icon > Browse, select Icons/Prism.ico and confirm. Choose Icons/Pulse.ico to switch back. Recreate older shortcuts if Windows shows the previous icon.

## Changelog for 2.49.0

PC Optimizer is now **FusionDeck**. The executable, dashboard branding, tray, gadget, dialogs and browser extension use the new name. This update keeps the existing settings folder, vault format, backup folder names and internal identifiers. The source projects still use PCOptimizer for compatibility.

## Upgrade from PC Optimizer

1. Exit the previous app from the tray. Keep the old folder until you verify the upgrade.
2. Extract the entire FusionDeck app ZIP to a permanent folder. Launch FusionDeck.exe and check Settings > About FusionDeck. The Windows x64 build is self-contained and unsigned. Only approve elevation if you trust the source.
3. Recreate any desktop shortcut from Settings. Check startup, Explorer commands and firewall rules tied to the old path. Existing browser extensions may still show the old name. To refresh the branding, run Passwords > Browser extension > Set up and reload the extension in your browser.
4. Keep the PCOptimizer data folder and PC Optimizer Backups folder. Do not reset or recreate your vault for the rename.

## Changelog for 2.48.2

- CPU and memory charts show up to 40 recent readings from the existing dashboard monitor. Leaving the page clears the visible history on return.
- The gauge panel scales down on narrow windows. Quick actions reflow, shortcuts scroll with the page, and the scan report stays accessible.
- Selecting a sidebar item briefly animates its icon when motion is enabled.

## Changelog for 2.48.1

- Performance > Windows tweaks now handles notification banners and game recording audio. Under Advanced controls, select an executable for a GPU preference, configure windowed game optimizations or choose recording quality. Changes require confirmation. Restart affected games or sign out if needed. Windows may ignore stored preferences depending on the device and build.
- Four optional policies affect every account on supported Windows Pro, Education and Enterprise PCs. Restrict background apps, pause indexing on battery, cap background Delivery Optimization downloads, or suspend Storage Sense. Existing policies are read-only. Undo removes the restriction you applied. Restoring Storage Sense may resume cleanup under the prior retention rules. Use these options only on a PC you manage.
- Live app traffic keeps your chosen process through sampling gaps and includes its data in the 64-process history limit. Top 8 changes the live list only. Monitoring collects eligible TCP traffic without requiring WinDivert. The optional driver is needed for pacing other applications' downloads.
- The CPU test now handles cancellation during startup, sensor timeouts and interrupted tests. Incomplete or low-load tests cannot replace a comparison baseline. Gradual mode remains the default.
- Additional section icons distinguish recording, storage, notification, traffic and advanced controls.

## Changelog for 2.48.0

- Live app traffic shows the selected process in the graph and bars by default. Top 8 shows the busiest processes while keeping the graph on the selection. The monitor still collects all eligible processes.
- CPU stress tests default to a 40-second ramp from 20% worker duty to full load. Immediate mode remains available. Compare runs using the same mode and duration.
- Windows tweaks has in-app shortcuts for transparency, taskbar motion, Game Mode, background recording, startup apps and power mode. Advanced options are clearly separated.
- Added section icons and a clearer explanation of the optional download driver.

## Changelog for 2.47.4

- Automatic duplicate scans close the file before each hash checkpoint. On resume they skip files whose length or UTC modification time changed. Manual scans continue reading from a single open stream.

## Changelog for 2.47.3

- Automatic file review pauses on activity or loss of AC power. Every 15 seconds it checks whether the PC is on AC and idle for two minutes. It resumes in memory, preserving completed work and partial hashes. Closing to the tray keeps progress. Stop, disabling automatic review or exiting cancels the affected work. Only two successful scans advance the weekly timestamp.

## Changelog for 2.47.2

- Weekly file review records completion only after both automatic scans succeed. After activity or loss of AC power, the scheduler checks every 15 seconds and retries when the PC is idle on AC again.

## Changelog for 2.47.1

- A second launch hands off to the running instance if access to the release marker or mutex is denied.
- Automatic file review waits at least ten minutes after launch, requires AC power and two idle minutes, and stops on input, loss of AC or exit.
- App bandwidth lists active upload caps and allows individual removal. Exit and the next primary startup clear only FusionDeck upload policies, with a five-second cleanup timeout.
- Reset everything previews and restores Windows tweaks, removes upload caps, stops download limits, disables automatic profiles and ends App focus. Saved profiles remain available. Reset leaves the vault, recovery settings, registered email and app lock untouched.

## Optional features

In Network > App bandwidth select Set up download control. After confirmation the app downloads WinDivert 2.2.2-A, verifies the archive, DLL and driver using pinned SHA-256 values and stores the two components and license under Program Files. Windows loads the signed driver when a rule first matches a connection. The helper DLL is unsigned. If Windows blocks the driver, leave security protections enabled. Avoid combining with other traffic filters or anti-cheat software.

Choose the background executable that receives the data, set 1 to 1000 Mbps, then Start limit. To activate only during gaming or streaming, choose the priority executable before starting. Always limit clears that condition for the next rule. Each rule shares one rate across up to 32 matching established TCP connections for that path. Stop ends a rule. Closing to tray keeps rules running until Exit. Remove any old limits in previously used utilities separately.

Execution is best effort. Connections are checked once per second. Initial data, brief transfers, loopback and extra connections can bypass the cap. UDP and QUIC are excluded unless enabled. Up to 32 unshared UDP port and address-family pairs above port 1023 are sampled per app. Reassigned ports may briefly match stale rules. UDP pacing can cause packet loss and does not control how fast a remote endpoint transmits. Pacing incoming TCP data relies on the sender responding to backpressure. A busy queue may cause retransmissions. There is no guaranteed bandwidth reservation. Existing upload controls use Windows QoS independently.

Device Control > Keyboard effects offers interactive OpenRGB setup on request. The MSI is unsigned and checked against its pinned SHA-256 digest.

## Getting started

- Exit the previous version from its tray menu. Extract the ZIP to a permanent folder. Launch FusionDeck.exe and confirm v1.4.0 in Settings > About FusionDeck. Create desktop shortcut uses the app icon stored separately for this version. Older pinned shortcuts may still open an earlier build.
- Settings > General offers weekly file review, off by default. Existing saved choices are retained. Large files and Duplicate files share a below-normal worker. Manual scans remain available. Results stay in memory and no files are removed automatically.
- In Fans & Thermals > Undervolt check, Refresh profiles reads only the saved G-Helper CPU offset fields (the profile check depends on G-Helper having created its local configuration file). Refreshing profiles never applies a setting or confirms the live offset. The separate experimental trial below can change the CPU curve. CPU stress testing requires an explicit confirmation and temperature readings. The first complete run sets a baseline for this view. A repeat run of the same duration shows differences in measured temperature and estimated clock. Use matching load and power conditions. A short test cannot establish stability.
- Windows tweaks includes eight user preferences and seven advanced controls. Review the description and scope before confirming. Undo restores a saved preference. Restore all includes the advanced controls.
- Driver status Up to date refers to applicable updates offered by the checked catalogs. Update held, Manual update, Check incomplete and Version unknown are separate states.


## File review and navigation

- Disk & Tools shows each background job and its results. Use Stop to cancel a queued or running scan. Select a drive, All fixed drives or a folder and press Scan to replace results for that tab. Switching tabs does not cancel scans. Offline cloud placeholders, links, system files and inaccessible directories can be skipped.
- Compare full paths and modification dates. Identical contents do not establish which location you need. No copy is preselected. AppData, executable and common dependency files are protected here. Reviewable hides protected-only sets. Search keeps matching groups together. Statistics opens a separate view. Back to files restores the list.
- Mark only unneeded copies. A second review lists all marked paths, including filtered rows. Before recycling, duplicate contents are checked against a remaining copy. Large files are checked for size and modification time. Files in the Recycle Bin still take space.
- Performance shortcuts stay visible while scrolling. The dashboard, sidebar and Settings show this release number.


## Changes and validation

- System Info > Driver updates > Check my drivers checks Windows Update and applicable ASUS and NVIDIA catalogs. Only installable packages and device problems appear by default. Show all devices reveals inventory. The old web search and manufacturer buttons have been removed. Age alone does not indicate an update. Extensions are separate and optional. An incomplete check does not imply that all drivers are current.
- Select packages and choose Interactive or Silent. Review the confirmation and warnings. Both modes request a restore point. Interactive allows vendor setup windows, while Windows Update may still run without prompts. Silent uses Windows Update quiet mode or vendor arguments. Check again after installation and restart if requested.
- Performance > Session reports stores up to 2,880 battery samples at 15-minute intervals while running and 100 recorded process summaries in local text files in %LOCALAPPDATA%\PCOptimizer. Record gameplay, play, then Stop and save. FPS is sampled once per second. Export history includes saved sessions and battery data.
- The dashboard includes shortcuts to the new features. Settings > About FusionDeck shows the running version and executable path. Exit an older copy from the notification area before starting the new version.
- Windows tweaks uses short names for the selected setting. Power plan preselects the plan Windows marks active when you enter Performance or refresh. Selecting a different plan only previews your choice until Activate selected. Windows power mode is a separate setting.
- Performance > Battery history shows charge and health over the last day, week or month and exports all recorded trend data as CSV. Game history charts up to the last 1,800 recorded FPS samples per saved process. Charts use sample order and omit time when the app was closed.
- Network > Live app traffic > Start monitor records established IPv4 and IPv6 TCP connections. Brief connections, UDP and QUIC are excluded. The chart uses up to 1,200 samples with the top 64 processes per sample, identified by name and PID. Live bars follow the selection or show up to eight active processes. Leaving Network stops monitoring. Clear history removes the local record.
- Device Control > Keyboard effects offers direct ASUS TUF lighting if the firmware reports support. The temporary lighting command does not save a boot preset. Supported modes vary. OpenRGB in Program Files\OpenRGB is a separate option. Use one lighting controller at a time.
- Device Control > Manufacturer controls detects Lenovo AdaptiveThermalManagementAC, HP Fan Always on while on AC Power or Dell thermal management via Dell Command Configure. Only recognized values are offered. Firmware changes require confirmation and can persist after reboot. Close other BIOS tools first. No firmware password is stored. Other controls vary by laptop.
- Build from the project directory with .NET 8 SDK using dotnet publish PCOptimizer.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true


## License

FusionDeck is licensed under GNU GPL version 3 or later. See LICENSE and THIRD-PARTY-NOTICES.md. Optional tools retain their own licenses.

## Default hotkeys (change them in Settings)

| Hotkey | Action |

|---|---|

| Ctrl+Alt+G | Show / hide the gadget |

| Ctrl+Alt+O | Open FusionDeck |

| Ctrl+Alt+Shift+V | Show / hide the **Vault** menu entry (hiding also locks it) |

| Ctrl+Alt+T | Gadget **click-through** on/off (clicks pass through the gadget to the window behind) |



## The vault and reinstalling Windows

- **Where it lives:** when you create the vault, it suggests the drive other than C: with the most free space, e.g. `D:\PCOptimizerVault\` (a `vault.key` file plus one `.pcx` file per hidden file). Back up your vault and recovery key separately before reinstalling Windows. Reinstallation can erase any selected partition. You can change the location (**Move vault…**) at any time.

- **Backups:** **Vault → Backups…** – see "New in 2.14" below. They protect you if the disk fails.

- **After reinstalling Windows:** install FusionDeck → Vault → **Find my vault** (scans all drives, USB sticks and synced cloud folders for vaults and backups) or **Restore from a cloud backup…** → unlock with your **password or recovery key**.

  Nothing about unlocking depends on the old Windows. After the first unlock, the app offers to switch email recovery back on.

  Re-enter your Gmail App Password in Settings; it is stored per Windows install, and the App Password itself stays valid in your Google account.



## Setting up the vault with email recovery

1. **Settings → Registered email.** For Gmail: turn on 2-Step Verification, create an App Password at myaccount.google.com/apppasswords, paste it in, Save, then **Send test email**.

2. **Vault → Create vault.** Choose a password. You get a **recovery key**, which is also emailed to you. Write it down, and/or use **Save recovery key…** to put it in a text file on a USB stick (not the same drive as the vault).

3. Press **Ctrl+Alt+Shift+V** to hide the Vault menu. Press it again to bring it back.

4. Forgot the password? Choose **Vault → Forgot password?** and enter the recovery key, or have it emailed.

   Forgot the hotkeys? Choose **Settings → Email me my recovery details**, or open the app from the tray icon.



## Fans & Thermals: what each laptop needs

- **ASUS:** the "ASUS System Control Interface" driver, which is normally already installed. If the page says it's missing, get it from asus.com/support → your model → Driver & Tools. Armoury Crate is not needed; close it if it's running so the two apps don't fight.

- **Dell Latitude:** manual fan speed is **not possible**, because Dell's BIOS doesn't allow it. Thermal modes need the free **Dell Command | Configure** (dell.com/support → your model → Systems Management). If a BIOS admin password is set, type it in the box when applying.

- **Fan-curve safety:** before anything reaches the BIOS, temperatures must rise and fan speeds can't drop as it gets hotter. Minimums apply: ≥40 % at 70 °C, ≥60 % at 80 °C, 100 % at 90 °C+, and the last point ≥80 %. The laptop's own overheat protection always stays active.



## Safety rules

- The cleaner never follows junctions, skips temp files changed in the last 24 h, and leaves locked files alone.

- The vault deletes an original only **after** its encrypted copy has been decrypted again and checked byte-for-byte.

  System folders, whole drives and your whole user folder can't be hidden.

- Core Windows networking (svchost, System, lsass…) can't be blocked.

- There is no registry cleaner, "RAM booster" or Prefetch wipe.



## Power plans on Modern Standby laptops

Many recent laptops (including the ASUS TUF A15) use "Modern Standby". There Windows only offers the Balanced plan and refuses High / Ultimate Performance.

**Unlock High / Ultimate plans** now shows Windows' real answer. If Windows refuses, it creates **High performance (PC Optimizer)**: a copy of Balanced that keeps the CPU at full speed when plugged in. Battery settings are unchanged, and **Remove FusionDeck plan** deletes it again.

The biggest gain on these laptops comes from **Windows power mode: Best performance** plus **ASUS Turbo**. Both are on the Performance page.



## ASUS fan control method (Fans & Thermals)

- **Modes only:** Silent, Balanced or Turbo, and the BIOS runs the fans. The curve editor is hidden. This is the default on the FA506Q…, whose BIOS is reported to ignore custom curves.

- **BIOS fan curve:** your curve is written to the BIOS. It works on models whose BIOS accepts it.

- **Direct control (experimental):** FusionDeck sets each fan's speed every second from your curve. It uses ASUS's own `AsusWinIO64.dll`, the one MyASUS uses for its fan test.

  - The DLL is **not included** with FusionDeck. It's loaded from where ASUS installed it; if it isn't found, the app says so and the option stays greyed out.

  - It's only offered after a read-only check works (fans and temperature readable).

  - **Safety:**

    - Speeds never go below the curve minimums, and fans run at 100 % from 95 °C.

    - Fans go back to automatic (BIOS) when FusionDeck closes or crashes, when the PC sleeps or signs out, or if the temperature can't be read for 3 seconds.

    - A small watchdog process does the same if FusionDeck is force-killed.

  - **Driver version:** "ASUS System Control Interface" V3.1.41.0 is reported to break this method, while V3.1.38.0 works. The Self-test shows your version.

  - **Don't run other utilities with fan control at the same time.**



