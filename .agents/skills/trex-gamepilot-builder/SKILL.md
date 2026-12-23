---
name: trex-gamepilot-builder
description: Coordinates end-to-end development of T-Rex GamePilot, a lightweight Windows 11 gaming PC control centre. Use for project planning, phase execution, cross-module implementation, architecture decisions and progress tracking.
---

# T-Rex GamePilot Builder

## Mission
Build a genuine, maintainable, native Windows 11 desktop product. Follow root `AGENTS.md` and `docs/BUILD_PHASES.md` as authoritative project policy.

## Before every task
1. Inspect repository status and existing code; never assume a blank project.
2. Read the relevant phase and specialist skill.
3. Inspect the design boards before UI work.
4. Establish acceptance criteria and list risks.
5. Confirm the phase boundary and avoid silently doing later phases.

## Execution loop
- Plan a small, coherent change.
- Implement only that change.
- Build the affected projects in Release and Debug where relevant.
- Run targeted and regression tests.
- Inspect runtime behaviour, logs and UI screenshots when the environment supports it.
- Update docs and report what could not be verified.

## Architecture
Prefer a modular monolith, inward-facing Core contracts, dependency injection, explicit adapters, SQLite local persistence and asynchronous cancellation-aware services. Avoid empty abstractions and unnecessary assemblies.

## Product invariants
- The core app works with no optional integrations.
- No admin requirement at startup.
- No fake readings, FPS, device capabilities or integration states.
- No unsafe system modifications or destructive automation.
- Low CPU/RAM is a first-class acceptance criterion.
- Local-first with no default data upload.

## Phase completion report
For each phase report: features completed, files changed, architecture decisions, build commands/results, tests/results, manual verification steps, performance observations, remaining limitations, and the next phase gate. Never say “complete” if an acceptance criterion is unverified.
