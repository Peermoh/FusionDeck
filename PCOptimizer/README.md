# FusionDeck 2.49.1

*Monitor. Optimize. Control.*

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

Execution is best effort. Connections are checked once per second. Initial data, brief transfers, UDP, QUIC, loopback and extra connections are outside the cap. Pacing incoming TCP data relies on the sender responding to backpressure. A busy queue may cause retransmissions. There is no guaranteed bandwidth reservation. Existing upload controls use Windows QoS independently.

Device Control > Keyboard effects offers interactive OpenRGB setup on request. The MSI is unsigned and checked against its pinned SHA-256 digest.

## Getting started

- Exit the previous version from its tray menu. Extract the ZIP to a permanent folder. Launch FusionDeck.exe and confirm v2.49.1 in Settings > About FusionDeck. Create desktop shortcut uses the app icon stored separately for this version. Older pinned shortcuts may still open an earlier build.
- Settings > General offers weekly file review, off by default. Existing saved choices are retained. Large files and Duplicate files share a below-normal worker. Manual scans remain available. Results stay in memory and no files are removed automatically.
- In Fans & Thermals > Undervolt check, Refresh profiles reads only the saved G-Helper CPU offset fields (the profile check depends on G-Helper having created its local configuration file). The tool does not change voltage, launch another tuning utility or verify a live offset. CPU stress testing requires an explicit confirmation and temperature readings. The first complete run sets a baseline for this view. A repeat run of the same duration shows differences in measured temperature and estimated clock. Use matching load and power conditions. A short test cannot establish stability.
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


