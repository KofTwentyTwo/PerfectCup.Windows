/*
 * Copyright (c) 2026 James Maes
 * SPDX-License-Identifier: MIT
 */

using System.Collections.ObjectModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using KofTwentyTwo.AppKit.Logging;
using KofTwentyTwo.AppKit.Settings;
using PerfectCup.Windows.Core.Bluetooth;
using PerfectCup.Windows.Core.Ember;


namespace PerfectCup.Windows.Core.Mug;

/// <summary>
/// Central UI-free state machine and view model coordinating Ember BLE discovery, pairing,
/// connection lifecycle, push events, controls, and full GATT state inspection.
/// Shared by both the system tray flyout and the main debugging window.
/// </summary>
public sealed partial class EmberMugController : ObservableObject, IAsyncDisposable
{
   /// <summary>Maximum number of protocol trace events retained in memory.</summary>
   public const int MaxProtocolEvents = 250;

   /// <summary>Maximum number of telemetry history samples retained for the session chart.</summary>
   public const int MaxHistorySamples = 360;

   private readonly AppSettings _settings;
   private readonly SettingsStore<AppSettings> _settingsStore;
   private readonly IActivityLog _log;
   private readonly TimeProvider _timeProvider;
   private readonly MugAlertEvaluator _alertEvaluator = new();
   private readonly BatteryEnduranceTracker _enduranceTracker;
   private IEmberBluetoothTransport _transport;
   private double _lastActiveTargetCelsius = TemperaturePreset.DefaultCelsius;
   private bool _disposed;



   /// <summary>Whether the most recent write was acknowledged by the connected mug.</summary>
   public bool LastWriteSucceeded { get; private set; }



   /// <summary>Whether a full poll returned a fresh battery reading.</summary>
   public bool LastBatteryReadSucceeded { get; private set; }



   /// <summary>Creates the controller over a Bluetooth transport, settings store, and activity log.</summary>
   public EmberMugController(
      IEmberBluetoothTransport transport,
      AppSettings settings,
      SettingsStore<AppSettings> settingsStore,
      IActivityLog log,
      TimeProvider? timeProvider = null,
      BatteryEnduranceStore? enduranceStore = null)
   {
      ArgumentNullException.ThrowIfNull(transport);
      ArgumentNullException.ThrowIfNull(settings);
      ArgumentNullException.ThrowIfNull(settingsStore);
      ArgumentNullException.ThrowIfNull(log);

      _transport = transport;
      _settings = settings;
      _settingsStore = settingsStore;
      _log = log;
      _timeProvider = timeProvider ?? TimeProvider.System;
      _enduranceTracker = new BatteryEnduranceTracker(enduranceStore ?? AppIdentity.BatteryEnduranceStore);
      IsSimulated = transport is SimulatedEmberTransport;

      AttachTransport(transport);
      RefreshTrayStatus();
   }



   /// <summary>Raised whenever <see cref="TrayStatus"/> changes so the Win32 tray icon can redraw.</summary>
   public event EventHandler<TrayStatusChangedEventArgs>? TrayStatusChanged;

   /// <summary>Raised when live telemetry triggers a target-reached or low-battery alert.</summary>
   public event EventHandler<MugAlertEventArgs>? AlertRaised;

   /// <summary>All discovered or paired Ember devices.</summary>
   public ObservableCollection<DiscoveredMug> DiscoveredMugs { get; } = [];

   /// <summary>All raw GATT characteristics read during the latest refresh.</summary>
   public ObservableCollection<GattCharacteristicSnapshot> GattCharacteristics { get; } = [];

   /// <summary>Newest-first log of BLE advertisements, push events, and GATT reads/writes.</summary>
   public ObservableCollection<ProtocolEventEntry> ProtocolEvents { get; } = [];

   /// <summary>Chronological session telemetry points plotted in the Debugging Window history chart.</summary>
   public ObservableCollection<MugTelemetrySample> TelemetryHistory { get; } = [];

   /// <summary>User-configured temperature presets from <see cref="AppSettings.Presets"/>.</summary>
   public IList<TemperaturePreset> Presets => _settings.Presets;



   /// <summary>Current Bluetooth connection lifecycle state.</summary>
   [ObservableProperty]
   public partial ConnectionState ConnectionState { get; set; } = ConnectionState.Disconnected;



   /// <summary>Whether the controller is currently attached to the simulated demo transport.</summary>
   [ObservableProperty]
   public partial bool IsSimulated { get; set; }



   /// <summary>Whether a BLE advertisement scan is active.</summary>
   [ObservableProperty]
   public partial bool IsScanning { get; set; }



   /// <summary>Whether an Ember mug is currently connected.</summary>
   [ObservableProperty]
   public partial bool IsConnected { get; set; }



   /// <summary>Currently selected discovered mug in the UI.</summary>
   [ObservableProperty]
   public partial DiscoveredMug? SelectedMug { get; set; }



   /// <summary>Bluetooth address of the connected mug (0 when disconnected).</summary>
   [ObservableProperty]
   public partial ulong ConnectedAddress { get; set; }



   /// <summary>Formatted Bluetooth MAC address of the connected mug.</summary>
   [ObservableProperty]
   public partial string ConnectedAddressText { get; set; } = "--";



   /// <summary>Last observed RSSI of the connected mug, if known.</summary>
   [ObservableProperty]
   public partial short? ConnectedRssi { get; set; }



   /// <summary>Decoded hardware model and finish of the connected mug.</summary>
   [ObservableProperty]
   public partial EmberModelInfo ModelInfo { get; set; } = EmberModelInfo.Unknown;



   /// <summary>Configured name read from characteristic 0x0001.</summary>
   [ObservableProperty]
   public partial string MugName { get; set; } = "";



   /// <summary>Current drink temperature in degrees Celsius.</summary>
   [ObservableProperty]
   public partial double? CurrentTempCelsius { get; set; }



   /// <summary>Target drink temperature in degrees Celsius (0 means heater off).</summary>
   [ObservableProperty]
   public partial double? TargetTempCelsius { get; set; }



   /// <summary>Temperature unit configured on the mug.</summary>
   [ObservableProperty]
   public partial EmberTemperatureUnit TemperatureUnit { get; set; } = EmberTemperatureUnit.Fahrenheit;



   /// <summary>Current thermal and fill state reported by characteristic 0x0008.</summary>
   [ObservableProperty]
   public partial EmberLiquidState LiquidState { get; set; } = EmberLiquidState.Unknown;



   /// <summary>Raw liquid level reading from characteristic 0x0005.</summary>
   [ObservableProperty]
   public partial int? LiquidLevelRaw { get; set; }



   /// <summary>Battery percentage, charging state, and optional temperature from characteristic 0x0007.</summary>
   [ObservableProperty]
   public partial EmberBatteryInfo? Battery { get; set; }



   /// <summary>Raw battery voltage byte from control register data (characteristic 0x0011).</summary>
   [ObservableProperty]
   public partial int? BatteryVoltage { get; set; }



   /// <summary>LED indicator RGBA colour from characteristic 0x0014.</summary>
   [ObservableProperty]
   public partial EmberLedColor LedColor { get; set; } = EmberLedColor.White;



   /// <summary>Travel mug speaker volume level from characteristic 0x0009.</summary>
   [ObservableProperty]
   public partial EmberVolumeLevel? VolumeLevel { get; set; }



   /// <summary>Firmware, hardware, and bootloader versions from characteristic 0x000C.</summary>
   [ObservableProperty]
   public partial EmberFirmwareInfo? Firmware { get; set; }



   /// <summary>Mug ID and serial number from characteristic 0x000D.</summary>
   [ObservableProperty]
   public partial EmberMugMeta? MugMeta { get; set; }



   /// <summary>Mug internal date, time, and timezone from characteristic 0x0006.</summary>
   [ObservableProperty]
   public partial DateTimeOffset? MugDateTimeZone { get; set; }



   /// <summary>Base64-encoded DSK read from characteristic 0x000E (never written to log files).</summary>
   [ObservableProperty]
   public partial string Dsk { get; set; } = "";



