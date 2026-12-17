/*
 * Copyright (c) 2026 James Maes
 * SPDX-License-Identifier: MIT
 */

using KofTwentyTwo.AppKit.Settings;
using PerfectCup.Windows.Core.Bluetooth;
using PerfectCup.Windows.Core.Ember;
using PerfectCup.Windows.Core.Mug;


namespace PerfectCup.Windows.Core.Tests;

/// <summary>End-to-end tests of <see cref="EmberMugController"/> and <see cref="SimulatedEmberTransport"/>.</summary>
public sealed class EmberMugControllerTests : IDisposable
{
   private readonly TempDirectory _temp = new();
   private readonly RecordingLog _log = new();



   /// <summary>Deletes the temporary settings directory.</summary>
   public void Dispose() => _temp.Dispose();



   /// <summary>Creates a controller backed by a temporary settings store and recording log.</summary>
   private EmberMugController CreateController(IEmberBluetoothTransport transport, AppSettings? settings = null, string? settingsPath = null)
   {
      AppSettings effectiveSettings = settings ?? new AppSettings();
      var store = new SettingsStore<AppSettings>(settingsPath ?? _temp.File("settings.json"), AppSettingsContext.Default.AppSettings);
      return new EmberMugController(transport, effectiveSettings, store, _log, new FixedTimeProvider(14));
   }



   /// <summary>Malformed preferences and non-finite targets cannot reach the mug.</summary>
   [Fact]
   public void MalformedPreferencesAndTargets_AreHandled()
   {
      var settings = new AppSettings { Presets = [null!] };
      settings.Sanitize();
      Assert.Equal(3, settings.Presets.Count);
      Assert.Throws<ArgumentOutOfRangeException>(() => EmberProtocolCodec.EncodeTargetTemperatureCelsius(double.NaN));
   }



   /// <summary>A demo session cannot replace the remembered physical mug.</summary>
   [Fact]
   public async Task DemoPreservesPhysicalMug()
   {
      var settings = new AppSettings { LastDeviceAddress = 123, LastDeviceName = "White" };
      await using EmberMugController controller = CreateController(new SimulatedEmberTransport(), settings);
      await controller.ConnectAsync(SimulatedEmberTransport.DefaultAddress);
      await controller.SetMugNameAsync("Practice");
      await controller.DisconnectAsync(clearRememberedDevice: true);
      Assert.Equal(123UL, settings.LastDeviceAddress);
      Assert.Equal("White", settings.LastDeviceName);
   }



   /// <summary>Physical mug names survive blank reads, device switches and generic advertisements.</summary>
   [Fact]
   public async Task PhysicalMugNames_AreRememberedByAddress()
   {
      var settings = new AppSettings();
      StubTransport stub = CreatePopulatedStubTransport();
      await using EmberMugController controller = CreateController(stub, settings);
      await controller.ConnectAsync(123);
      await controller.SetMugNameAsync("White");
      stub.Characteristics[EmberUuids.MugName] = [0];
      await controller.RefreshAllCharacteristicsAsync();
      Assert.Equal("White", controller.MugName);
      await controller.DisconnectAsync();
      await controller.ConnectAsync(456);
      await controller.SetMugNameAsync("Black");
      var next = new StubTransport();
      await using EmberMugController restarted = CreateController(next, settings);
      next.EmitDiscovery(new DiscoveredMug(123, "Ember Ceramic Mug", -60, true, EmberModelInfo.Unknown, [], null, "", DateTimeOffset.UtcNow));
      Assert.Equal("White", restarted.SelectedMug!.LocalName);
      await controller.DisconnectAsync(clearRememberedDevice: true);
      Assert.Equal(0UL, settings.LastDeviceAddress);
   }



   /// <summary>Constructor validates every required dependency.</summary>
   [Fact]
   public void Constructor_ValidatesArguments()
   {
      var transport = new SimulatedEmberTransport();
      var settings = new AppSettings();
      var store = new SettingsStore<AppSettings>(_temp.File("settings.json"), AppSettingsContext.Default.AppSettings);

      Assert.Throws<ArgumentNullException>(() => new EmberMugController(null!, settings, store, _log));
      Assert.Throws<ArgumentNullException>(() => new EmberMugController(transport, null!, store, _log));
      Assert.Throws<ArgumentNullException>(() => new EmberMugController(transport, settings, null!, _log));
      Assert.Throws<ArgumentNullException>(() => new EmberMugController(transport, settings, store, null!));
   }



