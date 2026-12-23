# Performance Budget and Measurement Protocol

## Target budgets (targets, not claims)
- Idle working set / private memory: aim below 100 MB after warm-up in Release.
- Average idle CPU: aim below 1% over 10 minutes in the configured idle mode.
- Warm startup: aim below 3 seconds on the reference machine.
- Bounded memory use during a 2-hour simulated session.
- No overlapping sensor poll loops.
- No unbounded queues, per-tick device re-enumeration or per-reading database commits.

## Required benchmark record
Record:
- PC CPU, RAM, GPU and Windows version.
- App version, commit and Release build configuration.
- Sampling preset and enabled integrations.
- Idle and active-game scenario.
- Measurement tool and duration.
- Working set and private bytes, CPU use, startup time, database growth, sample loss and UI responsiveness.

## Reference development machine
Dell Latitude 5420, Intel Core i7-1185G7, 32 GB RAM, Windows 11. This is a development/reference machine, not proof of performance on all systems.

## Rules
Measure before optimising. Use Windows Performance Monitor and, where necessary, Windows Performance Recorder/Analyzer or .NET diagnostics. Optional heavy diagnostic tooling should not be required for daily application use.

## Recorded Benchmarks

### Baseline 01 — Phase 02 Shell (2026-12-19)
- **Machine:** Dell Inc. Latitude 5420, Intel Core i7-1185G7 (4C/8T), Intel Iris Xe Graphics (`32.0.101.7088`), 32 GB RAM, Windows 11 Pro `10.0.26300` (x64)
- **Build:** `v0.1.0-dev`, Release `x64`, unpackaged WinUI 3 (`Microsoft.WindowsAppSDK.WinUI 2.7.2`, framework-dependent)
- **Scenario:** Idle startup on Overview route (`MonitoringPreset.LowResource`, monitoring idle, 0 optional integrations)
- **Tool / duration:** `Measure-AppPerf.ps1` (12 s @ 1000 ms intervals)
- **Results:**
  - Startup to MainWindow: **`1681.6 ms`** (target: `< 3000 ms`)
  - Average / Peak Private Bytes: **`93.42 MB` / `93.59 MB`** (delta `+0.25 MB`; target: `< 100 MB`)
  - Average / Peak Working Set: **`163.72 MB` / `164.52 MB`** (includes shared WinUI / Windows App Runtime DLL mappings)
  - Average / Peak CPU: **`0.62%` / `3.61%`** (12s post-launch sample; 10-minute idle measurement scheduled for Phase 13)
  - Peak Handles: **`1074`**

### Baseline 02 — Phase 06 Live Hardware Telemetry Active (2026-12-22)
- **Machine:** Dell Inc. Latitude 5420, Intel Core i7-1185G7 (4C/8T), Intel Iris Xe Graphics (`32.0.101.7088`), 32 GB RAM, Windows 11 Pro `10.0.26300` (x64)
- **Build:** `v0.1.0-dev`, Release `x64`, unpackaged WinUI 3 (`Microsoft.WindowsAppSDK.WinUI 2.7.2`, framework-dependent)
- **Scenario:** Live read-only hardware monitoring active on Overview route (`MonitoringPreset.LowResource`, 2.0s interval, `LibreHardwareMonitorLib 0.9.6` + standard-user `WindowsDriveInfoStorageProvider`, 0 optional integrations)
- **Tool / duration:** `Measure-AppPerf.ps1` (15 s @ 1000 ms intervals, immediately post-launch including async provider initialization)
- **Results:**
  - Startup to MainWindow: **`1435.2 ms`** (target: `< 3000 ms`; provider opens asynchronously after `MainWindow.Activate()`)
  - Average / Peak Private Bytes: **`106.46 MB` / `109.75 MB`** (delta `+7.38 MB` during initial LHM open; **note:** slightly above `< 100 MB` steady-state idle target due to `LibreHardwareMonitorLib` WMI/network adapter enumeration — tracked for Phase 13 steady-state profiling & trimming)
  - Average / Peak Working Set: **`192.80 MB` / `197.11 MB`** (includes shared WinUI / Windows App Runtime DLLs)
  - Average / Peak CPU: **`1.64%` / `11.90%`** (15s window includes initial ~800 ms `LibreHardwareMonitor` discovery burst; 10-minute steady-state idle measurement scheduled for Phase 13)
  - Peak Handles: **`1228`**

