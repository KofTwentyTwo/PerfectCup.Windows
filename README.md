> [!IMPORTANT]
> **Moved and archived:** PerfectCup for Windows has been unified with the native macOS and universal iOS/iPadOS apps into **[KofTwentyTwo/PerfectCup](https://git.kof22.com/KofTwentyTwo/PerfectCup)** (mirror: [github.com/KofTwentyTwo/PerfectCup](https://github.com/KofTwentyTwo/PerfectCup)).
>
> All new releases (starting with **[v0.4.1](https://git.kof22.com/KofTwentyTwo/PerfectCup/releases/tag/v0.4.1)**), Scoop manifests, issues, and pull requests now live at **[git.kof22.com/KofTwentyTwo/PerfectCup](https://git.kof22.com/KofTwentyTwo/PerfectCup)**. Existing Windows installs retain %LOCALAPPDATA%\perfectcup-windows settings and battery history seamlessly.
# PerfectCup for Windows

Keep your Ember mug at your favorite temperature from the Windows system tray. Pair it once, leave PerfectCup running, and bring your coffee back to your desk. PerfectCup looks for your mug even if it was out of range when you signed in.

**[Download PerfectCup for Windows x64](https://git.kof22.com/KofTwentyTwo/PerfectCup.Windows/releases/download/latest/perfectcup-windows-stable-Setup.exe)** · [Latest release](https://git.kof22.com/KofTwentyTwo/PerfectCup.Windows/releases/latest) · [Screenshots](docs/screenshots/README.md) · [Report a problem](https://git.kof22.com/KofTwentyTwo/PerfectCup.Windows/issues)

![PerfectCup Home with the demo mug heating to 135.5 °F, drink presets and battery charge](docs/screenshots/home.png)

## Download and install

Run the [latest Windows setup](https://git.kof22.com/KofTwentyTwo/PerfectCup.Windows/releases/download/latest/perfectcup-windows-stable-Setup.exe), then open **PerfectCup** from Start. PerfectCup runs on 64-bit Windows 10 (1809 or later) and Windows 11. Setup includes the runtime.

Your PC needs Bluetooth Low Energy to connect to a mug. To explore the app without a mug, choose **Connect Demo Mug**.

| Other downloads | How to use them |
| --- | --- |
| [Windows Installer (MSI)](https://git.kof22.com/KofTwentyTwo/PerfectCup.Windows/releases/download/latest/perfectcup-windows-stable.msi) | Install for your Windows account using Windows Installer. |
| [Portable desktop app (ZIP)](https://git.kof22.com/KofTwentyTwo/PerfectCup.Windows/releases/download/latest/perfectcup-windows-stable-Portable.zip) | Extract everything and open `PerfectCup.exe` in the top folder. |
| [Command-line tool (ZIP)](https://git.kof22.com/KofTwentyTwo/PerfectCup.Windows/releases/latest) | Download the ZIP that starts with `perfectcup-windows-cli-win-x64-`, extract it and run `.\perfectcup-windows.exe --help` in PowerShell. |

Find [all releases](https://git.kof22.com/KofTwentyTwo/PerfectCup.Windows/releases) on Gitea. The [GitHub mirror](https://github.com/KofTwentyTwo/PerfectCup.Windows) carries the source. Check **Help → Check for updates** in an installed copy.

<details>
<summary>Verify your download</summary>

Check that Windows reports a valid signature from James Maes and compare the SHA-256 hash with [SHA256SUMS](https://git.kof22.com/KofTwentyTwo/PerfectCup.Windows/releases/download/latest/SHA256SUMS).

```powershell
Get-AuthenticodeSignature .\perfectcup-windows-stable-Setup.exe | Format-List Status, SignerCertificate, TimeStamperCertificate
Get-FileHash .\perfectcup-windows-stable-Setup.exe -Algorithm SHA256
```

</details>

## Quick start

1. Turn on Bluetooth in Windows. If Windows already knows your mug, open PerfectCup and let it connect.
2. For a new mug, hold the button underneath until the light blinks blue. Open **Devices → Scan**, choose the mug, and select **Pair**.
3. Under **Settings → Connections**, leave **Auto-connect to paired mugs** enabled. Under **Appearance and startup**, turn on **Start with Windows** to have PerfectCup ready each morning.
4. On **Home**, choose a preset or set a temperature and press **Apply target**. PerfectCup keeps your edit while the mug refreshes.

[See pairing and the Home screen](docs/screenshots/README.md#pairing) · [Compare tray controls](docs/screenshots/README.md#quick-controls) · [Explore Settings](docs/screenshots/README.md#settings)

### Quick controls

Click the PerfectCup icon in the Windows system tray to adjust the target, switch units or pick a preset. Turn the heater off and back on to resume the previous target. The gear opens **Settings**. Right-click the tray icon to disconnect or exit.

![PerfectCup tray controls with the Tea preset selected and the mug on its coaster](docs/screenshots/quick-controls.png)

### One mug or several

PerfectCup tries your last mug first, then the other mugs paired with Windows. It retries while running, including in the tray, normally every 15 seconds. The Bluetooth adapter can take longer to report an unavailable mug.

Enable **Settings → Connections → Keep multiple mugs connected** to monitor several at once. Use the selector at the top to choose which mug the window and tray control. Each mug has its own battery history. **Disconnect** pauses automatic connections for that mug until you choose **Connect** or restart PerfectCup. Remove its Windows pairing to forget it permanently for automatic connections.

### Choose your notifications

Open **Settings → Notifications**. You can mute all mug notifications, toggle drink-ready alerts, or set **Low battery warning** to **Off**, **5%**, **10%**, **15%**, or **20%**.

If a mug stays at 9%, choose 5% to get a warning only when it drops further. A low-battery alert is sent once per mug while off its coaster. Reconnecting or briefly setting the mug down does not reset the warning. The battery needs to rise more than two percentage points above your threshold first.

![Settings with automatic connections enabled and a 5% battery warning](docs/screenshots/notifications.png)

### Change the LED color

Open **Home → Personalization**. Choose a preset, use **Pick Color**, or enter a hex value and select **Apply Hex**. PerfectCup reads the saved color back from the mug. Tap the power button briefly to see it. Heating and charging have their own status lights, as explained in [Ember’s light guide](https://support.ember.com/en-US/ember-mug-color-light-index-1757455).

![Personalization showing the color confirmed by the demo mug and the mug name field](docs/screenshots/personalization.png)

### Battery and endurance

PerfectCup tracks how long your mug heats off the coaster. After three qualifying runs it can compare new sessions with your own baseline. Open [**Home → Health and endurance**](docs/screenshots/README.md#battery-and-history). **Start Guided Test** walks you through a controlled run. Ember does not report hardware battery health.

### Supported Ember hardware

| Device family | Models | Notes |
| --- | --- | --- |
| Ember Mug (1st gen) | 10 oz (`CM17`), 14 oz (`CM17P`) | Full telemetry, target temp, LED color, name |
| Ember Mug 2 | 10 oz (`CM19`/`CM21M`), 14 oz (`CM19P`/`CM21L`) | Full telemetry, target temp, LED color, name |
| Ember Mug 3 | 10 oz (`CM2510`), 14 oz (`CM2514`) | Full telemetry, target temp, LED color (hardware omits writable mug name) |
| Ember Cup | 6 oz (`CM21S`) | Full telemetry, target temp, LED color |
| Ember Travel Mug | 12 oz (`TM19`) | Full telemetry, target temp, speaker volume |
| Ember Tumbler | 16 oz (`CM21XL`) | Full telemetry, target temp, LED color |

## Presets, local data, and the command line

Your settings, presets, battery history, and daily logs stay on your PC in `%LOCALAPPDATA%\perfectcup-windows`. No cloud account is required.

See the [advanced controls guide](docs/advanced-use.md) to customize the preset buttons or use PerfectCup from PowerShell.

## Support and troubleshooting

- **Bluetooth issues.** Open [**View → Activity log**](docs/screenshots/README.md#diagnostics) to check adapter status, scan events, pairing results, and connection errors. Ensure a Bluetooth LE radio or USB BLE adapter is enabled in **Windows Settings → Bluetooth & devices**.
- **Bug reports and feature requests.** Open an issue at [git.kof22.com/KofTwentyTwo/PerfectCup.Windows/issues](https://git.kof22.com/KofTwentyTwo/PerfectCup.Windows/issues) with your app version (**Help → About PerfectCup**), Windows version, and mug model. Before sharing logs or debug JSON, remove device addresses, serial numbers, mug names, and other personal data. PerfectCup redacts DSK and UDSK automatically.

## Security

**Do not open a public issue for a security vulnerability.** Report security issues privately following [SECURITY.md](SECURITY.md).

<details>
<summary>Contributing</summary>

### Build from source

See the [contributor guide](CONTRIBUTING.md) for build instructions. PerfectCup follows the Product tier of the [KofTwentyTwo standards](https://git.kof22.com/KofTwentyTwo/standards/src/commit/8e05206) (v1.2.1 with subsequent updates).

</details>

## License and credits

- Licensed under the [MIT License](LICENSE). Copyright (c) 2026 James Maes.
- Built with [KofTwentyTwo.AppKit](https://git.kof22.com/KofTwentyTwo/AppKit), [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet), [Velopack](https://github.com/velopack/velopack), [Windows App SDK](https://github.com/microsoft/WindowsAppSDK), and `.NET 10`.
- Ember BLE GATT protocol documentation informed by the open-source Ember community ([orlopau/ember-mug](https://github.com/orlopau/ember-mug), [sopelj/python-ember-mug](https://github.com/sopelj/python-ember-mug)) and [PerfectCup for macOS](https://git.kof22.com/KofTwentyTwo/PerfectCup).
