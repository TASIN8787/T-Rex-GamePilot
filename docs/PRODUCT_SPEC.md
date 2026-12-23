# T-Rex GamePilot — Product Specification

## Product promise
A lightweight, local-first Windows gaming PC control centre for hardware visibility, game library management, safe game profiles, performance history, diagnostics and optional integrations.

## Main navigation
1. Overview
2. Hardware
3. Cooling
4. RGB Lighting
5. Game Library
6. Profiles
7. Performance
8. Diagnostics
9. Troubleshooting
10. Integrations
11. Notifications
12. Settings

## Core modules

### Overview
At-a-glance CPU/GPU/RAM/storage/network/temperature status; active game/profile; supported sensor health; recent sessions; recent diagnostic findings; quick actions.

### Hardware
Device inventory and details for CPU, GPU, memory, motherboard, storage and network adapters. Show only supported readings and disclose the provider and last update time. Include a sensor compatibility page.

### Cooling
Monitor fan RPM and supported temperature sources. Advanced control is exposed only through a verified, supported integration and capability model. If no reliable control route exists, keep controls disabled and provide a companion-app hand-off. No kernel driver or proprietary controller in the MVP.

### RGB Lighting
Show supported devices and capabilities. Use a documented OpenRGB integration only after current API/protocol and license review. Device group, effect, colour, brightness and profile UI is conditional on actual provider capabilities. No in-house driver in MVP.

### Game Library
Discover Steam/Epic/GOG local installations where supported, plus manual executable selection. Store local metadata, detection source and confidence. No credentials, DRM bypass or protected game-memory access.

### Profiles
Game-linked profiles for monitoring, session recording, notifications, selected existing Windows power plan, companion app launch and explicitly selected eligible background-app rules. Persist a restoration journal. Never stop essential, security or anti-cheat processes.

### Performance
Live telemetry, bounded chart history, session records, selected snapshots, comparison and CSV export. FPS / frame-time / 1% low only when supplied by an installed compatible provider and computed correctly. Never fabricate readings.

### Diagnostics
Evidence-based findings from available sensor data, app/system logs and session events. Findings state the evidence, method, confidence and next investigation. No unsupported causal claims.

### Troubleshooting
Searchable issue library and guided workflows for heat, high CPU/GPU, memory pressure, low storage, missing sensors, game crashes, stutter, FPS, integration problems and game detection. Do not run destructive actions automatically.

### Integrations
Optional provider catalogue, version/status/capabilities, connect/disconnect/open-docs actions, health diagnostics. Core functionality must remain usable if none are installed.

### Settings and lifecycle
General, appearance, startup/tray, monitoring, recording, notifications, game detection, profiles, cooling, RGB, integrations, privacy/data, logs, updates, keyboard shortcuts and About. Close flow offers minimise-to-tray or exit; active-session and restoration impacts must be clear.

## Explicitly excluded from MVP
- Kernel drivers and custom low-level hardware drivers.
- Overclocking, undervolting, voltage, firmware or BIOS modification.
- Anti-cheat bypass, process injection or game-memory reading.
- Security software disabling.
- Registry cleaners or undocumented “optimisation” tweaks.
- Cloud account, social network, game streaming, mandatory AI or ads.
- Unverified universal fan/RGB control.

## Definition of useful MVP
The application is useful without optional integrations: it launches reliably, shows supported read-only telemetry, discovers/manages games, applies only safe supported profile actions, records sessions, explains available diagnostics, stores settings locally, and provides a complete user-controlled lifecycle.
