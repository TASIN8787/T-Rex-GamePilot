<div align="center">

<img src="docs/media/banner-hero.jpg" alt="T-Rex GamePilot — Free, Local-First Windows 11 Gaming PC Control Centre" width="100%" />

# T-Rex GamePilot

**A free, open-source, local-first Windows 11 gaming PC control centre built for ultra-low CPU, RAM, and disk overhead.**

[![Release](https://img.shields.io/badge/release-v1.0.0--rc.1-3B82F6?style=for-the-badge&logo=github)](https://github.com/TASIN8787/T-Rex-GamePilot/releases/latest)
[![Platform](https://img.shields.io/badge/Windows%2011-x64-0078D4?style=for-the-badge&logo=windows11)](https://github.com/TASIN8787/T-Rex-GamePilot/releases/latest)
[![Stack](https://img.shields.io/badge/.NET%2010%20%7C%20WinUI%203-Native-512BD4?style=for-the-badge&logo=dotnet)](docs/ARCHITECTURE.md)
[![Privacy](https://img.shields.io/badge/Telemetry-Zero%20%7C%20Local--First-10B981?style=for-the-badge)](docs/PRIVACY_POLICY.md)
[![License](https://img.shields.io/badge/License-MIT-84CC16?style=for-the-badge)](LICENSE)

[**Download Installer (`Setup.exe`)**](https://github.com/TASIN8787/T-Rex-GamePilot/releases/latest) · [**Screenshots**](#-screenshots) · [**How to Install**](#-how-to-install) · [**How to Use**](#-how-to-use-t-rex-gamepilot) · [**User Guide**](docs/USER_GUIDE.md) · [**Privacy Policy**](docs/PRIVACY_POLICY.md)

</div>

---

## What Is T-Rex GamePilot?

Most PC gaming control centres ship hundreds of megabytes of background web views, require cloud logins, push ads, silently install risky kernel drivers (`WinRing0`), or conflict with game anti-cheat software.

**T-Rex GamePilot** is the opposite: a clean, native **Windows 11 WinUI 3 (`MicaAlt`)** desktop utility written in **C# and .NET 10** that brings hardware monitoring, game library management, reversible per-game profiles, session performance recording, and local PC diagnostics into **one fast, honest, privacy-first app**.

- **Zero accounts, zero cloud sync, zero ads, zero telemetry.** Everything lives locally in SQLite WAL under `%LOCALAPPDATA%\TRexGamePilot`.
- **Standard-user (`asInvoker`) & Anti-Cheat Safe.** Installs zero kernel drivers, never injects into games, never hooks DirectX/Vulkan, and never reads protected game memory.
- **100% Honest Telemetry.** Unavailable sensors on locked laptops or OEM motherboards display clearly as `Unavailable` (`—`) — never fabricated `0` readings or fake FPS numbers.
- **Self-Contained Windows Installer.** One standard Windows `Setup.exe` wizard — no `.NET` or runtime prerequisites to install manually and no Administrator UAC prompt required.

<p align="center">
  <img src="docs/media/feature-highlights.jpg" alt="T-Rex GamePilot Core Highlights: Ultra-Low Overhead, Anti-Cheat Safe, Reversible Profiles, 100% Local Privacy" width="100%" />
</p>

---

## Who Is It For?

| Audience | Why T-Rex GamePilot Fits |
|---|---|
| **Competitive & Multiplayer Gamers** | Zero DLL injection, zero kernel drivers, and a built-in `ProtectedProcessDenylist` so anti-cheat systems (`Vanguard`, `EAC`, `BattlEye`, `Ricochet`) and Windows Defender are never touched. |
| **Gaming Laptop & Handheld Users** | Minimal background footprint (`0.22%` 10-minute idle CPU in tray), clean battery/power-plan switching per game, and transparent handling of locked OEM thermal/fan sensors. |
| **Privacy-Focused PC Builders** | Replaces bloated vendor control suites that demand accounts and phone home. All profiles, session history, and redacted diagnostics stay strictly on your local drive. |
| **PC Enthusiasts & Troubleshooters** | Smooth real-time telemetry charts, bounded SQLite session logging (`~194 KB/hour`), RFC-4180 CSV exports, standard-user Windows Event Log diagnostics, and optional clean hand-offs to **HWiNFO64**, **OpenRGB**, **FanControl**, and **Intel PresentMon**. |

---

## Screenshots

All screenshots below are real, unretouched captures (`1440×900`) from the packaged Release `v1.0.0-rc.1` Windows 11 application:

<table>
  <tr>
    <td width="50%">
      <strong>Overview Dashboard</strong><br/>
      <img src="docs/media/screenshots/01-overview.png" alt="Overview Dashboard — Live CPU, GPU, Memory Ring Gauge, Storage Bar, and Auto-Zoom Charts" />
    </td>
    <td width="50%">
      <strong>Hardware Monitor</strong><br/>
      <img src="docs/media/screenshots/02-hardware.png" alt="Hardware Monitor — Component Topology, Live Metrics, and Sensor Compatibility" />
    </td>
  </tr>
  <tr>
    <td width="50%">
      <strong>Performance &amp; Session Telemetry</strong><br/>
      <img src="docs/media/screenshots/05-performance.png" alt="Performance Monitoring — Live Monotone Splines, Sparklines, and Session Recording" />
    </td>
    <td width="50%">
      <strong>Game Library (Steam / Epic / GOG / Manual)</strong><br/>
      <img src="docs/media/screenshots/03-games.png" alt="Game Library — Local Zero-Credential Launcher Discovery and Manual Launch" />
    </td>
  </tr>
  <tr>
    <td width="50%">
      <strong>Safe Reversible Game Profiles</strong><br/>
      <img src="docs/media/screenshots/04-profiles.png" alt="Game Profiles — Reversible Power Plan & Companion Rules with Restoration Journal" />
    </td>
    <td width="50%">
      <strong>Local Evidence-Based Diagnostics</strong><br/>
      <img src="docs/media/screenshots/06-diagnostics.png" alt="Diagnostics — 5-Stage Local Scan with Redacted JSON Export" />
    </td>
  </tr>
  <tr>
    <td width="50%">
      <strong>Optional Companion Integrations Hub</strong><br/>
      <img src="docs/media/screenshots/07-integrations.png" alt="Integrations — LibreHardwareMonitor, OpenRGB, FanControl, HWiNFO64, Intel PresentMon" />
    </td>
    <td width="50%">
      <strong>Settings (All 17 Categories Live)</strong><br/>
      <img src="docs/media/screenshots/08-settings.png" alt="Settings — Fluent Windows 11 Settings Cards, Privacy, Tray, Storage, and Updates" />
    </td>
  </tr>
</table>

---

## What the Software Includes

1. **Real-Time Hardware Monitoring (`Overview` & `Hardware`):** Live CPU, GPU, Memory (ring gauge), OS Storage (capacity bar), Motherboard, Cooling (read-only), and zero-WMI Network throughput via `LibreHardwareMonitorLib 0.9.6` + native `.NET 10` providers + passive read-only `HWiNFO64` Shared Memory support, plus a 4-category **Sensor Compatibility Centre**.
2. **Zero-Credential Game Library (`Game Library`):** Reads local **Steam**, **Epic Games**, and **GOG** manifests without logins, supports custom folders and manual `.exe` mappings, safely launches games, and detects active game processes read-only.
3. **Reversible Game Profiles (`Profiles`):** Declarative per-game Windows power plans (`powrprof.dll`), sampling presets, and polite companion-app rules backed by a durable SQLite WAL **Restoration Journal** with automatic startup crash recovery. Registry tweaks, overclocking, and terminating security/anti-cheat processes are permanently excluded.
4. **Performance Recording & CSV Export (`Performance`):** Bounded 450-sample live ring buffer, batched SQLite interval snapshots (`388 KB` over a verified 2-hour simulated session), session replay charts, side-by-side comparisons, RFC-4180 CSV export, and read-only **Intel PresentMon** detection (never fabricates FPS).
5. **Diagnostics & Guided Troubleshooting (`Diagnostics` & `Troubleshooting`):** 5-stage Quick & Full local scans covering sensors, disk space, and standard-user `Application`/`System` Event Logs with automatic `[USER_PROFILE]` path redaction, plus 13 troubleshooting playbooks and a 5-step guided wizard.
6. **Optional Capability-Gated Integrations (`Cooling`, `RGB Lighting`, `Integrations`):** Zero proprietary/GPL binaries bundled. Connect cleanly to your separately installed **OpenRGB** (clean-room MIT loopback TCP client + vendor RGB conflict warnings + prior-state restore), **FanControl** (safe `FanControl.exe -w` companion hand-off), **HWiNFO64** (passive read-only `Global\HWiNFO_SENS_SM2`), or **Intel PresentMon**.
7. **Full Desktop Lifecycle (`Notifications`, `Settings`, System Tray):** Persisted Notification Centre with cooldowns & quiet hours, optional Windows desktop toasts, zero-dependency Win32 system tray, opt-in standard-user `HKCU\...\Run` startup, 3-way active-session close prompt, and one-click SQLite backup/restore + secure erasure.

---

## How to Install

### Option 1: Standard Windows Installer (`Setup.exe`) — Recommended
1. Go to [**Releases**](https://github.com/TASIN8787/T-Rex-GamePilot/releases/latest) and download **`TRexGamePilot-Setup-1.0.0-rc.1-x64.exe`**.
2. *(Recommended)* Verify its SHA-256 checksum against **`SHA256SUMS.txt`** from the same release:
   ```powershell
   Get-FileHash .\TRexGamePilot-Setup-1.0.0-rc.1-x64.exe -Algorithm SHA256
   ```
3. Double-click **`TRexGamePilot-Setup-1.0.0-rc.1-x64.exe`** and follow the standard Windows Setup Wizard:
   - Installs cleanly into `%LOCALAPPDATA%\Programs\TRexGamePilot` as a **standard user** (no Administrator UAC prompt required).
   - Includes self-contained `.NET 10` and `Windows App SDK 2.7.2` (no separate runtime downloads needed).
   - Creates a Start Menu entry, optional Desktop shortcut, and a standard entry in **Windows Settings -> Apps -> Installed apps**.
4. Click **Finish** with **Launch T-Rex GamePilot** checked!

> **Note on Windows SmartScreen (`v1.0.0-rc.1` Unsigned Release Candidate):**
> Because this release candidate is currently **unsigned** (no commercial Authenticode / Microsoft Trusted Signing certificate is attached yet), Windows SmartScreen may show *"Windows protected your PC / Unknown publisher"* on first run. Verify the SHA-256 hash against `SHA256SUMS.txt`, then click **More info -> Run anyway**.

### Option 2: Portable ZIP Archive (No Installer Needed)
1. Download **`TRexGamePilot-1.0.0-rc.1-win-x64.zip`** from [**Releases**](https://github.com/TASIN8787/T-Rex-GamePilot/releases/latest) and extract it to any local folder.
2. Run `.\app\TRex.GamePilot.App.exe` directly — or run `Install-TRexGamePilot.ps1` for a script-based per-user install with transactional upgrade rollback.
3. Optional isolated profile flag for testing without touching `%LOCALAPPDATA%\TRexGamePilot`:
   ```powershell
   .\app\TRex.GamePilot.App.exe --data-dir="C:\Path\To\TestProfile"
   ```

### Upgrading & Uninstalling
- **Upgrading:** Close T-Rex GamePilot (including from the system tray) and run the newer `Setup.exe`. All local profiles, sessions, settings, and SQLite backups under `%LOCALAPPDATA%\TRexGamePilot` are preserved automatically.
- **Uninstalling:** Open **Windows Settings -> Apps -> Installed apps -> T-Rex GamePilot -> Uninstall**. The uninstaller removes the app, shortcuts, and optional startup key, and asks whether you want to keep or delete `%LOCALAPPDATA%\TRexGamePilot` (**defaults to keeping your data**). See [UNINSTALL_AND_DATA_RETENTION.md](docs/UNINSTALL_AND_DATA_RETENTION.md).

---

## How to Use T-Rex GamePilot

1. **Check Live System Telemetry:** Launch the app to inspect CPU, GPU, Memory, Storage, and live auto-zoom charts on **Overview**. Visit **Hardware -> Sensor Compatibility** to see every available and unavailable sensor transparently.
2. **Index Your Games:** Open **Game Library** (`Ctrl+Shift+G`) and click **Scan Local Launchers** to detect Steam, Epic Games, and GOG titles automatically — or click **+ Add Game** for any standalone `.exe`.
3. **Create a Safe Game Profile:** Open **Profiles** (`Ctrl+Shift+P` for Performance / click **Profiles**), create a profile with your preferred Windows power plan or companion apps, and link it to a game. GamePilot automatically restores your original settings when the game exits (or offers guided crash recovery if your PC restarts mid-game).
4. **Record & Export Performance:** Start a session in **Performance** (or enable auto-recording in **Settings -> Performance Recording**) to compare sessions and export clean CSV telemetry.
5. **Connect Optional Companion Tools (Optional):** If you already run **HWiNFO64** (with Shared Memory enabled for deep laptop temps/fans), **OpenRGB** (SDK Server on port `6742`), **FanControl**, or **Intel PresentMon**, enable them under **Integrations**.
6. **Customize Tray, Startup & Privacy:** Configure opt-in startup, close-to-tray, quiet hours, reduced motion, SQLite backups, or secure data deletion under **Settings** (`Ctrl+Shift+S`).

For detailed step-by-step instructions and keyboard shortcuts, read the full [**User Guide**](docs/USER_GUIDE.md).

---

## Measured Reference Performance

Measured on **Dell Latitude 5420** (Intel Core i7-1185G7, Intel Iris Xe, 32 GB RAM, Windows 11 Pro `10.0.26300`, Release `x64`, `Low Resource 2.0s` preset, `0` optional integrations — see [PERFORMANCE_BUDGET.md](docs/PERFORMANCE_BUDGET.md)):

| Metric | Measured Result | Target / Notes |
|---|---|---|
| **Warm Startup to MainWindow** | **`648.1 ms`** | Target `< 3,000 ms` (**4.6× faster**) |
| **True 10-Minute Tray Idle CPU** | **`0.224%` avg** (`0.93%` peak 5s) | Target `< 1.0%` (**4.5× lower**) |
| **10-Minute Idle SQLite Growth** | **`0 bytes`** (`118,784 -> 118,784 B`) | Zero idle database writes |
| **10-Minute Tray Private Bytes** | **`105.00 MB` avg** (`98.26 -> 106.56 MB`) | ~5 MB above aspirational `< 100 MB` goal (WinUI 3 + `MicaAlt` + LHM + live ring buffer; `0` handle/thread leaks) |
| **2-Hour Simulated Session DB** | **`388.0 KB`** (`450 / 450` bounded buffer) | Batched SQLite snapshots (`~194 KB/hour`) |
| **Automated Test & Security Gates** | **`113 / 113` tests PASS** | `0` warnings, `0` vulnerable NuGet packages, `0` secrets |

---

## Honest Limitations (`v1.0.0-rc.1`)

- **Unsigned Release Candidate:** Binaries are currently unsigned (`NotSigned`); Windows SmartScreen will prompt on first run outside local build machines until code signing is provisioned.
- **Physical Hardware Verification:** Tested physically on Intel Core i7-1185G7 + Intel Iris Xe (`Windows 11 Pro 26300`). Physical NVIDIA GeForce, AMD Radeon/Ryzen, physical multi-GPU laptops, desktop SuperIO fan controllers, older Windows 11 builds (`22H2`–`24H2`), high-DPI scaling (`125%–200%`), Windows High Contrast themes, and live external OpenRGB/FanControl/HWiNFO64/PresentMon installs remain **Untested** (see [COMPATIBILITY.md](docs/COMPATIBILITY.md)).
- **Standard-User Sensor Limits:** Locked OEM/MSR temperatures, S.M.A.R.T. wear, and fan RPMs stay `Unavailable` unless you optionally run HWiNFO64 Shared Memory.
- **Manual Updates Only:** No silent background auto-updater in v1.0; upgrades are verified manually via `SHA256SUMS.txt`.

---

## Build From Source

Prerequisites: Windows 11 x64, `.NET 10 SDK` (`10.0.405` pinned in `global.json`), and optionally **Inno Setup 6** to compile `Setup.exe`.

```powershell
# Restore, verify formatting, build Debug & Release x64, and run all 113 tests
dotnet restore T-Rex.GamePilot.sln -r win-x64
dotnet format T-Rex.GamePilot.sln --verify-no-changes --no-restore
dotnet build T-Rex.GamePilot.sln -c Debug -p:Platform=x64 --no-restore -warnaserror
dotnet build T-Rex.GamePilot.sln -c Release -p:Platform=x64 --no-restore -warnaserror
dotnet test tests\TRex.GamePilot.Core.Tests\TRex.GamePilot.Core.Tests.csproj -c Release --no-restore

# Build & legally audit both TRexGamePilot-Setup-<ver>-x64.exe and the portable ZIP + SHA256SUMS.txt
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\Build-ReleasePackage.ps1
```

---

## Documentation & Legal

- [User Guide](docs/USER_GUIDE.md) · [Troubleshooting Guide](docs/TROUBLESHOOTING.md) · [Install, Upgrade & Uninstall](docs/UNINSTALL_AND_DATA_RETENTION.md)
- [Privacy Policy](docs/PRIVACY_POLICY.md) · [Security & Privacy Requirements](docs/SECURITY_PRIVACY.md) · [Local Storage & Recovery](docs/STORAGE_AND_RECOVERY.md)
- [Compatibility Matrix](docs/COMPATIBILITY.md) · [Performance Budget & Baselines](docs/PERFORMANCE_BUDGET.md)
- [Architecture Baseline](docs/ARCHITECTURE.md) · [Architecture Decisions (ADR-001–015)](docs/DECISIONS.md) · [Release Checklist](docs/RELEASE_CHECKLIST.md)
- [MIT License](LICENSE) · [Third-Party Notices](docs/THIRD_PARTY_NOTICES.md) · [Bundled Verbatim Licenses](docs/licenses/)
