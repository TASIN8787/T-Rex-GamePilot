# Troubleshooting Guide — T-Rex GamePilot

This guide covers common installation, sensor telemetry, gaming session, integration, and storage issues on Windows 11 x64.

---

## 1. Windows SmartScreen Shows "Windows protected your PC"
**Cause:** `v1.0.0-rc.1` is an **unsigned release candidate** (`NotSigned` — no commercial Authenticode or Microsoft Trusted Signing certificate is attached yet).  
**Resolution:**
1. Verify the downloaded archive against `SHA256SUMS.txt` from the official release before running anything:
   ```powershell
   Get-FileHash .\TRexGamePilot-1.0.0-rc.1-win-x64.zip -Algorithm SHA256
   ```
2. Extract the full ZIP archive locally (do not run scripts from inside a compressed Explorer preview).
3. If SmartScreen prompts on first launch, confirm the SHA-256 matches, click **More info** -> **Run anyway**.

---

## 2. Some CPU/GPU Temperatures, Clocks, or Fan RPMs Show `Unavailable` (`—`)
**Cause:** T-Rex GamePilot runs strictly as a standard Windows user (`asInvoker`) and **never installs kernel drivers** (zero `WinRing0.sys`, zero anti-cheat risk). On many laptops and locked OEM motherboards, Windows restricts direct MSR, Embedded Controller (EC), and SuperIO access from standard-user processes. GamePilot displays missing sensors honestly as `Unavailable` rather than showing fake `0` values.  
**Options:**
- **Recommended standard-user upgrade (optional):** Install and run **HWiNFO64** (separately) and enable **Settings -> General -> Shared Memory Support**. GamePilot passively reads `Global\HWiNFO_SENS_SM2` in read-only mode and merges available sensors automatically. *(Note: HWiNFO freeware turns off Shared Memory after 12 hours; continuous/commercial use requires HWiNFO Pro.)*
- Inspect **Hardware -> Sensor Compatibility** to see exact per-sensor availability (`Available`, `Unavailable`, `Unsupported`, `Errors / Stale`).

---

## 3. FPS, 1% Low, and Frame-Time Show `Unavailable`
**Cause:** GamePilot never injects into games, never hooks DirectX/Vulkan/DXGI, and never fabricates FPS numbers.  
**Resolution:**
- Install **Intel PresentMon** (MIT) separately and ensure `PresentMonService` is running.
- Check **Integrations -> Intel PresentMon** to verify installation and service status.
- Even without PresentMon, CPU, GPU, Memory, Disk, and Network session summaries and timeline charts record normally.

---

## 4. A Game Was Not Auto-Detected or Uses a Separate Launcher
**Resolution:**
1. Go to **Games** and click **Scan Libraries** to refresh Steam (`libraryfolders.vdf`), Epic Games (`.item`), and GOG (`goggame-*.info` / Registry).
2. Add custom library folders in **Settings -> Game Detection**.
3. Use **Add Game Manually** to pick the game's `.exe` directly, or edit an existing game entry to add secondary executable mappings (for games whose launcher spawns a different game binary).

---

## 5. Cooling Fan Curves Cannot Be Edited Directly Inside GamePilot
**Cause:** GamePilot keeps fan RPM monitoring read-only unless a verified provider exposes a safe external write API, preserving your motherboard UEFI/BIOS and GPU VBIOS fail-safe curves.  
**Resolution:**
- Use **Cooling -> Open FanControl** if you have Rem0o's **FanControl** installed separately (GamePilot launches your local `FanControl.exe -w` cleanly), or adjust fan curves directly in UEFI/BIOS.

---

## 6. RGB Controls Are Unavailable or Flicker
**Cause:** RGB control requires a separately installed **OpenRGB** server running locally on loopback (`127.0.0.1:6742`). Flickering occurs when another vendor RGB suite competes for the same hardware controllers.  
**Resolution:**
1. Open **OpenRGB -> SDK Server -> Start Server** (port `6742`).
2. In GamePilot, open **RGB Lighting** and click **Connect**.
3. Review the **Conflicting Vendor RGB Apps** notice (e.g., iCUE, Armoury Crate, MSI Center, G HUB, Synapse, L-Connect, SignalRGB) and close conflicting apps before applying lighting changes.

---

## 7. Upgrade Failed Midway or App Will Not Start After Upgrade
**Automatic Rollback:** `Install-TRexGamePilot.ps1` stages the new version into a separate `.staging` folder, verifies the executable's SHA-256 hash, moves your previous installation to `.previous`, and **automatically restores `.previous`** if activation fails.  
**If you see "T-Rex GamePilot is currently running":**
- Right-click the T-Rex GamePilot icon in the Windows system tray and choose **Exit GamePilot**, then re-run `Install-TRexGamePilot.ps1`.

---

## 8. Database Corruption Warning or Settings Reset Needed
**Automatic Quarantine:** If `gamepilot.db` is damaged (e.g., sudden power loss), GamePilot automatically moves the damaged files to `data\gamepilot.db.corrupt-<timestamp>-<id>`, recreates a clean WAL database, and notifies you.  
**Restore From Backup:**
1. Open **Settings -> Storage & History**.
2. Click **Restore Backup...** and select a previously exported `.db` backup file. GamePilot validates integrity (`PRAGMA quick_check`) and saves a pre-restore safety copy automatically before swapping.

---

## 9. Collecting a Privacy-Safe Diagnostic Report
1. Open **Diagnostics** and run a **Quick Scan** or **Full Scan**.
2. Click **Export Redacted JSON** (saved locally under `%LOCALAPPDATA%\TRexGamePilot\exports\`).
3. Verify that all personal profile paths appear as `[USER_PROFILE]` before sharing any report in a GitHub issue.
4. Local logs are located at `%LOCALAPPDATA%\TRexGamePilot\logs\gamepilot-YYYY-MM-DD.log` (also path-redacted).