   /// <summary>Base64-encoded UDSK read from characteristic 0x000F (null when unset; never written to log files).</summary>
   [ObservableProperty]
   public partial string? Udsk { get; set; }



   /// <summary>UTC timestamp of the last successful full telemetry refresh.</summary>
   [ObservableProperty]
   public partial DateTimeOffset? LastSyncUtc { get; set; }



   /// <summary>Latest user-facing status or error message.</summary>
   [ObservableProperty]
   public partial string StatusMessage { get; set; } = "Ready. Scan for nearby Ember mugs or select a paired device.";



   /// <summary>Computed tray badge and tooltip descriptor.</summary>
   [ObservableProperty]
   public partial TrayStatusInfo TrayStatus { get; set; } = TrayStatusFormatter.Build(
      ConnectionState.Disconnected,
      "",
      null,
      null,
      EmberTemperatureUnit.Fahrenheit,
      EmberLiquidState.Unknown,
      null);



   /// <summary>Formatted current temperature for UI display.</summary>
   public string CurrentTempDisplay => CurrentTempCelsius is { } temp
      ? EmberProtocolCodec.FormatTemperature(temp, TemperatureUnit)
      : "--";



   /// <summary>Formatted target temperature for UI display.</summary>
   public string TargetTempDisplay => TargetTempCelsius switch
   {
      null => "--",
      <= 0 => "Heater Off",
      double temp => EmberProtocolCodec.FormatTemperature(temp, TemperatureUnit),
   };



   /// <summary>Formatted liquid state label.</summary>
   public string LiquidStateDisplay => EmberProtocolCodec.FormatLiquidState(LiquidState);



   /// <summary>Scaled liquid level percentage (0..100), or null when unread.</summary>
   public int? LiquidLevelPercent => LiquidLevelRaw is { } raw
      ? EmberProtocolCodec.LiquidLevelToPercent(raw, ModelInfo.DeviceType)
      : null;



   /// <summary>Whether the mug has a non-empty UDSK authorizing write operations.</summary>
   public bool CanWrite => !string.IsNullOrEmpty(Udsk);



   /// <summary>Formatted firmware, hardware, and bootloader summary.</summary>
   public string FirmwareDisplay => Firmware is { } fw
      ? string.Create(CultureInfo.InvariantCulture, $"FW {fw.FirmwareVersion} / HW {fw.HardwareVersion} / BL {fw.BootloaderVersion}")
      : "--";



   /// <summary>Formatted battery summary including coaster state and battery temperature.</summary>
   public string BatteryDisplay => Battery is { } info
      ? info.TemperatureCelsius is { } temp
         ? string.Create(CultureInfo.InvariantCulture, $"{info.Percent}% ({(info.OnChargingBase ? "On Coaster" : "On Battery")}, {EmberProtocolCodec.FormatTemperature(temp, TemperatureUnit)})")
         : string.Create(CultureInfo.InvariantCulture, $"{info.Percent}% ({(info.OnChargingBase ? "On Coaster" : "On Battery")})")
      : "--";



   /// <summary>Single consistent mug name shared across the header, cards, and CLI.</summary>
   public string ConsistentMugName => MugDashboardState.ConsistentMugName(MugName, SelectedMug?.LocalName, ModelInfo);



   /// <summary>Whether the heater currently has a non-zero target temperature.</summary>
   public bool IsHeaterOn => MugDashboardState.IsHeaterOn(TargetTempCelsius);



   /// <summary>Clear heater status label kept separate from heater command buttons.</summary>
   public string HeaterStatusDisplay => MugDashboardState.FormatHeaterStatus(TargetTempCelsius, LiquidState);



   /// <summary>Primary heater action label opposite the current heater state.</summary>
   public string HeaterActionLabel => MugDashboardState.FormatHeaterActionLabel(TargetTempCelsius);



   /// <summary>Battery charge percentage formatted separately from liquid level.</summary>
   public string BatteryChargeDisplay => MugDashboardState.FormatBatteryCharge(Battery);



   /// <summary>Coaster / charging base state label.</summary>
   public string BatteryCoasterDisplay => MugDashboardState.FormatCoasterState(Battery);



   /// <summary>Explicitly labeled battery temperature so it is never confused with drink temperature.</summary>
   public string BatteryTemperatureDisplay => MugDashboardState.FormatBatteryTemperature(Battery, TemperatureUnit);



   /// <summary>Hardware battery health status (honestly reports that the mug does not expose SOH).</summary>
   public string BatteryHealthStatus => BatteryEndurance.HardwareHealthStatus;



   /// <summary>Liquid level and state formatted separately from battery percentage.</summary>
   public string LiquidSummaryDisplay => MugDashboardState.FormatLiquidSummary(LiquidLevelPercent, LiquidState);



   /// <summary>Relative timestamp of the most recent telemetry sync.</summary>
   public string LastUpdatedDisplay => MugDashboardState.FormatLastUpdated(LastSyncUtc, _timeProvider.GetUtcNow());



   /// <summary>Accessible text summary of the current session telemetry history.</summary>
   public string ChartAccessibleSummary => MugDashboardState.FormatChartAccessibleSummary(TelemetryHistory, TemperatureUnit);



   /// <summary>Active mug key used to store per-mug battery endurance trials.</summary>
   public string ActiveMugKey => ConnectedAddress != 0 ? ConnectedAddressText : "";



   /// <summary>Baseline-relative battery endurance summary for the currently connected mug.</summary>
   public BatteryEnduranceSummary BatteryEndurance => _enduranceTracker.BuildSummary(ActiveMugKey);



   /// <summary>All persisted battery endurance trials for the currently connected mug.</summary>
   public IReadOnlyList<BatteryEnduranceTrial> BatteryEnduranceTrials => _enduranceTracker.GetTrials(ActiveMugKey);



   /// <summary>Current lifecycle state of the user-initiated Guided Calibration test.</summary>
   public GuidedCalibrationState GuidedCalibrationState => _enduranceTracker.GuidedState;



   /// <summary>Guidance or progress message for the Guided Calibration test.</summary>
   public string GuidedCalibrationMessage => _enduranceTracker.GuidedStatusMessage;



   /// <summary>Turns the heater off if active, or resumes heating at the last active target temperature.</summary>
   public Task ToggleHeaterAsync(CancellationToken cancellationToken = default)
      => SetTargetTemperatureCelsiusAsync(IsHeaterOn ? 0.0 : _lastActiveTargetCelsius, cancellationToken);



   /// <summary>Arms a Guided Battery Endurance Calibration run and sets the mug's calibration target temperature.</summary>
   public async Task<bool> StartGuidedCalibrationAsync(
      double targetTempCelsius = BatteryEnduranceTracker.CalibrationTargetCelsius,
      CancellationToken cancellationToken = default)
   {
      if(!IsConnected || string.IsNullOrWhiteSpace(ActiveMugKey))
      {
         StatusMessage = "Connect to a mug before starting a guided battery calibration test.";
         return false;
      }

      await SetTargetTemperatureCelsiusAsync(targetTempCelsius, cancellationToken);
      if(!LastWriteSucceeded)
      {
         return false;
      }

      _enduranceTracker.StartGuidedCalibration(ActiveMugKey, ConsistentMugName, targetTempCelsius);
      if(Battery is not null)
      {
         _ = _enduranceTracker.Observe(
            ActiveMugKey,
            ConsistentMugName,
            _timeProvider.GetUtcNow(),
            CurrentTempCelsius,
            TargetTempCelsius,
            LiquidState,
            Battery);
      }

      StatusMessage = _enduranceTracker.GuidedStatusMessage;
      NotifyDerivedProperties();
      return true;
   }



   /// <summary>Cancels any armed or active Guided Battery Endurance Calibration run.</summary>
   public void CancelGuidedCalibration()
   {
      _enduranceTracker.CancelGuidedCalibration();
      StatusMessage = _enduranceTracker.GuidedStatusMessage;
      NotifyDerivedProperties();
   }