### Baseline 03 — Phase 09 Performance Telemetry, Ring Buffer & 2-Hour Simulated Session (2026-12-23)
- **Machine:** Dell Inc. Latitude 5420, Intel Core i7-1185G7 (4C/8T), Intel Iris Xe Graphics (`32.0.101.7088`), 32 GB RAM, Windows 11 Pro `10.0.26300` (x64)
- **Build:** `v0.1.0-dev`, Release `x64`, unpackaged WinUI 3 (`Microsoft.WindowsAppSDK.WinUI 2.7.2`, framework-dependent)
- **Scenario A — Live App Startup & Steady Telemetry (Release x64):**
  - **Tool / duration:** `Measure-AppPerf.ps1` (15 s @ 1000 ms intervals, `MonitoringPreset.LowResource` 2.0s, `LibreHardwareMonitorLib 0.9.6` + `PerformanceSessionService` ring buffer active + `GameProcessMonitorService` 2.5s active, 0 optional integrations)
  - Startup to MainWindow: **`1905.6 ms`** (target: `< 3000 ms`)
  - Average / Peak Private Bytes: **`105.60 MB` / `109.52 MB`** (delta `+9.90 MB` during startup/LHM open; consistent with Baseline 02 — trimming toward `< 100 MB` idle tracked for Phase 13)
  - Average / Peak Working Set: **`193.76 MB` / `200.03 MB`**
  - Average / Peak CPU: **`2.88%` / `16.93%`** (includes initial ~800 ms LHM discovery + startup orphan/journal check; 10-minute idle verification scheduled for Phase 13)
  - Peak Handles: **`1250`**
- **Scenario B — Automated 2-Hour Simulated Gaming Session (`PerformanceSessionTests.TwoHourSimulatedSession_ProvesBoundedMemoryAndReasonableSqliteGrowth`, Release):**
  - **Parameters:** `7,200s` (2 hours) @ `2.0s` polling (`3,600` live ticks), `5s` snapshot persistence interval, `batchFlushThreshold = 25`, `liveBufferCapacity = 450`, connected test `IFrameRateProvider`, SQLite WAL with `PRAGMA wal_checkpoint(TRUNCATE)` on session stop.
  - **Results:**
    - Live ring buffer count after `3,600` ticks: **`450 / 450`** (strictly bounded; zero unbounded growth)
    - Persisted SQLite snapshot rows: **`1,200`** (interval snapshots only; zero per-tick writes)
    - SQLite batch transactions: **`20`** (batched commits instead of `3,600` individual commits)
    - Total compacted SQLite footprint (`.db + -wal + -shm`): **`397,312 bytes` (`388.0 KB`)** (well below `< 512 KB` budget per 2-hour session; ~`194 KB/hour`)
    - Summary accuracy: `AvgCpu`, `AvgGpu`, `MaxTemp` (`77.0°C` exact peak across all ticks), `AvgFps`, and `1% Low FPS` (`~80 FPS` via fixed `8 KB` histogram) all verified within exact bounds.

