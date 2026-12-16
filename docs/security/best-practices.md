# OpenSSF Best Practices assessment

## Project and ownership

- **Repository:** `KofTwentyTwo/PerfectCup.Windows` (Product tier, MIT license; canonical public repository on `https://git.kof22.com/KofTwentyTwo/PerfectCup.Windows`, synced via Gitea push mirror to GitHub)
- **Owner:** James Maes (`@KofTwentyTwo`)
- **Last reviewed:** 2026-12-12
- **Next review:** 2027-03-12 (within 90 days)
- **Enrollment status:** The public repository and GitHub mirror are live. Pending registration at <https://www.bestpractices.dev/en>. Once registered, update `badge.projectUrl` in `docs/security/assurance.json` and add the real linked badge to `README.md`.

## Criterion evidence (pre-publication baseline)

| Area | Status | Evidence |
| --- | --- | --- |
| Licensing & legal | Implemented | `LICENSE` (MIT), SPDX headers in every source file |
| Documentation | Implemented | `README.md`, `CONTRIBUTING.md`, `docs/RELEASING.md`, `docs/release-signing.md`, `docs/distribution.md`, `docs/adr/` |
| Vulnerability reporting | Implemented | `SECURITY.md` with response timeframes and private vulnerability reporting |
| Threat model | Implemented | `docs/security/threat-model.md` (STRIDE + BLE data-flow diagram) |
| Build & dependency pinning | Implemented | `Directory.Build.props` (`TreatWarningsAsErrors`, `NuGetAuditMode=all`, `RestoreLockedMode`), `Directory.Packages.props`, committed `packages.lock.json` |
| Automated testing & coverage | Implemented | xUnit unit tests (100% line coverage gate on `PerfectCup.Windows.Core` and `perfectcup-windows` CLI), FlaUI end-to-end UI tests, BLE parser fuzz tests (`docs/security/fuzzing.md`) |
| Static analysis & CI/CD | Configured on Gitea | `.gitea/workflows/build.yaml` (`KofTwentyTwo/ci-workflows@v1`: locked restore, zero-warning build, `dotnet format`, 100% coverage, fuzzing, pinned `PSScriptAnalyzer 1.25.0`, pinned `Pester 5.7.1`, `yamllint`, JSON lint) and `.gitea/workflows/release.yaml` (signed Velopack + MSI + Scoop) |
| Gitea forge exception | Pending human action | Record Gitea-only CI/CD forge exception in `KofTwentyTwo/standards/exceptions/register.md` (parallel to `EX-0016`) |
| OpenSSF Best Practices registration | Pending human action | Register repository on `bestpractices.dev` after creating the public repository and GitHub mirror |
| Repository inventory (`K22-REPO-42`) | Pending human action | Add `PerfectCup.Windows` to `KofTwentyTwo/standards` `MAINTAINERS.md` |

## Maintenance

Reassess every 90 days and before each MINOR or MAJOR release.