   /// <summary>Clears all stored battery endurance trials for the currently connected mug.</summary>
   public bool ResetBatteryEnduranceHistory()
   {
      if(string.IsNullOrWhiteSpace(ActiveMugKey))
      {
         return false;
      }

      bool saved = _enduranceTracker.ResetForMug(ActiveMugKey);
      StatusMessage = saved ? "Cleared saved battery endurance history for this mug." : "Could not save battery history changes.";
      NotifyDerivedProperties();
      return saved;
   }



   /// <summary>Loads paired Ember mugs from the transport and attempts auto-reconnect if configured.</summary>
   public async Task InitializeAsync(CancellationToken cancellationToken = default)
   {
      IReadOnlyList<DiscoveredMug> paired = await LoadPairedDevicesAsync(cancellationToken);
      if(_settings.AutoReconnect)
      {
         await ConnectFirstAvailableAsync(paired, cancellationToken);
      }
   }



   /// <summary>Tries distinct candidates, preferring the last mug without letting its absence block another.</summary>
   public async Task ConnectFirstAvailableAsync(IEnumerable<DiscoveredMug> candidates, CancellationToken cancellationToken = default)
   {
      foreach(ulong address in candidates.Select(mug => mug.BluetoothAddress).Distinct().OrderByDescending(address => address == _settings.LastDeviceAddress).ToArray())
      {
         await ConnectAsync(address, cancellationToken);
         if(IsConnected)
         {
            break;
         }
      }
   }



   /// <summary>Swaps the underlying Bluetooth transport (for example, switching between WinRT BLE and simulated demo mode).</summary>
   public async Task SwitchTransportAsync(IEmberBluetoothTransport newTransport, CancellationToken cancellationToken = default)
   {
      ArgumentNullException.ThrowIfNull(newTransport);
      await DisconnectAsync(clearRememberedDevice: false, cancellationToken);
      DetachTransport(_transport);
      await _transport.DisposeAsync();

      _transport = newTransport;
      IsSimulated = newTransport is SimulatedEmberTransport;
      DiscoveredMugs.Clear();
      SelectedMug = null;
      AttachTransport(newTransport);
      StatusMessage = IsSimulated
         ? "Switched to simulated Ember Mug 2 transport."
         : "Switched to Windows Bluetooth LE transport.";
      _log.Info(StatusMessage);
      await LoadPairedDevicesAsync(cancellationToken);
   }



   /// <summary>Refreshes the list of already-paired Ember devices from the transport.</summary>
   public async Task<IReadOnlyList<DiscoveredMug>> LoadPairedDevicesAsync(CancellationToken cancellationToken = default)
   {
      try
      {
         IReadOnlyList<DiscoveredMug> paired = await _transport.GetPairedDevicesAsync(cancellationToken);
         paired = paired.Where(mug => mug.IsPaired && mug.BluetoothAddress != 0).ToArray();
         foreach(DiscoveredMug mug in paired)
         {
            _ = UpsertDiscoveredMug(mug);
         }

         return paired;
      }
      catch(Exception ex) when(ex is not OperationCanceledException)
      {
         RecordError("Failed to query paired Bluetooth devices", ex);
         return [];
      }
   }



   /// <summary>Starts scanning for nearby Ember Bluetooth LE advertisements.</summary>
   public async Task StartScanAsync(CancellationToken cancellationToken = default)
   {
      try
      {
         await LoadPairedDevicesAsync(cancellationToken);
         await _transport.StartScanningAsync(cancellationToken);
         IsScanning = true;
         if(!IsConnected)
         {
            ConnectionState = ConnectionState.Scanning;
            RefreshTrayStatus();
         }

         StatusMessage = "Scanning for nearby Ember mugs...";
         AddProtocolEvent(ProtocolEventKind.Discovery, "Started BLE advertisement scan.");
         _log.Info("Started Bluetooth LE scan for Ember mugs.");
      }
      catch(Exception ex) when(ex is not OperationCanceledException)
      {
         IsScanning = false;
         if(!IsConnected)
         {
            ConnectionState = ConnectionState.Disconnected;
            RefreshTrayStatus();
         }

         RecordError("Failed to start Bluetooth scan", ex);
      }
   }



   /// <summary>Stops an active BLE advertisement scan.</summary>
   public async Task StopScanAsync(CancellationToken cancellationToken = default)
   {
      try
      {
         await _transport.StopScanningAsync(cancellationToken);
         IsScanning = false;
         if(!IsConnected)
         {
            ConnectionState = ConnectionState.Disconnected;
            RefreshTrayStatus();
         }

         StatusMessage = "Bluetooth scan stopped.";
         AddProtocolEvent(ProtocolEventKind.Discovery, "Stopped BLE advertisement scan.");
         _log.Info("Stopped Bluetooth LE scan.");
      }
      catch(Exception ex) when(ex is not OperationCanceledException)
      {
         RecordError("Failed to stop Bluetooth scan", ex);
      }
   }



   /// <summary>Attempts OS-level Bluetooth pairing with the specified mug address.</summary>
   public async Task<bool> PairAsync(ulong bluetoothAddress, CancellationToken cancellationToken = default)
   {
      try
      {
         string addressText = EmberProtocolCodec.FormatBluetoothAddress(bluetoothAddress);
         StatusMessage = $"Pairing with {addressText}...";
         AddProtocolEvent(ProtocolEventKind.Connection, $"Pairing requested for {addressText}.");
         _log.Info($"Pairing requested for {addressText}.");
         bool paired = await _transport.PairAsync(bluetoothAddress, cancellationToken);
         StatusMessage = paired
            ? $"Paired with {addressText}."
            : $"Pairing did not complete for {addressText}. Hold the mug button until the LED flashes blue and try again.";
         AddProtocolEvent(ProtocolEventKind.Connection, StatusMessage);
         if(paired)
         {
            _log.Info(StatusMessage);
            await LoadPairedDevicesAsync(cancellationToken);
         }
         else
         {
            _log.Warning(StatusMessage);
         }

         return paired;
      }
      catch(Exception ex) when(ex is not OperationCanceledException)
      {
         RecordError("Bluetooth pairing failed", ex);
         return false;
      }
   }



   /// <summary>Connects to the specified Ember mug address and performs a full GATT state read.</summary>
   public Task ConnectAsync(ulong bluetoothAddress, CancellationToken cancellationToken = default)
      => ConnectAsync(bluetoothAddress, remember: true, cancellationToken);



   /// <summary>Connects a session without changing the preferred address for background mugs.</summary>
   internal async Task ConnectAsync(ulong bluetoothAddress, bool remember, CancellationToken cancellationToken = default)
   {
      string addressText = EmberProtocolCodec.FormatBluetoothAddress(bluetoothAddress);
      try
      {
         if(IsScanning)
         {
            await _transport.StopScanningAsync(cancellationToken);
            IsScanning = false;
         }

         if(ConnectedAddress != 0 && ConnectedAddress != bluetoothAddress)
         {
            IsConnected = false;
            ResetTelemetry();
         }

         ConnectionState = ConnectionState.Connecting;
         StatusMessage = $"Connecting to {addressText}...";
         RefreshTrayStatus();
         AddProtocolEvent(ProtocolEventKind.Connection, $"Connecting to {addressText}.");
         _log.Info($"Connecting to Ember mug at {addressText}...");

         await _transport.ConnectAsync(bluetoothAddress, cancellationToken);

         ConnectedAddress = bluetoothAddress;
         ConnectedAddressText = addressText;
         DiscoveredMug? known = DiscoveredMugs.FirstOrDefault(item => item.BluetoothAddress == bluetoothAddress);
         if(known is not null)
         {
            SelectedMug = known;
            ModelInfo = known.ModelInfo;
            ConnectedRssi = known.Rssi;
            if(string.IsNullOrWhiteSpace(MugName))
            {
               MugName = known.LocalName;
            }
         }

         IsConnected = true;
         ConnectionState = ConnectionState.Connected;
         AddProtocolEvent(ProtocolEventKind.Connection, $"Connected to {addressText}.");

         await RefreshAllCharacteristicsAsync(cancellationToken);

         if(remember && IsConnected)
         {
            RememberActiveMug();
         }

         StatusMessage = $"Connected to {(string.IsNullOrWhiteSpace(MugName) ? addressText : MugName)}.";
         _log.Info($"Connected to Ember mug at {addressText}.");
      }
      catch(Exception ex) when(ex is not OperationCanceledException)
      {
         IsConnected = false;
         ConnectionState = ConnectionState.Disconnected;
         RefreshTrayStatus();
         RecordError($"Failed to connect to {addressText}", ex);
      }
   }



