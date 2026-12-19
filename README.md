<p align="center"><img src="docs/icon.png" alt="" width="88"></p>

# FusionDeck

**Version 1.4.0** · [Download for Windows x64](https://github.com/Peermoh/FusionDeck/releases/download/v1.4.0/FusionDeck-1.4.0-app.zip) · [Source ZIP](https://github.com/Peermoh/FusionDeck/releases/download/v1.4.0/FusionDeck-1.4.0-source.zip) · [Build from source](#build-from-source) · [What’s new](PCOptimizer/README.md)

**Review duplicate files, track battery health and see which apps use your connection on Windows.** FusionDeck brings these tools into one desktop app, with a small monitoring gadget for when you want the main window out of the way.

[Install](#install-on-windows) · [Build from source](#build-from-source) · [Report a bug](https://github.com/Peermoh/FusionDeck/issues/new/choose)

## Screenshot tour

Each dashboard remembers its own widget order. Switching views leaves your power plan unchanged. These screenshots use sample readings. Available sensors vary by PC.

### Everyday

Check CPU load, memory, storage and temperature at a glance. Open **Startup apps** to review what runs at sign-in.

![Everyday dashboard with four live charts and a system health summary](docs/dashboard.png)

<details>
<summary><strong>Gaming</strong> · Frame rate and GPU load</summary>

Compare frame rate with GPU load, temperature and CPU load. Open **Game history** to review a recorded session.

![Gaming dashboard with frame rate monitoring and game shortcuts](docs/gaming.png)

</details>

<details>
<summary><strong>Expert</strong> · Detailed monitoring and recent activity</summary>

Use the performance timeline, app traffic and crash reports to investigate a slowdown.

![Expert dashboard with six live metrics and recent activity](docs/expert.png)

</details>

<details>
<summary><strong>PC diagnostics</strong> · Which apps are busy?</summary>

Choose **Diagnose PC** during a slowdown. Compare the processes using CPU, memory, disk and network resources during the check.

![PC diagnostics with resource readings grouped by process](docs/diagnostics.png)

</details>

<details>
<summary><strong>Appearance</strong> · Preview the look of FusionDeck</summary>

![FusionDeck appearance controls and preview](docs/appearance.png)

</details>

## Upgrading from PC Optimizer

Exit the old version from the tray before launching FusionDeck. Keep your existing PCOptimizer data folder and PC Optimizer Backups folder. You can recreate desktop shortcuts in Settings. The project paths retain their original names.

## Install on Windows

1. Download [FusionDeck-1.4.0-app.zip](https://github.com/Peermoh/FusionDeck/releases/download/v1.4.0/FusionDeck-1.4.0-app.zip) for 64-bit Windows. The app includes the .NET runtime.
2. From your download folder, run `Get-FileHash -Algorithm SHA256 .\FusionDeck-1.4.0-app.zip` in PowerShell. Compare the result with the SHA-256 below.
3. Exit the previous version from the tray. Choose **Extract All** and select a new folder.
4. Run **FusionDeck.exe**. The app is unsigned and requests administrator access. Only proceed if you trust the source.

**App ZIP SHA-256**

```text
D808D551FE53757B4D641CA2DB5A62D9A3FC2865C865E54F23CC1CAE683642EB
```

> **First launch:** Smart Scan, startup monitoring and App Firewall are enabled by default on a fresh profile. New network requests can be held for your decision and blocked if unanswered. Review **App Firewall** before leaving the app running unattended. Weekly large-file and duplicate scans are off by default.

### 🎨 Shortcut icons

Pulse is the default icon. To use Prism on a desktop shortcut, extract the app ZIP and select **Properties > Shortcut > Change Icon > Browse** on the shortcut. Choose `Icons/Prism.ico`.

## Try it with two copies of a file

1. Make a test folder with two copies of a photo larger than 1 MB.
2. Open **Maintenance → Duplicate files → Folder**. Select that folder, choose **1 MB** and click **Scan**.
3. Compare the paths and dates in the matching set. Use **Show in folder** to check the location. No copy is selected automatically.
4. To try the review screen, mark one copy and choose **Review removal**. Cancel to leave both copies untouched. Confirmed removals go to the Recycle Bin.

Automatic review is optional under **Settings → General**. It waits at least ten minutes after launch and requires AC power and two idle minutes. Activity or battery power pauses work. The app checks every 15 seconds and resumes in memory. Exit clears progress. The weekly timer advances only after both scans succeed.

## Where to find each tool

| Goal | Open | What to expect |
|---|---|---|
| Identify large files | Maintenance → Large files | Pick a drive or folder and review up to 200 results by size. |
| Compare power settings | Performance → Power plan | See the active plan and review a change before applying it. |
| Track a game or battery | Performance → Game history or Battery history | Review recorded sessions and export history. Battery samples accumulate while the app runs. |
| See network use | Network → Live app traffic | Start the monitor to compare TCP transfers by process. Short connections, UDP and QUIC may be missed. |
| Limit background transfers | Network → App bandwidth | Apply Windows upload caps or opt into the download driver. |
| Check drivers | Hardware → Driver Updates | Review offers from the checked catalogs. Coverage varies by device. |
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