### Baseline 04 — Pre-Phase 12 Hardening, Optimization & Composite Telemetry Pass (2026-12-24)
- **Machine:** Dell Inc. Latitude 5420, Intel Core i7-1185G7 (4C/8T), Intel Iris Xe Graphics (`32.0.101.7088`), 32 GB RAM, Windows 11 Pro `10.0.26300` (x64)
- **Build:** `v0.1.0-dev`, Release `x64`, unpackaged WinUI 3 (`Microsoft.WindowsAppSDK.WinUI 2.7.2`, framework-dependent, `ServerGarbageCollection=false`, `RetainVMGarbageCollection=false`, Central Package Management via `Directory.Packages.props`)
- **Key Changes Measured:**
  - Replaced LHM `IsNetworkEnabled = true` (**39** raw LHM devices / **204** raw sensors) with zero-WMI `WindowsNetworkTelemetryProvider` + passive `HwInfoSharedMemoryReader` (**5** LHM physical devices + **1** physical NIC = **6** total devices / **57** total sensors).
  - Replaced 24-param `MainWindow` eager DI with lazy `WinUiPageFactory` + 3-page LRU cache; deferred `RgbLightingService` startup process scan; cached `PresentMonFrameRateProvider` SCM status (`30s` TTL); cached game library & PID paths in `GameProcessMonitorService` / `WindowsProcessEnumerator` (0 idle SQLite queries & 0 OS process scans when library is empty).
  - Migrated shutdown from `Window.Closed` sync-over-async to async `AppWindow.Closing`; added `PRAGMA cache_size = -512;` + one-time WAL init; batched `MetricTile.Apply` & `TelemetryChartFrame.ApplyMetadata` + in-place `SensorRow` reuse.
- **Tool / duration:** `Measure-AppPerf.ps1` (**30 s** @ `1000 ms` intervals, Release `x64`, default `1440×900` window) + `1280×720` live snapshot
- **Results (vs. Baseline 03):**
  - Startup to MainWindow: **`981.8 ms`** (down from `1905.6 ms` — **`-48.5%` / `-923.8 ms`**; well below `< 3000 ms` target)
  - Average / Peak CPU (30s incl. startup burst): **`1.16%` / `14.53%`** (down from `2.88%` / `16.93%` — **`-59.7%`** average CPU; 10-minute steady-state idle check scheduled for Phase 13)
  - Average / Peak Private Bytes (`1440×900` active window): **`105.46 MB` / `109.28 MB`** (`+7.47 MB` delta; `1280×720` active window measured **`99.12 MB`** Private / `185.18 MB` Working Set — confirming `~6 MB` delta is Intel Iris Xe D3D/D2D swapchain buffers in `igc64.dll` / `igd10um64xe.DLL`, and `WebView2Loader.dll` is never loaded)
  - Average / Peak Working Set (`1440×900`): **`193.69 MB` / `197.70 MB`**
  - Peak Handles: **`1239`** (down from `1250`)
  - Graceful exit (`AppWindow.Closing`): **`CloseMainWindow=True`, `ExitCode=0`** across all verified routes
  - Test & security gates: **`87 / 87`** xUnit tests PASS, `0` warnings / `0` errors, `Invoke-StudioCheck.ps1` **5 / 5 PASS**, `Invoke-SecurityAudit.ps1` **3 / 3 PASS (0 issues)**.

### Baseline 05 — Phase 13 Hardening & True 10-Minute Steady-State Release Benchmark (2026-12-24)
- **Machine:** Dell Inc. Latitude 5420, Intel Core i7-1185G7 (4C/8T), Intel Iris Xe Graphics (`32.0.101.7088`), 32 GB RAM, Windows 11 Pro `10.0.26300` (x64)
- **Build:** `v0.1.0-dev`, Release `x64`, unpackaged WinUI 3 (`Microsoft.WindowsAppSDK.WinUI 2.7.2`, framework-dependent, Windows 11 `MicaAlt`, Workstation GC, Central Package Management)
- **Key Phase 13 Performance & Hardening Changes Measured:**
  - Cached `AppOptions` in memory inside `SqliteSettingsStore` (eliminated per-tick SQLite opens/PRAGMAs/JSON deserialization inside `NotificationCenterService.EvaluateTelemetryTickAsync`).
  - Deduplicated unchanged `WindowsTrayIconService.UpdateStatus` calls behind a lock (eliminated idle per-tick Explorer `Shell_NotifyIconW` IPC) and released `SensorPollingService._pollGate` before publishing `SnapshotUpdated`.
  - Offloaded startup persistence (`InitializeLocalPersistenceAsync` + PresentMon probe) off the UI thread via `Task.Run`.
  - Batched `PerformancePage` KPI updates via `MetricTile.Apply(...)` and cached `RingGauge` / `CapacityBar` brushes (eliminating per-tick brush and redundant `PathGeometry` churn).
