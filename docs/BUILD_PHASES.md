# T-Rex GamePilot — Phased Build Prompts

**How to use:** Execute only one phase per Antigravity task. Paste the exact prompt for that phase. Review source changes and test results before advancing. The master constraints in root `AGENTS.md` always apply.

## Universal instruction appended to every phase

For every phase: inspect existing files and Git status first; preserve user changes; state scope and acceptance criteria; implement only this phase; restore/build; run relevant tests; fix introduced errors; update docs; report changed files, exact commands and actual outcomes. Do not silently begin another phase. If a requirement is blocked by an unavailable API, license, toolchain or hardware capability, implement the correct safe unavailable state and document the blocker rather than faking it.

---

## Phase 00 — Environment and design-reference audit (NO SOURCE MODIFICATIONS)

**Prompt to paste:**

```text
/trex-gamepilot-builder

Execute Phase 00 only. Do not create or modify application source code and do not install software.

1. Inspect the current repository, Git status, existing solution/project files and all root instructions.
2. Audit the Windows 11 environment: dotnet --info, installed SDKs, Visual Studio and WinUI workload, Windows SDK/Windows App SDK, Git, PowerShell, WinGet, Antigravity customizations and any available WinApp CLI. Do not assume the commands exist; report unavailable checks honestly.
3. Inventory assets/design-reference. Open and inspect all eight T-Rex GamePilot UI boards if present. Record filenames, dimensions, pages represented, design tokens, any ambiguities and missing boards. Do not claim an image was visually inspected if it could not be opened.
4. Check whether .NET 10 and the current Microsoft WinUI 3 toolchain are installed. Use current official Microsoft documentation for anything version-sensitive. The WinApp CLI is optional and may be preview; do not make it the only build route.
5. Compare the environment with README.md, AGENTS.md and docs/THIRD_PARTY_AND_RESOURCE_REGISTER.md.
6. Produce docs/ENVIRONMENT_AUDIT.md containing: machine/tool versions, prerequisites present/missing, design-board inventory, repository status, risks, and the smallest recommended next steps.
7. Do not install, upgrade, delete or change any software, Windows setting or repository content other than the audit report itself.

Acceptance: a truthful environment audit exists; no app source files or system settings have been changed; a Phase 01 readiness decision is stated.
```

**Gate:** Review the audit and install only the missing prerequisites through their official installers.

## Phase 01 — Product definition, architecture decisions and solution skeleton

**Prompt to paste:**

```text
/trex-gamepilot-builder

Execute Phase 01 only. Read the Phase 00 audit, PRODUCT_SPEC.md, ARCHITECTURE.md, SECURITY_PRIVACY.md and the design reference register.

Create or adapt the repository into a buildable T-Rex GamePilot solution using C#, .NET 10 and native WinUI 3. Before selecting templates/packages, verify current installed SDK and Microsoft-supported project creation guidance.

Tasks:
1. Preserve existing user code. If a solution already exists, inspect and adapt it rather than recreating it.
2. Create a solution with the smallest sensible modular project structure. Start with App, Core, Infrastructure, Hardware, Gaming, Profiles, Performance, Diagnostics and Integrations only where each has a concrete responsibility. Do not create empty projects solely to match a diagram; document any merge decisions.
3. Define project reference direction and ensure no cycles. Core must not reference WinUI or hardware provider packages.
4. Set nullable reference types, implicit usings where appropriate, analyzers and consistent formatting. Add .editorconfig and .gitignore.
5. Add CommunityToolkit.Mvvm, DI/logging and SQLite packages only if needed. Verify current compatible versions and licenses. Avoid adding hardware providers in this phase.
6. Add the composition root, minimal application startup and a basic window that opens reliably.
7. Add xUnit test projects and a smoke test for core startup/configuration where practical.
8. Create or update docs/PRODUCT_SPEC.md, ARCHITECTURE.md, SECURITY_PRIVACY.md, COMPATIBILITY.md, DECISIONS.md and THIRD_PARTY_NOTICES.md.
9. Add GitHub Actions CI for restore, build and tests if the project is ready for it. Do not publish or push.

Do not implement dashboard features, hardware monitoring, game detection or integrations in this phase.

Acceptance: solution restores and builds; app launches to a minimal window; tests pass; project references are acyclic; architecture and dependency choices are documented.
```

**Gate:** Open the application locally and confirm a clean build before UI work.

## Phase 02 — Design system, application shell and navigation

**Prompt to paste:**

