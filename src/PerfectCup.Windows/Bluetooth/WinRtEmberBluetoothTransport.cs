/*
 * Copyright (c) 2026 James Maes
 * SPDX-License-Identifier: MIT
 */

using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;
using Windows.Storage.Streams;


namespace PerfectCup.Windows.Bluetooth;

/// <summary>
/// Windows Runtime Bluetooth Low Energy implementation of <see cref="IEmberBluetoothTransport"/>.
/// Dispatches live events to WinUI or collects a bounded headless scan for the CLI.
/// </summary>
[ExcludeFromCodeCoverage(Justification = "WinRT adapter requires a Bluetooth radio. Both hosts test the controller using transport fakes.")]
public sealed class WinRtEmberBluetoothTransport : IEmberBluetoothTransport
{
   private readonly Action<Action>? _dispatcher;
   private readonly ConcurrentQueue<DiscoveredMug> _pending = new();
   private string? _scanError;
   private readonly Dictionary<Guid, GattCharacteristic> _characteristicsByUuid = [];
   private readonly List<GattDeviceService> _openServices = [];
   private readonly List<GattCharacteristic> _subscribedCharacteristics = [];
   private readonly HashSet<ulong> _seenEmberAddresses = [];
   private readonly Lock _seenGate = new();
   private BluetoothLEAdvertisementWatcher? _watcher;
   private BluetoothLEDevice? _device;
   private bool _intentionalDisconnect;
   private bool _intentionalStopScan;
   private bool _disposed;



   /// <summary>Creates a WinRT BLE transport dispatching callbacks onto <paramref name="dispatcher"/>.</summary>
   public WinRtEmberBluetoothTransport(Action<Action>? dispatcher = null)
   {
      _dispatcher = dispatcher;
   }



   /// <inheritdoc/>
   public event EventHandler<DiscoveredMugEventArgs>? DeviceDiscovered;

   /// <inheritdoc/>
   public event EventHandler<CharacteristicNotificationEventArgs>? CharacteristicNotified;

   /// <inheritdoc/>
   public event EventHandler<ConnectionLostEventArgs>? ConnectionLost;

   /// <inheritdoc/>
   public event EventHandler<ScanStoppedEventArgs>? ScanStopped;

   /// <inheritdoc/>
   public bool IsScanning { get; private set; }

   /// <inheritdoc/>
   public bool IsConnected => _device is { ConnectionStatus: BluetoothConnectionStatus.Connected };



   /// <inheritdoc/>
   public async Task<IReadOnlyList<DiscoveredMug>> GetPairedDevicesAsync(CancellationToken cancellationToken = default)
   {
      await EnsureBluetoothReadyAsync(cancellationToken);

      string selector = BluetoothLEDevice.GetDeviceSelectorFromPairingState(pairingState: true);
      DeviceInformationCollection pairedDevices = await DeviceInformation.FindAllAsync(selector).AsTask(cancellationToken);
      var results = new List<DiscoveredMug>();

      foreach(DeviceInformation deviceInfo in pairedDevices)
      {
         cancellationToken.ThrowIfCancellationRequested();
         bool nameLooksLikeEmber = deviceInfo.Name.Contains("Ember", StringComparison.OrdinalIgnoreCase);

         using BluetoothLEDevice? bleDevice = await TryFromDeviceIdAsync(deviceInfo.Id, cancellationToken);
         if(bleDevice is null)
         {
            continue;
         }

         List<Guid> emberServices = await GetCachedEmberServicesAsync(bleDevice, cancellationToken);
         if(!nameLooksLikeEmber && emberServices.Count == 0)
         {
            continue;
         }

         EmberModelInfo modelInfo = EmberProtocolCodec.DecodeModelInfo(null, [], emberServices, bleDevice.Name);
         results.Add(new DiscoveredMug(
            bleDevice.BluetoothAddress,
            bleDevice.Name,
            Rssi: 0,
            IsPaired: true,
            ModelInfo: modelInfo,
            ServiceUuids: emberServices,
            ManufacturerCompanyId: null,
            ManufacturerDataHex: "",
            LastSeenUtc: DateTimeOffset.UtcNow));
      }

      return results;
   }