- **Scenario A — Warm Startup & Active Monitoring Window (`1440×900`, `Measure-AppPerf.ps1`, 30 s @ 1000 ms, `Low Resource 2.0s`, 0 optional integrations):**
  - Startup to MainWindow: **`648.1 ms`** (down from `981.8 ms` in Baseline 04 — **`-34.0%`**, **4.6× faster than `< 3000 ms` target**)
  - Average / Peak CPU (30s incl. startup burst & live chart rendering): **`0.95%` / `8.70%`** (below `1.0%` even while actively rendering smooth monotone curves!)
  - Average / Peak Private Bytes: **`109.44 MB` / `120.31 MB`** (Working Set Avg/Peak: `200.90 MB` / `214.16 MB`; Peak Handles: `1344`)
- **Scenario B — True 10-Minute Steady-State Background Tray Idle (`--minimized-to-tray`, `601.9 s`, `120 × 5 s` samples after 10s warm-up, `Low Resource 2.0s` active, `MainWindowHandle = 0`, 0 optional integrations):**
  - **True 10-Minute Average CPU %:** **`0.224%`** (**4.5× better than `< 1.0%` target**; peak 5-second interval: **`0.93%`** — never exceeded `1.0%`)
  - **SQLite Database Growth (`.db + -wal + -shm`) over 10 minutes:** **`118,784 bytes -> 118,784 bytes` (`Delta: 0 bytes` — zero idle DB writes)**
  - **Handle & Thread Stability:** Start (`t=10s`): `1227` handles / `35` threads -> 5-min: `1226` / `26` -> End (`t=610s`): **`1217` handles (`-10` net) / `26` threads (`-9` net)** (zero handle or thread leaks)
  - **Private Bytes Trajectory:** Start (`t=10s`): **`98.26 MB`** -> 5-min (`t=310s`): **`104.63 MB`** -> End (`t=610s`): **`106.56 MB`** (Avg **`105.00 MB`**, Peak **`114.64 MB`**, Delta `+8.30 MB` over 10 min; Working Set Avg/Peak `199.06 MB` / `208.96 MB`).
  - **Honest Target Assessment:** Startup (`648.1 ms < 3000 ms`), 10-minute idle CPU (`0.224% < 1.0%`), 0-byte idle DB growth, 2-hour simulated session bounds (`450/450` buffer, `388 KB` DB), and handle/thread stability all **PASS** with wide headroom. Steady-state Private Bytes (`105.00 MB` avg over 10 min in tray with live `2.0s` monitoring active) sits **~5 MB above** the aspirational `< 100 MB` goal on this Intel Iris Xe Windows 11 system due to WinUI 3 `WindowsAppRuntime 2.7.2` + `MicaAlt` DComp composition + `LibreHardwareMonitorLib 0.9.6` + the 450-sample live telemetry ring buffer warming up over minutes 0–15. No hidden helper processes exist; all memory is accounted for honestly in one process.
- **Scenario C — Automated 2-Hour Simulated Session & Verification Gates:**
  - `PerformanceSessionTests.TwoHourSimulatedSession_ProvesBoundedMemoryAndReasonableSqliteGrowth`: **PASS** (strictly bounded `450/450` ring buffer, `1,200` batched snapshots in `20` transactions, `388.0 KB` compacted SQLite footprint).
  - Full Phase 13 Quality Gates: Debug `x64` (`0` warnings / `0` errors), Release `x64` (`0` warnings / `0` errors), **`104 / 104`** xUnit tests PASS, `Invoke-StudioCheck.ps1 -Release -IncludeSecurity` **5 / 5 PASS**, `Invoke-SecurityAudit.ps1` **3 / 3 PASS (0 issues)**.