   /// <summary>Simulated mug scan, pair, connect, and initial full GATT state refresh populate all telemetry fields.</summary>
   [Fact]
   public async Task SimulatedMug_ScanPairConnectAndReadFullState()
   {
      var transport = new SimulatedEmberTransport(new FixedTimeProvider(14));
      await using EmberMugController controller = CreateController(transport);

      Assert.True(controller.IsSimulated);
      Assert.Equal("--", controller.CurrentTempDisplay);
      Assert.Equal("--", controller.TargetTempDisplay);
      Assert.Equal("--", controller.FirmwareDisplay);
      Assert.Equal("--", controller.BatteryDisplay);
      Assert.Null(controller.LiquidLevelPercent);
      Assert.Equal(3, controller.Presets.Count);

      var trayUpdates = new List<TrayStatusInfo>();
      controller.TrayStatusChanged += (_, args) => trayUpdates.Add(args.Status);

      await controller.StartScanAsync();
      Assert.True(controller.IsScanning);
      Assert.Equal(ConnectionState.Scanning, controller.ConnectionState);
      DiscoveredMug discovered = Assert.Single(controller.DiscoveredMugs);
      Assert.Contains("Ember Ceramic Mug", discovered.DisplayLabel, StringComparison.Ordinal);
      Assert.True(discovered.IsPaired);
      Assert.NotEmpty(discovered.ServiceUuids);
      Assert.Equal(EmberUuids.EmberCompanyId, discovered.ManufacturerCompanyId);
      Assert.True(discovered.LastSeenUtc > DateTimeOffset.MinValue);

      Assert.True(await controller.PairAsync(SimulatedEmberTransport.DefaultAddress));
      Assert.False(await controller.PairAsync(0x123456UL));

      await controller.ConnectAsync(SimulatedEmberTransport.DefaultAddress);
      AssertConnectedTelemetryAndEvents(controller, trayUpdates);
   }



   /// <summary>Verifies connected telemetry properties, history sample fields, and protocol events.</summary>
   private static void AssertConnectedTelemetryAndEvents(EmberMugController controller, List<TrayStatusInfo> trayUpdates)
   {
      Assert.True(controller.IsConnected);
      Assert.False(controller.IsScanning);
      Assert.Equal(ConnectionState.Connected, controller.ConnectionState);
      Assert.Equal("Desk Mug", controller.MugName);
      Assert.Equal(56.5, controller.CurrentTempCelsius);
      Assert.Equal(57.5, controller.TargetTempCelsius);
      Assert.Equal(EmberTemperatureUnit.Fahrenheit, controller.TemperatureUnit);
      Assert.Equal(EmberLiquidState.Heating, controller.LiquidState);
      Assert.Equal(80, controller.LiquidLevelPercent);
      Assert.True(controller.CanWrite);
      Assert.NotNull(controller.Firmware);
      Assert.NotNull(controller.MugMeta);
      Assert.NotNull(controller.Battery);
      Assert.NotNull(controller.LastSyncUtc);
      Assert.NotEmpty(controller.GattCharacteristics);
      Assert.Contains("FW 380", controller.FirmwareDisplay, StringComparison.Ordinal);
      Assert.Contains("86%", controller.BatteryDisplay, StringComparison.Ordinal);

      Assert.NotEmpty(trayUpdates);
      MugTelemetrySample sample = Assert.Single(controller.TelemetryHistory);
      Assert.True(sample.TimestampUtc > DateTimeOffset.MinValue);
      Assert.Equal(56.5, sample.CurrentTempCelsius);
      Assert.Equal(57.5, sample.TargetTempCelsius);
      Assert.Equal(86, sample.BatteryPercent);
      Assert.Equal(EmberLiquidState.Heating, sample.LiquidState);
      ProtocolEventEntry latestEvent = controller.ProtocolEvents[0];
      Assert.NotEmpty(latestEvent.TimestampText);
      Assert.Equal(ProtocolEventKind.GattRead, latestEvent.Kind);
      Assert.NotEmpty(latestEvent.Summary);
      Assert.NotNull(latestEvent.RawHex);
   }



   /// <summary>Simulated mug temperature controls, LED, rename, clock sync, UDSK claim, debug JSON, and disconnect.</summary>
   [Fact]
   public async Task SimulatedMug_ControlsDebugJsonAndDisconnect()
   {
      var transport = new SimulatedEmberTransport(new FixedTimeProvider(14));
      await using EmberMugController controller = CreateController(transport);
      await controller.ConnectAsync(SimulatedEmberTransport.DefaultAddress);

      await controller.AdjustTargetTemperatureAsync(0);
      await controller.AdjustTargetTemperatureAsync(1);
      await controller.SetTemperatureUnitAsync(EmberTemperatureUnit.Celsius);
      Assert.Equal(EmberTemperatureUnit.Celsius, controller.TemperatureUnit);
      await controller.AdjustTargetTemperatureAsync(-1);
      await controller.ApplyPresetAsync(controller.Presets[2]);
      Assert.Equal(60.0, controller.TargetTempCelsius);
      await controller.SetTargetTemperatureCelsiusAsync(0);
      Assert.Equal("Heater Off", controller.TargetTempDisplay);
      await controller.AdjustTargetTemperatureAsync(1);
      Assert.Equal(55.5, controller.TargetTempCelsius);

      await controller.SetLedColorAsync(new EmberLedColor(0x10, 0x20, 0x30, 0xFF));
      Assert.Equal("#102030", controller.LedColor.ToHex());
      await controller.SetMugNameAsync("InvalidNameBecauseTooLong");
      Assert.Contains("1 to 16", controller.StatusMessage, StringComparison.Ordinal);
      await controller.SetMugNameAsync("Office Mug");
      Assert.Equal("Office Mug", controller.MugName);
      await controller.SyncDateTimeAsync();
      await controller.ClaimMugUdskAsync();
      await ExerciseThermalStepsAndDebugJsonAsync(controller, transport);

      await controller.DisconnectAsync(clearRememberedDevice: true);
      Assert.False(controller.IsConnected);
      await AssertDisconnectedCommandsAreNoOpsAsync(controller, transport);
      await controller.DisposeAsync();
      await controller.DisposeAsync();
   }