```text
/trex-gamepilot-builder

Execute Phase 02 only. Read reference-to-winui-ui skill and inspect the actual board-01 image plus the other boards for shared visual consistency.

Implement the T-Rex GamePilot WinUI design system and persistent app shell:
- T-Rex GamePilot wordmark/logo treatment (use supplied approved artwork if present; otherwise create a simple vector placeholder and clearly mark it for replacement, do not invent a final brand asset).
- Shared colour, typography, spacing, radius and elevation resources matching the boards.
- Sidebar with Overview, Hardware, Cooling, RGB Lighting, Game Library, Profiles, Performance, Diagnostics, Troubleshooting and Integrations; Notifications and Settings in the lower navigation area.
- Top bar with page title/breadcrumb, global search presentation, status, notification button and standard window controls.
- Main content host and subtle bottom status area.
- Expanded/collapsed navigation modes, tooltips and keyboard navigation.
- Reusable card, metric tile, status chip, sensor row, button variants, dialog, toast, loading and empty-state components.

Keep business logic out of the view. Add typed navigation and view-model scaffolding. Do not implement real sensor or game services. Do not add fake readings to production views.

Run the app, inspect at 1440x900 and 1280x720 if possible, and compare with board 01. Verify keyboard focus, accessible names, resizing and no clipped navigation.

Acceptance: all main navigation routes render; design tokens are centralised; shell matches the supplied board; app remains buildable and responsive.
```

**Gate:** Approve the shell and common components before creating every detail page.

## Phase 03 — Build every page layout using typed contracts and design-time-only sample data

**Prompt to paste:**

```text
/trex-gamepilot-builder

Execute Phase 03 only. Inspect all eight reference boards and their page mappings. Implement the complete page inventory and visual states described in PRODUCT_SPEC.md and the boards.

Pages required:
1. Overview dashboard.
2. Hardware overview, CPU, GPU, Memory, Storage, Motherboard and Sensor Compatibility.
3. Cooling overview and fan-curve editor.
4. RGB overview, device groups and lighting controller.
5. Game Library, Add Game and Game Details.
6. Profiles overview, Profile Editor and Restoration History.
7. Performance live view, Gaming Sessions, Session Details and Comparisons.
8. Diagnostics overview, scan progress and report details.
9. Troubleshooting library, guided wizard and completion report.
10. Integrations catalogue and integration detail/status.
11. Notifications centre.
12. Settings subpages: General, Appearance, Startup & Tray, Hardware Monitoring, Performance Recording, Notifications, Game Detection, Profiles & Automation, Cooling, RGB, Integrations, Privacy & Data, Storage & History, Logs & Diagnostics, Updates, Shortcuts and About.

Build navigation, view models, loading/empty/error/unavailable states and reusable controls. Use an explicit DesignTimeDataProvider that cannot be selected by production startup configuration. Label all sample values as design preview data in development. Production mode must show unavailable/loading states until real services are connected.

Do not implement hardware, game scanning, profile actions, RGB, fan control or diagnostics logic yet. Do not make visual buttons silently inert: either connect them to navigation/design-time previews or clearly disable them as “Not implemented yet” in development.

Capture screenshots where the runtime allows. Compare each page against its matching board and record deviations.

Acceptance: all required pages navigate; visual hierarchy is consistent; no production fake data; every page has relevant normal/loading/empty/error/unavailable states; build/tests pass.
```

**Gate:** Approve page completeness and visual consistency before connecting data.

## Phase 04 — Local persistence, settings, migrations and privacy controls

**Prompt to paste:**

```text
/trex-gamepilot-builder

Execute Phase 04 only. Implement local persistence and settings.

1. Use SQLite via Microsoft.Data.Sqlite unless a documented reason justifies another lightweight approach.
2. Implement a database initializer, schema versioning/migrations, transactions, parameterised queries and integrity checks.
3. Create entities/repositories for app settings, game library metadata, profiles, profile action journal, gaming sessions, selected performance snapshots, diagnostic reports and integration preferences. Avoid prematurely persisting every hardware reading.
4. Store data under the Windows per-user app data location. Do not require admin rights.
5. Implement settings service and typed options with defaults matching low-resource mode.
6. Add export/import for app configuration with schema version and strict validation. Never import arbitrary executable actions.
7. Add local data retention, export and deletion controls.
8. Ensure database failure produces a recoverable UI state and useful local log, not a crash loop.
9. Test fresh database, upgrades, rollback, locked database, corrupted database recovery and deletion.

Do not add cloud sync or telemetry uploads.

Acceptance: settings persist across restart; migrations are tested; data stays local; export/import validation and retention controls work; docs describe storage and recovery.
```

## Phase 05 — Hardware provider abstraction and read-only sensor collection

**Prompt to paste:**

