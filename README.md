# FusionDeck

**Windows x64 · v1.4.50 · .NET 8 WPF**

FusionDeck lets you check PC health, review files before cleanup, monitor network activity and manage supported laptop controls. Choose **Everyday**, **Gaming** or **Expert** on Home. Use Simple mode for quick controls or open the full app to browse every tool.

[Download source ZIP](https://github.com/Peermoh/FusionDeck/archive/refs/heads/main.zip) · [What's new](CHANGELOG.md) · [Feature guide](PCOptimizer/README.md) · [Report a bug](https://github.com/Peermoh/FusionDeck/issues/new/choose)

## What you can do

| Area | Start here |
| --- | --- |
| Home | Check the health gauge, review findings and see what FusionDeck checked. |
| Maintenance | Inspect individual cache files, compare duplicates and review installed apps. |
| Cooling and power | Read fan speeds, review battery history and check available firmware controls. |
| Gaming | Set game profiles and review session reports. |
| Network | Compare traffic by app, inspect connections and troubleshoot Wi-Fi. |

## Build from source

Install the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) on Windows x64. Extract the source ZIP and open PowerShell in the directory containing this README. The first build needs access to NuGet.

```powershell
dotnet publish PCOptimizer -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
.\publish\FusionDeck.exe
```

The source ZIP contains the project files. The publish command creates the Windows application. Windows may request administrator permission for system controls.

## Run the checks

```powershell
dotnet build PCOptimizer -c Release -r win-x64 --self-contained true
dotnet run --project CurveTests -c Release
dotnet run --project ComfortTests -c Release
dotnet run --project NavigationTests -c Release
```

Hardware support depends on your model, drivers and firmware. Verify backups before cleanup and save your work before testing CPU settings.

[Contributing](CONTRIBUTING.md) · [Security](SECURITY.md) · [GPL-3.0-or-later](LICENSE) · [Third-party notices](PCOptimizer/THIRD-PARTY-NOTICES.md)