   /// <inheritdoc/>
   public async Task StartScanningAsync(CancellationToken cancellationToken = default)
   {
      cancellationToken.ThrowIfCancellationRequested();
      if(IsScanning)
      {
         return;
      }

      await EnsureBluetoothReadyAsync(cancellationToken);

      lock(_seenGate)
      {
         _seenEmberAddresses.Clear();
      }

      var watcher = new BluetoothLEAdvertisementWatcher
      {
         ScanningMode = BluetoothLEScanningMode.Active,
      };
      if(OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
      {
         watcher.AllowExtendedAdvertisements = true;
      }
      watcher.Received += OnAdvertisementReceived;
      watcher.Stopped += OnWatcherStopped;
      _intentionalStopScan = false;
      _watcher = watcher;
      IsScanning = true;
      _scanError = null;
      watcher.Start();
      if(_dispatcher is null)
      {
         await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
         StopWatcherInternal();
         if(_scanError is not null)
         {
            throw new InvalidOperationException(_scanError);
         }

         while(_pending.TryDequeue(out DiscoveredMug? discovered))
         {
            DeviceDiscovered?.Invoke(this, new DiscoveredMugEventArgs(discovered));
         }
      }
   }



   /// <inheritdoc/>
   public Task StopScanningAsync(CancellationToken cancellationToken = default)
   {
      cancellationToken.ThrowIfCancellationRequested();
      StopWatcherInternal();
      return Task.CompletedTask;
   }



   /// <inheritdoc/>
   public async Task<bool> PairAsync(ulong bluetoothAddress, CancellationToken cancellationToken = default)
   {
      using BluetoothLEDevice? device = await BluetoothLEDevice.FromBluetoothAddressAsync(bluetoothAddress).AsTask(cancellationToken);
      if(device is null)
      {
         return false;
      }

      DeviceInformationPairing pairing = device.DeviceInformation.Pairing;
      if(pairing.IsPaired)
      {
         return true;
      }

      if(!pairing.CanPair)
      {
         return false;
      }

      DeviceInformationCustomPairing custom = pairing.Custom;
      custom.PairingRequested += OnCustomPairingRequested;
      try
      {
         DevicePairingResult result = await custom.PairAsync(DevicePairingKinds.ConfirmOnly).AsTask(cancellationToken);
         if(result.Status is DevicePairingResultStatus.Paired or DevicePairingResultStatus.AlreadyPaired)
         {
            return true;
         }
      }
      finally
      {
         custom.PairingRequested -= OnCustomPairingRequested;
      }

      DevicePairingResult fallback = await pairing.PairAsync().AsTask(cancellationToken);
      return fallback.Status is DevicePairingResultStatus.Paired or DevicePairingResultStatus.AlreadyPaired;
   }



   /// <inheritdoc/>
   public async Task ConnectAsync(ulong bluetoothAddress, CancellationToken cancellationToken = default)
   {
      await DisconnectAsync(cancellationToken);

      BluetoothLEDevice? device = await BluetoothLEDevice.FromBluetoothAddressAsync(bluetoothAddress).AsTask(cancellationToken);
      if(device is null)
      {
         throw new InvalidOperationException($"Bluetooth device {EmberProtocolCodec.FormatBluetoothAddress(bluetoothAddress)} could not be opened.");
      }

      _intentionalDisconnect = false;
      _device = device;
      _device.ConnectionStatusChanged += OnConnectionStatusChanged;

      GattDeviceServicesResult servicesResult = await _device.GetGattServicesAsync(BluetoothCacheMode.Uncached).AsTask(cancellationToken);
      if(servicesResult.Status != GattCommunicationStatus.Success)
      {
         await DisconnectAsync(cancellationToken);
         throw new InvalidOperationException($"Failed to discover GATT services: {servicesResult.Status}.");
      }

      foreach(GattDeviceService service in servicesResult.Services)
      {
         _openServices.Add(service);
         GattCharacteristicsResult charsResult = await service.GetCharacteristicsAsync(BluetoothCacheMode.Uncached).AsTask(cancellationToken);
         if(charsResult.Status != GattCommunicationStatus.Success)
         {
            continue;
         }

         foreach(GattCharacteristic characteristic in charsResult.Characteristics)
         {
            _characteristicsByUuid[characteristic.Uuid] = characteristic;
         }
      }

      if(!_characteristicsByUuid.ContainsKey(EmberUuids.CurrentTemperature) && !_characteristicsByUuid.ContainsKey(EmberUuids.TargetTemperature))
      {
         await DisconnectAsync(cancellationToken);
         throw new InvalidOperationException("Connected device does not expose Ember GATT characteristics.");
      }

      if(_dispatcher is not null)
      {
         await TrySubscribeAsync(EmberUuids.PushEvent, cancellationToken);
         await TrySubscribeAsync(EmberUuids.Statistics, cancellationToken);
      }
   }



   /// <inheritdoc/>
   public async Task DisconnectAsync(CancellationToken cancellationToken = default)
   {
      _intentionalDisconnect = true;

      foreach(GattCharacteristic characteristic in _subscribedCharacteristics)
      {
         characteristic.ValueChanged -= OnCharacteristicValueChanged;
         try
         {
            await characteristic.WriteClientCharacteristicConfigurationDescriptorAsync(
               GattClientCharacteristicConfigurationDescriptorValue.None).AsTask(cancellationToken);
         }
         catch(Exception)
         {
            // Expected when the BLE link is already dropped during cleanup.
         }
      }

      _subscribedCharacteristics.Clear();
      _characteristicsByUuid.Clear();

      foreach(GattDeviceService service in _openServices)
      {
         service.Dispose();
      }

      _openServices.Clear();

      if(_device is not null)
      {
         _device.ConnectionStatusChanged -= OnConnectionStatusChanged;
         _device.Dispose();
         _device = null;
      }
   }



   /// <inheritdoc/>
   public async Task<IReadOnlyList<GattCharacteristicSnapshot>> ReadAllCharacteristicsAsync(CancellationToken cancellationToken = default)
   {
      if(_device is null)
      {
         throw new InvalidOperationException("No Ember Bluetooth device is connected.");
      }

      EmberTemperatureUnit displayUnit = EmberTemperatureUnit.Celsius;
      if(await ReadCharacteristicAsync(EmberUuids.TemperatureUnit, cancellationToken) is { } unitBytes
         && EmberProtocolCodec.DecodeTemperatureUnit(unitBytes) is { } decodedUnit)
      {
         displayUnit = decodedUnit;
      }

      var snapshots = new List<GattCharacteristicSnapshot>(_characteristicsByUuid.Count);
      foreach(GattCharacteristic characteristic in _characteristicsByUuid.Values)
      {
         cancellationToken.ThrowIfCancellationRequested();
         snapshots.Add(await ReadSingleSnapshotAsync(characteristic, displayUnit, cancellationToken));
      }

      return snapshots;
   }



   /// <summary>Reads one GATT characteristic into a <see cref="GattCharacteristicSnapshot"/> without failing the full refresh.</summary>
   private static async Task<GattCharacteristicSnapshot> ReadSingleSnapshotAsync(
      GattCharacteristic characteristic,
      EmberTemperatureUnit displayUnit,
      CancellationToken cancellationToken)
   {
      if(!characteristic.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Read))
      {
         return CreateSnapshot(characteristic, [], "(not readable)", readError: null);
      }

      try
      {
         GattReadResult result = await characteristic.ReadValueAsync(BluetoothCacheMode.Uncached).AsTask(cancellationToken);
         if(result.Status != GattCommunicationStatus.Success)
         {
            return CreateSnapshot(characteristic, [], "", $"GATT {result.Status}");
         }

         byte[] raw = ReadBufferBytes(result.Value);
         string decoded = EmberProtocolCodec.DescribeCharacteristicValue(characteristic.Uuid, raw, displayUnit);
         return CreateSnapshot(characteristic, raw, decoded, readError: null);
      }
      catch(Exception ex) when(ex is not OperationCanceledException)
      {
         return CreateSnapshot(characteristic, [], "", ex.Message);
      }
   }