   /// <summary>Only a foreground connection should set the preferred mug for the next session.</summary>
   internal void RememberActiveMug()
   {
      if(!IsSimulated)
      {
         _settings.LastDeviceAddress = ConnectedAddress;
         _settings.LastDeviceName = string.IsNullOrWhiteSpace(MugName) ? ConnectedAddressText : MugName;
         SaveSettings();
      }
   }



   /// <summary>Disconnects from the active mug and resets live telemetry.</summary>
   public async Task DisconnectAsync(bool clearRememberedDevice = false, CancellationToken cancellationToken = default)
   {
      try
      {
         await _transport.DisconnectAsync(cancellationToken);
      }
      catch(Exception ex) when(ex is not OperationCanceledException)
      {
         RecordError("Error while disconnecting from mug", ex);
      }

      ResetTelemetry();
      ConnectionState = ConnectionState.Disconnected;
      IsConnected = false;

      if(clearRememberedDevice && !IsSimulated)
      {
         _settings.LastDeviceAddress = 0;
         _settings.LastDeviceName = "";
         SaveSettings();
      }

      StatusMessage = "Disconnected.";
      AddProtocolEvent(ProtocolEventKind.Connection, "Disconnected from mug.");
      _log.Info("Disconnected from Ember mug.");
      RefreshTrayStatus();
   }



   /// <summary>Reads every GATT characteristic exposed by the connected mug and updates all decoded properties.</summary>
   public async Task RefreshAllCharacteristicsAsync(CancellationToken cancellationToken = default)
   {
      if(!IsConnected)
      {
         return;
      }

      try
      {
         LastBatteryReadSucceeded = false;
         IReadOnlyList<GattCharacteristicSnapshot> snapshots = await _transport.ReadAllCharacteristicsAsync(cancellationToken);
         GattCharacteristics.Clear();
         foreach(GattCharacteristicSnapshot snapshot in snapshots)
         {
            GattCharacteristics.Add(snapshot);
            if(snapshot.ReadError is null && snapshot.RawBytes.Length > 0)
            {
               ApplyCharacteristicPayload(snapshot.CharacteristicUuid, snapshot.RawBytes);
            }
         }

         LastSyncUtc = _timeProvider.GetUtcNow();
         LastBatteryReadSucceeded = snapshots.Any(item => item.CharacteristicUuid == EmberUuids.Battery && item.ReadError is null && item.RawBytes.Length >= 2);
         RecordTelemetrySample(LastBatteryReadSucceeded);
         EvaluateAlerts();
         string summary = string.Create(
            CultureInfo.InvariantCulture,
            $"Refreshed {snapshots.Count} GATT characteristics (temp {CurrentTempDisplay}, target {TargetTempDisplay}, {LiquidStateDisplay}, battery {BatteryDisplay}).");
         AddProtocolEvent(ProtocolEventKind.GattRead, summary);
         _log.Info(summary);
         NotifyDerivedProperties();
         RefreshTrayStatus();
      }
      catch(Exception ex) when(ex is not OperationCanceledException)
      {
         RecordError("Failed to refresh GATT characteristics", ex);
      }
   }



   /// <summary>Writes a new target temperature in Celsius (0 for heater off, or 49..63°C).</summary>
   public async Task SetTargetTemperatureCelsiusAsync(double celsius, CancellationToken cancellationToken = default)
   {
      if(!IsConnected)
      {
         return;
      }

      double normalized = celsius == 0 ? 0 : Math.Clamp(Math.Round(celsius, 2), TemperaturePreset.MinCelsius, TemperaturePreset.MaxCelsius);
      byte[] payload = EmberProtocolCodec.EncodeTargetTemperatureCelsius(normalized);
      await WriteAndApplyAsync(
         EmberUuids.TargetTemperature,
         payload,
         normalized == 0
            ? "Turned mug heater off."
            : $"Set target temperature to {EmberProtocolCodec.FormatTemperature(normalized, TemperatureUnit)}.",
         cancellationToken);
   }



   /// <summary>Steps the target temperature up or down by 0.5°C (or 1°F when in Fahrenheit mode).</summary>
   public async Task AdjustTargetTemperatureAsync(int direction, CancellationToken cancellationToken = default)
   {
      if(!IsConnected || direction == 0)
      {
         return;
      }

      int sign = Math.Sign(direction);
      double baseline = TargetTempCelsius is > 0 ? TargetTempCelsius.Value : 55.0;
      double nextCelsius;
      if(TemperatureUnit == EmberTemperatureUnit.Fahrenheit)
      {
         double currentF = Math.Round(EmberProtocolCodec.CelsiusToFahrenheit(baseline), MidpointRounding.AwayFromZero);
         nextCelsius = EmberProtocolCodec.FahrenheitToCelsius(currentF + sign);
      }
      else
      {
         nextCelsius = Math.Round((baseline + (sign * 0.5)) * 2.0, MidpointRounding.AwayFromZero) / 2.0;
      }

      await SetTargetTemperatureCelsiusAsync(nextCelsius, cancellationToken);
   }



   /// <summary>Applies a saved temperature preset to the connected mug.</summary>
   public Task ApplyPresetAsync(TemperaturePreset preset, CancellationToken cancellationToken = default)
   {
      ArgumentNullException.ThrowIfNull(preset);
      return SetTargetTemperatureCelsiusAsync(preset.TemperatureCelsius, cancellationToken);
   }



   /// <summary>Writes the display temperature unit (°C or °F) to the mug.</summary>
   public Task SetTemperatureUnitAsync(EmberTemperatureUnit unit, CancellationToken cancellationToken = default)
   {
      if(!IsConnected)
      {
         return Task.CompletedTask;
      }

      byte[] payload = EmberProtocolCodec.EncodeTemperatureUnit(unit);
      return WriteAndApplyAsync(
         EmberUuids.TemperatureUnit,
         payload,
         $"Set temperature unit to {unit}.",
         cancellationToken);
   }



   /// <summary>Writes a new RGBA LED colour to the mug.</summary>
   public Task SetLedColorAsync(EmberLedColor color, CancellationToken cancellationToken = default)
   {
      if(!IsConnected)
      {
         return Task.CompletedTask;
      }

      return WriteAndApplyAsync(
         EmberUuids.LedColor,
         color.ToBytes(),
         $"Mug confirmed LED color {color.ToHex()}.",
         cancellationToken);
   }



   /// <summary>Writes a validated 1..16 character name to the mug.</summary>
   public async Task SetMugNameAsync(string name, CancellationToken cancellationToken = default)
   {
      if(!IsConnected)
      {
         return;
      }

      if(!EmberProtocolCodec.IsValidMugName(name))
      {
         StatusMessage = "Mug name must be 1 to 16 allowed ASCII characters.";
         return;
      }

      await WriteAndApplyAsync(
         EmberUuids.MugName,
         EmberProtocolCodec.EncodeMugName(name),
         $"Renamed mug to '{name}'.",
         cancellationToken);
   }



   /// <summary>Synchronizes the mug's internal clock and timezone with the local PC time.</summary>
   public Task SyncDateTimeAsync(CancellationToken cancellationToken = default)
   {
      if(!IsConnected)
      {
         return Task.CompletedTask;
      }

      DateTimeOffset now = _timeProvider.GetLocalNow();
      return WriteAndApplyAsync(
         EmberUuids.DateTimeAndZone,
         EmberProtocolCodec.EncodeDateTimeZone(now),
         $"Synchronized mug clock to {now:O}.",
         cancellationToken);
   }



