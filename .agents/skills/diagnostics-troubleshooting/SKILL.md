---
name: diagnostics-troubleshooting
description: Creates evidence-based PC diagnostics, health reports and safe guided troubleshooting for temperature, memory, storage, game crashes, sensor and integration problems.
---

# Diagnostics and Troubleshooting

## Finding contract
Each finding includes ID, category, severity, timestamp UTC, evidence, source, rule ID/version, confidence, related device/game/session and recommended next investigation.

## Reasoning standards
Distinguish confirmed observation, potential issue, suspected cause and recommended investigation. Do not infer hardware failure from temperature/load alone. Account for workload and device-specific sensor semantics.

## Rules engine
Use deterministic, testable rules first. Thresholds must be configurable or grounded in reliable device/source context. Explain how the finding was produced. Avoid an opaque AI diagnosis.

## Guided workflows
Ask focused questions, collect only supported local evidence, show observations and safe next steps, and require consent before any system change. Provide a skip/cancel path.

## Reports
Reports should be local by default, exportable, redacted of unnecessary personal paths, and deletable. Do not transmit reports automatically.

## Safety
No registry cleaners, driver deletion, scripts from unknown sources, anti-cheat bypass, security disabling or automatic destructive repair.