   /// <summary>Constructs a <see cref="GattCharacteristicSnapshot"/> for a WinRT characteristic.</summary>
   private static GattCharacteristicSnapshot CreateSnapshot(
      GattCharacteristic characteristic,
      byte[] raw,
      string decoded,
      string? readError)
      => new(
         characteristic.Service.Uuid,
         characteristic.Uuid,
         EmberUuids.GetCharacteristicName(characteristic.Uuid),
         characteristic.CharacteristicProperties.ToString(),
         raw,
         EmberProtocolCodec.FormatHex(raw),
         decoded,
         readError,
         DateTimeOffset.UtcNow);



   /// <inheritdoc/>
   public async Task<byte[]?> ReadCharacteristicAsync(Guid characteristicUuid, CancellationToken cancellationToken = default)
   {
      if(!_characteristicsByUuid.TryGetValue(characteristicUuid, out GattCharacteristic? characteristic))
      {
         return null;
      }

      GattReadResult result = await characteristic.ReadValueAsync(BluetoothCacheMode.Uncached).AsTask(cancellationToken);
      if(result.Status != GattCommunicationStatus.Success)
      {
         throw new InvalidOperationException($"GATT read failed ({result.Status}) for {EmberUuids.GetCharacteristicName(characteristicUuid)}.");
      }

      return ReadBufferBytes(result.Value);
   }



