# Third-Party Notices

**Application License:** MIT License — see [LICENSE](../LICENSE) (bundled as `LICENSE` in release packages).  
**Bundled Verbatim Licenses:** See [docs/licenses/](licenses/) (bundled as `licenses/` in release packages).

This document records every direct and transitive third-party component verified in the published self-contained Release `win-x64` output of **T-Rex GamePilot** (`v1.0.0-rc.1`), their exact versions, SPDX/license identifiers, upstream source URLs, and redistribution obligations. Optional external companion tools (`OpenRGB`, `FanControl`, `HWiNFO`, `Intel PresentMon`) are **never bundled** as NuGet packages or binary redistributables.

---

## 1. Optional External Companion Providers (Never Bundled)

| External Provider | License | Source / Repository | Integration Boundary | Redistribution Status |
|---|---|---|---|---|
| `OpenRGB` | GPL-2.0-or-later (external server) | https://openrgb.org/ / https://gitlab.com/CalcProgrammer1/OpenRGB | Clean-room MIT TCP SDK client strictly restricted to loopback (`127.0.0.1`, `[::1]`, `localhost`) | **Not bundled** — zero GPL code linked or shipped. |
| `FanControl (Rem0o)` | Proprietary Freeware (Personal Use) | https://getfancontrol.com/ / https://github.com/Rem0o/FanControl.Releases | Safe local fixed-drive companion hand-off (`UseShellExecute = false`, `-w`) | **Not bundled** — redistribution not permitted. |
| `HWiNFO` | Proprietary Freeware / Commercial HWiNFO Pro | https://www.hwinfo.com/ | Passive read-only Shared Memory reader (`Global\HWiNFO_SENS_SM2`, `FILE_MAP_READ`) | **Not bundled** — redistribution not permitted. Free edition stops Shared Memory after 12h; continuous/commercial use requires HWiNFO Pro. |
| `Intel PresentMon (API2)` | MIT | https://github.com/GameTechDev/PresentMon | Read-only local install probe + pure managed PE Export Table verification (`PEReader`, zero `LoadLibrary`/`DllMain`) + read-only SCM check | **Not bundled** — user installs separately; FPS remains honestly `Unavailable` when absent. |

---

## 2. Shipped Runtime & Managed / Native Dependencies (Verified in `win-x64` Self-Contained Publish)