   /// <summary>
   /// Writes a freshly generated random UDSK so an unclaimed mug accepts write commands
   /// without requiring the mobile app. The generated token is never written to logs.
   /// </summary>
   public async Task ClaimMugUdskAsync(CancellationToken cancellationToken = default)
   {
      if(!IsConnected)
      {
         return;
      }

      byte[] randomBytes = RandomNumberGenerator.GetBytes(14);
      string token = Convert.ToHexString(randomBytes);
      byte[] payload = EmberProtocolCodec.EncodeUdsk(token);

      try
      {
         await _transport.WriteCharacteristicAsync(EmberUuids.Udsk, payload, cancellationToken);
         ApplyCharacteristicPayload(EmberUuids.Udsk, payload);
         NotifyDerivedProperties();
         StatusMessage = "Wrote new UDSK to authorize mug writes.";
         AddProtocolEvent(ProtocolEventKind.GattWrite, "Wrote UDSK (redacted).", "[REDACTED]");
         _log.Info("Wrote UDSK to mug to authorize write operations.");
      }
      catch(Exception ex) when(ex is not OperationCanceledException)
      {
         RecordError("Failed to write UDSK", ex);
      }
   }



   /// <summary>Reads a single raw GATT characteristic on demand for the interactive debugger tool.</summary>
   public async Task<string?> ReadRawCharacteristicAsync(Guid characteristicUuid, CancellationToken cancellationToken = default)
   {
      if(!IsConnected)
      {
         StatusMessage = "Connect to a mug before reading raw GATT characteristics.";
         return null;
      }

      try
      {
         byte[]? raw = await _transport.ReadCharacteristicAsync(characteristicUuid, cancellationToken);
         if(raw is null)
         {
            StatusMessage = $"Characteristic {EmberUuids.GetCharacteristicName(characteristicUuid)} was not found on this mug.";
            return null;
         }

         ApplyCharacteristicPayload(characteristicUuid, raw);
         UpsertGattSnapshot(characteristicUuid, raw);
         LastSyncUtc = _timeProvider.GetUtcNow();
         RecordTelemetrySample(characteristicUuid == EmberUuids.Battery);
         EvaluateAlerts();
         NotifyDerivedProperties();
         RefreshTrayStatus();

         bool isSecret = characteristicUuid == EmberUuids.Dsk || characteristicUuid == EmberUuids.Udsk;
         string hex = EmberProtocolCodec.FormatHex(raw);
         string readSummary = $"Read {EmberUuids.GetCharacteristicName(characteristicUuid)} ({raw.Length} bytes).";
         AddProtocolEvent(
            ProtocolEventKind.GattRead,
            readSummary,
            isSecret ? "[REDACTED]" : hex);
         _log.Info($"Raw GATT: {readSummary}");
         StatusMessage = readSummary;
         return hex;
      }
      catch(Exception ex) when(ex is not OperationCanceledException)
      {
         RecordError($"Raw GATT read failed for {EmberUuids.GetCharacteristicName(characteristicUuid)}", ex);
         return null;
      }
   }



   /// <summary>Parses a hex byte string and writes it directly to the chosen GATT characteristic.</summary>
   public async Task<bool> WriteRawCharacteristicHexAsync(Guid characteristicUuid, string hexPayload, CancellationToken cancellationToken = default)
   {
      if(!IsConnected)
      {
         StatusMessage = "Connect to a mug before writing raw GATT characteristics.";
         return false;
      }

      if(!EmberProtocolCodec.TryParseHexBytes(hexPayload, out byte[] payload))
      {
         StatusMessage = "Enter 1 to 64 valid hex bytes (for example: 8E 16).";
         return false;
      }

      if((characteristicUuid == EmberUuids.TargetTemperature
            && (payload.Length != 2 || EmberProtocolCodec.DecodeTemperatureCelsius(payload) is not (0 or >= TemperaturePreset.MinCelsius and <= TemperaturePreset.MaxCelsius)))
         || (characteristicUuid == EmberUuids.MugName
            && (payload.Contains((byte)0) || !EmberProtocolCodec.IsValidMugName(EmberProtocolCodec.DecodeMugName(payload)))))
      {
         StatusMessage = "Invalid target temperature or mug name. Use the Home controls to set this value.";
         return false;
      }

      bool isSecret = characteristicUuid == EmberUuids.Dsk || characteristicUuid == EmberUuids.Udsk;
      try
      {
         await _transport.WriteCharacteristicAsync(characteristicUuid, payload, cancellationToken);
         ApplyCharacteristicPayload(characteristicUuid, payload);
         UpsertGattSnapshot(characteristicUuid, payload);
         NotifyDerivedProperties();
         RefreshTrayStatus();
         string message = $"Wrote {payload.Length} raw byte(s) to {EmberUuids.GetCharacteristicName(characteristicUuid)}.";
         StatusMessage = message;
         AddProtocolEvent(ProtocolEventKind.GattWrite, message, isSecret ? "[REDACTED]" : EmberProtocolCodec.FormatHex(payload));
         _log.Info($"Raw GATT: {message}");
         return true;
      }
      catch(Exception ex) when(ex is not OperationCanceledException)
      {
         RecordError($"Raw GATT write failed for {EmberUuids.GetCharacteristicName(characteristicUuid)}", ex);
         return false;
      }
   }



   /// <summary>Clears the in-memory protocol trace stream.</summary>
   public void ClearProtocolEvents() => ProtocolEvents.Clear();



   /// <summary>Builds a redacted JSON snapshot of full mug state and GATT characteristics for debugging.</summary>
   public string BuildDebugJson()
   {
      var snapshot = new EmberDebugSnapshot
      {
         CapturedUtc = _timeProvider.GetUtcNow(),
         ConnectionState = ConnectionState.ToString(),
         IsSimulated = IsSimulated,
         BluetoothAddress = ConnectedAddressText,
         MugName = MugName,
         ModelName = ModelInfo.DisplayName,
         ModelCode = ModelInfo.ModelCode,
         DeviceColour = ModelInfo.Colour.ToString(),
         CapacityMl = ModelInfo.CapacityMl,
         SerialNumber = MugMeta?.SerialNumber ?? "",
         MugId = MugMeta?.MugId ?? "",
         Rssi = ConnectedRssi,
         CurrentTempCelsius = CurrentTempCelsius,
         TargetTempCelsius = TargetTempCelsius,
         CurrentTempDisplay = CurrentTempDisplay,
         TargetTempDisplay = TargetTempDisplay,
         TemperatureUnit = TemperatureUnit.ToString(),
         LiquidState = LiquidStateDisplay,
         LiquidLevelRaw = LiquidLevelRaw,
         LiquidLevelPercent = LiquidLevelPercent,
         BatteryPercent = Battery?.Percent,
         OnChargingBase = Battery?.OnChargingBase,
         BatteryTempCelsius = Battery?.TemperatureCelsius,
         BatteryVoltage = BatteryVoltage,
         BatteryHealthStatus = BatteryHealthStatus,
         BatteryEndurance = BatteryEndurance,
         LedColorHex = LedColor.ToRgbaHex(),
         FirmwareSummary = FirmwareDisplay,
         MugClock = MugDateTimeZone?.ToString("O", CultureInfo.InvariantCulture) ?? "",
         CanWrite = CanWrite,
         DskStatus = string.IsNullOrEmpty(Dsk) ? "Unset" : "Present (redacted)",
         UdskStatus = string.IsNullOrEmpty(Udsk) ? "Unset" : "Present (redacted)",
      };

      foreach(GattCharacteristicSnapshot item in GattCharacteristics)
      {
         bool isSecretCharacteristic = item.CharacteristicUuid == EmberUuids.Dsk
            || item.CharacteristicUuid == EmberUuids.Udsk;
         snapshot.Characteristics.Add(new EmberGattDebugEntry
         {
            ServiceUuid = item.ServiceUuid.ToString("D"),
            CharacteristicUuid = item.CharacteristicUuid.ToString("D"),
            Name = item.Name,
            Properties = item.Properties,
            HexValue = isSecretCharacteristic ? "[REDACTED]" : item.HexValue,
            DecodedValue = isSecretCharacteristic ? "[REDACTED]" : item.DecodedValue,
            ReadError = item.ReadError,
            UpdatedUtc = item.UpdatedUtc,
         });
      }

      return JsonSerializer.Serialize(snapshot, AppSettingsContext.Default.EmberDebugSnapshot);
   }



