# Architecture Baseline

## Style
Use a modular monolith. Keep the app in-process by default; only isolate a provider in another process if a reproducible crash or stability problem justifies the added IPC and memory overhead.

## Suggested solution layout

```text
T-Rex.GamePilot.sln
src/
  T-Rex.GamePilot.App/             # WinUI 3 UI, navigation, composition root
  T-Rex.GamePilot.Core/            # Domain models, contracts, result types
  T-Rex.GamePilot.Infrastructure/  # SQLite, settings, logging, file paths, OS adapters
  T-Rex.GamePilot.Hardware/        # Providers, discovery, sensors, polling
  T-Rex.GamePilot.Gaming/          # Launcher discovery, game library, process detection
  T-Rex.GamePilot.Profiles/        # Profile rules, actions, restoration journal
  T-Rex.GamePilot.Performance/     # Telemetry buffers, sessions, exports
  T-Rex.GamePilot.Diagnostics/    # Evidence collection, rules, reports, troubleshooting
  T-Rex.GamePilot.Integrations/   # Optional provider adapters and capability checks
tests/
  T-Rex.GamePilot.Core.Tests/
  T-Rex.GamePilot.Integration.Tests/
  T-Rex.GamePilot.App.Tests/       # Only if a stable UI test path is available
docs/
assets/design-reference/
```

This is a target shape, not a command to create empty projects. Merge small modules where that improves maintainability. Keep project references acyclic.

## Dependency rules
- Core references no other GamePilot project and no Windows UI assemblies.
- Infrastructure implements Core contracts.
- Hardware, Gaming, Profiles, Performance, Diagnostics and Integrations depend on Core contracts.
- App references the modules it composes.
- Tests reference production modules; production code never references tests.
- Avoid cyclic module dependencies.

## Cross-cutting requirements
- Constructor injection; no service locator in view models.
- Strongly typed options with validation and documented defaults.
- Structured local logs with configurable retention.
- SQLite schema migrations with a backup/recovery strategy.
- UTC timestamps in storage; convert for display.
- CancellationToken on long-running operations.
- Deterministic `IDisposable` / `IAsyncDisposable` provider lifetimes.
- UI updates marshalled through appropriate WinUI dispatcher abstractions.
- Domain events or explicit service calls; avoid a global event-bus dependency unless justified.

## Hardware contracts
Define `IHardwareProvider`, `IHardwareDiscoveryService`, `ISensorPollingService` and immutable sensor/device DTOs. Model capabilities and failure states. The UI must not know LibreHardwareMonitor classes.

Example reading fields:
- `SensorId`, `DeviceId`, `Name`, `SensorType`, `Value`, `Unit`, `TimestampUtc`, `IsAvailable`, `Source`, optional `Quality/Error`.

## Profile action contracts
Every action has a stable identifier, user-visible description, required capability, approval requirement, original value, applied value, journal state and restoration method. Unknown and essential processes are never eligible for termination.

## Persistence
Keep live samples in bounded memory. Persist settings, game metadata, profiles, action journal, session metadata, selected time-series snapshots, diagnostic reports and integration configuration. Avoid one SQLite write per sensor per poll tick.