```text
/trex-gamepilot-builder

Execute Phase 05 only. Implement the provider-neutral hardware monitoring foundation; do not add fan control.

1. Research current LibreHardwareMonitor project API, package version, supported target frameworks, Windows compatibility and MPL-2.0 obligations. Record the verified facts and source links. Do not assume its API from memory.
2. Define provider contracts in Core, including device discovery, sensor capability, readings, source, timestamps, availability, errors and lifecycle.
3. Implement an adapter in Hardware without leaking provider-specific types into Core or UI.
4. Add coordinated async polling with configurable low-resource/balanced/detailed presets, CancellationToken support, no overlapping cycles, bounded buffers, stale-data handling and deterministic disposal.
5. Cache hardware enumeration and refresh only on an explicit interval/event.
6. Implement a deterministic simulated provider strictly for unit tests and design-time preview; ensure production DI selects the real provider or an honest unavailable provider.
7. Handle unsupported/missing sensors, provider exceptions, device disappearance and concurrent monitoring apps.
8. Add tests for mapping, scheduling, cancellation, stale values, invalid values and provider failure.

Never request elevation at startup. Do not add low-level drivers, overclocking, voltage or fan modification.

Acceptance: real supported read-only sensors reach the service layer; no fake readings in production; polling is cancellable, bounded and tested; missing sensors fail gracefully.
```

## Phase 06 — Hardware pages and compatibility centre

**Prompt to paste:**

```text
/trex-gamepilot-builder

Execute Phase 06 only. Connect the hardware UI to the provider-neutral monitoring services.

Implement CPU, GPU, RAM, Storage, Motherboard and sensor inventory pages. Show device identity and only actually supported readings. Include units, source/provider, last refresh and stale/unavailable states. Add the sensor compatibility page with available, unsupported, unavailable and provider-error categories.

Build live graphs with bounded point collections and low redraw overhead. Avoid third-party chart libraries until maintenance, compatibility, footprint and license have been checked. Show a useful “No supported sensor data found” state.

Ensure the Overview dashboard uses the same service projections, not duplicate polling. Add refresh controls and configurable sampling settings. Verify UI-thread safety and dispose view subscriptions when pages are no longer active.

Acceptance: pages display actual provider data on supported hardware; gracefully show missing sensors; a single polling service feeds all pages; app remains responsive; tests and screenshots are recorded.
```

## Phase 07 — Game detection, library and process association

**Prompt to paste:**

```text
/trex-gamepilot-builder

Execute Phase 07 only. Implement local game discovery and library management.

1. Research current on-disk metadata conventions for Steam, Epic Games and GOG. Use documented or stable local metadata; never ask for or read credentials.
2. Implement separate discovery adapters with user-configurable library folders and permission/error reporting.
3. Support manual executable browsing, multiple executable mappings, duplicate resolution and edit/remove.
4. Store source and confidence for each discovery result.
5. Implement efficient process detection using supported Windows APIs. Handle launcher-to-game process transitions, child processes and false matches without injection or protected-memory access.
6. Allow users to correct the executable association and mark a game as ignored.
7. Implement grid/list library, search, sort, filter, game details, launch hand-off where safe, and refresh.
8. Add tests for malformed manifests, missing folders, duplicate games, inaccessible paths, process exit and ambiguous association.

No DRM bypass, game memory reading, process injection or anti-cheat interaction.

Acceptance: Steam/Epic/GOG detection works for verified supported formats on test data; manual add works; ambiguous detection is visible; no credentials are accessed; library survives restart.
```

## Phase 08 — Game profiles, safe actions and restoration journal

**Prompt to paste:**

```text
/trex-gamepilot-builder

Execute Phase 08 only. Implement the profile model and safe, reversible action engine.

Profile features:
- Global default and per-game profiles.
- Monitoring preset and metrics selection.
- Automatic session recording preference.
- Notification preferences.
- User-selected existing Windows power plan, only after explicit approval and verified supported API.
- Launch user-selected companion applications.
- User-selected allowlist rules for eligible background applications, with exact action preview.

Safety requirements:
1. No killing essential Windows processes, drivers, Defender/security software, anti-cheat or unknown processes.
2. Never write registry “optimisations”, disable security, overclock, undervolt or change BIOS/firmware.
3. Every system action must have a capability check, user approval, captured original value, durable journal record and a tested restoration route.
4. If restoration cannot be guaranteed for an action, do not automate it in this phase.
5. On startup, detect unfinished journal entries and offer a recovery screen. Do not claim recovery is guaranteed after power loss.
6. Support manual profile activation/deactivation and clear status/errors.

Build tests for concurrent game starts, duplicate process events, cancelled launch, game crash, app exit during action, restoration failure and restart recovery.

Acceptance: profile actions are limited to verified safe operations, approval is explicit, journal is durable and rollback behaviour is tested.
```

