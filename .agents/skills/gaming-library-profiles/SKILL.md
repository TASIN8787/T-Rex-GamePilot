---
name: gaming-library-profiles
description: Builds local game discovery, launcher metadata, executable mapping, process detection, game profiles and reversible user-approved automation for T-Rex GamePilot.
---

# Game Library and Profiles

## Game discovery
Support best-effort local discovery for Steam, Epic and GOG using documented/local metadata locations where possible, plus manual executable selection. Inspect current launcher formats and avoid assuming all installs use default paths. Do not read credentials, bypass DRM or inspect protected game memory.

## Game model
Store stable local ID, title, executable mappings, install folder, launcher, detection source/confidence, icon/artwork cache path, last played and tracked sessions. Support multiple executable mappings and duplicate resolution.

## Process detection
Use supported Windows process enumeration only. Account for launcher-to-game process transitions without injecting into processes. Avoid polling every few milliseconds. Let users correct an incorrect association.

## Profile engine
A profile is a declarative set of actions with capabilities, approval and restoration metadata. Only implement verified supported actions. Allow monitoring interval, recording, notifications, selected existing power plan, launch user-selected companion app and an explicit allowlist of eligible user apps.

## Restoration
Before an action, capture original value and write a durable journal entry. Record apply/restore status and errors. On app restart, inspect unfinished entries and offer a safe recovery workflow. Do not promise restoration after every crash/power loss.

## Denylist invariants
Never stop Windows/system services, security tools, antivirus, anti-cheat, drivers, unknown critical processes or apps outside the user-approved allowlist. No registry optimisation, process injection, game-memory access, overclock or voltage action.
