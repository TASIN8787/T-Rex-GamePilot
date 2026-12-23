# Install, Upgrade, Uninstall & Data Retention Guide

T-Rex GamePilot (`v1.0.0-rc.1`) distributes as an **unpackaged, self-contained Windows 11 x64 bundle** requiring **zero Administrator rights** and **zero pre-installed runtimes** (`.NET 10` and `Windows App SDK 2.7.2` are bundled cleanly per ADR-015).

---

## 1. Where Files Live on Your PC

| Purpose | Default Path | Admin Required? |
|---|---|---|
| **Application Binaries** | `%LOCALAPPDATA%\Programs\TRexGamePilot\` | No (standard user) |
| **Start Menu Shortcut** | `%APPDATA%\Microsoft\Windows\Start Menu\Programs\T-Rex GamePilot.lnk` | No |
| **Windows Installed Apps Entry** | `HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\TRexGamePilot` | No |
| **Optional Run-at-Startup Entry** *(off by default)* | `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\TRexGamePilot` | No |
| **User Data (SQLite DB, Logs, Exports, Backups)** | `%LOCALAPPDATA%\TRexGamePilot\` | No |

GamePilot creates **zero Windows Services**, **zero kernel drivers**, **zero `HKLM` machine registry keys**, and **zero files in `Program Files`** by default.

---

## 2. Clean Install (Standard User)

### Option A: Standard Windows Setup Wizard (`Setup.exe`) — Recommended
1. Verify `SHA256SUMS.txt`:
   ```powershell
   Get-FileHash .\TRexGamePilot-Setup-1.0.0-rc.1-x64.exe -Algorithm SHA256
   ```
2. Double-click `TRexGamePilot-Setup-1.0.0-rc.1-x64.exe` and follow the wizard (installs to `%LOCALAPPDATA%\Programs\TRexGamePilot` with zero Administrator elevation required, optional Desktop shortcut, Start Menu shortcut, and Windows Installed Apps uninstaller).

### Option B: Portable ZIP + PowerShell Installer
1. Verify `SHA256SUMS.txt`:
   ```powershell
   Get-FileHash .\TRexGamePilot-1.0.0-rc.1-win-x64.zip -Algorithm SHA256
   ```
2. Extract the full archive to a local folder.
3. Run the per-user installer:
   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\Install-TRexGamePilot.ps1
   ```
4. Launch **T-Rex GamePilot** from the Windows Start Menu.

### Optional Portable / Isolated Profile Run
You can run the app directly from the extracted `app\` folder without installing, and optionally isolate user data into a custom local directory on a fixed drive:
```powershell
.\app\TRex.GamePilot.App.exe --data-dir="C:\Path\To\IsolatedData"
```
*(UNC paths, Alternate Data Streams, symlinks/junctions, and protected Windows system paths are rejected safely.)*

---

## 3. Upgrading & Automatic Rollback on Failure
1. Close T-Rex GamePilot completely (including from the Windows system tray via **Exit GamePilot**).
2. Extract the new release archive and run `Install-TRexGamePilot.ps1`.
3. **What happens automatically:**
   - The installer stages all new files into `TRexGamePilot.staging` and verifies the SHA-256 hash of `TRex.GamePilot.App.exe` plus required legal notices (`LICENSE`, `THIRD_PARTY_NOTICES.md`) before touching your existing install.
   - Your existing installation is moved to `TRexGamePilot.previous` before the new folder is activated.
   - **Failed-Update Recovery:** If copying, verification, or activation fails for any reason, `Install-TRexGamePilot.ps1` removes the broken `.staging` folder and **automatically restores `TRexGamePilot.previous`** so your working installation remains intact.
   - Your `%LOCALAPPDATA%\TRexGamePilot\` SQLite database, profiles, sessions, and backups are **never overwritten or deleted during an upgrade**; forward-only SQLite migrations create an automatic pre-migration backup (`gamepilot-pre-v<N>-*.backup.db`) before altering any schema.

---

## 4. Uninstalling & User Data Retention Policy

### Standard Uninstall (Preserves Your Local Data)
Uninstall from **Windows Settings -> Apps -> Installed apps -> T-Rex GamePilot -> Uninstall**, or run:
```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File "%LOCALAPPDATA%\Programs\TRexGamePilot\Uninstall-TRexGamePilot.ps1"
```
This cleanly removes:
- Application binaries (`%LOCALAPPDATA%\Programs\TRexGamePilot\`)
- Start Menu shortcut (`T-Rex GamePilot.lnk`)
- Opt-in Windows startup entry (`HKCU\...\Run\TRexGamePilot`, if enabled)
- Windows Installed Apps entry (`HKCU\...\Uninstall\TRexGamePilot`)

**By default, `%LOCALAPPDATA%\TRexGamePilot\` is PRESERVED** so you do not lose game profiles, performance history, or backups if you reinstall later.

### Full Uninstall Including User Data Deletion
To delete both the application AND all local SQLite data, logs, exports, and backups in one step:
```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File "%LOCALAPPDATA%\Programs\TRexGamePilot\Uninstall-TRexGamePilot.ps1" -RemoveUserData
```
Alternatively, delete `%LOCALAPPDATA%\TRexGamePilot\` manually at any time, or use **Settings -> Privacy & Data -> Delete All Local Data** inside the app (which runs `PRAGMA secure_delete = ON;`, `PRAGMA wal_checkpoint(TRUNCATE);`, and `VACUUM;` before removing backups).