   /// <summary>Exercises thermal simulation steps, redacted debug JSON export, and scan-while-connected.</summary>
   private static async Task ExerciseThermalStepsAndDebugJsonAsync(EmberMugController controller, SimulatedEmberTransport transport)
   {
      transport.SimulateThermalStep(2.0);
      await controller.SetTargetTemperatureCelsiusAsync(50.0);
      transport.SimulateThermalStep(1.0);
      await controller.SetTargetTemperatureCelsiusAsync(0);
      transport.SimulateThermalStep(1.0);

      string json = controller.BuildDebugJson();
      Assert.Contains("Office Mug", json, StringComparison.Ordinal);
      Assert.Contains("[REDACTED]", json, StringComparison.Ordinal);
      Assert.DoesNotContain("SIMULATED-UDSK", json, StringComparison.Ordinal);

      controller.ClearProtocolEvents();
      Assert.Empty(controller.ProtocolEvents);

      await controller.StartScanAsync();
      await controller.StopScanAsync();
      Assert.Equal(ConnectionState.Connected, controller.ConnectionState);
   }



   /// <summary>Verifies all write and simulation helpers safely no-op when disconnected.</summary>
   private static async Task AssertDisconnectedCommandsAreNoOpsAsync(EmberMugController controller, SimulatedEmberTransport transport)
   {
      await controller.RefreshAllCharacteristicsAsync();
      await controller.SetTargetTemperatureCelsiusAsync(55.0);
      await controller.AdjustTargetTemperatureAsync(1);
      await controller.SetTemperatureUnitAsync(EmberTemperatureUnit.Celsius);
      await controller.SetLedColorAsync(EmberLedColor.White);
      await controller.SetMugNameAsync("Ignored");
      await controller.SyncDateTimeAsync();
      await controller.ClaimMugUdskAsync();
      transport.SimulateThermalStep();
      transport.SimulateConnectionDrop();
   }



   /// <summary>InitializeAsync auto-reconnects to a remembered paired mug and SwitchTransportAsync swaps transports cleanly.</summary>
   [Fact]
   public async Task InitializeAndSwitchTransport_ReconnectsAndSwaps()
   {
      var settings = new AppSettings
      {
         AutoReconnect = true,
         LastDeviceAddress = SimulatedEmberTransport.DefaultAddress,
      };

      var firstTransport = new SimulatedEmberTransport(new FixedTimeProvider(9));
      await using EmberMugController controller = CreateController(firstTransport, settings);

      await controller.InitializeAsync();
      Assert.True(controller.IsConnected);

      // Simulate unexpected connection drop with AutoReconnect = true
      firstTransport.SimulateConnectionDrop("Link timeout");
      Assert.Equal(ConnectionState.Reconnecting, controller.ConnectionState);

      // Switch to a second transport
      var secondTransport = new StubTransport();
      await controller.SwitchTransportAsync(secondTransport);
      Assert.False(controller.IsSimulated);
      Assert.Equal(ConnectionState.Disconnected, controller.ConnectionState);

      // StopScan while disconnected
      await controller.StartScanAsync();
      await controller.StopScanAsync();
      Assert.Equal(ConnectionState.Disconnected, controller.ConnectionState);

      // Simulate OS stopping scan both with an error (e.g., RadioNotAvailable) and cleanly
      var simForScanStop = new SimulatedEmberTransport(new FixedTimeProvider(9));
      await using EmberMugController scanStopController = CreateController(simForScanStop);
      await scanStopController.StartScanAsync();
      Assert.True(scanStopController.IsScanning);
      simForScanStop.SimulateScanStopped("No Bluetooth radio available.", isError: true);
      Assert.False(scanStopController.IsScanning);
      Assert.Equal(ConnectionState.Disconnected, scanStopController.ConnectionState);
      Assert.Contains("No Bluetooth radio available.", scanStopController.StatusMessage, StringComparison.Ordinal);

      await scanStopController.ConnectAsync(SimulatedEmberTransport.DefaultAddress);
      simForScanStop.SimulateScanStopped("Bluetooth scan stopped.", isError: false);
      Assert.Equal(ConnectionState.Connected, scanStopController.ConnectionState);
   }



