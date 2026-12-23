---
name: cooling-rgb-integrations
description: Implements capability-gated optional fan/cooling, OpenRGB lighting, HWiNFO and PresentMon integrations with documented APIs, compatibility checks and safe fallback states.
---

# Cooling, RGB and Optional Integrations

## Integration contract
Each adapter reports ID, display name, detected version, installed/connected state, supported capabilities, compatibility, health/error and documentation/handoff URI. Connect/disconnect must be explicit and cancellation-aware.

## Research gate
Before writing an adapter, inspect current official documentation, API/protocol support, redistribution terms and license. Record evidence in `docs/THIRD_PARTY_AND_RESOURCE_REGISTER.md`. Do not reverse engineer undocumented/private APIs.

## Cooling
Sensor monitoring is separate from fan control. Only expose control for devices and methods that the verified provider reports as supported. If FanControl has no stable documented external control route for the desired operation, provide an Open FanControl hand-off and keep direct control disabled. No kernel driver or firmware/BIOS access.

## RGB
Use a documented OpenRGB integration only where supported. Device list, groups, effects, colour, brightness and per-game presets are capability-dependent. Handle conflicting software, busy devices and disconnects. Never claim a lighting change applied until the provider confirms it.

## HWiNFO and PresentMon
Review licensing and supported interfaces before use. Do not bundle companion binaries unless redistribution is permitted. Optional providers must not be required for app startup.

## UI truthfulness
Show Not installed, Disconnected, Unsupported, Permission required, Connected or Error accurately. Disable controls that the adapter cannot perform and explain why.
