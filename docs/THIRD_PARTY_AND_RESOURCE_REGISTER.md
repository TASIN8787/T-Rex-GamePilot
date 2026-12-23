# Third-Party and Resource Register

Verify current versions, APIs, support status and license terms before implementing or shipping. Links are starting points, not blanket approval to redistribute software.

## Core development
- .NET 10: https://dotnet.microsoft.com/en-us/download/dotnet/10.0
- Windows App SDK / WinUI: https://learn.microsoft.com/en-us/windows/apps/
- Visual Studio: https://visualstudio.microsoft.com/
- WinApp CLI: https://learn.microsoft.com/en-us/windows/apps/dev-tools/winapp-cli/
- Git: https://git-scm.com/downloads
- GitHub Actions: https://docs.github.com/en/actions
- CommunityToolkit.Mvvm: https://learn.microsoft.com/en-us/dotnet/communitytoolkit/mvvm/
- SQLite: https://www.sqlite.org/docs.html
- Microsoft.Data.Sqlite: https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/
- xUnit: https://xunit.net/

## Antigravity
- Agent skills: https://antigravity.google/docs/skills/
- Customization discovery: https://antigravity.google/docs/customization-discovery/
- Rules: https://antigravity.google/docs/rules/
- Custom subagents: https://antigravity.google/docs/subagents/
- Build plugins: https://antigravity.google/docs/build-plugins/

## Optional hardware/performance ecosystem
- LibreHardwareMonitor: https://github.com/LibreHardwareMonitor/LibreHardwareMonitor
- OpenRGB: https://openrgb.org/ and https://gitlab.com/CalcProgrammer1/OpenRGB
- FanControl: https://github.com/Rem0o/FanControl.Releases
- PresentMon: https://github.com/GameTechDev/PresentMon
- HWiNFO: https://www.hwinfo.com/

## Windows diagnostics and release
- Sysinternals: https://learn.microsoft.com/en-us/sysinternals/
- Windows Performance Toolkit: https://learn.microsoft.com/en-us/windows-hardware/test/wpt/
- WinDbg: https://learn.microsoft.com/en-us/windows-hardware/drivers/debugger/
- MSIX packaging: https://learn.microsoft.com/en-us/windows/msix/
- Windows app certification / Store guidance: https://learn.microsoft.com/en-us/windows/apps/publish/

## Mandatory review before shipping
For every dependency, record package name, version, source URL, license identifier, redistribution obligations, transitive dependencies, security advisories and whether binaries are bundled. If information is missing, mark it as unresolved and do not ship the dependency until reviewed.

## Phase 11 Verified External Integration & Library Audit (2026-12-24)

| Provider / Library | Verified Version / Surface | Source URL | License Identifier | Bundled? | Integration Model | Redistribution Obligations & Unresolved Items |
|---|---|---|---|---|---|---|
| **LibreHardwareMonitorLib** | `0.9.6` (NuGet, commit `3d331e3370efb858411f19511373eff65a218701`) | https://github.com/LibreHardwareMonitor/LibreHardwareMonitor | `MPL-2.0` (transitives: `DiskInfoToolkit` MPL-2.0, `RAMSPDToolkit-NDD` MPL-2.0, `HidSharp` Apache-2.0, `Mono.Posix.NETStandard` MIT) | **Yes** (unmodified managed DLL via NuGet) | Core read-only in-process telemetry adapter (`TRex.GamePilot.Hardware`) | File-level copyleft: preserve original notices and provide source-code availability link/URL for exact unmodified library version in shipped releases (`THIRD_PARTY_NOTICES.md`). Does not affect MIT license of GamePilot app files. |
| **OpenRGB** | OpenRGB SDK TCP Protocol v0–v3 (`"ORGB"` 16-byte header, TCP port `6742`) | https://openrgb.org/ / https://gitlab.com/CalcProgrammer1/OpenRGB | `GPL-2.0-or-later` (external server app) | **No** | Clean-room MIT TCP client (`OpenRgbSdkClient`) over localhost IPC | Do **not** bundle OpenRGB binaries or link GPL C++ code. End-user installs OpenRGB separately and enables SDK Server. |
| **FanControl (Rem0o)** | GUI CLI hand-off (`FanControl.exe -w`); in-process `IPlugin` DLLs only (no external IPC curve-control API) | https://getfancontrol.com/ / https://github.com/Rem0o/FanControl.Releases | Proprietary Freeware (Personal Use; non-OSI) | **No** | Companion hand-off ONLY (`FanControlHandoffCoolingProvider`); direct curve writes remain disabled | Redistribution of `FanControl.exe` or `FanControl.Plugins.dll` is **not** permitted. Keep fan RPM monitoring read-only and launch user-installed app safely via `UseShellExecute=false`. |
| **HWiNFO** | Passive read-only Windows Shared Memory (`Global\HWiNFO_SENS_SM2`, `"HWiS"` header) | https://www.hwinfo.com/ | Proprietary Freeware (personal non-commercial) / Commercial `HWiNFO Pro` | **No** | Passive read-only shared-memory probe (`HwInfoIntegrationAdapter`) | Redistribution of HWiNFO binaries/SDK is **not** permitted. Free edition disables Shared Memory after **12 hours**; continuous or commercial deployments require **HWiNFO Pro**. |
| **Intel PresentMon** | `PresentMonService` + `PresentMonAPI2` (`PresentMonAPI2Loader.dll`) | https://github.com/GameTechDev/PresentMon | `MIT` | **No** | Standard-user read-only installation & service probe (`PresentMonFrameRateProvider`) | Requires separate user install of Intel PresentMon (privileged ETW service). GamePilot never installs `PresentMonService` silently and never fabricates FPS when disconnected. **Unresolved before optional future bundling:** verify redistribution of `PresentMonService` installer if bundling is ever considered post-MVP (currently not bundled). |
