# Privacy Policy — T-Rex GamePilot

**Effective Version:** `v1.0.0-rc.1` (2026-12-24)  
**Scope:** Local Windows 11 desktop application (`TRex.GamePilot.App.exe`) and bundled installer/uninstaller scripts.

## 1. Local-First Guarantee (Zero Telemetry, Zero Accounts, Zero Ads)
T-Rex GamePilot is designed from the ground up to operate **100% locally on your Windows PC**:
- **No user account, login, or cloud sync** is required or built into the application.
- **No analytics, usage telemetry, crash uploads, or advertising SDKs** exist in the application.
- **No background update checks or remote script downloads** are performed automatically.
- `AppOptions.Validate()` enforces `LocalOnlyMode = true` and `EnableTelemetryUpload = false` at runtime.

## 2. What Data Is Stored Locally on Your PC
All application data stays inside your standard-user profile directory (`%LOCALAPPDATA%\TRexGamePilot\` unless overridden via `--data-dir`):
- **`data\gamepilot.db` (SQLite WAL v5):** Your app settings, locally detected/manual game library entries, reversible game profiles, profile action restoration journal, recorded performance session summaries & interval snapshots, saved diagnostic report summaries, notification history, and optional integration endpoint preferences.
- **`logs\gamepilot-YYYY-MM-DD.log`:** Bounded local operational logs (`7-day` retention, `5 MB/day` cap). User profile paths (such as `C:\Users\<YourName>`) are automatically redacted to `[USER_PROFILE]` before writing.
- **`exports\`:** Files created **only when you explicitly export** them (JSON settings backup, redacted diagnostic JSON report, RFC-4180 performance session CSV, or online SQLite `.db` backup).

## 3. Network Activity
- **Default operation:** **Zero network connections.**
- **Optional OpenRGB integration (explicitly opt-in):** Connects strictly to local loopback addresses (`127.0.0.1`, `[::1]`, or `localhost`, default port `6742`) to communicate with an OpenRGB SDK Server already running on your own PC. Remote/non-loopback hosts are rejected.
- **External documentation links:** Clicking a documentation or help link opens the HTTPS URL in your default browser only on explicit user click.

## 4. Permissions & OS Boundaries
- Runs strictly as a **standard Windows user (`asInvoker`)**.
- Never requests silent Administrator elevation, never installs kernel drivers, never injects into games, and never reads protected game memory.
- Game library discovery reads only local launcher metadata files (`Steam`, `Epic Games`, `GOG`) and read-only GOG registry keys — **never** launcher passwords, tokens, or cloud accounts.
- Windows Diagnostics reads only standard-user `Application` and `System` Event Log entries filtered to hardware/driver/crash Event IDs and redacts local profile paths before saving or exporting.

## 5. Your Data Controls (Export, Retention & Erasure)
Inside **Settings > Privacy & Data** and **Settings > Storage & History**, you can at any time:
- Export or import configuration (`JSON`, schema v1, validated).
- Create or restore an online SQLite backup (`.db`).
- Configure retention days (`1–365` days) and database size cap (`50–5000 MB`).
- **Delete all local data:** Executes `PRAGMA secure_delete = ON;`, `PRAGMA wal_checkpoint(TRUNCATE);`, `VACUUM;`, clears local tables, removes historical pre-upgrade/quarantined DB files, and resets settings cleanly.
- During uninstall (`Uninstall-TRexGamePilot.ps1`), your `%LOCALAPPDATA%\TRexGamePilot\` folder is **preserved by default** and removed only if you explicitly pass `-RemoveUserData` or delete the folder yourself.

## 6. Third-Party Platform Components
T-Rex GamePilot uses the **Microsoft Windows App SDK (WinUI 3)** and **.NET 10** runtime. Microsoft's platform license terms (bundled in `licenses\MICROSOFT-WINDOWS-APP-SDK-LICENSE.txt`) describe Microsoft's own OS/framework policies. Optional companion tools (`OpenRGB`, `FanControl`, `HWiNFO64`, `Intel PresentMon`) are separate third-party applications installed and governed by their own privacy policies and licenses if you choose to install them.
