# Release Notes Template (Pre-Filled for `v1.0.0-rc.1`)

> **Release Candidate Notice:** Do not publish or push tags until all checks in [RELEASE_CHECKLIST.md](RELEASE_CHECKLIST.md) are reviewed and explicitly approved by the maintainer.

---

## T-Rex GamePilot `v1.0.0-rc.1` (Windows 11 x64 — Release Candidate)

**Release Date:** `YYYY-MM-DD` (Candidate prepared `2026-12-24`)  
**Package:** `TRexGamePilot-1.0.0-rc.1-win-x64.zip` (Self-contained `.NET 10` + `Windows App SDK 2.7.2` — zero external runtime prerequisites)  
**Signing Status:** **Unsigned (`NotSigned`)** — verify `SHA256SUMS.txt` before installing (see SmartScreen disclosure below).  
**License:** MIT License (`LICENSE`, `THIRD_PARTY_NOTICES.md`, `licenses/` bundled).

### Highlights
- **Native Windows 11 WinUI 3 Control Centre:** Fluent `MicaAlt` shell, collapsible sidebar, live search (`Ctrl+K`), keyboard shortcuts (`Ctrl+Shift+O/H/G/P/D/S`), responsive layouts (`1024×680` to `1440×900+`), WCAG 2.1 AA contrast, and persisted `ReducedMotion` support.
- **Honest Read-Only Hardware Telemetry:** Composite standard-user telemetry (`LibreHardwareMonitorLib 0.9.6` with zero kernel drivers + zero-WMI `WindowsNetworkTelemetryProvider` + OS `WindowsDriveInfoStorageProvider` + passive read-only `HWiNFO64` Shared Memory fallback). Missing sensors display honestly as `Unavailable`, never fabricated.
- **Smooth Monotone Live Charts & Gauges:** Fritsch-Carlson monotone cubic spline charts with smart auto-zoom, right-aligned live timelines, area sparklines, Memory ring gauge, and Storage capacity bar.
- **Local Zero-Credential Game Library & Reversible Profiles:** Local Steam/Epic/GOG discovery, manual `.exe` mapping, safe game launch hand-off, declarative reversible game profiles (Windows power plan switching + companion rules), `ProtectedProcessDenylist`, and durable SQLite WAL rollback journal with startup crash recovery.
- **Bounded Performance Recording & Diagnostics:** 450-sample live ring buffer, batched SQLite interval snapshots (`388 KB` over a verified 2-hour simulated session), RFC-4180 CSV export, read-only Intel PresentMon probe, standard-user Windows Event Log diagnostics with `[USER_PROFILE]` path redaction, and 13-topic guided troubleshooting wizard.
- **Capability-Gated Optional Integrations:** Isolated adapters for LibreHardwareMonitor, OpenRGB (clean-room MIT loopback-only TCP SDK client), FanControl (safe companion launch hand-off only), HWiNFO64 (passive read-only SM2), and Intel PresentMon (pure managed PE export verification via `PEReader`). Zero proprietary/GPL companion binaries bundled.
- **Full Desktop Lifecycle:** Persisted Notification Centre with cooldowns & quiet hours, optional Windows desktop toasts, zero-dependency native Win32 system tray, opt-in standard-user `HKCU\...\Run` startup, 3-way active-session close protection, and SQLite backup/restore + corruption recovery.

### Verified Reference Performance (`Baseline 05`, Dell Latitude 5420, i7-1185G7, 32 GB RAM, Windows 11 Pro `26300`, Release `x64`)
- **Warm startup to MainWindow:** `648.1 ms` (target `< 3000 ms`)
- **True 10-minute background tray idle CPU:** `0.224%` avg / `0.93%` peak 5s (target `< 1.0%`)
- **10-minute idle SQLite DB growth:** `0 bytes` (`118,784 -> 118,784 bytes`)
- **10-minute tray Private Bytes:** `105.00 MB` avg (`98.26 -> 106.56 MB`, ~5 MB above aspirational `< 100 MB` goal due to WinUI 3 + `MicaAlt` + LHM + live telemetry buffer; zero handle/thread leaks)
- **Automated Verification:** `113 / 113` xUnit tests PASS, `0` warnings / `0` errors across Debug & Release `x64`, `0` vulnerable NuGet packages, `0` secrets detected.

### Integrity Verification (SHA-256)
Verify downloaded files against `SHA256SUMS.txt` before extracting or installing:
```powershell
Get-FileHash .\TRexGamePilot-1.0.0-rc.1-win-x64.zip -Algorithm SHA256
```

### Install, Upgrade & Uninstall
- **Install / Upgrade (no admin rights required):** Extract the archive and run `powershell -NoProfile -ExecutionPolicy Bypass -File .\Install-TRexGamePilot.ps1`. Upgrades preserve `%LOCALAPPDATA%\TRexGamePilot\` and automatically roll back on failure.
- **Uninstall:** Use Windows **Installed apps** or run `Uninstall-TRexGamePilot.ps1` (preserves `%LOCALAPPDATA%\TRexGamePilot\` by default; pass `-RemoveUserData` to delete local data).
- See [UNINSTALL_AND_DATA_RETENTION.md](UNINSTALL_AND_DATA_RETENTION.md) and [TROUBLESHOOTING.md](TROUBLESHOOTING.md).

### Known Limitations & Honest Disclosures
- **Unsigned Binaries:** No Authenticode / Microsoft Trusted Signing certificate is configured for `v1.0.0-rc.1`. Windows SmartScreen will display an "Unknown publisher" prompt on first launch outside local development machines.
- **Untested Physical Hardware Matrix:** Physically verified on Intel Core i7-1185G7 + Intel Iris Xe (Windows 11 Pro `26300`). Physical NVIDIA RTX/GTX, AMD Radeon/Ryzen, physical multi-GPU laptops, desktop SuperIO fan controllers, older Windows 11 builds (`22H2`–`24H2`), high-DPI (`125%–200%`), Windows High Contrast, and live physical OpenRGB/FanControl/HWiNFO64/PresentMon installs remain **Untested** (see [COMPATIBILITY.md](COMPATIBILITY.md)).
- **Clean VM / Windows Sandbox:** Clean install/upgrade/rollback/uninstall was verified on an isolated local directory + isolated `--data-dir` profile on the development workstation (`WindowsSandbox.exe` is not enabled on this host). Full clean-VM verification on a separate Windows 11 machine without `.NET 10` or `Windows App Runtime` pre-installed is recommended before final `v1.0.0` GA.
- **Standard-User Sensor Limits:** Locked OEM/MSR CPU/GPU temperatures, S.M.A.R.T. wear, and fan RPMs remain `Unavailable` without an optional provider such as HWiNFO64 Shared Memory.
- **Manual Updates Only:** No background auto-updater in v1.0; upgrades are verified manually via `SHA256SUMS.txt`.
