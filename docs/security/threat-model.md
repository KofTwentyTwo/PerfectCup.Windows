# Threat model: PerfectCup

<!-- K22-SDLC-03. Update in any pull request that changes the attack surface, and review
     in every MINOR/MAJOR release checklist (K22-SEC-30). Method: data flow + STRIDE. -->

- **Version reviewed:** 0.2.0 · **Last reviewed:** 2026-12-17

## 1. What the product is and does

PerfectCup is a Windows desktop application (WinUI 3, .NET 10) installed per user with
Velopack and updating anonymously from its public Gitea Releases
(`https://git.kof22.com/KofTwentyTwo/PerfectCup.Windows`). It discovers, pairs with, monitors, and
controls Ember Bluetooth Low Energy (BLE) coffee mugs directly over Windows Runtime
Bluetooth APIs, renders live temperature and connection state in the Windows system tray
with a quick-control flyout, and provides a full device state and raw GATT debugging
window. It has no cloud or telemetry backend; all data stays on the user's PC.

Automatic connections use a fresh Windows pairing enumeration. Cached names and
previous scan results cannot authorize an automatic connection. Each simultaneous
connection has its own transport, telemetry and command state. Only the selected
mug receives desktop commands. Low-battery alert state is stored locally by
Bluetooth address alongside the saved mug names. Treat settings as private.

## 2. Actors and components

| Actor or component | Description | Trust level |
| --- | --- | --- |
| User | The person running PerfectCup | Trusted for their own data and paired mug |
| WinUI shell (`PerfectCup.Windows.exe`) | Debug window, tray icon, tray flyout, WinRT BLE transport, Gitea updater, toasts, startup registration | Runs as the user |
| Command line (`perfectcup-windows.exe`) | Scriptable CLI head over Core (`CliApp`) and headless WinRT BLE transport | Runs as the user |
| Core (`PerfectCup.Windows.Core`) | Ember BLE protocol codec, alert evaluator, controller, settings, view models | Runs as the user |
| Nearby BLE devices | Ember mugs and arbitrary unauthenticated BLE advertisers in radio range | Untrusted binary input |
| AppKit packages | Shell services: logging, settings, updates, splash, About | Pinned, locked, audited |
| Gitea Releases (`git.kof22.com`) | Update feed, signed installers, Scoop archives, and `SHA256SUMS` | Self-hosted HTTPS server |

## 3. Data flow and trust boundaries

```mermaid
flowchart LR
    ble(["Nearby BLE Devices<br/>(Advertisements &amp; GATT)"]) -- BLE Radio --> winrt[WinRtEmberBluetoothTransport]
    user([User]) --> shell[PerfectCup.Windows.exe<br/>Debug Window &amp; Tray Flyout]
    winrt --> core[PerfectCup.Windows.Core<br/>EmberProtocolCodec &amp; Controller]
    shell --> core
    core --> data[("%LOCALAPPDATA%\perfectcup-windows<br/>settings.json · battery-endurance.json · logs")]
    shell -- HTTPS --> gitea[(Gitea Releases<br/>git.kof22.com)]
    subgraph machine [Trust boundary: the user's machine and account]
        winrt
        shell
        core
        data
    end
```

## 4. External interfaces

| Interface | Direction | Data | Authenticated? | Validated where? |
| --- | --- | --- | --- | --- |
| BLE advertisements (manufacturer data, local name, service UUIDs) | In | Binary frames from any nearby BLE device | Unauthenticated | `EmberProtocolCodec.DecodeModelInfo` (length/bounds checks, non-throwing) |
| BLE GATT characteristics & push notifications | In/out | Binary telemetry, temperatures, LED RGBA, mug name, clock, DSK/UDSK | OS BLE link / pairing | `EmberProtocolCodec`, `EmberBatteryInfo`, `EmberFirmwareInfo`, `EmberMugMeta`, `EmberLedColor` (strict bounds checks, fuzzed) |
| Window and tray controls | In | Target temperature, unit, presets, hex LED color, mug name | Signed-in user | `EmberProtocolCodec.EncodeTargetTemperatureCelsius` (0 or 49-63 C), `IsValidMugName` (1-16 ASCII allowlist, `NonBacktracking` regex), `EmberLedColor.TryParseHex` |
| `settings.json` | In/out | Preferences, last mug address, presets | User profile ACLs | `SettingsStore` source-generated JSON + `AppSettings.Sanitize` |
| Activity log files | Out | Operational messages | User profile ACLs | DSK/UDSK values are never logged (`K22-CODE-21`) |
| Clipboard debug JSON export | Out | Redacted device snapshot | User-initiated | `EmberMugController.BuildDebugJson` redacts DSK/UDSK fields and raw GATT bytes |
| Update feed (Gitea Releases over HTTPS) | In | Release metadata and packages | TLS + Velopack hashes | Velopack (`GiteaSource`) |

