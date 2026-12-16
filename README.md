# PerfectCup for Windows

Keep your coffee, latte, or tea at the exact temperature you like — right from your Windows 11 desktop, system tray, and command line.

[![License: MIT](https://img.shields.io/badge/license-MIT-green)](LICENSE)
[![Platform: Windows 10/11](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-blue)](https://git.kof22.com/KofTwentyTwo/PerfectCup.Windows/releases)
[![OpenSSF Scorecard](https://api.scorecard.dev/projects/github.com/KofTwentyTwo/PerfectCup.Windows/badge)](https://scorecard.dev/viewer/?uri=github.com/KofTwentyTwo/PerfectCup.Windows)

**[Download Latest Release](https://git.kof22.com/KofTwentyTwo/PerfectCup.Windows/releases) · [Report an Issue](https://git.kof22.com/KofTwentyTwo/PerfectCup.Windows/issues) · [Security Policy](SECURITY.md)**

---

## Download and install

PerfectCup runs on **Windows 10 (1809+) and Windows 11 (x64)** with no extra runtime installs required. A Bluetooth Low Energy (BLE) adapter is needed to connect to a physical Ember mug; built-in demo mode works without Bluetooth hardware.

### Windows installer (recommended)

Download the latest signed installer from **[Releases](https://git.kof22.com/KofTwentyTwo/PerfectCup.Windows/releases)**:

| Download | Best for | File |
| --- | --- | --- |
| **Installer (EXE)** | Everyday desktop use with automatic per-user updates (no admin rights required) | `perfectcup-windows-stable-Setup.exe` |
| **Windows Installer (MSI)** | Per-user `.msi` deployments | `perfectcup-windows-stable.msi` |
| **Portable ZIP** | Extract the whole ZIP and run `perfectcup-windows.exe` at the top level | `perfectcup-windows-stable-Portable.zip` |
| **Command-Line Tool (CLI)** | Scripting and terminal control (`perfectcup-windows.exe`) | `perfectcup-windows-cli-win-x64-<version>.zip` |

Installed builds check for updates automatically and on demand via **Menu → Check for updates**.

### Install with Scoop

```powershell
scoop bucket add perfectcup https://git.kof22.com/KofTwentyTwo/PerfectCup.Windows
scoop install perfectcup-windows       # Desktop app (adds Start Menu shortcut)
scoop install perfectcup-windows-cli   # Standalone CLI (puts perfectcup-windows.exe on PATH)
```

Update anytime with `scoop update perfectcup-windows` or `scoop update perfectcup-windows-cli`. When managing updates through Scoop, turn off **Menu → Preferences → Check for updates at startup** so Scoop stays your single updater.

### Verify your download

The installers and PerfectCup executables are Authenticode-signed and timestamped. Compare each downloaded file against `SHA256SUMS` on the release page.

```powershell
# 1. Verify SHA-256 checksum against SHA256SUMS
(Get-FileHash .\perfectcup-windows-stable-Setup.exe -Algorithm SHA256).Hash

# 2. Verify Authenticode publisher signature and timestamp
Get-AuthenticodeSignature .\perfectcup-windows-stable-Setup.exe | Format-List Status, SignerCertificate, TimeStamperCertificate
```

---

## Features

- **Live system tray badge & quick-control flyout:** Shows your drink's live temperature right in the Windows taskbar notification area, color-coded by state (heating, cooling, at target, empty, or disconnected). Left-click for instant presets, warmer/cooler steppers, heater off, and °F/°C switching; right-click for quick actions; double-click to open the main window.
- **Calm Windows 11 desktop companion:**
  - **Home:** Live drink temperature, bounded target temperature control with steppers, one-click presets (`Latte`, `Coffee`, `Tea`), mutually exclusive `°F`/`°C` toggle, separate **Heater Status** and **Turn Heater Off / Resume Heating** controls, separate **Battery & Endurance** and **Liquid Level** cards, plus collapsible **Session History** (temperature & battery chart) and **Personalization** (LED color picker and mug rename) panels.
  - **Battery & Observed Heating Endurance:** Displays battery charge %, coaster status, and explicitly labeled **Battery temperature**. Because Ember mugs do not report hardware battery state-of-health (SOH), PerfectCup honestly displays `Hardware battery health: Not reported by mug` and lets you track your mug's real-world off-coaster heating runtime against your own personal baseline (via automatic passive observation and an optional Guided Calibration test).
  - **Devices:** Native Windows Bluetooth LE scanning, pairing, auto-reconnect, and multi-mug switching — plus a one-click **Connect Demo Mug** mode to try the app without hardware.
  - **Diagnostics:** Full device state inspector, raw GATT read/write tools, live event trace, clock sync, and one-click **Copy Debug JSON** (automatically redacts mug auth keys `DSK`/`UDSK`).
- **Notifications & startup:** Optional Windows toast alerts when your drink reaches target temperature or when battery drops below your chosen threshold (`Off`, `5%`, `10%`, `15%`, `20%`), plus optional **Start with Windows (minimized to tray)**.
- **Companion CLI (`perfectcup-windows.exe`):** Scriptable single-file command-line tool sharing the same core engine as the desktop app.

---

## Usage

### Pairing your Ember mug

1. Make sure Bluetooth is turned on in **Windows Settings → Bluetooth & devices**.
2. Put your Ember mug in pairing mode by holding the power button on the bottom of the mug until the LED blinks blue.
3. Open **Devices** in PerfectCup (or click **Scan for Mugs** on **Home**).
4. Select your mug from the list, click **Pair**, and then click **Connect**.
5. If a newly reset mug rejects temperature changes, open **Diagnostics** and click **Claim Mug (Write UDSK)** to authorize writes.

### Supported Ember hardware

| Device family | Models | Notes |
| --- | --- | --- |
| Ember Mug (1st gen) | 10 oz (`CM17`), 14 oz (`CM17P`) | Full telemetry, target temp, LED color, name |
| Ember Mug 2 | 10 oz (`CM19`/`CM21M`), 14 oz (`CM19P`/`CM21L`) | Full telemetry, target temp, LED color, name |
| Ember Mug 3 | 10 oz (`CM2510`), 14 oz (`CM2514`) | Full telemetry, target temp, LED color (hardware omits writable mug name) |
| Ember Cup | 6 oz (`CM21S`) | Full telemetry, target temp, LED color |
| Ember Travel Mug | 12 oz (`TM19`) | Full telemetry, target temp, speaker volume |
| Ember Tumbler | 16 oz (`CM21XL`) | Full telemetry, target temp, LED color |

### System tray & startup options

- **Left-click tray icon:** Open or close the Quick Controls flyout.
- **Right-click tray icon:** Quick menu (Quick Controls, Open Window, Refresh, Turn Heater Off, Connect/Disconnect, Exit).
- **Double-click tray icon:** Restore and focus the main window.
- **Menu → Preferences → Minimize to system tray on close:** Closing the window keeps PerfectCup running in the tray (**Menu → Exit** or tray **Exit PerfectCup** always exits cleanly).
- **Menu → Preferences → Start with Windows (minimized to tray):** Automatically launches minimized to the tray when you sign in.

### Custom temperature presets

Your settings, presets, battery endurance history, and daily logs are stored locally in `%LOCALAPPDATA%\perfectcup-windows` (no cloud account or telemetry). Edit `Presets` in `settings.json` to customize your quick buttons (temperatures automatically stay within Ember's safe `49.0`–`63.0` °C / `120`–`145` °F range):

```json
{
  "Presets": [
    { "Name": "Latte", "TemperatureCelsius": 52.0 },
    { "Name": "Coffee", "TemperatureCelsius": 55.0 },
    { "Name": "Tea", "TemperatureCelsius": 60.0 }
  ]
}
```

### Command line (`perfectcup-windows.exe`)

Every command supports `--simulated` to test without physical hardware:

```powershell
perfectcup-windows scan [--simulated]
perfectcup-windows status [--json] [--simulated]
perfectcup-windows set-temp <value> [--unit c|f] [--simulated]
perfectcup-windows heater-off [--simulated]
perfectcup-windows set-unit <c|f> [--simulated]
perfectcup-windows set-led <#RRGGBB> [--simulated]
perfectcup-windows rename <name> [--simulated]
perfectcup-windows sync-clock [--simulated]
perfectcup-windows battery-history [--json] [--simulated]
perfectcup-windows battery-test [--reset] [--simulated]
perfectcup-windows --version
perfectcup-windows --help
```

For a guided battery test, charge the mug to at least 90%, fill it and run `perfectcup-windows battery-test`. The command sets the target to 57.2 °C (135 °F). Lift the mug off the coaster and leave the terminal open. The command polls every 15 seconds until the test finishes or is interrupted. The simulated command previews the instructions and exits. `battery-test --reset` removes stored trials for the connected mug.

| Exit code | Meaning |
| --- | --- |
| `0` | Success |
| `1` | Operation failed (Bluetooth unavailable, no mug found, out-of-range value, or GATT error) |
| `2` | Usage error (unknown command or invalid arguments) |

---

## Support and troubleshooting

- **Bluetooth issues:** Open **Menu → Activity log** to check adapter status, scan events, pairing results, and connection errors. Ensure a Bluetooth LE radio or USB BLE adapter is enabled in **Windows Settings → Bluetooth & devices**.
- **Bug reports & feature requests:** Open an issue at [git.kof22.com/KofTwentyTwo/PerfectCup.Windows/issues](https://git.kof22.com/KofTwentyTwo/PerfectCup.Windows/issues) with your app version (**Menu → About PerfectCup**), Windows version, and mug model. Before sharing logs or debug JSON, remove device addresses, serial numbers, mug names, and other personal data. PerfectCup redacts DSK and UDSK automatically.

## Security

**Do not open a public issue for a security vulnerability.** Report security issues privately following [SECURITY.md](SECURITY.md).

## Contributing & building from source

PerfectCup is a Product tier app adopting the [KofTwentyTwo standards](https://git.kof22.com/KofTwentyTwo/standards) v1.2.1. See [CONTRIBUTING.md](CONTRIBUTING.md) for prerequisites, building from source, running tests, and pull request guidelines.

## License and credits

- Licensed under the [MIT License](LICENSE). Copyright (c) 2026 James Maes.
- Built with [KofTwentyTwo.AppKit](https://git.kof22.com/KofTwentyTwo/AppKit), [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet), [Velopack](https://github.com/velopack/velopack), [Windows App SDK](https://github.com/microsoft/WindowsAppSDK), and `.NET 10`.
- Ember BLE GATT protocol documentation informed by the open-source Ember community ([orlopau/ember-mug](https://github.com/orlopau/ember-mug), [sopelj/python-ember-mug](https://github.com/sopelj/python-ember-mug)) and [PerfectCup for macOS](https://git.kof22.com/KofTwentyTwo/PerfectCup).