## Phase 09 — Performance telemetry and gaming sessions

**Prompt to paste:**

```text
/trex-gamepilot-builder

Execute Phase 09 only. Implement low-overhead performance history and gaming sessions.

1. Define a telemetry model independent from hardware provider implementation.
2. Use bounded in-memory buffers/ring buffers for live data and avoid unbounded ObservableCollection growth.
3. Persist session metadata and selected interval snapshots only. Make retention configurable.
4. Start/stop sessions from reliable game process lifecycle events; handle multiple executables, process handoff, crash, manual stop and app restart.
5. Implement live performance charts, session list, session detail, comparison and CSV export.
6. FPS/frame-time/percentile metrics must remain unavailable until an installed, verified provider is connected. Research current PresentMon integration API, compatibility and license before implementing any adapter.
7. CSV export must include units, timestamps and explicit missing-data values.
8. Add a two-hour simulated session test proving bounded memory and reasonable database growth.

Do not fabricate FPS or claim a performance improvement from a simple before/after correlation.

Acceptance: sessions are accurate, persisted and exportable; buffers stay bounded; missing data is honest; performance and storage measurements are documented.
```

## Phase 10 — Diagnostics engine and guided troubleshooting

**Prompt to paste:**

```text
/trex-gamepilot-builder

Execute Phase 10 only. Implement evidence-based local diagnostics and guided troubleshooting.

1. Define diagnostic finding/report contracts with ID, category, severity, timestamp, evidence, data source, rule ID/version, confidence, related hardware/game/session and recommended next investigation.
2. Start with deterministic, unit-tested rules. Separate observation, possible issue, suspected cause and confirmed issue.
3. Collect only relevant, supported local evidence: sensor trends, app logs, session events and selected relevant Windows event-log entries where access is permitted.
4. Design quick scan and full scan with progress, cancellation and partial-result handling.
5. Implement the troubleshooting library and guided wizard for temperature, CPU/GPU usage, memory pressure, storage, fan sensors, game crashes, stutter, low FPS/provider availability, RGB, missing sensors, integration errors and game detection.
6. Any proposed system modification must show exact change, evidence and risk and require explicit user approval; do not implement destructive one-click repair.
7. Reports are local by default, exportable and deletable. Redact unnecessary personal file paths.
8. Add synthetic test cases for false positives and boundary values.

Do not diagnose hardware failure from temperature or utilisation alone. Do not upload reports.

Acceptance: every finding is traceable to evidence and a rule; wizard can be cancelled; no unsafe repairs; reports can be exported and deleted.
```

## Phase 11 — Cooling, RGB and optional third-party integrations

**Prompt to paste:**

```text
/trex-gamepilot-builder

Execute Phase 11 only. Implement the optional integrations layer and capability-gated UI. Do not invent undocumented control APIs.

Research before coding:
- OpenRGB documented SDK/network protocol and current licensing.
- FanControl supported external interfaces, if any; if no safe documented control route exists, use a companion-app hand-off only.
- HWiNFO supported API/SDK and redistribution terms.
- PresentMon supported integration surface and license.
- LibreHardwareMonitor usage/redistribution obligations.
Record evidence, versions, license identifiers and unresolved obligations in docs/THIRD_PARTY_AND_RESOURCE_REGISTER.md and THIRD_PARTY_NOTICES.md.

Implement a common integration contract for identity, version, installed/connected state, compatibility, capabilities, connect/disconnect, health/error and documentation/handoff.

RGB:
- Discover compatible devices through verified provider capabilities.
- Enable colour/effect/brightness/group controls only when the provider confirms support.
- Show unsupported, disconnected, busy and conflict states accurately.

Cooling:
- Separate fan RPM monitoring from fan-speed control.
- Only apply a curve where a supported, documented provider confirms the device/control method.
- Otherwise show current monitoring data (if available) and an “Open FanControl” hand-off; direct control remains disabled.
- Include preview, explicit apply, restore where supported, and clear failure handling.

All integrations are optional. App must launch and operate if none are installed. Do not bundle companion executables unless redistribution is explicitly permitted.

Acceptance: every adapter has a verified supported interface or remains a transparent unavailable/handoff implementation; no private API reverse engineering; all errors are isolated from app startup.
```

## Phase 12 — Notifications, system tray, startup and full lifecycle

**Prompt to paste:**