| Component / Package | Version | License | Upstream Source URL | Bundled Artifacts | Redistribution & Compliance Notes |
|---|---|---|---|---|---|
| **.NET 10 Runtime & BCL** (`Microsoft.NETCore.App.Runtime.win-x64`, `Microsoft.Extensions.DependencyInjection` / `.Logging` `10.0.16`, `msquic.dll`) | `10.0.x` / `10.0.16` | MIT | https://github.com/dotnet/runtime | Self-contained `.NET 10` runtime & BCL DLLs | MIT license text included in `licenses/MIT-DOTNET-LICENSE.txt`. |
| **Microsoft Windows App SDK (WinUI 3 & Runtime)** (`Microsoft.WindowsAppSDK.WinUI`, `.Runtime`, `.Foundation`, `.InteractiveExperiences`, `.Base`) | `2.7.2` | Microsoft Software License Terms (Windows App SDK) | https://github.com/microsoft/windowsappsdk | Binplaced WinUI 3 / Windows App Runtime DLLs (`SelfContained=true`) | Section 3(a)(i) explicitly permits redistributing all binplaced files for self-contained deployments. Verbatim license and third-party notice bundled in `licenses/MICROSOFT-WINDOWS-APP-SDK-LICENSE.txt` and `licenses/MICROSOFT-WINDOWS-APP-SDK-NOTICE.txt`. Note: `WebView2Loader.dll` is binplaced by WinUI but never loaded by GamePilot (zero WebView2 controls). |
| **CommunityToolkit.Mvvm** | `8.4.2` | MIT | https://github.com/CommunityToolkit/dotnet | `CommunityToolkit.Mvvm.dll` | Verbatim notice bundled in `licenses/COMMUNITYTOOLKIT-MVVM-LICENSE.txt`. |
| **LibreHardwareMonitorLib** | `0.9.6` (commit `3d331e3370efb858411f19511373eff65a218701`) | MPL-2.0 | https://github.com/LibreHardwareMonitor/LibreHardwareMonitor | `LibreHardwareMonitorLib.dll` | Unmodified NuGet binary used strictly read-only (`IsNetworkEnabled = false`, zero kernel drivers or PawnIO installers shipped). Verbatim MPL-2.0 text bundled in `licenses/MPL-2.0-LICENSE.txt`; exact upstream source available at repository URL. |
| **DiskInfoToolkit** (transitive of LHM) | `1.1.2` | MPL-2.0 | https://github.com/Blacktempel/DiskInfoToolkit | `DiskInfoToolkit.dll` | Unmodified NuGet binary. Verbatim MPL-2.0 text bundled in `licenses/MPL-2.0-LICENSE.txt`; upstream source at repository URL. |
| **RAMSPDToolkit-NDD** (transitive of LHM) | `1.4.2` | MPL-2.0 | https://github.com/Blacktempel/RAMSPDToolkit | `RAMSPDToolkit-NDD.dll` | Unmodified NuGet binary. Verbatim MPL-2.0 text bundled in `licenses/MPL-2.0-LICENSE.txt`; upstream source at repository URL. |
| **BlackSharp.Core** (transitive of DiskInfoToolkit / RAMSPDToolkit) | `1.0.7` | MPL-2.0 | https://github.com/Blacktempel/BlackSharp | `BlackSharp.Core.dll` | Unmodified NuGet binary. Verbatim MPL-2.0 text bundled in `licenses/MPL-2.0-LICENSE.txt`; upstream source at repository URL. |
| **HidSharp** (transitive of LHM) | `2.6.4` | Apache-2.0 | https://software.seekye.com/hidsharp | `HidSharp.dll` | Verbatim Apache-2.0 license + author copyright notice bundled in `licenses/HIDSHARP-APACHE-2.0-LICENSE.txt`. |
| **Mono.Posix.NETStandard** (transitive of LHM) | `1.0.0` | MIT | https://github.com/mono/mono | `Mono.Posix.NETStandard.dll`, `MonoPosixHelper.dll`, `libMonoPosixHelper.dll` | MIT license (`licenses/MIT-DOTNET-LICENSE.txt`). |
| **Microsoft.Data.Sqlite** | `10.0.16` | MIT | https://github.com/dotnet/efcore | `Microsoft.Data.Sqlite.dll` | MIT license (`licenses/MIT-DOTNET-LICENSE.txt`). |
| **SQLitePCLRaw (`bundle_e_sqlite3`, `core`, `lib.e_sqlite3`, `provider.e_sqlite3`) + SQLite** | `2.1.14` | Apache-2.0 (SQLitePCLRaw) & Public Domain (SQLite C engine) | https://github.com/ericsink/SQLitePCL.raw / https://www.sqlite.org/copyright.html | `SQLitePCLRaw.*.dll`, `e_sqlite3.dll` | Verbatim Apache-2.0 text bundled in `licenses/APACHE-2.0-LICENSE.txt`; SQLite C library is dedicated to the Public Domain. |

---

## 3. Build-Time & Test-Only Dependencies (Not Shipped in Release Packages)

| Package | Version | License | Role |
|---|---|---|---|
| `Microsoft.Windows.SDK.BuildTools` | `10.0.28000.3231` | Microsoft Software License | XAML/PRI build tooling only (not shipped) |
| `Microsoft.NET.Test.Sdk` | `18.13.0` | MIT | Automated test host (not shipped) |
| `xunit` | `2.9.3` | Apache-2.0 | Automated unit test framework (not shipped) |
| `xunit.runner.visualstudio` | `3.1.5` | Apache-2.0 | Test runner adapter (not shipped) |

---

## 4. Built-In Zero-Dependency Windows / .NET BCL Providers
- **`WindowsNetworkTelemetryProvider`**: Pure `.NET 10` `System.Net.NetworkInformation` (zero WMI, zero external packages).
- **`WindowsDriveInfoStorageProvider`**: Pure `.NET 10` `System.IO.DriveInfo`.
- **`WindowsTrayIconService`**: Pure Win32 `shell32.dll` / `user32.dll` system tray host.

## 5. Redistribution & Security Verification Gate (Phase 14)
- Automated binary audit in `scripts/Build-ReleasePackage.ps1` verifies every `.exe`, `.dll`, and `.sys` in the Release `win-x64` output:
  - **0 kernel drivers (`.sys`)** bundled (no `WinRing0.sys`, no `PawnIO` installer).
  - **0 GPL or proprietary companion binaries** (`OpenRGB`, `FanControl`, `HWiNFO`, `PresentMon`).
  - **0 debug/test/design-preview binaries** (`DesignTimeDataProvider`, `xunit`, `*.pdb`).
- `NuGetAudit` (`all`, `moderate`) and `Invoke-SecurityAudit.ps1` verified **0 vulnerable NuGet packages** and **0 committed secrets**.