## 5. Assets

- Integrity of the installed desktop app and its update channel.
- Safe operation of the user's physical Ember mug (preventing out-of-range temperature writes).
- Confidentiality of mug DSK/UDSK authentication keys in logs and exported diagnostic snapshots.
- Availability of the desktop UI and tray icon in the presence of malformed nearby BLE traffic.

## 6. Threats (STRIDE)

| # | Boundary / component | Category | Threat | Likelihood | Impact | Mitigation | Status |
| --- | --- | --- | --- | --- | --- | --- | --- |
| T1 | Update feed | Tampering | Malicious update served to installed copies | Low | Critical | Updates only over HTTPS from `git.kof22.com`; Velopack verifies package hashes; release pipeline Authenticode-signs all owned binaries and installers (`signtool verify /pa /all /v`) and publishes `SHA256SUMS` (note: Velopack itself checks hashes rather than Authenticode signatures during in-app apply, per `gclo` ADR-0009) | Mitigated (residual host trust accepted) |
| T2 | BLE advertisements & GATT reads | Denial of service / Tampering | Malformed or adversarial BLE packets from nearby devices crash the decoder or inject invalid state | Medium | Medium | All decoders in `EmberProtocolCodec` validate lengths and ranges without throwing, clamp battery/timezone bounds, use `NonBacktracking` regex, and are gated by deterministic fuzz tests (`K22-TEST-25`) | Mitigated |
| T3 | GATT write path | Tampering / Safety | Out-of-range temperature or invalid mug name written to mug hardware | Low | Medium | Raw writes and `EncodeTargetTemperatureCelsius` enforce 0 (off) or 49.0-63.0 C; `IsValidMugName` enforces 1-16 allowed ASCII characters | Mitigated |
| T4 | Logs & Debug JSON | Information disclosure | Mug DSK/UDSK authentication keys leak into log files or shared bug reports | Medium | Low | DSK/UDSK are never logged, masked in the GATT list and hidden by default in the inspector and raw editor, and replaced with `[REDACTED]` in `BuildDebugJson()` | Mitigated |
| T5 | Settings file | Tampering | Crafted `settings.json` crashes the app or sets unsafe preset temperatures | Low | Low | Source-generated JSON deserialization, `AppSettings.Sanitize` and `TemperaturePreset.Sanitize` clamp all ranges, defaults on failure | Mitigated |
| T6 | Install folder | Elevation of privilege | DLL planting next to the exe | Low | High | Per-user install under `%LOCALAPPDATA%` owned by the user; no loading from working directory | Mitigated |
| T7 | WinUI & Win32 tray shell | Denial of service | Unhandled UI exception closes the app or leaks GDI tray icon handles | Medium | Low | AppKit crash net catches UI exceptions; `TrayIconManager` disposes every previous `HICON` and GDI bitmap cleanly | Mitigated |

## 7. Accepted risks

- In-app Velopack updates trust HTTPS transport and the `git.kof22.com` release server (Authenticode signatures protect user-run installers, portable archives, and Scoop installs; Velopack verifies SHA hashes during in-app apply).
- Ember mugs use unauthenticated BLE advertisements for discovery; pairing and connection remain user-initiated (or limited to the user's remembered device address).

## 8. Review log

| Date | Version | Reviewer | Changes |
| --- | --- | --- | --- |
| 2026-12-12 | 0.1.0-dev | maintainer | Initial PerfectCup threat model covering BLE advertisements, GATT protocol parsing, DSK/UDSK redaction, and Win32 tray shell |
