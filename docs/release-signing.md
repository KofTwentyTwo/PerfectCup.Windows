# Windows release signing

Public PerfectCup Windows releases require Authenticode signing via Azure Artifact Signing.
All signing runs exclusively on the `kof-windows-amd64` Gitea host runner inside
[`.gitea/workflows/release.yaml`](../.gitea/workflows/release.yaml) and
[`.gitea/scripts/Release.ps1`](../.gitea/scripts/Release.ps1). Preflight validation
([`build/Assert-ReleaseSigning.ps1`](../build/Assert-ReleaseSigning.ps1)) and post-pack
`signtool verify /pa /all /v` verification fail closed before any release is created or
published.

## Configure Gitea Actions variables and secret

Because self-hosted Gitea does not issue Azure OIDC tokens, the release runner authenticates
as a dedicated Entra ID app registration (`EnvironmentCredential` only; all other credential
providers are explicitly excluded in `metadata.json`) with the **Artifact Signing Certificate
Profile Signer** role scoped strictly to KofTwentyTwo's active Public Trust profile.

Set these repository/organization values in Gitea (`Settings → Actions`):

| Kind | Name | Value |
| --- | --- | --- |
| Variable | `AZURE_TENANT_ID` | Tenant GUID |
| Variable | `AZURE_CLIENT_ID` | Repository-approved Entra signing app GUID |
| Secret | `AZURE_CLIENT_SECRET` | Entra client secret (rotate regularly; never logged) |
| Variable | `ARTIFACT_SIGNING_ENDPOINT` | Regional HTTPS `*.codesigning.azure.net` endpoint |
| Variable | `ARTIFACT_SIGNING_ACCOUNT` | Artifact Signing account name |
| Variable | `ARTIFACT_SIGNING_PROFILE` | Active Public Trust certificate profile name |
| Variable | `ARTIFACT_SIGNING_SUBJECT` | Exact expected publisher certificate subject |

Never export a PFX or store signing keys in the repository.

## Owned binary signing catalog

`Release.ps1` signs strictly the 7 KofTwentyTwo-owned binaries; third-party runtime signatures
(Microsoft .NET and Windows App SDK DLLs) are preserved untouched:

- `publish/app/PerfectCup.Windows.exe`
- `publish/app/PerfectCup.Windows.dll`
- `publish/app/PerfectCup.Windows.Core.dll`
- `publish/app/KofTwentyTwo.AppKit.dll`
- `publish/app/KofTwentyTwo.AppKit.Updates.dll`
- `publish/app/KofTwentyTwo.AppKit.WinUI.dll`
- `publish/cli/perfectcup-windows.exe`

Velopack signs `Setup.exe`, the per-user `.msi`, `Squirrel.exe`, and `*_ExecutionStub.exe`
with the same Azure Artifact Signing identity during `vpk pack`.

## Tool and output verification

1. Before running signing tools, `Release.ps1` verifies that `nuget.exe` and
   `Azure.CodeSigning.Dlib.dll` carry valid Microsoft Corporation Authenticode signatures.
2. Before creating the Gitea release, `Release.ps1` extracts the portable ZIP, full update package and CLI ZIP. It checks the update feed hash and verifies
   `Setup.exe`, the per-user `.msi`, `Update.exe`, every owned `.exe`/`.dll`, and
   `perfectcup-windows.exe` with `signtool verify /pa /all /v` and `Get-AuthenticodeSignature`
   (`Status == Valid`, non-null RFC 3161 `TimeStamperCertificate`, and expected publisher subject).
3. A CycloneDX 1.6 inventory for each installer, ZIP and update package lists the resolved
   .NET runtime dependencies and identifies the file by its final SHA-256 hash. The
   inventories are included in `SHA256SUMS`. They do not include cosign attestations.