```text
/trex-gamepilot-builder

Execute Phase 12 only. Implement the full app lifecycle and user-configurable background behaviour.

Implement:
- Notification centre, severity categories, unread/read, dismiss/clear and per-category settings.
- Cooldowns and deduplication to prevent alert spam.
- Windows notifications only when permission/OS support is available.
- Optional run-at-startup behaviour with clear user consent and a visible setting.
- System tray icon and context menu: Open, Overview, Hardware Monitor, monitoring status, Pause/Resume, active game, Quick Diagnostics, Settings and Exit.
- Normal window, minimise, close-to-tray, restore and full exit flows.
- Close confirmation when a session is active: Minimise to Tray, Exit, Cancel.
- On shutdown: stop session recording cleanly, persist required data, attempt supported profile restoration, release hardware provider resources and disconnect optional integrations.
- On next startup: recover unfinished journal entries through a transparent workflow.
- Quiet hours and notification tests.

Do not keep monitoring running when disabled or when no feature requires it. Do not install a Windows service. Do not elevate the app by default.

Acceptance: each lifecycle route works; tray and startup are optional; no orphaned polling workers; active sessions and restoration state are handled honestly; tests cover shutdown/restart/error paths.
```

## Phase 13 — Hardening, compatibility, accessibility and performance verification

**Prompt to paste:**

```text
/trex-gamepilot-builder

Execute Phase 13 only. Perform a comprehensive engineering hardening pass; do not add new feature scope unless required to fix a blocker.

1. Run full Debug and Release builds, all unit/integration tests, analyzers and formatting checks.
2. Run architecture, performance, security and QA reviewer agents in read-only mode; consolidate findings and fix blockers.
3. Test absent sensors, provider crashes, GPU/device removal, multi-GPU, integrated-only, concurrent monitor tools, game process handoff, game crash, database failure, integration missing/disconnect, app exit during profile and restart recovery.
4. Test UI scaling, resizing, keyboard-only operation, focus, accessible names, contrast and reduced-motion behaviour.
5. Measure idle startup, working set/private bytes, CPU over 10 minutes, active monitoring overhead, a two-hour session, database growth and chart responsiveness on the Dell Latitude reference machine where available.
6. Use Windows Performance Recorder/Analyzer or .NET diagnostics only when measurements show a need. Do not make profiling tools runtime dependencies.
7. Verify no fake production data, no hidden upload, no unnecessary privileges, no unbounded buffers and no excessive database writes.
8. Review license files and third-party notices.
9. Update COMPATIBILITY.md with tested hardware/OS matrix and exact evidence. Mark untested combinations as untested, not supported.

Acceptance: no release-blocking test/security issues; measured performance data exists; all limitations are documented; all critical UI paths are testable.
```

## Phase 14 — Packaging, CI/CD and v1.0 release readiness

**Prompt to paste:**

```text
/trex-gamepilot-builder

Execute Phase 14 only. Prepare a release candidate for T-Rex GamePilot; do not publish or push without explicit user approval.

1. Choose MSIX or a conventional installer based on app capabilities, update strategy, permissions and target distribution. Document the decision.
2. Create clean Release x64 publish/package configuration.
3. Add GitHub Actions workflow for restore, build, tests, analyzers and package artifact creation. Use least-privilege permissions and do not store signing secrets in the repository.
4. Add application icon, version metadata, package identity as needed, release notes template and uninstall/data-retention guidance.
5. Include license, third-party notices, privacy policy, README, troubleshooting docs, compatibility matrix and known limitations.
6. Test clean install, first launch, upgrade, failed update/recovery, uninstall, data deletion and standard user operation on a clean Windows test profile.
7. Sign binaries only if a valid certificate is available; accurately report unsigned status otherwise.
8. Verify all bundled binaries can legally be redistributed.
9. Create a release checklist and candidate tag suggestion (do not create/push a public release unless asked).

Acceptance: clean reproducible build/package process, CI success, documented install/uninstall/update behaviour, legal notices present and no critical known release blocker. Report any untested packaging scenario honestly.
```

---

## Universal phase completion template

At the end of every phase, output:

1. **Status:** completed / partially completed / blocked.
2. **Implemented:** concrete functionality, not aspirations.
3. **Files changed:** paths and purposes.
4. **Build:** exact command and result.
5. **Tests:** exact command, pass/fail counts and skipped tests.
6. **Visual verification:** screenshots/viewports inspected or reason not available.
7. **Performance/security observations:** only evidence-backed findings.
8. **Known limitations:** APIs, hardware, packaging, licensing or test gaps.
9. **Next gate:** what the user should review before authorising the next phase.