   /// <summary>Handles an incoming push-event or statistics notification by re-reading only affected characteristics.</summary>
   public async Task HandleNotificationAsync(EmberCharacteristicNotification notification, CancellationToken cancellationToken = default)
   {
      ArgumentNullException.ThrowIfNull(notification);
      string hex = notification.CharacteristicUuid == EmberUuids.Dsk || notification.CharacteristicUuid == EmberUuids.Udsk
         ? "[REDACTED]"
         : EmberProtocolCodec.FormatHex(notification.Payload);

      if(notification.CharacteristicUuid == EmberUuids.Statistics)
      {
         AddProtocolEvent(ProtocolEventKind.Statistics, $"Statistics packet ({notification.Payload.Length} bytes).", hex);
         return;
      }

      if(notification.CharacteristicUuid != EmberUuids.PushEvent)
      {
         AddProtocolEvent(ProtocolEventKind.PushEvent, $"Notification on {EmberUuids.GetCharacteristicName(notification.CharacteristicUuid)}.", hex);
         return;
      }

      EmberPushEventKind eventKind = EmberProtocolCodec.DecodePushEvent(notification.Payload);
      AddProtocolEvent(ProtocolEventKind.PushEvent, $"Push event: {eventKind}.", hex);
      _log.Info($"Mug push event: {eventKind}.");

      Guid? characteristicToRead = eventKind switch
      {
         EmberPushEventKind.BatteryChanged => EmberUuids.Battery,
         EmberPushEventKind.ChargerConnected => EmberUuids.Battery,
         EmberPushEventKind.ChargerDisconnected => EmberUuids.Battery,
         EmberPushEventKind.TargetTemperatureChanged => EmberUuids.TargetTemperature,
         EmberPushEventKind.DrinkTemperatureChanged => EmberUuids.CurrentTemperature,
         EmberPushEventKind.LiquidLevelChanged => EmberUuids.LiquidLevel,
         EmberPushEventKind.LiquidStateChanged => EmberUuids.LiquidState,
         EmberPushEventKind.BatteryVoltageStateChanged => EmberUuids.ControlRegisterData,
         _ => null,
      };

      if(eventKind == EmberPushEventKind.AuthInfoNotFound)
      {
         StatusMessage = "Mug reported missing auth info (UDSK). Use 'Claim UDSK' to authorize writes.";
         return;
      }

      if(characteristicToRead is { } targetUuid && IsConnected)
      {
         await RefreshSingleCharacteristicAsync(targetUuid, cancellationToken);
      }
   }



   /// <inheritdoc/>
   public async ValueTask DisposeAsync()
   {
      if(_disposed)
      {
         return;
      }

      _disposed = true;
      DetachTransport(_transport);
      await _transport.DisposeAsync();
   }



   /// <summary>Reads a single characteristic, updates decoded state, and refreshes the corresponding debug table entry.</summary>
   private async Task RefreshSingleCharacteristicAsync(Guid characteristicUuid, CancellationToken cancellationToken)
   {
      try
      {
         byte[]? raw = await _transport.ReadCharacteristicAsync(characteristicUuid, cancellationToken);
         if(raw is null || raw.Length == 0)
         {
            return;
         }

         ApplyCharacteristicPayload(characteristicUuid, raw);
         UpsertGattSnapshot(characteristicUuid, raw);
         LastSyncUtc = _timeProvider.GetUtcNow();
         RecordTelemetrySample(characteristicUuid == EmberUuids.Battery);
         EvaluateAlerts();
         NotifyDerivedProperties();
         RefreshTrayStatus();
      }
      catch(Exception ex) when(ex is not OperationCanceledException)
      {
         RecordError($"Failed to refresh {EmberUuids.GetCharacteristicName(characteristicUuid)}", ex);
      }
   }



   /// <summary>Writes a characteristic payload, updates local state, logs the write, and notifies listeners.</summary>
   private async Task WriteAndApplyAsync(Guid characteristicUuid, byte[] payload, string successMessage, CancellationToken cancellationToken)
   {
      LastWriteSucceeded = false;
      try
      {
         await _transport.WriteCharacteristicAsync(characteristicUuid, payload, cancellationToken);
         if(characteristicUuid == EmberUuids.LedColor)
         {
            byte[]? confirmed = await _transport.ReadCharacteristicAsync(characteristicUuid, cancellationToken);
            if(confirmed is null || EmberLedColor.TryFromBytes(confirmed) is null)
            {
               throw new InvalidOperationException("The mug did not confirm its LED color. Refresh and try again.");
            }

            if(!payload.AsSpan().SequenceEqual(confirmed))
            {
               ApplyCharacteristicPayload(characteristicUuid, confirmed);
               UpsertGattSnapshot(characteristicUuid, confirmed);
               throw new InvalidOperationException($"The mug reported {LedColor.ToHex()} instead. Check write access in Diagnostics.");
            }
         }

         ApplyCharacteristicPayload(characteristicUuid, payload);
         UpsertGattSnapshot(characteristicUuid, payload);
         LastWriteSucceeded = true;
         StatusMessage = successMessage;
         AddProtocolEvent(ProtocolEventKind.GattWrite, successMessage, EmberProtocolCodec.FormatHex(payload));
         _log.Info(successMessage);
         NotifyDerivedProperties();
         RefreshTrayStatus();
      }
      catch(Exception ex) when(ex is not OperationCanceledException)
      {
         RecordError($"Failed to write {EmberUuids.GetCharacteristicName(characteristicUuid)}", ex);
      }
   }



   /// <summary>Decodes raw characteristic bytes into the corresponding observable state property.</summary>
   private void ApplyCharacteristicPayload(Guid characteristicUuid, ReadOnlySpan<byte> payload)
   {
      switch(EmberUuids.TryGetCharacteristicKind(characteristicUuid))
      {
         case EmberCharacteristicKind.MugName:
            ApplyMugName(EmberProtocolCodec.DecodeMugName(payload));
            break;
         case EmberCharacteristicKind.CurrentTemperature:
            CurrentTempCelsius = EmberProtocolCodec.DecodeTemperatureCelsius(payload);
            break;
         case EmberCharacteristicKind.TargetTemperature:
            TargetTempCelsius = EmberProtocolCodec.DecodeTemperatureCelsius(payload);
            if(TargetTempCelsius is >= TemperaturePreset.MinCelsius and <= TemperaturePreset.MaxCelsius)
            {
               _lastActiveTargetCelsius = TargetTempCelsius.Value;
            }
            break;
         case EmberCharacteristicKind.TemperatureUnit:
            if(EmberProtocolCodec.DecodeTemperatureUnit(payload) is { } unit)
            {
               TemperatureUnit = unit;
            }
            break;
         case EmberCharacteristicKind.LiquidLevel:
            LiquidLevelRaw = EmberProtocolCodec.DecodeLiquidLevel(payload);
            break;
         case EmberCharacteristicKind.DateTimeAndZone:
            MugDateTimeZone = EmberProtocolCodec.DecodeDateTimeZone(payload);
            break;
         case EmberCharacteristicKind.Battery:
            Battery = EmberBatteryInfo.TryFromBytes(payload);
            break;
         case EmberCharacteristicKind.LiquidState:
            LiquidState = EmberProtocolCodec.DecodeLiquidState(payload);
            break;
         case EmberCharacteristicKind.Volume:
            VolumeLevel = EmberProtocolCodec.DecodeVolumeLevel(payload);
            break;
         case EmberCharacteristicKind.Firmware:
            Firmware = EmberFirmwareInfo.TryFromBytes(payload);
            break;
         case EmberCharacteristicKind.MugId:
            MugMeta = EmberMugMeta.TryFromBytes(payload);
            break;
         case EmberCharacteristicKind.Dsk:
            Dsk = EmberProtocolCodec.DecodeDsk(payload);
            break;
         case EmberCharacteristicKind.Udsk:
            Udsk = EmberProtocolCodec.DecodeUdsk(payload);
            break;
         case EmberCharacteristicKind.ControlRegisterData:
            BatteryVoltage = EmberProtocolCodec.DecodeBatteryVoltage(payload);
            break;
         case EmberCharacteristicKind.LedColor:
            if(EmberLedColor.TryFromBytes(payload) is { } color)
            {
               LedColor = color;
            }
            break;
      }
   }



