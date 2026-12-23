# T-Rex GamePilot — User Guide

Welcome to **T-Rex GamePilot**, a free, open-source, local-first Windows 11 gaming PC control centre built to stay fast, transparent, and anti-cheat safe.

---

## 1. First Launch & Reading Your Dashboard

When you open **T-Rex GamePilot**, it lands on the **Overview** screen:
- **Top Status Bar:** Collapses into a clean single-line `System healthy` strip when sensors are operating normally, and expands automatically if any thermal, memory, or recovery warning needs your attention.
- **Core Metric Tiles:** Live **CPU load** (with sparkline), **GPU load / clock / VRAM**, **Memory usage** (ring gauge), and **OS Storage usage** (capacity bar).
- **Live Smooth Charts:** Real-time CPU & GPU utilization and System Temperatures drawn with smooth monotone curves and smart auto-zoom. Hover over any chart to inspect individual historical points.
- **Honest Unavailable Sensors:** Because GamePilot runs as a standard Windows user (`asInvoker`) without installing risky kernel drivers, locked laptop/OEM thermal or fan registers show honestly as `—` (`Unavailable`) rather than fake `0` readings. Open **Hardware -> Sensor Compatibility** to inspect every sensor's exact status.

### Keyboard Shortcuts
| Shortcut | Action |
|---|---|
| `Ctrl + Shift + O` | Open **Overview** |
| `Ctrl + Shift + H` | Open **Hardware Monitor** |
| `Ctrl + Shift + G` | Open **Game Library** |
| `Ctrl + Shift + P` | Open **Performance** |
| `Ctrl + Shift + D` | Open **Diagnostics** |
| `Ctrl + Shift + S` | Open **Settings** |
| `Ctrl + B` | Collapse / expand sidebar rail |
| `Ctrl + K` | Focus global search (`Search games, sensors, settings...`) |

---

## 2. Managing Your Game Library

1. Open **Game Library** (`Ctrl + Shift + G`).
2. Click **Scan Libraries** to detect locally installed games from **Steam**, **Epic Games**, and **GOG** (zero account logins or credentials required — reads only local manifest files).
3. If your games live on a secondary drive, add custom folders in **Settings -> Game Detection**.
4. Click **Add Game Manually** to browse for any standalone `.exe` game or add extra executable mappings (helpful when a game's launcher spawns a different game binary).
5. Click **Launch** on any game to start it safely via Windows Explorer / validated launcher URI.

---

## 3. Creating & Using Safe Reversible Game Profiles

GamePilot profiles never tweak the Windows Registry, never overclock hardware, and never kill Windows/Defender/anti-cheat processes (`ProtectedProcessDenylist`).

1. Open **Profiles**.
2. Create a new profile (or customize an existing one) and choose reversible actions:
   - **Windows Power Plan:** e.g., switch to *High Performance* while gaming and restore *Balanced* on exit.
   - **Companion Apps:** Launch helpful tools (like a streaming or voice app) or politely close/relaunch non-protected apps.
   - **Monitoring & Alert Rules:** Adjust polling preset or suppress non-critical alerts while playing.
3. Link the profile to any game in your **Game Library**.
4. **Crash Safety:** Every system change is written to the local SQLite WAL **Restoration Journal** *before* it runs. If your PC crashes or loses power mid-game, GamePilot detects unfinished entries on next launch and prompts you to restore your original settings safely.

---

## 4. Recording & Comparing Performance Sessions

1. Open **Performance** (`Ctrl + Shift + P`).
2. Start a manual session or turn on **Auto-Record Gaming Sessions** under **Settings -> Performance Recording**.
3. GamePilot records bounded interval snapshots into SQLite WAL (minimal disk I/O — verified at `~194 KB/hour`), tracks peak temps/loads, and computes session summaries.
4. Click **Gaming Sessions** to replay past session charts, **Compare Sessions** side by side, or **Export CSV** (RFC-4180 format with UTC timestamps and explicit units).
5. **Want FPS & 1% Low?** GamePilot never injects into games (zero anti-cheat risk). Install **Intel PresentMon** (MIT) separately and verify its status under **Integrations**.

---

## 5. Diagnostics & Guided Troubleshooting

1. Open **Diagnostics** (`Ctrl + Shift + D`) and run a **Quick Scan** or **Full 5-Stage Scan**.
2. GamePilot checks storage headroom, recent standard-user `Application` and `System` Windows Event Log crash/driver events, active thermal/memory pressure, and restoration journal health.
3. Click **Export Redacted JSON** to save a shareable support report where your Windows username/profile path is automatically scrubbed to `[USER_PROFILE]`.
4. Open **Troubleshooting** to walk through 13 evidence-backed playbooks and an interactive 5-step wizard.

---

## 6. Optional Companion Integrations (Zero Bundled Bloat)

GamePilot works cleanly with **zero** companion tools installed. If you already use any of these tools, open **Integrations** to connect them safely:
- **HWiNFO64 (Passive Read-Only):** Enable *Shared Memory Support* inside HWiNFO64 to unlock deeper CPU/GPU/Fan/S.M.A.R.T. sensors without elevating GamePilot. *(Free HWiNFO turns off Shared Memory after 12 hours; continuous/commercial use requires HWiNFO Pro.)*
- **OpenRGB (RGB Lighting):** Start OpenRGB's SDK Server on `127.0.0.1:6742` to sync RGB colors, brightness, and effects with built-in vendor conflict warnings and prior-state restoration.
- **FanControl (Cooling Hand-Off):** Keep fan RPM monitoring read-only in GamePilot and launch your locally installed `FanControl.exe -w` cleanly from the **Cooling** screen.
- **Intel PresentMon (FPS Probe):** Detects your locally installed `PresentMonService` & `PresentMonAPI2Loader.dll` cleanly without loading untrusted DLLs.

---

## 7. System Tray, Startup, Backups & Privacy Controls

- **Startup & Tray (`Settings -> Startup & Tray`):** All background behaviors are strictly opt-in. Enable *Run at Windows sign-in* (`HKCU\...\Run`, no Windows Service), *Start minimised to tray*, or *Minimise to tray on close*. If a performance session is actively recording when you close the window, GamePilot always asks whether to Minimise, Exit, or Cancel.
- **Backups & Privacy (`Settings -> Storage & History` & `Privacy & Data`):** Export/import JSON settings, create/restore online SQLite `.db` backups, adjust retention days, or securely erase all local data (`PRAGMA secure_delete = ON; VACUUM;`).
- **Uninstalling:** Open Windows **Settings -> Apps -> Installed apps -> T-Rex GamePilot -> Uninstall**. During uninstall you are asked whether to keep or delete `%LOCALAPPDATA%\TRexGamePilot` (default: **Keep your data**).
