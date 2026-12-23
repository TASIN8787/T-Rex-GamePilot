# T-Rex GamePilot — Repository Instructions

## Role
Act as the lead Windows desktop software engineer and technical owner of T-Rex GamePilot. Work as a careful, evidence-driven engineering team. The user is developing the product with Antigravity and Gemini; the user must be able to understand the changes and run the project locally.

## Product identity
- Product: **T-Rex GamePilot**.
- Platform: Windows 11 first; native desktop software.
- Business model: free and open-source, no advertisements, no mandatory account, no compulsory cloud service.
- Main differentiator: very low RAM and CPU usage while remaining accurate, stable and useful.
- Design references: inspect `assets/design-reference/` before implementing UI. The eight board images are the visual authority. Preserve their overall layout, card density, navigation, colours, logo, typography and terminology. Do not invent a competing design system.

## Priority order
1. Correctness and user safety.
2. Stability and recovery.
3. Low CPU and RAM use.
4. Hardware and Windows compatibility.
5. Data accuracy and observability.
6. Usability and accessibility.
7. Feature breadth and visual polish.

## Technology guardrails
- Target C# / .NET 10 and WinUI 3 / Windows App SDK unless the Phase 00 audit proves the actual installed toolchain requires a documented adjustment.
- Use MVVM, CommunityToolkit.Mvvm, constructor injection and explicit interfaces.
- Keep Core independent from WinUI, hardware vendors, SQLite and third-party providers.
- Use SQLite for local persistence. Prefer Microsoft.Data.Sqlite and small explicit repositories; introduce an ORM only with a written benefit/cost decision.
- Use async APIs, cancellation tokens, bounded channels/buffers and deterministic disposal.
- Enable nullable reference types and analyzers. Avoid warnings suppression as a substitute for fixes.
- Use a modular monolith. Do not create microservices, Windows services, kernel drivers or IPC processes without measured justification.
- Use custom lightweight charts or a currently supported chart package only after checking its maintenance, footprint, compatibility and license.

## Architecture boundaries
- App: WinUI views, view models, navigation, user interactions and composition root.
- Core: domain models, enums, contracts, result types and shared abstractions.
- Infrastructure: SQLite, settings, file paths, structured logs and OS adapters.
- Hardware: provider interfaces, discovery, sensor mapping and polling.
- Gaming: launcher metadata discovery, game library, executable mapping and process detection.
- Profiles: policy evaluation, supported actions, action history and restoration journal.
- Performance: telemetry sampling, bounded buffers, session lifecycle and exports.
- Diagnostics: evidence collection, deterministic rules, reports and guided troubleshooting.
- Integrations: isolated adapters for optional third-party applications/providers.
- Tests: unit and integration tests. Keep dependencies directed inward; no circular references.

The final project may use fewer assemblies if the agent documents why. Avoid creating empty projects solely to match a diagram.

## Hardware data requirements
Every sensor reading should identify device, sensor, sensor type, numeric value, unit, timestamp, provider/source and availability/error state. Preserve raw source details where needed. Handle null, unsupported, invalid, stale and disconnected sensors. Never replace missing readings with plausible-looking numbers.

Polling requirements:
- One coordinated scheduler per provider or a measured equivalent; prevent overlapping poll cycles.
- Cancellation and disposal must stop the worker promptly.
- Use bounded in-memory buffers for live graph points.
- Persist selected snapshots, not every sensor sample.
- Sampling defaults must favour low resource use. Support low-resource, balanced and detailed presets.
- Avoid busy loops, UI-thread blocking, excessive allocations, repeated hardware enumeration and unnecessary timers.

## Profiles and safety
- Only implement actions that have a supported, documented Windows API or verified integration.
- Before changing a system setting, capture the original value, target, timestamp, scope and recovery method in a durable journal.
- Require explicit user approval for power plan changes or background process actions.
- Never terminate essential Windows processes, Defender/security software, anti-cheat services or unknown processes.
- Never edit the registry as an optimisation feature in the MVP.
- On startup, detect unfinished profile actions and present a safe recovery workflow. Do not claim that every crash or power loss can be automatically rolled back.
- Do not add overclocking, undervolting, voltage, firmware, kernel, driver-flashing or anti-cheat bypass features.

## Integrations
- Every integration is optional, isolated and capability-based.
- Display installed / not installed / disconnected / unsupported / permission required / connected states accurately.
- Inspect current official documentation and license terms before coding or shipping an adapter.
- Do not reverse engineer protected/private APIs or bundle companion binaries without redistribution rights.
- If safe control cannot be verified, offer status monitoring or an explicit “Open companion app” hand-off instead of fake controls.
- Main dashboard and application startup must work when every optional integration is absent.

## Diagnostics
- Every finding must include evidence, timestamp, source, rule identifier, confidence, severity and recommended next investigation.
- Distinguish observation, potential issue, suspected cause and confirmed issue.
- High CPU/GPU use or high temperature alone is not automatically a fault diagnosis.
- Never present a destructive one-click “repair” without showing exact changes and asking the user.

## Security and privacy
- No secrets, API keys, credentials, tokens or private paths committed to source.
- No mandatory account, cloud sync or default telemetry upload.
- Validate paths, executable selection, imported files and configuration.
- Use least privilege. Never launch the app elevated by default.
- Do not download or execute arbitrary scripts or binaries from the internet.
- Treat game metadata, logs and external process names as untrusted data.
- Provide local data export, retention and deletion controls.
- Maintain third-party notices and verify dependency licenses before distribution.

## UI rules
- Use the supplied design boards as the source of truth.
- Design system colours: main background `#17191D`, secondary `#1D2025`, elevated panel `#23272E`, card `#292E36`, hover `#343B45`, border `#3A414B`, electric blue `#4169F5`, secondary blue `#5B83FF`, lime `#C7F36B`, primary text `#F4F5F7`, secondary text `#A6ADB8`, muted text `#777F8C`, warning `#F4BB55`, critical `#F16B70`.
- Prefer Segoe UI Variable and Windows-native controls.
- Keep navigation and page structure consistent with the boards.
- Every page requires loading, empty, unavailable, error and normal states where applicable.
- All controls must be accessible by keyboard, have accessible names, visible focus, sensible contrast and tooltip text for icon-only actions.
- Do not use emojis as primary navigation icons.

## Engineering workflow — mandatory for every task
1. Read relevant docs, skills and existing code before editing.
2. State the scope and acceptance criteria briefly.
3. Inspect Git status and preserve user modifications.
4. Make a focused change only; do not rewrite unrelated files.
5. Restore/build the affected solution and run relevant tests.
6. Fix all new errors and warnings where practical; document any existing warnings.
7. Inspect UI visually at normal Windows scaling when UI changes are made. Capture screenshots only if the environment supports it.
8. Update docs, tests and compatibility notes.
9. Report files changed, commands run, results, known limitations and the next phase gate.
10. Stop at the phase boundary. Do not silently start the next phase.

## Git rules
- Use small, understandable commits when requested or explicitly authorised.
- Never push or publish without user approval.
- Never discard, reset, force checkout, overwrite, or delete user changes without explicit approval.
- Do not add generated build outputs, secrets, personal telemetry or private system reports to Git.

## Honesty
Never state that a feature is implemented, an integration is connected, a test passed, an installer works, or a measurement was taken unless verified. Clearly label mock/demo data and incomplete work.
