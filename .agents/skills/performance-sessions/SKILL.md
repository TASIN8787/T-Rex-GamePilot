---
name: performance-sessions
description: Implements low-overhead performance charts, bounded telemetry buffers, optional FPS/frame-time provider contracts, gaming sessions, comparisons and CSV export.
---

# Performance and Gaming Sessions

## Sampling and memory
Use bounded in-memory history, ring buffers or an equivalent bounded structure. Avoid UI-bound collection growth. Sample according to the monitoring preset and active game/profile. Persist selected snapshots or interval summaries, not every sensor event.

## Session lifecycle
Start when a configured game process is reliably identified; handle process handoff, duplicate processes, crash, app shutdown and manual stop. Track start/end time, game, profile, provider availability and missing data intervals.

## Frame performance
FPS, frame time and percentile/1% low must come from a verified provider. Check current PresentMon API/license and compatibility before integrating. Do not show fabricated sample readings in production. Show “provider unavailable” when absent.

## Export
CSV must include units, timestamps, missing-data representation and schema/version metadata. Validate file names and use user-selected export locations.

## Performance tests
Run at least a two-hour simulated session; assert buffers remain bounded, UI stays responsive, cancellations complete and database growth is reasonable.
