---
name: hardware-telemetry
description: Implements safe, read-only CPU, GPU, memory, storage, motherboard and sensor monitoring with provider abstraction, efficient polling, compatibility reporting and bounded telemetry.
---

# Hardware Telemetry

## Provider boundary
Create provider-neutral contracts. UI, storage and diagnostics must not reference LibreHardwareMonitor classes. Verify current package version, API surface, license and Windows support before use.

## Sensor model
Include stable sensor/device identifiers, display name, type, nullable value, unit, timestamp UTC, availability, source/provider, freshness and optional diagnostic/error information.

## Collection loop
- One coordinated, cancellation-aware polling loop; prevent overlap.
- Avoid repeated hardware enumeration; cache device metadata and refresh deliberately.
- Use sensible configurable sampling presets, low-resource default.
- Release provider resources deterministically.
- Handle unsupported, missing, inaccessible, stale and invalid sensors without crashing.
- Do not run at high frequency by default.

## Data flow
Provider -> normalisation/mapping -> immutable domain readings -> bounded live buffer -> UI projections -> selected persistence snapshots. Persist summaries/selected snapshots, not every tick.

## Accuracy
Never turn unavailable readings into zero or guessed values. Display “Unavailable” or “Not supported”. Mark stale readings. Show source and update time. Test provider errors and device changes using simulated providers only in tests/design-time.

## Safety
Monitoring does not imply control. Do not add overclock, voltage, BIOS, firmware, kernel or driver operations.