   /// <inheritdoc/>
   public async Task WriteCharacteristicAsync(Guid characteristicUuid, byte[] payload, CancellationToken cancellationToken = default)
   {
      ArgumentNullException.ThrowIfNull(payload);
      if(!_characteristicsByUuid.TryGetValue(characteristicUuid, out GattCharacteristic? characteristic))
      {
         throw new InvalidOperationException($"Characteristic {EmberUuids.GetCharacteristicName(characteristicUuid)} is not available on this device.");
      }

      GattWriteOption option = characteristic.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Write)
         ? GattWriteOption.WriteWithResponse
         : GattWriteOption.WriteWithoutResponse;
      GattCommunicationStatus status = await characteristic.WriteValueAsync(payload.AsBuffer(), option).AsTask(cancellationToken);
      if(status != GattCommunicationStatus.Success)
      {
         throw new InvalidOperationException($"GATT write failed ({status}) for {EmberUuids.GetCharacteristicName(characteristicUuid)}.");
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
      StopWatcherInternal();
      await DisconnectAsync();
   }



   /// <summary>Stops and detaches the active advertisement watcher.</summary>
   private void StopWatcherInternal()
   {
      if(_watcher is null)
      {
         IsScanning = false;
         return;
      }

      _intentionalStopScan = true;
      _watcher.Received -= OnAdvertisementReceived;
      _watcher.Stopped -= OnWatcherStopped;
      try
      {
         _watcher.Stop();
      }
      catch(Exception)
      {
         // Expected if the watcher had already transitioned to Stopped.
      }

      _watcher = null;
      IsScanning = false;
   }



   /// <summary>Verifies that a Bluetooth LE adapter is present and powered on before scanning or querying devices.</summary>
   private static async Task EnsureBluetoothReadyAsync(CancellationToken cancellationToken)
   {
      BluetoothAdapter? adapter = await BluetoothAdapter.GetDefaultAsync().AsTask(cancellationToken);
      if(adapter is null)
      {
         throw new InvalidOperationException("No Bluetooth adapter was found on this PC. Connect a Bluetooth LE adapter or enable Bluetooth in Windows Settings.");
      }

      if(!adapter.IsLowEnergySupported)
      {
         throw new InvalidOperationException("This PC's Bluetooth adapter does not support Bluetooth Low Energy (BLE).");
      }

      Radio? radio = await TryGetRadioAsync(adapter, cancellationToken);
      if(radio is not null && radio.State != RadioState.On)
      {
         throw new InvalidOperationException($"Bluetooth radio '{radio.Name}' is currently {radio.State}. Turn Bluetooth on in Windows Settings and try again.");
      }
   }



   /// <summary>Attempts to read the OS radio state for <paramref name="adapter"/> without failing on restricted systems.</summary>
   private static async Task<Radio?> TryGetRadioAsync(BluetoothAdapter adapter, CancellationToken cancellationToken)
   {
      try
      {
         return await adapter.GetRadioAsync().AsTask(cancellationToken);
      }
      catch(Exception) when(!cancellationToken.IsCancellationRequested)
      {
         return null;
      }
   }



