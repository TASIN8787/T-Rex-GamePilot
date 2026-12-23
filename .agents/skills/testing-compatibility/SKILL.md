---
name: testing-compatibility
description: Plans and executes unit, integration, UI, hardware compatibility, accessibility, regression and performance tests for T-Rex GamePilot.
---

# Testing and Compatibility

## Test layers
- Unit tests for domain rules, models, data transformations, polling scheduling, profile policy, restoration state machine and diagnostics.
- Integration tests for SQLite migrations/repositories, provider adapters and export.
- UI tests or manual verification for navigation, keyboard accessibility, dialogs and lifecycle.
- Hardware compatibility matrix covering Intel laptops/iGPU, NVIDIA, AMD GPU, integrated-only, multi-GPU, missing fans, unsupported sensors and concurrent monitoring utilities.

## Required failure tests
- No sensors/provider missing.
- Provider throws or becomes unavailable.
- GPU/device disappears.
- Game exits/crashes during profile.
- Duplicate process/game detection.
- SQLite locked/corrupt or migration fails.
- Integration is not installed/disconnects.
- App exits during a profile action.
- Long session buffer and database growth.

## Quality gate
Restore, build Release, run all tests, inspect warnings, run analyzers, and record exact commands/results. Do not claim UI verification if no runtime was available. Keep synthetic providers out of production configuration.

## Accessibility
Check keyboard-only operation, focus order, accessible names, contrast, scaling, readable status colour plus text, and reduced motion where relevant.
