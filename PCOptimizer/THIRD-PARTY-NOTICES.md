# Third-party notices

## Built-in sensors (bundled from 1.4.14)

- **LibreHardwareMonitorLib 0.9.6**: LibreHardwareMonitor contributors, Mozilla Public License 2.0. Source: https://github.com/LibreHardwareMonitor/LibreHardwareMonitor (unmodified library, used as a NuGet package). License text: Notices/MPL-2.0.txt.
- **DiskInfoToolkit 1.1.2** and **RAMSPDToolkit-NDD 1.4.2**: Florian K. (Blacktempel), Mozilla Public License 2.0. Sources: https://github.com/Blacktempel/DiskInfoToolkit and https://github.com/Blacktempel/RAMSPDToolkit.
- **HidSharp 2.6.4**: Copyright 2010-2025 James F. Bellinger, Apache License 2.0. License text: Notices/hidsharp-LICENSE.txt.
- **Mono.Posix.NETStandard 1.0.0**, **System.IO.Ports 10.0.3**, **System.Threading.AccessControl 10.0.3**: Microsoft / .NET Foundation, MIT License.
- LibreHardwareMonitorLib contains compiled PawnIO modules from https://github.com/namazso/PawnIO.Modules, distributed under that project's terms. The PawnIO driver itself is **not** bundled; the user installs it from https://pawnio.eu/ if they want CPU and board sensors.

## System.Management 10.0.2 and System.CodeDom

Copyright .NET Foundation and contributors. Licensed under the MIT License. License text: https://licenses.nuget.org/MIT

## .NET 8 runtime

The Windows self-contained executable includes the .NET runtime. Microsoft .NET components are distributed under their respective MIT and Apache-2.0 licenses. Notices and license texts are published by Microsoft at https://dotnet.microsoft.com/en-us/dotnet and https://github.com/dotnet/runtime/tree/main/LICENSE.TXT.

See Notices for the license and attribution files from the packages used for the Windows build.

## Optional integrations

WinDivert 2.2.2-A (Basil Projects, LGPL v3 option, https://github.com/basil00/WinDivert/releases/tag/v2.2.2) and OpenRGB are downloaded only on request and use their own terms. The saved CPU profile reader can read an existing G-Helper configuration. No voltage control software is included.

## Optional CPU curve trial

The Cezanne MP1 interface follows [G-Helper RyzenSmu.cs](https://github.com/seerge/g-helper/blob/ddece35f5cb3b19b46ad88db1e06d3db036f511f/app/Pawn/RyzenSmu.cs) (seerge and contributors, GPL-3.0). With consent, FusionDeck fetches RyzenSMU.bin from the same revision for the installed PawnIO runtime. See [PawnIO.Modules RyzenSMU source and license](https://github.com/namazso/PawnIO.Modules/blob/master/RyzenSMU.p). Neither the driver nor this module is bundled.

The optional Cezanne temperature control uses the G-Helper and PawnIO interfaces credited above. Temperature target and table layout references include [RyzenAdj api.c](https://github.com/FlyGoat/RyzenAdj/blob/v0.19.0/lib/api.c). No RyzenAdj driver or binary is bundled.