   /// <summary>Accepts JustWorks confirm-only BLE pairing requests automatically.</summary>
   private static void OnCustomPairingRequested(DeviceInformationCustomPairing sender, DevicePairingRequestedEventArgs args)
   {
      if(args.PairingKind == DevicePairingKinds.ConfirmOnly)
      {
         args.Accept();
      }
   }



   /// <summary>Filters incoming BLE advertisements for Ember devices and raises <see cref="DeviceDiscovered"/>.</summary>
   private void OnAdvertisementReceived(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
   {
      BluetoothLEAdvertisement advertisement = args.Advertisement;
      List<Guid> services = [.. advertisement.ServiceUuids];
      bool hasEmberService = services.Any(EmberUuids.IsEmberService);

      ushort? companyId = null;
      byte[] manufacturerBytes = [];
      foreach(BluetoothLEManufacturerData entry in advertisement.ManufacturerData)
      {
         if(entry.CompanyId is EmberUuids.EmberCompanyId or EmberUuids.TestingCompanyId)
         {
            companyId = entry.CompanyId;
            manufacturerBytes = ReadBufferBytes(entry.Data);
            break;
         }
      }

      string localName = advertisement.LocalName ?? "";
      bool nameLooksLikeEmber = localName.Contains("Ember", StringComparison.OrdinalIgnoreCase);
      bool matchesEmber = hasEmberService || companyId is not null || nameLooksLikeEmber;
      bool alreadySeen;
      lock(_seenGate)
      {
         if(matchesEmber)
         {
            _seenEmberAddresses.Add(args.BluetoothAddress);
            alreadySeen = true;
         }
         else
         {
            alreadySeen = _seenEmberAddresses.Contains(args.BluetoothAddress);
         }
      }

      if(!alreadySeen)
      {
         return;
      }

      EmberModelInfo modelInfo = EmberProtocolCodec.DecodeModelInfo(companyId, manufacturerBytes, services, localName);
      var discovered = new DiscoveredMug(
         args.BluetoothAddress,
         localName,
         args.RawSignalStrengthInDBm,
         IsPaired: false,
         ModelInfo: modelInfo,
         ServiceUuids: services,
         ManufacturerCompanyId: companyId,
         ManufacturerDataHex: EmberProtocolCodec.FormatHex(manufacturerBytes),
         LastSeenUtc: DateTimeOffset.UtcNow);

      if(_dispatcher is null)
      {
         _pending.Enqueue(discovered);
      }
      else
      {
         _dispatcher(() => DeviceDiscovered?.Invoke(this, new DiscoveredMugEventArgs(discovered)));
      }
   }



   /// <summary>Reports asynchronous OS watcher stops (such as <c>RadioNotAvailable</c>) back to the controller.</summary>
   private void OnWatcherStopped(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementWatcherStoppedEventArgs args)
   {
      IsScanning = false;
      if(_intentionalStopScan && args.Error == BluetoothError.Success)
      {
         return;
      }

      bool isError = args.Error != BluetoothError.Success;
      string reason = args.Error switch
      {
         BluetoothError.Success => "Bluetooth scan stopped.",
         BluetoothError.RadioNotAvailable => "Bluetooth scan stopped: no Bluetooth radio is available on this PC.",
         BluetoothError.ResourceInUse => "Bluetooth scan stopped: the Bluetooth radio is busy.",
         BluetoothError.DeviceNotConnected => "Bluetooth scan stopped: Bluetooth device is not connected.",
         BluetoothError.DisabledByPolicy => "Bluetooth scan stopped: Bluetooth is disabled by system policy.",
         BluetoothError.DisabledByUser => "Bluetooth scan stopped: Bluetooth is turned off in Windows Settings.",
         BluetoothError.NotSupported => "Bluetooth scan stopped: Bluetooth Low Energy scanning is not supported by this adapter.",
         BluetoothError.TransportNotSupported => "Bluetooth scan stopped: BLE transport is not supported.",
         BluetoothError.ConsentRequired => "Bluetooth scan stopped: Bluetooth permission was denied.",
         _ => $"Bluetooth scan stopped ({args.Error}).",
      };

      _scanError = isError ? reason : null;
      _dispatcher?.Invoke(() => ScanStopped?.Invoke(this, new ScanStoppedEventArgs(reason, isError)));
   }



   /// <summary>Raises <see cref="ConnectionLost"/> when the OS reports an unexpected BLE disconnection.</summary>
   private void OnConnectionStatusChanged(BluetoothLEDevice sender, object args)
   {
      if(sender.ConnectionStatus == BluetoothConnectionStatus.Disconnected && !_intentionalDisconnect)
      {
         _dispatcher?.Invoke(() =>
         {
            if(ReferenceEquals(sender, _device) && !_intentionalDisconnect)
            {
               ConnectionLost?.Invoke(this, new ConnectionLostEventArgs("Bluetooth link disconnected."));
            }
         });
      }
   }



   /// <summary>Subscribes to GATT notifications on a characteristic when supported by the mug.</summary>
   private async Task TrySubscribeAsync(Guid characteristicUuid, CancellationToken cancellationToken)
   {
      if(!_characteristicsByUuid.TryGetValue(characteristicUuid, out GattCharacteristic? characteristic))
      {
         return;
      }

      if(!characteristic.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Notify))
      {
         return;
      }

      try
      {
         GattCommunicationStatus status = await characteristic.WriteClientCharacteristicConfigurationDescriptorAsync(
            GattClientCharacteristicConfigurationDescriptorValue.Notify).AsTask(cancellationToken);
         if(status == GattCommunicationStatus.Success)
         {
            characteristic.ValueChanged += OnCharacteristicValueChanged;
            _subscribedCharacteristics.Add(characteristic);
         }
      }
      catch(Exception)
      {
         // Some mug generations omit or restrict optional notification streams such as Statistics.
      }
   }



