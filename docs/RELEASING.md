# Releasing PerfectCup

Releases follow the
[KofTwentyTwo release standard](https://git.kof22.com/KofTwentyTwo/standards/src/branch/main/standards/releases.md)
and run **exclusively on Gitea Actions** (`git.kof22.com`) via
[`.gitea/workflows/release.yaml`](../.gitea/workflows/release.yaml) and
[`.gitea/scripts/Release.ps1`](../.gitea/scripts/Release.ps1). The public Gitea repository
is configured with a read-only push mirror to GitHub; no GitHub Actions workflows run on the
mirror.

## Workflow baseline

- CI runs on branch pushes via [`.gitea/workflows/build.yaml`](../.gitea/workflows/build.yaml),
  calling `self:KofTwentyTwo/ci-workflows/.gitea/workflows/windows.yaml@6d0b70f5102647adc6d12045aab49001985e37f4` (locked restore,
  zero-warning build, `dotnet format`, 100% Core + CLI coverage gate, BLE parser fuzz suite,
  pinned `PSScriptAnalyzer 1.25.0`, and pinned `Pester 5.7.1`) and
  `self:KofTwentyTwo/ci-workflows/.gitea/workflows/lint.yaml@6d0b70f5102647adc6d12045aab49001985e37f4` (`yamllint` + JSON validation).
- Releases run on every `v*` tag push on `kof-windows-amd64`, failing closed on signing
  configuration (`build/Assert-ReleaseSigning.ps1 -RequireClientSecret`), re-running every
  build/test/coverage/fuzz/format gate in Release configuration, Authenticode-signing all 7
  owned binaries via Azure Artifact Signing, packing signed Velopack `Setup.exe`, per-user
  `.msi`, portable ZIP, full update package, update feed, and single-file CLI ZIP, verifying
  every final signature with `signtool verify /pa /all /v`, publishing the Gitea Release with
  `SHA256SUMS`, and opening a Gitea PR updating `bucket/*.json` for Scoop on stable tags.

## Versioning and channels

The version is the tag without the leading `v`, in strict [SemVer 2.0](https://semver.org).

| Tag | Version | Release type | Velopack channel | Package ID |
| --- | --- | --- | --- | --- |
| `v1.2.3` | `1.2.3` | Stable | `stable` | `perfectcup-windows` |
| `v1.2.3-beta.1` | `1.2.3-beta.1` | Prerelease | `dev` | `perfectcup-windows-dev` |

Stable and dev installations use separate Velopack package IDs and update feeds so they can
coexist side by side without crossing channels. Installed apps check Gitea Releases directly
via `GiteaUpdateService` (`Velopack.Sources.GiteaSource`). `Directory.Build.props` holds
`VersionPrefix`, the next expected release; local builds are `<prefix>-dev`.

## One-time owner setup (Gitea)

1. **Public Gitea repository & GitHub push mirror:** Create public repository
   `KofTwentyTwo/PerfectCup.Windows` on `git.kof22.com`, protect `main` and `v*` tags, and
   configure a Gitea push mirror to `https://github.com/KofTwentyTwo/PerfectCup.Windows`.
2. **Standards inventory & Gitea exception:** Register `PerfectCup.Windows` in
   `KofTwentyTwo/standards/MAINTAINERS.md` and record its Gitea-only CI/CD forge exception
   (matching `EX-0016` for Gitea-hosted runners/workflows) and OpenSSF Best Practices badge
   enrollment.
3. **Azure Artifact Signing settings on Gitea:** Configure the Entra signing app variables
   and secret documented in [docs/release-signing.md](release-signing.md).
4. The release job uses the repository job token (`github.token`) with `contents: write`
   and `pull-requests: write` to publish a release and update the Scoop bucket. Package
   registry credentials cannot create repository releases.

## Cutting a release

1. Verify `main` is green in Gitea Actions and run static conformance locally:
   `pwsh ../standards/tools/Test-RepoConformance.ps1 -LocalPath . -StaticOnly`
2. For a MINOR or MAJOR release, complete a release checklist issue from
   `KofTwentyTwo/standards/templates/release-checklist.md`.
3. Tag `main` and push the signed tag to Gitea (`origin`):

   ```powershell
   git switch main
   git pull
   git tag -s v0.1.0 -m "v0.1.0"
   git push origin v0.1.0
   ```

4. Watch the **release** workflow on `git.kof22.com`, review and merge the automated Scoop
   bucket PR (`packaging/v0.1.0`), and verify the downloaded assets as described in the
   [README](../README.md#verify-your-download).
5. Open a PR bumping `VersionPrefix` in `Directory.Build.props`.

## When something fails

- **Before the Gitea release is published (`draft: false`):** Nothing is public; delete the
  draft release on `git.kof22.com`, fix the cause, and re-run.
- **After publication:** Never reuse a version number; installed copies may have seen it.
  Fix forward with a new patch version.
