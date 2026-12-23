# v1.0 Release Readiness Checklist

**Target Release Candidate Tag Suggestion:** `v1.0.0-rc.1` *(suggested only — do NOT create tag, commit, push, or publish without explicit maintainer approval)*  
**Target GA Tag (after clean-VM & optional signing review):** `v1.0.0`

---

## Mandatory Release Quality Gate

| # | Gate Criterion | Status | Evidence / Verification Notes |
|---|---|---|---|
| 1 | **Clean Release `x64` build (`0` warnings / `0` errors)** | Verified (Local) | `dotnet build T-Rex.GamePilot.sln -c Release -p:Platform=x64 -warnaserror` & `win-x64.pubxml` self-contained publish pass cleanly. |
| 2 | **Automated unit & integration test suite passes** | Verified (Local) | `dotnet test -c Release` passes 100% (`0` failed, `0` skipped), including Phase 13 security/persistence hardening and Phase 14 release metadata tests. |
| 3 | **Static analysis, code formatting, NuGet audit & secret scan pass** | Verified (Local) | `Invoke-StudioCheck.ps1 -Release -IncludeSecurity` (5/5 PASS) and `Invoke-SecurityAudit.ps1` (3/3 PASS, `0` vulnerable packages, `0` secrets). |
| 4 | **Packaging decision documented (MSIX vs. conventional)** | Verified | Documented in `docs/DECISIONS.md` (**ADR-015**): self-contained unpackaged `win-x64` ZIP + standard-user per-user installer/uninstaller. |
| 5 | **CI & manual release workflow configured with least privilege** | Verified (Workflow Files) | `.github/workflows/ci.yml` & `.github/workflows/release-candidate.yml` use `permissions: contents: read`, pinned `@v4` GitHub actions, zero repo secrets, vulnerability audit, and Release artifact + `SHA256SUMS.txt` upload. *(Live GitHub Actions run pending first user-approved push to GitHub.)* |
| 6 | **No unsupported features, fake sensor data, or debug-only code in Release** | Verified | `DesignTimeDataProvider` strictly `#if DEBUG`; `Build-ReleasePackage.ps1` fails if any `.pdb`, `.sys`, `xunit`, or `DesignTimeDataProvider` appears in publish output. |
| 7 | **All bundled binaries legally verified & verbatim licenses included** | Verified | `LICENSE` (MIT), `THIRD_PARTY_NOTICES.md`, and 7 verbatim license files in `licenses/` (`MPL-2.0`, `Apache-2.0`, `HidSharp`, `Microsoft Windows App SDK 2.7.2`, `CommunityToolkit.Mvvm`, `MIT`) bundled inside app & ZIP; 0 GPL/proprietary companion binaries shipped. |
| 8 | **Application icon, version metadata & user documentation complete** | Verified | `TRexAppIcon.ico` / `.png`, `Directory.Build.props` (`1.0.0-rc.1`), `app.manifest` (`1.0.0.0`), dynamic `AssemblyAppInfoProvider`, `README.md`, `PRIVACY_POLICY.md`, `TROUBLESHOOTING.md`, `UNINSTALL_AND_DATA_RETENTION.md`, `COMPATIBILITY.md`, `PERFORMANCE_BUDGET.md`, `RELEASE_NOTES_TEMPLATE.md`. |
| 9 | **Install, first launch, upgrade, failed-update rollback, uninstall & data deletion verified** | Verified (Isolated Local Profile) / **Pending Clean Separate Windows VM** | Executed end-to-end from built ZIP using isolated install folder + `--data-dir` clean profile on Windows 11 Pro `26300` (see Phase 14 report). Separate clean Windows 11 VM without `.NET 10` / `Windows App Runtime` pre-installed remains **Untested** because `WindowsSandbox.exe` is not installed on this host. |
| 10 | **Code signing status verified & honestly reported** | Verified (**Unsigned**) | `Get-AuthenticodeSignature` confirms `NotSigned` (no certificate configured). Disclosed transparently in `README-INSTALL.txt`, `RELEASE_NOTES_TEMPLATE.md`, `TROUBLESHOOTING.md`, and ADR-015. No fake self-signed certs generated. |

---

## Pre-Public-GA Sign-Off Actions (User-Controlled — Not Automated)
Before promoting `v1.0.0-rc.1` to a public `v1.0.0` GitHub Release:
1. [ ] Review `git status` / `git diff` (when ready to initialize git and push to a remote repository).
2. [ ] Run `.github/workflows/ci.yml` on GitHub `windows-latest` runner and confirm green status + downloadable artifact.
3. [ ] Test `TRexGamePilot-1.0.0-rc.1-win-x64.zip` on a clean Windows 11 x64 VM or second PC (without `.NET 10` SDK or Windows App Runtime pre-installed) to confirm zero-prerequisite launch and SmartScreen UX.
4. [ ] *(Optional — Recommended for wide public distribution)* Provision Microsoft Trusted Signing (Azure Artifact Signing) in a protected CI environment so `TRex.GamePilot.App.exe` is Authenticode-signed.
5. [ ] *(Optional — Recommended)* Smoke-test on physical NVIDIA discrete GPU, AMD GPU/CPU, and desktop motherboard hardware and update `docs/COMPATIBILITY.md`.
6. [ ] Explicitly approve creating tag `v1.0.0-rc.1` (and later `v1.0.0`) and publishing GitHub Release notes + `SHA256SUMS.txt`.