   /// <summary>Forwards incoming GATT notification bytes onto the UI thread.</summary>
   private void OnCharacteristicValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
   {
      byte[] payload = ReadBufferBytes(args.CharacteristicValue);
      var notification = new EmberCharacteristicNotification(sender.Uuid, payload, DateTimeOffset.UtcNow);
      _dispatcher?.Invoke(() =>
      {
         if(_subscribedCharacteristics.Contains(sender))
         {
            CharacteristicNotified?.Invoke(this, new CharacteristicNotificationEventArgs(notification));
         }
      });
   }



   /// <summary>Attempts to open a paired <see cref="BluetoothLEDevice"/> without failing enumeration on stale devices.</summary>
   private static async Task<BluetoothLEDevice?> TryFromDeviceIdAsync(string deviceId, CancellationToken cancellationToken)
   {
      try
      {
         return await BluetoothLEDevice.FromIdAsync(deviceId).AsTask(cancellationToken);
      }
      catch(Exception)
      {
         // Paired device record may be offline or inaccessible.
         return null;
      }
   }



   /// <summary>Reads cached GATT service UUIDs for a paired device to recognize Ember mugs.</summary>
   private static async Task<List<Guid>> GetCachedEmberServicesAsync(BluetoothLEDevice device, CancellationToken cancellationToken)
   {
      var found = new List<Guid>();
      try
      {
         GattDeviceServicesResult result = await device.GetGattServicesAsync(BluetoothCacheMode.Cached).AsTask(cancellationToken);
         if(result.Status != GattCommunicationStatus.Success)
         {
            return found;
         }

         foreach(GattDeviceService service in result.Services)
         {
            using(service)
            {
               if(EmberUuids.IsEmberService(service.Uuid))
               {
                  found.Add(service.Uuid);
               }
            }
         }
      }
      catch(Exception)
      {
         // Cached GATT table may be absent until the device has been connected once.
      }

      return found;
   }



   /// <summary>Copies bytes out of a WinRT <see cref="IBuffer"/> into a managed byte array.</summary>
   private static byte[] ReadBufferBytes(IBuffer? buffer)
   {
      if(buffer is null || buffer.Length == 0)
      {
         return [];
      }

      byte[] bytes = new byte[buffer.Length];
      using var reader = DataReader.FromBuffer(buffer);
      reader.ReadBytes(bytes);
      return bytes;
   }
}
