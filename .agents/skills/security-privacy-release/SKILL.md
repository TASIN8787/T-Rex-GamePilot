---
name: security-privacy-release
description: Reviews Windows desktop security, data privacy, dependency licenses, packaging, installers, update strategy, GitHub Actions and release readiness.
---

# Security, Privacy and Release Engineering

## Security review
Review path handling, process enumeration, imported config, SQLite parameters, logging, IPC (if any), elevation, update delivery and optional integrations. No hard-coded secrets or default uploads. Use least privilege.

## Dependency and license review
Inspect direct and transitive dependencies and any bundled companion binaries. Record version, source, license, redistribution obligations and update policy. An app-level license does not override dependency licenses.

## Release process
Use reproducible build settings where practical, versioned releases, CI restore/build/test, artifact hashes, release notes, third-party notices, uninstall path and data deletion instructions. Sign installers/binaries if a valid signing certificate is available; do not claim a package is signed when it is not.

## Installer acceptance
Test install, first run, update, failed update/recovery, uninstall, clean user profile, non-admin install path where supported, and coexistence with security tools. Do not silently install optional companion applications.

## Release gate
No release if there are unresolved critical/high security findings, failed tests, undisclosed bundled binaries, missing third-party notices, destructive bugs or unverified compatibility claims.