   /// <summary>Push events, statistics, and unknown notifications update state, RSSI, and disconnect transitions.</summary>
   [Fact]
   public async Task Notifications_HandleAllPushEventKindsAndRssiUpdates()
   {
      StubTransport stub = CreatePopulatedStubTransport();
      var settings = new AppSettings { AutoReconnect = false };
      await using EmberMugController controller = CreateController(stub, settings);

      stub.EmitDiscovery(new DiscoveredMug(0xAABBCCDDEEFFUL, "", -62, true, EmberModelInfo.Unknown, [EmberUuids.StandardService], EmberUuids.EmberCompanyId, "01 02", DateTimeOffset.UtcNow));
      stub.EmitDiscovery(new DiscoveredMug(0xAABBCCDDEEFFUL, "", 0, false, EmberModelInfo.Unknown, [EmberUuids.TravelMugService], null, "", DateTimeOffset.UtcNow));
      stub.EmitDiscovery(new DiscoveredMug(0x112233445566UL, "Second Mug", -70, false, EmberModelInfo.Unknown, [EmberUuids.StandardService], null, "", DateTimeOffset.UtcNow));
      await controller.ConnectAsync(0xAABBCCDDEEFFUL);
      Assert.Contains("AA:BB:CC:DD:EE:FF", controller.SelectedMug!.DisplayLabel, StringComparison.Ordinal);
      Assert.Equal(2, controller.SelectedMug.ServiceUuids.Count);
      Assert.Equal(EmberUuids.EmberCompanyId, controller.SelectedMug.ManufacturerCompanyId);
      Assert.Equal("01 02", controller.SelectedMug.ManufacturerDataHex);
      Assert.Equal((short)-62, controller.SelectedMug.Rssi);

      EmberModelInfo mug2 = EmberProtocolCodec.DecodeModelInfo(EmberUuids.EmberCompanyId, [0x01, 0x02], [EmberUuids.StandardService], "My Ember");
      stub.EmitDiscovery(new DiscoveredMug(0xAABBCCDDEEFFUL, "My Ember", -48, true, mug2, [EmberUuids.StandardService], null, "", DateTimeOffset.UtcNow));
      stub.EmitDiscovery(new DiscoveredMug(0xAABBCCDDEEFFUL, "My Ember", -47, true, EmberModelInfo.Unknown, [EmberUuids.StandardService], null, "", DateTimeOffset.UtcNow));
      Assert.Equal((short)-47, controller.ConnectedRssi);
      Assert.Equal(mug2, controller.SelectedMug.ModelInfo);

      DateTimeOffset now = DateTimeOffset.UtcNow;
      foreach(byte code in new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 99 })
      {
         await controller.HandleNotificationAsync(new EmberCharacteristicNotification(EmberUuids.PushEvent, [code], now));
      }

      await controller.HandleNotificationAsync(new EmberCharacteristicNotification(EmberUuids.Statistics, [0x01, 0x02], now));
      await controller.HandleNotificationAsync(new EmberCharacteristicNotification(EmberUuids.Acceleration, [0x03], now));

      Assert.Equal(39, controller.BatteryVoltage);
      Assert.Equal(EmberVolumeLevel.Medium, controller.VolumeLevel);
      Assert.Contains("75%", controller.BatteryDisplay, StringComparison.Ordinal);

      stub.Characteristics.Remove(EmberUuids.LiquidLevel);
      await controller.HandleNotificationAsync(new EmberCharacteristicNotification(EmberUuids.PushEvent, [(byte)EmberPushEventKind.LiquidLevelChanged], now));

      stub.EmitConnectionLost("User powered off mug");
      Assert.Equal(ConnectionState.Disconnected, controller.ConnectionState);