   /// <summary>Updates or appends a single GATT characteristic entry in <see cref="GattCharacteristics"/>.</summary>
   private void UpsertGattSnapshot(Guid characteristicUuid, byte[] raw)
   {
      DateTimeOffset now = _timeProvider.GetUtcNow();
      string hex = EmberProtocolCodec.FormatHex(raw);
      string decoded = EmberProtocolCodec.DescribeCharacteristicValue(characteristicUuid, raw, TemperatureUnit);

      for(int index = 0; index < GattCharacteristics.Count; index++)
      {
         GattCharacteristicSnapshot existing = GattCharacteristics[index];
         if(existing.CharacteristicUuid == characteristicUuid)
         {
            GattCharacteristics[index] = existing with
            {
               RawBytes = [.. raw],
               HexValue = hex,
               DecodedValue = decoded,
               ReadError = null,
               UpdatedUtc = now,
            };
            return;
         }
      }

      GattCharacteristics.Add(new GattCharacteristicSnapshot(
         EmberUuids.StandardService,
         characteristicUuid,
         EmberUuids.GetCharacteristicName(characteristicUuid),
         "Read",
         [.. raw],
         hex,
         decoded,
         ReadError: null,
         UpdatedUtc: now));
   }



   /// <summary>Subscribes to transport discovery, notification, scan, and disconnect events.</summary>
   private void AttachTransport(IEmberBluetoothTransport transport)
   {
      transport.DeviceDiscovered += OnTransportDeviceDiscovered;
      transport.CharacteristicNotified += OnTransportCharacteristicNotified;
      transport.ConnectionLost += OnTransportConnectionLost;
      transport.ScanStopped += OnTransportScanStopped;
   }



   /// <summary>Unsubscribes from transport events.</summary>
   private void DetachTransport(IEmberBluetoothTransport transport)
   {
      transport.DeviceDiscovered -= OnTransportDeviceDiscovered;
      transport.CharacteristicNotified -= OnTransportCharacteristicNotified;
      transport.ConnectionLost -= OnTransportConnectionLost;
      transport.ScanStopped -= OnTransportScanStopped;
   }



   /// <summary>Handles an advertisement from the transport and updates <see cref="DiscoveredMugs"/>.</summary>
   private void OnTransportDeviceDiscovered(object? sender, DiscoveredMugEventArgs args)
   {
      DiscoveredMug mug = args.Mug;
      (DiscoveredMug merged, bool metadataChanged) = UpsertDiscoveredMug(mug);
      if(IsConnected && merged.BluetoothAddress == ConnectedAddress)
      {
         ConnectedRssi = merged.Rssi;
      }

      string summary = string.Create(
         CultureInfo.InvariantCulture,
         $"Discovered {merged.DisplayLabel} (RSSI {merged.Rssi} dBm, {merged.ModelInfo.DisplayName}).");
      AddProtocolEvent(ProtocolEventKind.Discovery, summary, merged.ManufacturerDataHex);
      if(metadataChanged)
      {
         _log.Info(summary);
      }
   }



   /// <summary>Bridges transport notification events into <see cref="HandleNotificationAsync"/>.</summary>
   private void OnTransportCharacteristicNotified(object? sender, CharacteristicNotificationEventArgs args)
   {
      _ = HandleNotificationAsync(args.Notification);
   }



   /// <summary>Handles an unexpected BLE link drop and updates connection state.</summary>
   private void OnTransportConnectionLost(object? sender, ConnectionLostEventArgs args)
   {
      string reason = args.Reason;
      _enduranceTracker.HandleDisconnect();
      LastWriteSucceeded = false;
      IsConnected = false;
      ConnectionState = _settings.AutoReconnect && ConnectedAddress != 0
         ? ConnectionState.Reconnecting
         : ConnectionState.Disconnected;
      StatusMessage = $"Connection lost: {reason}";
      AddProtocolEvent(ProtocolEventKind.Connection, StatusMessage);
      _log.Warning($"Ember mug connection lost: {reason}");
      RefreshTrayStatus();
   }



   /// <summary>Handles asynchronous OS scan termination (such as missing or disabled Bluetooth radio).</summary>
   private void OnTransportScanStopped(object? sender, ScanStoppedEventArgs args)
   {
      IsScanning = false;
      if(!IsConnected)
      {
         ConnectionState = ConnectionState.Disconnected;
         RefreshTrayStatus();
      }

      StatusMessage = args.Reason;
      AddProtocolEvent(args.IsError ? ProtocolEventKind.Error : ProtocolEventKind.Discovery, args.Reason);
      if(args.IsError)
      {
         _log.Warning(args.Reason);
      }
      else
      {
         _log.Info(args.Reason);
      }
   }



   /// <summary>
   /// Inserts or merges a discovered mug entry in place so split ADV_IND and SCAN_RSP BLE packets
   /// accumulate name, service UUID, and manufacturer metadata rather than overwriting each other.
   /// </summary>
   private (DiscoveredMug Merged, bool MetadataChanged) UpsertDiscoveredMug(DiscoveredMug mug)
   {
      if(_settings.MugNames.TryGetValue(mug.BluetoothAddress, out string? savedName) && IsGenericAdvertisedName(mug.LocalName))
      {
         mug = mug with { LocalName = savedName };
      }
      else if(mug.BluetoothAddress == _settings.LastDeviceAddress
         && !string.IsNullOrWhiteSpace(_settings.LastDeviceName)
         && IsGenericAdvertisedName(mug.LocalName))
      {
         mug = mug with { LocalName = _settings.LastDeviceName };
      }

      for(int index = 0; index < DiscoveredMugs.Count; index++)
      {
         DiscoveredMug existing = DiscoveredMugs[index];
         if(existing.BluetoothAddress == mug.BluetoothAddress)
         {
            DiscoveredMug merged = MergeDiscoveredMug(existing, mug);
            bool metadataChanged = !string.Equals(existing.LocalName, merged.LocalName, StringComparison.Ordinal)
               || existing.IsPaired != merged.IsPaired
               || existing.ModelInfo != merged.ModelInfo;
            DiscoveredMugs[index] = merged;
            if(SelectedMug?.BluetoothAddress == merged.BluetoothAddress)
            {
               SelectedMug = merged;
            }

            return (merged, metadataChanged);
         }
      }

      DiscoveredMugs.Add(mug);
      SelectedMug ??= mug;
      return (mug, true);
   }



   /// <summary>Merges newly advertised fields with previously captured metadata for the same Bluetooth address.</summary>
   private static DiscoveredMug MergeDiscoveredMug(DiscoveredMug existing, DiscoveredMug incoming)
   {
      List<Guid> services = [.. existing.ServiceUuids];
      foreach(Guid uuid in incoming.ServiceUuids)
      {
         if(!services.Contains(uuid))
         {
            services.Add(uuid);
         }
      }

      string localName = !string.IsNullOrWhiteSpace(incoming.LocalName)
         && !(IsGenericAdvertisedName(incoming.LocalName) && !IsGenericAdvertisedName(existing.LocalName))
         ? incoming.LocalName
         : existing.LocalName;
      EmberModelInfo modelInfo = incoming.ModelInfo.Model != EmberDeviceModel.Unknown ? incoming.ModelInfo : existing.ModelInfo;
      ushort? companyId = incoming.ManufacturerCompanyId ?? existing.ManufacturerCompanyId;
      string mfgHex = !string.IsNullOrEmpty(incoming.ManufacturerDataHex) ? incoming.ManufacturerDataHex : existing.ManufacturerDataHex;
      short rssi = incoming.Rssi != 0 ? incoming.Rssi : existing.Rssi;

      return new DiscoveredMug(
         existing.BluetoothAddress,
         localName,
         rssi,
         existing.IsPaired || incoming.IsPaired,
         modelInfo,
         services,
         companyId,
         mfgHex,
         incoming.LastSeenUtc);
   }



