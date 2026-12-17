# PerfectCup for Windows

Keep your Ember mug at your favorite temperature from the Windows system tray. Pair it once, leave PerfectCup running, and bring your coffee back to your desk. PerfectCup looks for your mug even if it was out of range when you signed in.

**[Download PerfectCup for Windows x64](https://git.kof22.com/KofTwentyTwo/PerfectCup.Windows/releases/download/v0.2.0/perfectcup-windows-stable-Setup.exe)** · [All releases](https://git.kof22.com/KofTwentyTwo/PerfectCup.Windows/releases) · [Report a problem](https://git.kof22.com/KofTwentyTwo/PerfectCup.Windows/issues)

![PerfectCup Home with the demo mug heating to 135.5 °F, temperature presets and battery history](docs/screenshots/home.png)

## Download and install

PerfectCup runs on 64-bit Windows 10 (1809 or later) and Windows 11. The desktop app includes its runtime. You need Bluetooth Low Energy for a real mug. Choose **Connect Demo Mug** to try the controls without hardware.

| Download v0.2.0 | How to use it |
| --- | --- |
| [Windows setup (EXE)](https://git.kof22.com/KofTwentyTwo/PerfectCup.Windows/releases/download/v0.2.0/perfectcup-windows-stable-Setup.exe) | Recommended. Run the installer, then open **PerfectCup** from Start. |
| [Windows Installer (MSI)](https://git.kof22.com/KofTwentyTwo/PerfectCup.Windows/releases/download/v0.2.0/perfectcup-windows-stable.msi) | Install for your Windows account using Windows Installer. |
| [Portable desktop app (ZIP)](https://git.kof22.com/KofTwentyTwo/PerfectCup.Windows/releases/download/v0.2.0/perfectcup-windows-stable-Portable.zip) | Extract everything and open `PerfectCup.exe` in the top folder. |
| [Command-line tool (ZIP)](https://git.kof22.com/KofTwentyTwo/PerfectCup.Windows/releases/download/v0.2.0/perfectcup-windows-cli-win-x64-0.2.0.zip) | Extract the executable and run `.\perfectcup-windows.exe --help` in PowerShell. |

Release files are hosted on Gitea. The [GitHub mirror](https://github.com/KofTwentyTwo/PerfectCup.Windows) carries the source. Check **Menu → Check for updates** in an installed copy.

<details>
<summary>Verify a download</summary>

Check that Windows reports a valid signature from James Maes and compare the SHA-256 hash with [SHA256SUMS](https://git.kof22.com/KofTwentyTwo/PerfectCup.Windows/releases/download/v0.2.0/SHA256SUMS).

```powershell
Get-AuthenticodeSignature .\perfectcup-windows-stable-Setup.exe | Format-List Status, SignerCertificate, TimeStamperCertificate
Get-FileHash .\perfectcup-windows-stable-Setup.exe -Algorithm SHA256
```

</details>

## Getting started

1. Turn on Bluetooth in Windows. If Windows already knows your mug, open PerfectCup and let it connect.
2. For a new mug, hold the button underneath until the light blinks blue. Open **Devices → Scan**, choose the mug, and select **Pair**.
3. Under **Menu → Preferences**, leave **Auto-connect to paired mugs** enabled. Turn on **Start with Windows** to have PerfectCup ready each morning.
4. On **Home**, choose a preset or set a temperature and press **Apply**. Click the tray icon for quick controls. Right-click for shortcuts or choose **Exit** to stop the app.

### One mug or several

PerfectCup tries your last mug first, then the other mugs paired with Windows. It retries while running, including in the tray, normally every 15 seconds. The Bluetooth adapter can take longer to report an unavailable mug.

Enable **Menu → Preferences → Keep multiple mugs connected** to monitor several at once. Use the selector at the top to choose which mug the window and tray control. Each mug has its own battery history. **Disconnect** pauses automatic connections for that mug until you choose **Connect** or restart PerfectCup. Remove its Windows pairing to forget it permanently for automatic connections.

### Choose your notifications

Open **Menu → Notifications**. You can mute all mug notifications, toggle drink-ready alerts, or set **Low battery warning** to **Off**, **5%**, **10%**, **15%**, or **20%**.

If a mug stays at 9%, choose 5% to hear about it only when it drops further. A low-battery alert is sent once per mug while off its coaster. Reconnecting or briefly setting the mug down does not reset the warning. The battery needs to rise more than two percentage points above your threshold first.

### Change the LED color

Open **Home → Personalization**. Choose a preset, use **Pick Color**, or enter a hex value and select **Apply Hex**. PerfectCup reads the saved color back from the mug. Tap the power button briefly to see it. Heating and charging have their own status lights, as explained in [Ember’s light guide](https://support.ember.com/en-US/ember-mug-color-light-index-1757455).

![Personalization showing the color confirmed by the demo mug and the mug name field](docs/screenshots/personalization.png)

### Battery and endurance

PerfectCup tracks how long your mug heats off the coaster. After three qualifying runs it can compare new sessions with your own baseline. **Start Guided Test** walks you through a controlled run. Ember does not report hardware battery health.

### Supported Ember hardware

| Device family | Models | Notes |
| --- | --- | --- |
| Ember Mug (1st gen) | 10 oz (`CM17`), 14 oz (`CM17P`) | Full telemetry, target temp, LED color, name |
| Ember Mug 2 | 10 oz (`CM19`/`CM21M`), 14 oz (`CM19P`/`CM21L`) | Full telemetry, target temp, LED color, name |
| Ember Mug 3 | 10 oz (`CM2510`), 14 oz (`CM2514`) | Full telemetry, target temp, LED color (hardware omits writable mug name) |
| Ember Cup | 6 oz (`CM21S`) | Full telemetry, target temp, LED color |
| Ember Travel Mug | 12 oz (`TM19`) | Full telemetry, target temp, speaker volume |
| Ember Tumbler | 16 oz (`CM21XL`) | Full telemetry, target temp, LED color |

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

## Command line (`perfectcup-windows.exe`)

The CLI targets one mug per command. Use `--simulated` to test without physical hardware:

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

- **Bluetooth issues.** Open **Menu → Activity log** to check adapter status, scan events, pairing results, and connection errors. Ensure a Bluetooth LE radio or USB BLE adapter is enabled in **Windows Settings → Bluetooth & devices**.
- **Bug reports and feature requests.** Open an issue at [git.kof22.com/KofTwentyTwo/PerfectCup.Windows/issues](https://git.kof22.com/KofTwentyTwo/PerfectCup.Windows/issues) with your app version (**Menu → About PerfectCup**), Windows version, and mug model. Before sharing logs or debug JSON, remove device addresses, serial numbers, mug names, and other personal data. PerfectCup redacts DSK and UDSK automatically.

## Security

**Do not open a public issue for a security vulnerability.** Report security issues privately following [SECURITY.md](SECURITY.md).

## Contributing & building from source

See [CONTRIBUTING.md](CONTRIBUTING.md) for prerequisites, building from source, running tests, and pull request guidelines.

## License and credits

- Licensed under the [MIT License](LICENSE). Copyright (c) 2026 James Maes.
- Built with [KofTwentyTwo.AppKit](https://git.kof22.com/KofTwentyTwo/AppKit), [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet), [Velopack](https://github.com/velopack/velopack), [Windows App SDK](https://github.com/microsoft/WindowsAppSDK), and `.NET 10`.
- Ember BLE GATT protocol documentation informed by the open-source Ember community ([orlopau/ember-mug](https://github.com/orlopau/ember-mug), [sopelj/python-ember-mug](https://github.com/sopelj/python-ember-mug)) and [PerfectCup for macOS](https://git.kof22.com/KofTwentyTwo/PerfectCup).
