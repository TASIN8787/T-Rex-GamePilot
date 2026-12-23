# T-Rex GamePilot — Environment & Design-Reference Audit (Phase 00)

- **Initial audit date:** 2026-12-19 (18:25 AEDT)
- **Re-audit date (post-prerequisite install):** 2026-12-19 (20:00 AEDT)
- **Workspace:** `C:\Antigravity\T-Rex GamePilot`
- **Reference machine:** Dell Inc. Latitude 5420
  - **CPU:** 11th Gen Intel(R) Core(TM) i7-1185G7 @ 3.00GHz (4 cores / 8 logical processors)
  - **GPU:** Intel(R) Iris(R) Xe Graphics (Driver `32.0.101.7088`)
  - **RAM:** 32 GB (33,711,067,136 bytes physical)
  - **OS:** Microsoft Windows 11 Pro, version `10.0.26300`, build `26300`, `win-x64`

---

## 1. Development Toolchain Audit (Updated After Prerequisites Installed)

| Component | Previous Status | Current Status | Verified Detail | Notes |
|---|---|---|---|---|
| Windows 11 | Present | **Present** | Windows 11 Pro `10.0.26300` (x64) | Meets Windows 11 x64 baseline |
| .NET SDKs | `10.0.405` | **Present** | `10.0.405` & `11.0.101` (`C:\Program Files\dotnet\sdk`) | Workspace pinned to `10.0.405` via `global.json` (verified `dotnet --version` = `10.0.405` in repo) |
| Visual Studio 2026 (WinUI workload) | Missing | **Resolved — Present** | `C:\Program Files\Microsoft Visual Studio\18\Community` | Verified WinUI workload installed |
| MSBuild (Visual Studio) | Missing | **Resolved — Present** | `C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe` | Verified Release `x64` solution build passes (`0 warnings, 0 errors`) |
| Windows SDK | Missing | **Resolved — Present** | `10.0.26100.0` (`C:\Program Files (x86)\Windows Kits\10\`) | Includes `makeappx.exe` & `signtool.exe` (`x64`) for MSIX/signing in Phase 14 |
| Windows Developer Mode | Unknown | **Resolved — Enabled** | `AllowDevelopmentWithoutDevLicense = 1` | Supports local MSIX sideloading & WinApp packaging workflows |
| Windows App Runtime | Present | **Present** | `Microsoft.WindowsAppRuntime.2` `2.7.2.0` (x64/x86) + `1.8`, `1.7`, `1.4` | Matches `Microsoft.WindowsAppSDK.WinUI 2.7.2` |
| `winapp` CLI | Present | **Present** | `0.8.0` | Optional CLI companion alongside Visual Studio / `dotnet build` |
| DB Browser for SQLite | Not audited | **Present** | `C:\Program Files\DB Browser for SQLite\DB Browser for SQLite.exe` | Ready for Phase 04 SQLite schema/data inspection |
| Sysinternals Tools | Not audited | **Present** | `procexp`, `procmon`, `rammap`, `handle`, `sigcheck` | Ready for Phase 13 handle/memory/I/O profiling |
| .NET Diagnostics Tools | Present | **Present** | `dotnet-counters`, `dotnet-trace`, `dotnet-dump`, `dotnet-coverage`, `reportgenerator` | Ready for Phase 13 profiling |
| Git & GitHub CLI | Present | **Present** | `git 2.56.1.windows.2`, `gh 2.107.0` | Local Git repo not initialized yet (waiting for user instruction) |
| PowerShell & WinGet | Present | **Present** | Windows PowerShell `5.1`, PowerShell `7.7.1`, `winget v1.30.320` | Ready |
| Antigravity Studio Plugin | v1.1.0 | **Upgraded — v1.2.0** | 13 skills, 4 reviewer agents, hooks active | `%USERPROFILE%\.gemini\config\plugins\pc-software-studio` |
| `rg` (ripgrep) & `gitleaks` | Missing | **Resolved — Present** | `ripgrep 16.0.0 (rev 669cb4c755)` & `gitleaks 8.30.1` (via WinGet `Links`) | Verified after refreshing `PATH` from Machine/User registry; all 3/3 `Invoke-SecurityAudit.ps1` and 5/5 `Invoke-StudioCheck.ps1` steps **PASS** |

---

## 2. Verified NuGet Package Baseline (Checked 2026-12-19)

| Package | Verified Stable Version | Purpose | License |
|---|---|---|---|
| `Microsoft.WindowsAppSDK.WinUI` + `Microsoft.WindowsAppSDK.Runtime` | `2.7.2` | Native WinUI 3 UI framework & runtime | Microsoft Software License (Windows App SDK) |
| `Microsoft.Windows.SDK.BuildTools` | `10.0.28000.3231` | XAML compiler & PRI/MRT resource tooling | Microsoft Software License |
| `CommunityToolkit.Mvvm` | `8.4.2` | Source-generated MVVM (`ObservableObject`, `[RelayCommand]`) | MIT |
| `Microsoft.Extensions.DependencyInjection` | `10.0.16` | Lightweight constructor-injection DI container | MIT |
| `Microsoft.Extensions.Logging` | `10.0.16` | Structured logging abstractions | MIT |
| `Microsoft.Data.Sqlite` | `10.0.16` (verified available; added in Phase 04) | Lightweight local SQLite persistence | MIT |
| `xunit` / `xunit.runner.visualstudio` / `Microsoft.NET.Test.Sdk` | `2.9.3` / `3.1.5` / `18.13.0` | Automated unit & integration tests | Apache-2.0 / MIT |

*Zero vulnerable direct or transitive packages verified via `dotnet list T-Rex.GamePilot.sln package --vulnerable --include-transitive`.*

---

## 3. Design Reference Board Inventory (All 9 Files Visually Inspected)

Originals remain untouched in `Design reference\`. Canonical copies are placed in `assets\design-reference\`. All 9 images were opened and visually inspected via rendered high-resolution copies.

| Workspace Copy (`assets/design-reference/`) | Original File (`Design reference/`) | Dimensions | Size | Visual Scope Inspected |
|---|---|---|---|---|
| `board-00-identity-alt-dashboard.jpg` | `Identity .jpg` | `10880 × 6120` | 20.3 MB | Brand identity system (horizontal logo with blue `GAMEPILOT`, compact logo, 512×512 app icon, 16×16 tray icon, palette, typography), expanded/collapsed sidebar, top bar, Overview dashboard variant |
| `board-01-brand-dashboard.jpg` | `Board 1 .jpg` | `10880 × 6120` | 20.7 MB | Master Design System: brand wordmark (lime `GAMEPILOT`), 6 core swatches, typography spec (`28px Bold`, `16px Semibold`, `12px Regular`, Tabular Numbers), core controls, expanded & collapsed sidebar, top bar architecture, system tray menu, Overview dashboard |
| `board-02-onboarding.jpg` | `Board 2 .jpg` | `5440 × 3060` | 6.67 MB | Splash, Welcome, Privacy & Data Control, Hardware Discovery, Configure Monitoring, Game Library Setup, Connect Existing Tools, Complete Setup, Loading & Empty states, Hardware Permission modal, Update & Restart flow |
| `board-03-hardware-cooling.jpg` | `Board 3 .jpg` | `5440 × 3060` | 6.58 MB | Hardware Overview (7 inventory cards), CPU/GPU/Memory/Storage/Motherboard details, Cooling Control Centre, fan curve editor, Sensor Compatibility, BIOS Fail-Safe banner & Unsupported Device conditional UI |
| `board-04-rgb-integrations.jpg` | `Board 4 .jpg` | `5440 × 3060` | 6.61 MB | RGB Overview & device grouping, Lighting Controller, RGB Profiles & conflict warning, RGB Compatibility states, Integrations Catalogue (5 providers) & Connection Manager modal |
| `board-05-games-profiles.jpg` | `Board 5 .jpg` | `5440 × 3060` | 6.71 MB | Game Library, Add Game dialog, Game Detail page, Profile Overview, Profile Editor, Profile Restoration History & safety log |
| `board-06-performance.jpg` | `Board 6 .jpg` | `5440 × 3060` | 6.51 MB | Live Performance Dashboard, FPS/Frame-Time Active vs Unavailable conditional UI, Gaming Session History, Individual Session Detail, Performance Comparisons, Export & Data Management |
| `board-07-diagnostics.jpg` | `Board 7 .jpg` | `5440 × 3060` | 6.37 MB | Diagnostics Overview, Diagnostic Scan Matrix & progress ring, Diagnostic Result findings, Troubleshooting Centre, 5-Step Guided Troubleshooting Wizard, Diagnostic Report Export modal |
| `board-08-settings-lifecycle.jpg` | `Board 8 .jpg` | `5440 × 3060` | 6.59 MB | Settings (17 subpages), Notification Centre flyout, System Tray menu, Close Dialogue & Shutdown Sequence progress |

---

## 4. Design System Tokens & Ambiguities Recorded

### Verified Canonical Design Tokens (from Board 01 & `AGENTS.md`)
- **Surfaces:** Main Background `#17191D`, Secondary `#1D2025`, Elevated Panel `#23272E`, Card `#292E36`, Hover `#343B45`, Border `#3A414B`
- **Brand & Accents:** Primary Electric Blue `#4169F5`, Secondary Blue `#5B83FF`, Brand Lime `#C7F36B`
- **Text:** Primary `#F4F5F7`, Secondary `#A6ADB8`, Muted `#777F8C`
- **Semantic:** Warning `#F4BB55`, Critical `#F16B70`, Healthy/Optimal `#C7F36B`
- **Typography:** `Segoe UI Variable`, Headline `28px Bold`, Subhead `16px Semibold`, Body `12–13px Regular`, Tabular Numbers for all live metrics.

### Recorded Board Ambiguities (Resolved by Policy)
1. **Wordmark subtitle color:** `Identity .jpg` shows blue `GAMEPILOT` (`#4169F5`), while `Board 1 .jpg` and `Board 2 .jpg` show lime `GAMEPILOT` (`#C7F36B`). **Resolution:** Follow `Board 1 .jpg` (white `T-REX` + lime `GAMEPILOT`).
2. **Sidebar drift & generative typos in Boards 3–8:** Corrected to canonical **Board 01 + `PRODUCT_SPEC.md`** navigation (10 primary routes + 3 utility footer routes) across every page.
3. **Sample text on boards:** Illustrative design mockups only; production mode never shows fabricated readings, games, or FPS.
4. **Restoration copy on Board 5:** Phrased honestly without promising crash/power-loss rollback guarantees.

---

## 5. Readiness Summary

- **All toolchain and security prerequisites are verified present (0 missing, 0 unknown):** Visual Studio 2026 Community (WinUI workload), VS `MSBuild.exe`, `.NET 10.0.405` (pinned via `global.json`), Windows SDK `10.0.26100.0` (`makeappx.exe`, `signtool.exe`), Windows Developer Mode, `winapp 0.8.0`, `rg 16.0.0`, `gitleaks 8.30.1`, DB Browser for SQLite, and Sysinternals tools are all verified green.
- **Hardware note only:** No discrete NVIDIA/AMD GPU is installed on the Dell Latitude 5420 reference PC (Intel Iris Xe integrated graphics only; discrete GPUs remain marked `Untested` in `COMPATIBILITY.md`).
- **Phase Status:** Phases 00, 01, and 02 are complete and verified across `dotnet`, Visual Studio 2026 `MSBuild.exe`, `Invoke-StudioCheck.ps1` (5/5 PASS), and `Invoke-SecurityAudit.ps1` (3/3 PASS). Ready for **Phase 03**.