   /// <summary>Sets <see cref="MugName"/> and syncs non-empty names into the discovered list and remembered device settings.</summary>
   private void ApplyMugName(string mugName)
   {
      if(string.IsNullOrWhiteSpace(mugName) || ConnectedAddress == 0)
      {
         return;
      }

      string trimmed = mugName.Trim();
      MugName = trimmed;
      if(!IsSimulated)
      {
         _settings.MugNames[ConnectedAddress] = trimmed;
      }

      for(int index = 0; index < DiscoveredMugs.Count; index++)
      {
         DiscoveredMug existing = DiscoveredMugs[index];
         if(existing.BluetoothAddress == ConnectedAddress
            && !string.Equals(existing.LocalName, trimmed, StringComparison.Ordinal))
         {
            DiscoveredMug updated = existing with { LocalName = trimmed };
            DiscoveredMugs[index] = updated;
            if(SelectedMug?.BluetoothAddress == ConnectedAddress)
            {
               SelectedMug = updated;
            }
         }
      }

      if(!IsSimulated && _settings.LastDeviceAddress == ConnectedAddress
         && !string.Equals(_settings.LastDeviceName, trimmed, StringComparison.Ordinal))
      {
         _settings.LastDeviceName = trimmed;
         SaveSettings();
      }
   }



   /// <summary>Returns whether a BLE advertised name is empty or Ember's factory default placeholder.</summary>
   private static bool IsGenericAdvertisedName(string? name)
      => string.IsNullOrWhiteSpace(name)
         || string.Equals(name.Trim(), "Ember Ceramic Mug", StringComparison.OrdinalIgnoreCase);



   /// <summary>Clears all live device telemetry when disconnecting.</summary>
   private void ResetTelemetry()
   {
      LastWriteSucceeded = false;
      _lastActiveTargetCelsius = TemperaturePreset.DefaultCelsius;
      ConnectedAddress = 0;
      ConnectedAddressText = "--";
      ConnectedRssi = null;
      ModelInfo = EmberModelInfo.Unknown;
      MugName = "";
      CurrentTempCelsius = null;
      TargetTempCelsius = null;
      LiquidState = EmberLiquidState.Unknown;
      LiquidLevelRaw = null;
      Battery = null;
      BatteryVoltage = null;
      LedColor = EmberLedColor.White;
      VolumeLevel = null;
      Firmware = null;
      MugMeta = null;
      MugDateTimeZone = null;
      Dsk = "";
      Udsk = null;
      LastSyncUtc = null;
      GattCharacteristics.Clear();
      TelemetryHistory.Clear();
      _alertEvaluator.Reset();
      _enduranceTracker.HandleDisconnect();
      NotifyDerivedProperties();
   }



   /// <summary>Appends a bounded telemetry snapshot to <see cref="TelemetryHistory"/> for charting.</summary>
   private void RecordTelemetrySample(bool freshBattery)
   {
      if(CurrentTempCelsius is null && Battery is null)
      {
         return;
      }

      DateTimeOffset now = _timeProvider.GetUtcNow();
      TelemetryHistory.Add(new MugTelemetrySample(
         now,
         CurrentTempCelsius,
         TargetTempCelsius,
         Battery?.Percent,
         LiquidState));
      while(TelemetryHistory.Count > MaxHistorySamples)
      {
         TelemetryHistory.RemoveAt(0);
      }

      if(freshBattery && !string.IsNullOrWhiteSpace(ActiveMugKey) && Battery is not null)
      {
         BatteryEnduranceTrial? completed = _enduranceTracker.Observe(
            ActiveMugKey,
            ConsistentMugName,
            now,
            CurrentTempCelsius,
            TargetTempCelsius,
            LiquidState,
            Battery);
         if(completed is not null)
         {
            _log.Info($"Recorded battery endurance trial ({completed.Kind}): {completed.DurationMinutes:0.#} min.");
         }
      }
   }



   /// <summary>Runs <see cref="MugAlertEvaluator"/> and emits any newly triggered user alerts.</summary>
   private void EvaluateAlerts()
   {
      int warningCount = _settings.LowBatteryWarnings.Count;
      IReadOnlyList<MugAlert> alerts = _alertEvaluator.Evaluate(
         _settings,
         MugName,
         LiquidState,
         TargetTempCelsius,
         TemperatureUnit,
         Battery,
         IsSimulated ? 0 : ConnectedAddress);
      if(!IsSimulated && warningCount != _settings.LowBatteryWarnings.Count)
      {
         SaveSettings();
      }

      foreach(MugAlert alert in alerts)
      {
         AlertRaised?.Invoke(this, new MugAlertEventArgs(alert));
         _log.Info($"Alert raised ({alert.Kind}): {alert.Title}");
      }
   }



   /// <summary>Raises PropertyChanged notifications for computed display properties.</summary>
   private void NotifyDerivedProperties()
   {
      OnPropertyChanged(nameof(CurrentTempDisplay));
      OnPropertyChanged(nameof(TargetTempDisplay));
      OnPropertyChanged(nameof(LiquidStateDisplay));
      OnPropertyChanged(nameof(LiquidLevelPercent));
      OnPropertyChanged(nameof(CanWrite));
      OnPropertyChanged(nameof(FirmwareDisplay));
      OnPropertyChanged(nameof(BatteryDisplay));
      OnPropertyChanged(nameof(ConsistentMugName));
      OnPropertyChanged(nameof(IsHeaterOn));
      OnPropertyChanged(nameof(HeaterStatusDisplay));
      OnPropertyChanged(nameof(HeaterActionLabel));
      OnPropertyChanged(nameof(BatteryChargeDisplay));
      OnPropertyChanged(nameof(BatteryCoasterDisplay));
      OnPropertyChanged(nameof(BatteryTemperatureDisplay));
      OnPropertyChanged(nameof(LiquidSummaryDisplay));
      OnPropertyChanged(nameof(LastUpdatedDisplay));
      OnPropertyChanged(nameof(ChartAccessibleSummary));
      OnPropertyChanged(nameof(BatteryEndurance));
      OnPropertyChanged(nameof(GuidedCalibrationState));
      OnPropertyChanged(nameof(GuidedCalibrationMessage));
   }



   /// <summary>Recomputes <see cref="TrayStatus"/> and notifies subscribers if it changed.</summary>
   private void RefreshTrayStatus()
   {
      TrayStatusInfo updated = TrayStatusFormatter.Build(
         ConnectionState,
         MugName,
         CurrentTempCelsius,
         TargetTempCelsius,
         TemperatureUnit,
         LiquidState,
         Battery);
      if(updated != TrayStatus)
      {
         TrayStatus = updated;
         TrayStatusChanged?.Invoke(this, new TrayStatusChangedEventArgs(updated));
      }
   }



   /// <summary>Prepends an entry to <see cref="ProtocolEvents"/> and enforces <see cref="MaxProtocolEvents"/>.</summary>
   private void AddProtocolEvent(ProtocolEventKind kind, string summary, string rawHex = "")
   {
      ProtocolEvents.Insert(0, new ProtocolEventEntry(_timeProvider.GetUtcNow(), kind, summary, rawHex));
      while(ProtocolEvents.Count > MaxProtocolEvents)
      {
         ProtocolEvents.RemoveAt(ProtocolEvents.Count - 1);
      }
   }



   /// <summary>Records an operation error in the status line, protocol trace, and activity log.</summary>
   private void RecordError(string context, Exception ex)
   {
      StatusMessage = $"{context}: {ex.Message}";
      AddProtocolEvent(ProtocolEventKind.Error, StatusMessage);
      _log.Warning($"{context}: {ex.Message}");
   }



   /// <summary>Saves settings and logs a warning if persistence fails.</summary>
   private void SaveSettings()
   {
      if(!_settingsStore.Save(_settings))
      {
         _log.Warning("Could not save PerfectCup settings.");
      }
   }
}