      string emptyJson = controller.BuildDebugJson();
      Assert.Contains("\"DskStatus\": \"Unset\"", emptyJson, StringComparison.Ordinal);
      Assert.Contains("\"UdskStatus\": \"Unset\"", emptyJson, StringComparison.Ordinal);
   }



   /// <summary>Protocol trace ring buffer caps retained entries at <see cref="EmberMugController.MaxProtocolEvents"/>.</summary>
   [Fact]
   public async Task ProtocolEvents_CapsAtMaximumCapacity()
   {
      var stub = new StubTransport();
      await using EmberMugController controller = CreateController(stub);

      DateTimeOffset now = DateTimeOffset.UtcNow;
      for(int index = 0; index < EmberMugController.MaxProtocolEvents + 10; index++)
      {
         await controller.HandleNotificationAsync(new EmberCharacteristicNotification(EmberUuids.Statistics, [0x01], now));
      }

      Assert.Equal(EmberMugController.MaxProtocolEvents, controller.ProtocolEvents.Count);
   }



   /// <summary>Raw GATT read/write debugger commands validate hex, redact secrets, cap history, and emit alerts.</summary>
   [Fact]
   public async Task RawGattAndHistoryAndAlerts_WorkEndToEnd()
   {
      var transport = new SimulatedEmberTransport(new FixedTimeProvider(14));
      await using EmberMugController controller = CreateController(transport);

      // Disconnected raw GATT commands fail gracefully
      Assert.Null(await controller.ReadRawCharacteristicAsync(EmberUuids.CurrentTemperature));
      Assert.False(await controller.WriteRawCharacteristicHexAsync(EmberUuids.TargetTemperature, "7C 15"));

      var raisedAlerts = new List<MugAlert>();
      controller.AlertRaised += (_, args) => raisedAlerts.Add(args.Alert);

      await controller.ConnectAsync(SimulatedEmberTransport.DefaultAddress);
      Assert.NotEmpty(controller.TelemetryHistory);

      string? tempHex = await controller.ReadRawCharacteristicAsync(EmberUuids.CurrentTemperature);
      Assert.NotNull(tempHex);
      Assert.NotNull(await controller.ReadRawCharacteristicAsync(EmberUuids.Dsk));
      GattCharacteristicSnapshot secret = controller.GattCharacteristics.First(row => row.CharacteristicUuid == EmberUuids.Dsk);
      Assert.Equal("[REDACTED]", secret.DisplayHex);
      Assert.Equal("[REDACTED]", secret.DisplayValue);
      Assert.Null(await controller.ReadRawCharacteristicAsync(Guid.NewGuid()));

      Assert.False(await controller.WriteRawCharacteristicHexAsync(EmberUuids.TargetTemperature, "NOT-HEX"));
      Assert.False(await controller.WriteRawCharacteristicHexAsync(EmberUuids.TargetTemperature, "FF FF"));
      Assert.False(await controller.WriteRawCharacteristicHexAsync(EmberUuids.TargetTemperature, "00"));
      Assert.False(await controller.WriteRawCharacteristicHexAsync(EmberUuids.MugName, "00 FF"));
      Assert.True(await controller.WriteRawCharacteristicHexAsync(EmberUuids.TargetTemperature, "76 16"));
      Assert.True(await controller.WriteRawCharacteristicHexAsync(EmberUuids.Udsk, "01 02 03 04"));
      Assert.True(await controller.WriteRawCharacteristicHexAsync(EmberUuids.Acceleration, "0A 0B"));

      // Empty stub refresh with no temperature or battery skips telemetry sample recording
      var emptyStub = new StubTransport();
      await using EmberMugController emptyController = CreateController(emptyStub);
      await emptyController.ConnectAsync(0x22UL);
      Assert.Empty(emptyController.TelemetryHistory);

      // Step thermal simulation to hit target temp and fire TargetTemperatureReached alert
      transport.SimulateThermalStep(2.0);
      await controller.RefreshAllCharacteristicsAsync();
      Assert.Contains(raisedAlerts, alert => alert.Kind == MugAlertKind.TargetTemperatureReached);

      // Cap telemetry history at MaxHistorySamples
      for(int index = 0; index < EmberMugController.MaxHistorySamples + 5; index++)
      {
         await controller.ReadRawCharacteristicAsync(EmberUuids.CurrentTemperature);
      }

      Assert.Equal(EmberMugController.MaxHistorySamples, controller.TelemetryHistory.Count);

      // Faulting raw GATT read/write paths
      var faulting = new FaultingTransport { AllowConnect = true };
      await using EmberMugController faultyController = CreateController(faulting);
      await faultyController.ConnectAsync(0x11UL);
      Assert.Null(await faultyController.ReadRawCharacteristicAsync(EmberUuids.CurrentTemperature));
      Assert.False(await faultyController.WriteRawCharacteristicHexAsync(EmberUuids.TargetTemperature, "76 16"));
   }



   /// <summary>Creates a stub transport pre-populated with characteristic payloads.</summary>
   private static StubTransport CreatePopulatedStubTransport()
   {
      var stub = new StubTransport();
      stub.Characteristics[EmberUuids.Battery] = [75, 0];
      stub.Characteristics[EmberUuids.CurrentTemperature] = EmberProtocolCodec.EncodeTargetTemperatureCelsius(54.0);
      stub.Characteristics[EmberUuids.TargetTemperature] = EmberProtocolCodec.EncodeTargetTemperatureCelsius(58.0);
      stub.Characteristics[EmberUuids.LiquidLevel] = [18];
      stub.Characteristics[EmberUuids.LiquidState] = [5];
      stub.Characteristics[EmberUuids.ControlRegisterData] = [39];
      stub.Characteristics[EmberUuids.Volume] = [1];
      return stub;
   }



   /// <summary>Transport errors and failed settings saves are recorded cleanly without crashing.</summary>
   [Fact]
   public async Task FaultingTransport_RecordsErrorsGracefully()
   {
      string notADirectory = _temp.File("blocker");
      File.WriteAllText(notADirectory, "");
      var faulting = new FaultingTransport();
      await using EmberMugController controller = CreateController(faulting, settingsPath: Path.Combine(notADirectory, "settings.json"));

      await controller.LoadPairedDevicesAsync();
      await controller.StartScanAsync();
      await controller.StopScanAsync();
      Assert.False(await controller.PairAsync(0x11UL));
      await controller.ConnectAsync(0x11UL);

      // Now allow ConnectAsync to succeed so we can test Refresh, Write, ClaimUdsk, SingleRead, and Disconnect errors
      faulting.AllowConnect = true;
      await controller.ConnectAsync(0x11UL);
      Assert.True(controller.IsConnected);

      await controller.SetTargetTemperatureCelsiusAsync(55.0);
      Assert.False(await controller.StartGuidedCalibrationAsync());
      await controller.ClaimMugUdskAsync();
      await controller.HandleNotificationAsync(new EmberCharacteristicNotification(EmberUuids.PushEvent, [(byte)EmberPushEventKind.DrinkTemperatureChanged], DateTimeOffset.UtcNow));
      await controller.DisconnectAsync();

      Assert.NotEmpty(_log.Entries);

      // Verify SimulatedEmberTransport throws cleanly on unknown address and disconnected reads/writes
      var sim = new SimulatedEmberTransport();
      await Assert.ThrowsAsync<InvalidOperationException>(() => sim.ConnectAsync(0x99UL));
      await Assert.ThrowsAsync<InvalidOperationException>(() => sim.ReadAllCharacteristicsAsync());
      await Assert.ThrowsAsync<InvalidOperationException>(() => sim.ReadCharacteristicAsync(EmberUuids.MugName));
      await Assert.ThrowsAsync<InvalidOperationException>(() => sim.WriteCharacteristicAsync(EmberUuids.MugName, [1]));
   }



   [Fact]
   public async Task FirstAvailable_SkipsOfflinePreferredMug()
   {
      var radio = new StubTransport { Paired = [Paired(1), Paired(2)] };
      radio.Offline.Add(2);
      await using EmberMugController controller = CreateController(radio, new AppSettings { LastDeviceAddress = 2 });
      await controller.InitializeAsync();
      Assert.Equal([2UL, 1UL], radio.Attempts);
      Assert.Equal(1UL, controller.ConnectedAddress);
   }



   private static DiscoveredMug Paired(ulong address)
      => new(address, "Ember", -50, true, EmberModelInfo.Unknown, [], null, "", DateTimeOffset.UtcNow);



   [Fact]
   public async Task AutoConnect_FindsLaterArrivalsAndHonorsDisconnectAndUnpairing()
   {
      var settings = new AppSettings { LastDeviceAddress = 2 };
      var radio = new StubTransport();
      await using var mugs = new MugConnections(CreateController(radio, settings), settings, () => throw new InvalidOperationException());
      await mugs.PollAsync();
      settings.AutoReconnect = false;
      radio.Paired = [Paired(8)];
      await mugs.PollAsync();
      Assert.Empty(mugs.Active.DiscoveredMugs);
      settings.AutoReconnect = true;
      radio.Paired = [Paired(1), Paired(2), Paired(1), Paired(3) with { IsPaired = false }, Paired(0)];
      radio.Offline.UnionWith([1, 2]);
      await mugs.PollAsync();
      Assert.Equal([2UL, 1UL], radio.Attempts);
      radio.Offline.Remove(1);
      radio.Paired = [.. radio.Paired, Paired(4)];
      await mugs.PollAsync();
      Assert.Equal(1UL, mugs.Active.ConnectedAddress);
      await mugs.PollAsync();
      Assert.Equal(4, radio.Attempts.Count);
      radio.EmitConnectionLost("out of range");
      radio.Paired = [Paired(99), Paired(2)];
      await mugs.PollAsync();
      Assert.False(mugs.Active.IsConnected);
      radio.Offline.Clear();
      await mugs.PollAsync();
      Assert.Equal(2UL, mugs.Active.ConnectedAddress);
      await mugs.DisconnectAsync();
      await mugs.PollAsync();
      Assert.False(mugs.Active.IsConnected);
      await mugs.ConnectAsync(2);
      await mugs.ConnectAsync(1);
      Assert.Equal(1UL, mugs.Active.ConnectedAddress);
      await mugs.SwitchTransportAsync(new SimulatedEmberTransport());
      Assert.True(mugs.Active.IsSimulated);
      settings.AutoReconnect = false;
      await mugs.SwitchTransportAsync(radio);
      Assert.False(mugs.Active.IsConnected);
   }



   [Fact]
   public async Task MultipleMugs_KeepIndependentControlsAndPromoteALiveMug()
   {
      var settings = new AppSettings { ConnectMultipleMugs = true };
      DiscoveredMug[] paired = [Paired(1), Paired(2), Paired(3)];
      var radios = new List<StubTransport>();
      EmberMugController Create()
      {
         var radio = new StubTransport { Paired = paired };
         radio.Offline.Add(3);
         radios.Add(radio);
         return CreateController(radio, settings);
      }

      await using var mugs = new MugConnections(Create(), settings, Create);
      await mugs.PollAsync();
      Assert.Equal([1UL, 2UL], mugs.Connected.Select(item => item.ConnectedAddress));
      Assert.Equal(1UL, settings.LastDeviceAddress);
      await mugs.ConnectAsync(2);
      await mugs.Active.SetLedColorAsync(new EmberLedColor(0, 1, 2));
      Assert.False(radios[0].Characteristics.ContainsKey(EmberUuids.LedColor));
      Assert.True(radios[1].Characteristics.ContainsKey(EmberUuids.LedColor));
      await mugs.ConnectAsync(3);
      Assert.Equal(2UL, mugs.Active.ConnectedAddress);
      radios[0].EmitConnectionLost("away");
      await mugs.PollAsync();
      Assert.Equal(2, mugs.Connected.Count());
      radios[1].EmitConnectionLost("away");
      await mugs.PollAsync();
      Assert.Equal(1UL, mugs.Active.ConnectedAddress);
      await mugs.DisconnectAsync();
      Assert.Equal(2UL, mugs.Active.ConnectedAddress);
      await mugs.ConnectAsync(1);
      Assert.Equal(1UL, mugs.Active.ConnectedAddress);
      settings.ConnectMultipleMugs = false;
      await mugs.PollAsync();
      Assert.Single(mugs.Connected);
   }



   [Fact]
   public async Task AutoConnect_DoesNotOverlapAndCancelsOnExit()
   {
      var settings = new AppSettings();
      var radio = new StubTransport { Block = true, Paired = [Paired(1)] };
      var mugs = new MugConnections(CreateController(radio, settings), settings, () => throw new InvalidOperationException());
      Task pending = mugs.PollAsync();
      await mugs.PollAsync();
      Assert.Single(radio.Attempts);
      await mugs.DisposeAsync();
      await pending;
   }



   [Fact]
   public async Task LedRequiresConfirmationAndLowBatterySurvivesRestart()
   {
      var settings = new AppSettings();
      var radio = new StubTransport { IgnoreLed = true };
      radio.Characteristics[EmberUuids.Battery] = [9, 0, 0, 0];
      await using EmberMugController controller = CreateController(radio, settings);
      await controller.ConnectAsync(1);
      Assert.Contains(1UL, settings.LowBatteryWarnings);
      var store = new SettingsStore<AppSettings>(_temp.File("settings.json"), AppSettingsContext.Default.AppSettings);
      Assert.Contains(1UL, store.Load().LowBatteryWarnings);
      await controller.SetLedColorAsync(EmberLedColor.White);
      Assert.False(controller.LastWriteSucceeded);
      radio.Characteristics[EmberUuids.LedColor] = [1, 2, 3, 255];
      await controller.SetLedColorAsync(EmberLedColor.White);
      Assert.False(controller.LastWriteSucceeded);
      Assert.Equal("#010203", controller.LedColor.ToHex());
      Assert.Contains("#010203", controller.StatusMessage, StringComparison.Ordinal);
   }



   /// <summary>Minimal in-memory transport for testing arbitrary characteristics and notifications.</summary>
   private sealed class StubTransport : IEmberBluetoothTransport
   {
      public Dictionary<Guid, byte[]> Characteristics { get; } = [];

      public IReadOnlyList<DiscoveredMug> Paired { get; set; } = [];

      public HashSet<ulong> Offline { get; } = [];

      public List<ulong> Attempts { get; } = [];

      public bool IgnoreLed { get; set; }

      public bool Block { get; set; }

      public event EventHandler<DiscoveredMugEventArgs>? DeviceDiscovered;

      public event EventHandler<CharacteristicNotificationEventArgs>? CharacteristicNotified;

      public event EventHandler<ConnectionLostEventArgs>? ConnectionLost;

      public event EventHandler<ScanStoppedEventArgs>? ScanStopped
      {
         add { }
         remove { }
      }

      public bool IsScanning { get; private set; }

      public bool IsConnected { get; private set; }

      public void EmitDiscovery(DiscoveredMug mug) => DeviceDiscovered?.Invoke(this, new DiscoveredMugEventArgs(mug));

      public void EmitConnectionLost(string reason) => ConnectionLost?.Invoke(this, new ConnectionLostEventArgs(reason));

      public Task<IReadOnlyList<DiscoveredMug>> GetPairedDevicesAsync(CancellationToken cancellationToken = default)
         => Task.FromResult(Paired);

      public Task StartScanningAsync(CancellationToken cancellationToken = default)
      {
         IsScanning = true;
         return Task.CompletedTask;
      }

      public Task StopScanningAsync(CancellationToken cancellationToken = default)
      {
         IsScanning = false;
         return Task.CompletedTask;
      }

      public Task<bool> PairAsync(ulong bluetoothAddress, CancellationToken cancellationToken = default)
         => Task.FromResult(true);

      public Task ConnectAsync(ulong bluetoothAddress, CancellationToken cancellationToken = default)
      {
         Attempts.Add(bluetoothAddress);
         if(Block)
         {
            return Task.Delay(Timeout.Infinite, cancellationToken);
         }

         if(bluetoothAddress == 99)
         {
            throw new OperationCanceledException();
         }

         if(Offline.Contains(bluetoothAddress))
         {
            throw new InvalidOperationException("Out of range");
         }

         IsConnected = true;
         return Task.CompletedTask;
      }

      public Task DisconnectAsync(CancellationToken cancellationToken = default)
      {
         IsConnected = false;
         return Task.CompletedTask;
      }

      public Task<IReadOnlyList<GattCharacteristicSnapshot>> ReadAllCharacteristicsAsync(CancellationToken cancellationToken = default)
      {
         var list = new List<GattCharacteristicSnapshot>();
         foreach(KeyValuePair<Guid, byte[]> pair in Characteristics)
         {
            list.Add(new GattCharacteristicSnapshot(
               EmberUuids.StandardService,
               pair.Key,
               EmberUuids.GetCharacteristicName(pair.Key),
               "Read",
               pair.Value,
               EmberProtocolCodec.FormatHex(pair.Value),
               EmberProtocolCodec.DescribeCharacteristicValue(pair.Key, pair.Value),
               ReadError: null,
               UpdatedUtc: DateTimeOffset.UtcNow));
         }

         return Task.FromResult<IReadOnlyList<GattCharacteristicSnapshot>>(list);
      }

      public Task<byte[]?> ReadCharacteristicAsync(Guid characteristicUuid, CancellationToken cancellationToken = default)
         => Task.FromResult(Characteristics.TryGetValue(characteristicUuid, out byte[]? value) ? value : null);

      public Task WriteCharacteristicAsync(Guid characteristicUuid, byte[] payload, CancellationToken cancellationToken = default)
      {
         if(IgnoreLed && characteristicUuid == EmberUuids.LedColor)
         {
            return Task.CompletedTask;
         }

         Characteristics[characteristicUuid] = payload;
         CharacteristicNotified?.Invoke(
            this,
            new CharacteristicNotificationEventArgs(new EmberCharacteristicNotification(EmberUuids.PushEvent, [(byte)EmberPushEventKind.TargetTemperatureChanged], DateTimeOffset.UtcNow)));
         return Task.CompletedTask;
      }

      public ValueTask DisposeAsync() => ValueTask.CompletedTask;
   }



   /// <summary>Transport whose operations throw to exercise controller error handling paths.</summary>
   private sealed class FaultingTransport : IEmberBluetoothTransport
   {
      public bool AllowConnect { get; set; }

      public event EventHandler<DiscoveredMugEventArgs>? DeviceDiscovered
      {
         add { }
         remove { }
      }

      public event EventHandler<CharacteristicNotificationEventArgs>? CharacteristicNotified
      {
         add { }
         remove { }
      }

      public event EventHandler<ConnectionLostEventArgs>? ConnectionLost
      {
         add { }
         remove { }
      }

      public event EventHandler<ScanStoppedEventArgs>? ScanStopped
      {
         add { }
         remove { }
      }

      public bool IsScanning => false;

      public bool IsConnected { get; private set; }

      public Task<IReadOnlyList<DiscoveredMug>> GetPairedDevicesAsync(CancellationToken cancellationToken = default)
         => throw new InvalidOperationException("Paired query error");

      public Task StartScanningAsync(CancellationToken cancellationToken = default)
         => throw new InvalidOperationException("Scan start error");

      public Task StopScanningAsync(CancellationToken cancellationToken = default)
         => throw new InvalidOperationException("Scan stop error");

      public Task<bool> PairAsync(ulong bluetoothAddress, CancellationToken cancellationToken = default)
         => throw new InvalidOperationException("Pair error");

      public Task ConnectAsync(ulong bluetoothAddress, CancellationToken cancellationToken = default)
      {
         if(!AllowConnect)
         {
            throw new InvalidOperationException("Connect error");
         }

         IsConnected = true;
         return Task.CompletedTask;
      }

      public Task DisconnectAsync(CancellationToken cancellationToken = default)
         => throw new InvalidOperationException("Disconnect error");

      public Task<IReadOnlyList<GattCharacteristicSnapshot>> ReadAllCharacteristicsAsync(CancellationToken cancellationToken = default)
         => throw new InvalidOperationException("ReadAll error");

      public Task<byte[]?> ReadCharacteristicAsync(Guid characteristicUuid, CancellationToken cancellationToken = default)
         => throw new InvalidOperationException("ReadSingle error");

      public Task WriteCharacteristicAsync(Guid characteristicUuid, byte[] payload, CancellationToken cancellationToken = default)
         => throw new InvalidOperationException("Write error");

      public ValueTask DisposeAsync() => ValueTask.CompletedTask;
   }
}
