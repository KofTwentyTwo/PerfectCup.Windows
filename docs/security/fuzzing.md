# Parser fuzzing assessment

- **Owner:** James Maes (`@KofTwentyTwo`)
- **Last reviewed:** 2026-12-17
- **Next review:** 2027-03-12 (within 90 days)

## Applicability

Fuzzing is **required** (`K22-TEST-25`). `PerfectCup.Windows.Core.Ember.EmberProtocolCodec`
and its value structs (`EmberBatteryInfo`, `EmberFirmwareInfo`, `EmberMugMeta`, `EmberLedColor`)
parse untrusted binary Bluetooth Low Energy advertisements and GATT characteristic payloads
received over the radio from nearby devices, as well as user-supplied hex strings and mug names.

Color confirmation uses the same RGBA decoder as telemetry. Session tests also cover
short or missing readback, unexpected colors, offline devices, duplicate addresses,
unpaired candidates and concurrent connections. No new binary format is introduced.

## Targets and properties

| Target | Entry points | Input limits | Security invariants |
| --- | --- | --- | --- |
| `tests/PerfectCup.Windows.Core.Tests/EmberProtocolFuzzTests.cs` (`AllBinaryDecoders_SurviveUntrustedArbitraryPayloads`) | Every binary decoder in `EmberProtocolCodec`, `EmberBatteryInfo.TryFromBytes`, `EmberFirmwareInfo.TryFromBytes`, `EmberMugMeta.TryFromBytes`, `EmberLedColor.TryFromBytes`, `DecodeModelInfo`, `DescribeCharacteristicValue` | Synthetic mutated byte arrays of lengths 0..64 (2,000 deterministic iterations per PR run; seed `20261212`) | Zero unhandled exceptions; decoded temperatures in `[0.0, 655.35]`; decoded battery percentages clamped to `[0, 100]`; optional battery temperature in `(0, 100)`; timezone offsets bounded to `[-14, +14]` hours; non-null display descriptions |
| `tests/PerfectCup.Windows.Core.Tests/EmberProtocolFuzzTests.cs` (`StringParsers_RejectUnsafeAndMalformedInputsSafely`) | `EmberProtocolCodec.IsValidMugName`, `EncodeMugName`, `EmberLedColor.TryParseHex` | Random character strings of length 0..39 including control characters, NUL, newlines, and punctuation (1,000 deterministic iterations per PR run; seed `991234`) | Zero unhandled exceptions; accepted mug names strictly match length 1..16 with no control/newline/NUL characters and encode cleanly; accepted hex colours round-trip cleanly to 7-char RGB and 9-char RGBA |

Deterministic generated-input property tests run under xUnit in .NET without requiring
native LibFuzzer instrumentation on Windows runners, and verify both crash freedom and
value-acceptance invariants.

## Run and replay

Local command (matches the fuzz gate in `.gitea/workflows/build.yaml` and `.gitea/scripts/Release.ps1`):

```powershell
dotnet test tests/PerfectCup.Windows.Core.Tests --filter Category=Fuzz
```

- **Push & release budget:** 3,000 generated inputs across all binary and string decoders in `.gitea/workflows/build.yaml` (runs on every branch push and tag) and re-run in Release mode in `.gitea/scripts/Release.ps1`.
- **Pre-MINOR/MAJOR campaign:** expand iteration counts locally with varied seeds before cutting a MINOR or MAJOR release tag.
- **Failure replay and minimization:** because seeds (`20261212`, `991234`) are deterministic, re-running the command reproduces any failing iteration immediately; capture the failing byte span or string as a dedicated `[Fact]` regression test in `EmberProtocolCodecTests.cs` and fix the parser before merging.
