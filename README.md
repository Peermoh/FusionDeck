<p align="center"><img src="docs/icon.png" alt="" width="88"></p>

# FusionDeck

**Source on main · 1.4.0** — [Everyday, Gaming and Expert dashboards](PCOptimizer/README.md). The installation steps and checksum below refer to the earlier 2.49.1 package. To try 1.4.0, [build from source](#build-from-source).

**Review duplicate files, track battery health and see which apps use your connection on Windows.** FusionDeck brings these tools into one desktop app, with a small monitoring gadget for when you want the main window out of the way.

[Download for Windows x64](https://github.com/Peermoh/FusionDeck/releases/latest) · [Install](#install-on-windows) · [Build from source](#build-from-source) · [Report a bug](https://github.com/Peermoh/FusionDeck/issues/new/choose)

## 📸 Screenshot tour

These screenshots use sample readings and files. Available sensors and controls depend on your PC.

### 🩺 Dashboard

Check CPU load and temperature together. If the health score needs attention, choose **View report** to see what Smart Scan found before making changes.

![Dashboard with CPU load, system health and temperature gauges above CPU and memory charts](docs/dashboard.png)

<details>
<summary>🌐 <strong>Live app traffic</strong> · Which app is using my connection?</summary>

Open **Network → Live app traffic** and start the monitor. The graph follows the process you select. **Top 8 active processes** compares live speeds below it without switching the graph. The monitor samples TCP connections and can miss short transfers, UDP and QUIC.

![Download and upload speeds for a sample browser process, with live speeds for three apps](docs/traffic.png)

</details>

<details>
<summary>🎮 <strong>Game history</strong> and 🔋 <strong>Battery history</strong> · How does performance change over time?</summary>

In **Performance → Game history**, pick a recorded session to spot drops in frames per second. Under **Battery history**, the blue line shows charge and the orange line shows estimated battery health. Choose **Export CSV** to compare readings in a spreadsheet.

![Frame rate over a sample gaming session and seven days of battery charge and health readings](docs/history.png)

</details>

<details>
<summary>⚙️ <strong>Windows tweaks</strong> · What will a setting change?</summary>

Open **Performance → Windows tweaks** and choose a setting to read its current value and trade-offs. For example, **Game Mode** changes how Windows prioritizes a recognized game. **Undo** restores the saved preference after a change.

![Windows tweaks with Game Mode selected and per-app graphics preferences below](docs/tweaks.png)

</details>

<details>
<summary>📂 <strong>Duplicate files</strong> · Which copy should I keep?</summary>

Open **Disk & Tools → Duplicate files**. Compare the folder paths and dates in each group. Every file starts marked **Keep**. Use **Show in folder** before marking an extra copy for removal.

![Duplicate review with sample files grouped by matching contents and each copy marked Keep](docs/duplicate-review.png)

</details>

## Upgrading from PC Optimizer

Exit the old version from the tray before launching FusionDeck. Keep your existing PCOptimizer data folder and PC Optimizer Backups folder. You can recreate desktop shortcuts in Settings. The project paths retain their original names.

## Install on Windows

1. Open [Releases](https://github.com/Peermoh/FusionDeck/releases). Under **Assets**, download **FusionDeck-2.49.1-app.zip** for 64-bit Intel or AMD Windows. The source archives are for developers.
2. Verify the ZIP before opening it. In PowerShell, from your download folder, run the command below and compare the result with the published hash.
3. Right-click the ZIP, select **Extract All** and choose a permanent folder. The app includes its .NET runtime.
4. Open **FusionDeck.exe**. It requests administrator access for system controls. **This build is unsigned.** Only proceed if you trust the source. If Windows blocks it, leave protections enabled.
5. Check **Settings → About FusionDeck** for version **2.49.1** and the running file path. You can create a desktop shortcut there.

```powershell
Get-FileHash -Algorithm SHA256 .\FusionDeck-2.49.1-app.zip
```

Expected SHA-256 for the 2.49.1 app ZIP

```text
e28b5203b4b7a81d6fd3973142195fc2576e6065bd5dfb55d3ce4a7605ff3466
```

A matching hash confirms that the bytes match this release. It does not authenticate the publisher.

> **First launch:** Smart Scan, startup monitoring and App Firewall are enabled by default on a fresh profile. New network requests can be held for your decision and blocked if unanswered. Review **App Firewall** before leaving the app running unattended. Weekly large-file and duplicate scans are off by default.

### 🎨 Shortcut icons

Pulse is the default icon. To use Prism on a desktop shortcut, extract the app ZIP and select **Properties > Shortcut > Change Icon > Browse** on the shortcut. Choose `Icons/Prism.ico`.

## Try it with two copies of a file

1. Make a test folder with two copies of a photo larger than 1 MB.
2. Open **Disk & Tools → Duplicate files → Folder**. Select that folder, choose **1 MB** and click **Scan**.
3. Compare the paths and dates in the matching set. Use **Show in folder** to check the location. No copy is selected automatically.
4. To try the review screen, mark one copy and choose **Review removal**. Cancel to leave both copies untouched. Confirmed removals go to the Recycle Bin.

Automatic review is optional under **Settings → General**. It waits at least ten minutes after launch and requires AC power and two idle minutes. Activity or battery power pauses work. The app checks every 15 seconds and resumes in memory. Exit clears progress. The weekly timer advances only after both scans succeed.

## Where to find each tool

| Goal | Open | What to expect |
|---|---|---|
| Identify large files | Disk & Tools → Large files | Pick a drive or folder and review up to 200 results by size. |
| Compare power settings | Performance → Power plan | See the active plan and review a change before applying it. |
| Track a game or battery | Performance → Game history or Battery history | Review recorded sessions and export history. Battery samples accumulate while the app runs. |
| See network use | Network → Live app traffic | Choose a process for the graph and bars. Switch live speeds to Top 8 to compare active processes. |
| Limit background transfers | Network → App bandwidth | Apply Windows upload caps or opt into the download driver. |
| Check drivers | System Info → Driver updates | Review offers from the checked catalogs. Coverage varies by device. |
| Change laptop controls | Device Control or Fans & Thermals | Availability depends on firmware and drivers. Unsupported controls are disabled. |
| Keep stats visible | Press **Ctrl+Alt+G** | Toggle the desktop gadget. **Ctrl+Alt+T** toggles click-through. |

## Performance controls

**Performance → Windows tweaks** lets you select Game Mode, taskbar animation, transparency and the gameplay capture buffer. Choose On or Off and confirm. Undo restores the original preference. Startup apps and Power mode open their own in-app sections. The seven advanced links are clearly marked as Windows Settings.

**Fans & Thermals → CPU stress test** starts at 20% worker duty by default and ramps to 100% over 40 seconds. Immediate mode is optional. Actual CPU use varies. The test stops at 98 °C or on loss of temperature readings. Use the same profile and duration for comparisons. Hardware testing is still needed across systems.

## Optional components and limits

- **Download control** downloads WinDivert on request. The driver is signed and the companion DLL is unsigned. The app checks pinned hashes. Limits cover up to 32 established TCP connections per app. UDP, QUIC and short transfers may bypass them. No bandwidth is guaranteed. Avoid mixing traffic filters with incompatible VPN or anti-cheat software.
- **Keyboard effects** offers optional OpenRGB setup for compatible keyboards. The MSI is unsigned and hash-checked. Use one lighting controller at a time.
- **Hardware settings** can persist after reboot. Use only controls supported by your model. The undervolt check reads saved preferences and does not change CPU voltage.

## Update, exit or remove

Closing the window normally leaves the app in the tray. Choose **Exit** from the tray before replacing the files. Extract an update into a new folder, launch it and check the version before replacing old shortcuts.

Before removing the app, review any changes you want to undo, disable **Start with Windows** if enabled and exit from the tray. Removing the app folder does not undo Windows settings or uninstall optional components. **Reset everything** lists changes before confirmation and leaves vault data, recovery settings, registered email and the app lock alone. Back up important files and recovery information separately.

## Build from source

Install the .NET 8 SDK on Windows. From the repository root, run these commands in PowerShell.

```powershell
dotnet restore .\PCOptimizer\PCOptimizer.csproj -r win-x64
dotnet build .\PCOptimizer\PCOptimizer.csproj -c Release -r win-x64 --no-restore -warnaserror
dotnet publish .\PCOptimizer\PCOptimizer.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o .\publish
```

The output is `publish\FusionDeck.exe`. The main project builds the networking library automatically.

## Help improve FusionDeck

[Report a reproducible issue](https://github.com/Peermoh/FusionDeck/issues/new/choose) or read [Contributing](CONTRIBUTING.md). Please remove personal paths, email addresses and network details from screenshots. See [Security](SECURITY.md) for sensitive reports.

[GPL-3.0-or-later](LICENSE) · [Third-party notices](PCOptimizer/THIRD-PARTY-NOTICES.md) · [Release notes](CHANGELOG.md)
