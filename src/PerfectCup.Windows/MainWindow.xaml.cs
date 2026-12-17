/*
 * Copyright (c) 2026 James Maes
 * SPDX-License-Identifier: MIT
 */

using System.ComponentModel;
using System.Globalization;
using KofTwentyTwo.AppKit.Settings;
using KofTwentyTwo.AppKit.Updates;
using KofTwentyTwo.AppKit.WinUI;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PerfectCup.Windows.Bluetooth;
using PerfectCup.Windows.Tray;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI;


namespace PerfectCup.Windows;

/// <summary>
/// Thin WinUI 3 shell over the shared <see cref="EmberMugController"/> and <see cref="MugDashboardState"/>.
/// All mug business logic, formatting, validation, and battery endurance tracking live in
/// <c>PerfectCup.Windows.Core</c> so both the GUI and CLI share identical behavior.
/// </summary>
public sealed partial class MainWindow : Window, IDisposable
{
   private readonly AppSettings _settings = AppIdentity.SettingsStore.Load();
   private readonly UpdateCoordinator _updates;
   private readonly MugConnections _connections;
   private EmberMugController _controller;
   private EmberLedColor? _shownLed;
   private ulong _shownAddress;
   private bool _savingLed;
   private readonly TrayIconManager _trayIcon;
   private readonly ToastNotifier _toastNotifier;
   private readonly DispatcherQueueTimer _pollTimer;
   private readonly List<(Guid Uuid, string Label)> _rawCharacteristicItems = BuildRawCharacteristicItems();
   private TrayFlyoutWindow? _trayFlyout;
   private SimulatedEmberTransport? _simulatedTransport;
   private string _lastMugName = "";
   private bool _suppressTargetChange;
   private bool _allowClose;
   private bool _disposed;



   /// <summary>Sizes and brands the window, wires AppKit, initializes BLE and the system tray, and schedules startup tasks.</summary>
   public MainWindow()
   {
      IEmberBluetoothTransport initialTransport = CreateInitialTransport();
      _controller = CreateController(initialTransport);
      _connections = new MugConnections(_controller, _settings, () => CreateController(CreatePhysicalTransport()));

      InitializeComponent();
      ConfigureWindowChrome();

      _updates = new UpdateCoordinator(
         new GiteaUpdateService(AppIdentity.Info.RepositoryUrl!),
         new ContentDialogPrompter(() => Content.XamlRoot),
         AppIdentity.Info.DisplayName,
         App.Log);

      _trayIcon = new TrayIconManager(_controller.TrayStatus);
      _toastNotifier = new ToastNotifier(_trayIcon);
      _pollTimer = DispatcherQueue.CreateTimer();

      WireTrayAndLifecycle();
      SplashOverlay.ShowOver(RootGrid, AppIdentity.Info, _settings);

      RefreshView();
      _ = _connections.PollAsync();
      if(_settings.CheckForUpdatesOnStartup)
      {
         _ = CheckForUpdatesAfterStartupAsync();
      }
   }



   /// <summary>Disposes native tray resources and releases controller subscriptions.</summary>
   public void Dispose()
   {
      if(_disposed)
      {
         return;
      }

      _disposed = true;
      _pollTimer.Stop();
      _controller.PropertyChanged -= OnControllerPropertyChanged;
      _trayIcon.Dispose();
      _trayFlyout?.ForceClose();
      _toastNotifier.Dispose();
      LogWindow.CloseCurrent();
      _connections.Changed -= OnConnectionsChanged;
      _ = _connections.DisposeAsync().AsTask();
   }



   /// <summary>Restores and focuses the main window (for example, when a second instance activates).</summary>
   internal void BringToForeground() => ShowAndFocusDebugWindow();



   /// <summary>Creates the tray quick-control flyout lazily on first demand so startup stays lightweight.</summary>
   private TrayFlyoutWindow GetOrCreateTrayFlyout()
   {
      if(_trayFlyout is null)
      {
         _trayFlyout = new TrayFlyoutWindow(
            _connections,
            ShowAndFocusDebugWindow,
            () => _ = ToggleSimulatedModeAsync(),
            ExitApplication);
         _trayFlyout.ApplyTheme(_settings.ThemeKind);
      }

      return _trayFlyout;
   }



   /// <summary>Sets title, DPI-aware window dimensions, icon, menu checkmarks, and list sources.</summary>
   private void ConfigureWindowChrome()
   {
      Title = AppIdentity.Info.DisplayName;
      this.ResizeForDpi(1080, 760);
      this.SetMinimumSize(720, 540);
      this.SetAppIcon(AppIdentity.Info);

      SplashToggle.IsChecked = _settings.ShowSplashScreen;
      UpdateCheckToggle.IsChecked = _settings.CheckForUpdatesOnStartup;
      CloseToTrayToggle.IsChecked = _settings.CloseToTray;
      StartWithWindowsToggle.IsChecked = _settings.StartWithWindows;
      AutoReconnectToggle.IsChecked = _settings.AutoReconnect;
      MultipleMugsToggle.IsChecked = _settings.ConnectMultipleMugs;
      NotificationsToggle.IsChecked = _settings.NotificationsEnabled;
      BatteryMenu.IsEnabled = NotifyTargetToggle.IsEnabled = _settings.NotificationsEnabled;
      NotifyTargetToggle.IsChecked = _settings.NotifyOnTargetReached;
      (_settings.ThemeKind switch { AppTheme.Light => ThemeLight, AppTheme.Dark => ThemeDark, _ => ThemeSystem }).IsChecked = true;
      (_settings.LowBatteryAlertThreshold switch
      {
         0 => LowBatteryOff,
         5 => LowBattery5,
         10 => LowBattery10,
         20 => LowBattery20,
         _ => LowBattery15,
      }).IsChecked = true;

      DiscoveredMugsList.ItemsSource = _controller.DiscoveredMugs;
      GattCharacteristicsList.ItemsSource = _controller.GattCharacteristics;
      ProtocolEventsList.ItemsSource = _controller.ProtocolEvents;

      foreach((Guid _, string label) in _rawCharacteristicItems)
      {
         RawCharacteristicCombo.Items.Add(label);
      }

      RawCharacteristicCombo.SelectedIndex = 1;
   }



   /// <summary>Connects system tray commands, controller change events, polling timer, and close behavior.</summary>
   private void WireTrayAndLifecycle()
   {
      _trayIcon.QuickControlsRequested += (_, _) => DispatcherQueue.TryEnqueue(() => GetOrCreateTrayFlyout().ToggleNearCursor());
      _trayIcon.OpenDebugWindowRequested += (_, _) => DispatcherQueue.TryEnqueue(ShowAndFocusDebugWindow);
      _trayIcon.RefreshRequested += (_, _) => DispatcherQueue.TryEnqueue(() => _ = _controller.RefreshAllCharacteristicsAsync());
      _trayIcon.HeaterOffRequested += (_, _) => DispatcherQueue.TryEnqueue(() => _ = _controller.SetTargetTemperatureCelsiusAsync(0));
      _trayIcon.ToggleConnectionRequested += (_, _) => DispatcherQueue.TryEnqueue(() => _ = HandleTrayToggleConnectionAsync());
      _trayIcon.ExitRequested += (_, _) => DispatcherQueue.TryEnqueue(ExitApplication);

      _controller.PropertyChanged += OnControllerPropertyChanged;
      _connections.Changed += OnConnectionsChanged;

      _pollTimer.Interval = TimeSpan.FromSeconds(_settings.PollIntervalSeconds);
      _pollTimer.Tick += async (_, _) => await OnPollTimerTickAsync();
      _pollTimer.Start();

      AppWindow.Closing += (_, args) =>
      {
         if(!_allowClose && _settings.CloseToTray)
         {
            args.Cancel = true;
            AppWindow.Hide();
            StatusText.Text = "Minimized to system tray. Click the tray icon for quick controls.";
         }
      };

      Closed += (_, _) => Dispose();
   }



   /// <summary>Selects the initial BLE transport (real WinRT BLE by default, or simulated when PERFECTCUP_SIMULATED=1).</summary>
   private IEmberBluetoothTransport CreateInitialTransport()
   {
      if(string.Equals(Environment.GetEnvironmentVariable("PERFECTCUP_SIMULATED"), "1", StringComparison.Ordinal))
      {
         _simulatedTransport = new SimulatedEmberTransport();
         return _simulatedTransport;
      }

      return CreatePhysicalTransport();
   }



   /// <summary>Creates a separate WinRT handle and notification stream for each mug.</summary>
   private WinRtEmberBluetoothTransport CreatePhysicalTransport() => new(action => DispatcherQueue.TryEnqueue(() => action()));



   /// <summary>All mugs can notify, while the tray always reflects the active mug.</summary>
   private EmberMugController CreateController(IEmberBluetoothTransport transport)
   {
      var controller = new EmberMugController(transport, _settings, AppIdentity.SettingsStore, App.Log);
      controller.TrayStatusChanged += (_, _) => DispatcherQueue.TryEnqueue(() => _trayIcon.Update(_controller.TrayStatus));
      controller.AlertRaised += (_, args) => DispatcherQueue.TryEnqueue(() => _toastNotifier.Show(args.Alert));
      return controller;
   }



   /// <summary>Rebinds controls, diagnostics and tray when the active mug changes.</summary>
   private void OnConnectionsChanged(object? sender, EventArgs args)
   {
      if(_controller != _connections.Active)
      {
         _trayFlyout?.ForceClose();
         _trayFlyout = null;
         _controller.PropertyChanged -= OnControllerPropertyChanged;
         _controller = _connections.Active;
         _controller.PropertyChanged += OnControllerPropertyChanged;
         DiscoveredMugsList.ItemsSource = _controller.DiscoveredMugs;
         GattCharacteristicsList.ItemsSource = _controller.GattCharacteristics;
         ProtocolEventsList.ItemsSource = _controller.ProtocolEvents;
         _trayIcon.Update(_controller.TrayStatus);
         _lastMugName = "";
         MugNameBox.Text = "";
      }

      RefreshMugSelector();
      RefreshView();
   }



   /// <summary>Labels connected mugs by name and address suffix for duplicate names.</summary>
   private void RefreshMugSelector()
   {
      ActiveMugBox.Items.Clear();
      foreach(EmberMugController mug in _connections.Connected)
      {
         ActiveMugBox.Items.Add(new ComboBoxItem { Content = $"{mug.ConsistentMugName} · {mug.ConnectedAddressText[^5..]}", Tag = mug.ConnectedAddress });
      }

      ActiveMugBox.Visibility = ActiveMugBox.Items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
      ActiveMugBox.SelectedIndex = _controller.IsConnected ? 0 : -1;
   }



   /// <summary>Changes the command target without dropping any live sessions.</summary>
   private async void ActiveMug_SelectionChanged(object sender, SelectionChangedEventArgs e)
   {
      if(ActiveMugBox.SelectedItem is ComboBoxItem { Tag: ulong address } && address != _controller.ConnectedAddress)
      {
         await _connections.ConnectAsync(address);
      }
   }



   /// <summary>Brings the window back from the system tray and activates it.</summary>
   private void ShowAndFocusDebugWindow()
   {
      AppWindow.Show();
      Activate();
   }



   /// <summary>Performs a true application shutdown even when minimize-to-tray is enabled.</summary>
   private void ExitApplication()
   {
      _allowClose = true;
      Close();
   }



   /// <summary>Handles the tray menu Connect/Disconnect command.</summary>
   private async Task HandleTrayToggleConnectionAsync()
   {
      if(_controller.IsConnected)
      {
         await _connections.DisconnectAsync();
      }
      else if(_controller.SelectedMug is { } selected)
      {
         await _connections.ConnectAsync(selected.BluetoothAddress);
      }
      else
      {
         ShowAndFocusDebugWindow();
         MainNavView.SelectedItem = NavDevicesItem;
         await _controller.StartScanAsync();
      }
   }



   /// <summary>Periodically polls telemetry while connected or retries auto-reconnect when the link drops.</summary>
   private Task OnPollTimerTickAsync() => _connections.PollAsync();



   /// <summary>Switches between real Windows BLE and the built-in simulated Ember Mug 2 transport.</summary>
   private async Task ToggleSimulatedModeAsync()
   {
      if(_controller.IsSimulated)
      {
         _simulatedTransport = null;
         await _connections.SwitchTransportAsync(CreatePhysicalTransport());
      }
      else
      {
         _simulatedTransport = new SimulatedEmberTransport();
         await _connections.SwitchTransportAsync(_simulatedTransport);
      }

      RefreshView();
   }



   /// <summary>Waits for the splash to clear, then runs the quiet startup update check.</summary>
   private async Task CheckForUpdatesAfterStartupAsync()
   {
      await Task.Delay(_settings.ShowSplashScreen ? _settings.SplashMilliseconds + 500 : 1000);
      await _updates.CheckQuietlyAsync();
   }



   /// <summary>Refreshes all UI controls whenever controller properties change.</summary>
   private void OnControllerPropertyChanged(object? sender, PropertyChangedEventArgs e)
   {
      if(e.PropertyName is nameof(EmberMugController.IsConnected) or nameof(EmberMugController.MugName))
      {
         DispatcherQueue.TryEnqueue(RefreshMugSelector);
      }

      if(DispatcherQueue.HasThreadAccess)
      {
         RefreshView();
      }
      else
      {
         DispatcherQueue.TryEnqueue(RefreshView);
      }
   }



   /// <summary>Synchronizes header, Home cards, controls, presets, battery endurance, and diagnostics from <see cref="_controller"/>.</summary>
   private void RefreshView()
   {
      bool connected = _controller.IsConnected;
      RefreshHeaderAndHome(connected);
      RefreshControlStates(connected);
      RebuildPresetButtons();
      RebuildStateInspector();
      HistoryChart.UpdateSamples(_controller.TelemetryHistory, _controller.TemperatureUnit);
   }



   /// <summary>Updates header identity, drink temperature hero, battery &amp; endurance card, and liquid card.</summary>
   private void RefreshHeaderAndHome(bool connected)
   {
      ConnectionDot.Fill = new SolidColorBrush(ParseColor(_controller.TrayStatus.AccentHex));
      string mugName = connected ? _controller.ConsistentMugName : AppIdentity.Info.DisplayName;
      HeaderMugNameText.Text = mugName;
      HeaderSubtitleText.Text = connected
         ? $"{_controller.ModelInfo.DisplayName} · {_controller.LastUpdatedDisplay}"
         : $"{_controller.ConnectionState} · {_controller.LastUpdatedDisplay}";

      DisconnectedBannerCard.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;

      HomeMugTitleText.Text = connected ? _controller.ConsistentMugName : "No mug connected";
      ModelHeroText.Text = connected
         ? $"{_controller.ModelInfo.DisplayName} ({_controller.ModelInfo.ModelCode})"
         : (_controller.SelectedMug is { } sel ? $"Selected: {sel.DisplayLabel}" : "Connect a mug from Devices or try the simulated demo mug");

      CurrentTempHeroText.Text = connected ? _controller.CurrentTempDisplay : "--";
      LiquidStateHeroText.Text = connected ? _controller.LiquidStateDisplay : _controller.ConnectionState.ToString();
      TargetTempHeroText.Text = connected ? _controller.TargetTempDisplay : "--";
      HeaterStatusBadgeText.Text = $"Heater status: {_controller.HeaterStatusDisplay}";
      HeaterOffButton.Content = _controller.HeaterActionLabel;

      BatteryChargeText.Text = _controller.BatteryChargeDisplay;
      BatteryCoasterText.Text = _controller.BatteryCoasterDisplay;
      BatteryTemperatureText.Text = _controller.BatteryTemperatureDisplay;
      BatteryLevelBar.Value = _controller.Battery?.Percent ?? 0;
      BatteryHealthText.Text = $"Hardware battery health: {_controller.BatteryHealthStatus}";

      BatteryEnduranceSummary endurance = _controller.BatteryEndurance;
      EnduranceHeadlineText.Text = endurance.HeadlineDisplay;
      EnduranceDetailText.Text = endurance.DetailDisplay;
      GuidedCalibrationStatusText.Text = _controller.GuidedCalibrationState == GuidedCalibrationState.Idle
         ? ""
         : _controller.GuidedCalibrationMessage;

      LiquidLevelHeroText.Text = connected ? _controller.LiquidSummaryDisplay : "--";
      LiquidLevelBar.Value = _controller.LiquidLevelPercent ?? 0;

      StatusText.Text = _controller.StatusMessage;
      LastSyncText.Text = _controller.LastUpdatedDisplay;
   }



   /// <summary>Updates mutually exclusive unit toggles, bounded target NumberBox, button states, and personalization inputs.</summary>
   private void RefreshControlStates(bool connected)
   {
      ScanButton.IsEnabled = !_controller.IsScanning;
      StopScanButton.IsEnabled = _controller.IsScanning;
      PairButton.IsEnabled = _controller.SelectedMug is not null;
      ConnectButton.IsEnabled = _controller.SelectedMug is { } mug && (!connected || mug.BluetoothAddress != _controller.ConnectedAddress);
      DisconnectButton.IsEnabled = connected;

      string demoLabel = _controller.IsSimulated ? "Switch to Real BLE" : "Connect Demo Mug";
      DemoMugButton.Content = demoLabel;
      DevicesDemoMugButton.Content = demoLabel;
      SimulateStepButton.IsEnabled = _controller.IsSimulated && connected;

      _suppressTargetChange = true;
      (double min, double max, double step) = MugDashboardState.GetTargetRange(_controller.TemperatureUnit);
      TargetTempNumberBox.Minimum = min;
      TargetTempNumberBox.Maximum = max;
      TargetTempNumberBox.SmallChange = step;
      TargetTempNumberBox.Value = MugDashboardState.TargetToDisplayValue(_controller.TargetTempCelsius, _controller.TemperatureUnit);
      _suppressTargetChange = false;

      TargetTempNumberBox.IsEnabled = connected;
      ApplyTargetButton.IsEnabled = connected;
      HeaterOffButton.IsEnabled = connected;

      UnitCelsiusButton.IsChecked = _controller.TemperatureUnit == EmberTemperatureUnit.Celsius;
      UnitFahrenheitButton.IsChecked = _controller.TemperatureUnit == EmberTemperatureUnit.Fahrenheit;
      UnitCelsiusButton.IsEnabled = connected;
      UnitFahrenheitButton.IsEnabled = connected;

      bool calibrationActive = _controller.GuidedCalibrationState is GuidedCalibrationState.WaitingForPrep or GuidedCalibrationState.Running;
      StartCalibrationButton.IsEnabled = connected && !calibrationActive;
      CancelCalibrationButton.Visibility = calibrationActive ? Visibility.Visible : Visibility.Collapsed;
      ResetEnduranceButton.IsEnabled = connected && _controller.BatteryEndurance.TotalTrials > 0;

      LedControls.IsEnabled = connected && !_savingLed && _controller.ModelInfo.SupportsLedColor;
      RenameMugButton.IsEnabled = connected;
      SyncClockButton.IsEnabled = connected;
      ClaimUdskButton.IsEnabled = connected;
      RefreshHeroButton.IsEnabled = connected;
      RawReadButton.IsEnabled = connected;
      RawWriteButton.IsEnabled = connected;

      RefreshPersonalizationInputs();
   }



   /// <summary>Synchronizes LED preview swatch, color picker, hex box, and mug name input.</summary>
   private void RefreshPersonalizationInputs()
   {
      if(_shownLed != _controller.LedColor || _shownAddress != _controller.ConnectedAddress)
      {
         EmberLedColor led = _controller.LedColor;
         _shownAddress = _controller.ConnectedAddress;
         _shownLed = led;
         var color = Color.FromArgb(255, led.Red, led.Green, led.Blue);
         LedSwatchPreview.Background = new SolidColorBrush(color);
         LedColorPicker.Color = color;
         LedHexBox.Text = led.ToHex();
         LedStatusText.Text = "";
      }

      if(!string.Equals(_lastMugName, _controller.MugName, StringComparison.Ordinal))
      {
         _lastMugName = _controller.MugName;
         MugNameBox.Text = _lastMugName;
      }
   }



   /// <summary>Rebuilds the temperature preset buttons with explicit target temperatures.</summary>
   private void RebuildPresetButtons()
   {
      PresetsButtonRow.Children.Clear();
      foreach(TemperaturePreset preset in _controller.Presets)
      {
         var button = new Button
         {
            Content = MugDashboardState.FormatPresetLabel(preset, _controller.TemperatureUnit),
            IsEnabled = _controller.IsConnected,
         };
         TemperaturePreset captured = preset;
         button.Click += async (_, _) => await _controller.ApplyPresetAsync(captured);
         PresetsButtonRow.Children.Add(button);
      }
   }



   /// <summary>Builds the ordered key-value rows shown in the Full Device State Inspector.</summary>
   private (string Key, string Value)[] BuildStateRows(bool revealSecrets) =>
   [
      ("Connection State", _controller.ConnectionState.ToString()),
      ("Transport Mode", _controller.IsSimulated ? "Simulated Ember Mug 2 (Demo)" : "Windows Runtime BLE"),
      ("Bluetooth Address", _controller.ConnectedAddressText),
      ("RSSI", _controller.ConnectedRssi is { } rssi ? string.Create(CultureInfo.InvariantCulture, $"{rssi} dBm") : "--"),
      ("Mug Name", _controller.ConsistentMugName),
      ("Model", $"{_controller.ModelInfo.DisplayName} ({_controller.ModelInfo.ModelCode})"),
      ("Enclosure Finish", _controller.ModelInfo.Colour.ToString()),
      ("Capacity", _controller.ModelInfo.CapacityMl is { } ml ? string.Create(CultureInfo.InvariantCulture, $"{ml} mL") : "--"),
      ("Serial Number", _controller.MugMeta?.SerialNumber ?? "--"),
      ("Mug ID (Base64)", _controller.MugMeta?.MugId ?? "--"),
      ("Firmware / Hardware / Bootloader", _controller.FirmwareDisplay),
      ("Drink Temperature", _controller.CurrentTempCelsius is { } cur ? string.Create(CultureInfo.InvariantCulture, $"{_controller.CurrentTempDisplay} ({cur:0.00} °C)") : "--"),
      ("Target Temperature", _controller.TargetTempCelsius is { } tgt ? string.Create(CultureInfo.InvariantCulture, $"{_controller.TargetTempDisplay} ({tgt:0.00} °C)") : "--"),
      ("Heater Status", _controller.HeaterStatusDisplay),
      ("Temperature Unit", _controller.TemperatureUnit.ToString()),
      ("Liquid State", $"{_controller.LiquidStateDisplay} ({(int)_controller.LiquidState})"),
      ("Liquid Level", _controller.LiquidLevelRaw is { } lvl ? string.Create(CultureInfo.InvariantCulture, $"{_controller.LiquidLevelPercent}% (raw {lvl})") : "--"),
      ("Battery Charge", $"{_controller.BatteryChargeDisplay} ({_controller.BatteryCoasterDisplay})"),
      ("Battery Temperature", _controller.BatteryTemperatureDisplay),
      ("Hardware Battery Health", _controller.BatteryHealthStatus),
      ("Observed Heating Endurance", _controller.BatteryEndurance.HeadlineDisplay),
      ("Battery Voltage (Control Reg)", _controller.BatteryVoltage is { } volt ? string.Create(CultureInfo.InvariantCulture, $"{volt}") : "--"),
      ("LED Colour (RGBA)", _controller.LedColor.ToRgbaHex()),
      ("Travel Mug Volume", _controller.VolumeLevel?.ToString() ?? "N/A"),
      ("Mug Clock & Timezone", _controller.MugDateTimeZone?.ToString("O", CultureInfo.InvariantCulture) ?? "--"),
      ("Write Authorized (UDSK Set)", _controller.CanWrite ? "Yes" : "No"),
      ("DSK (0x000E)", string.IsNullOrEmpty(_controller.Dsk) ? "Unset" : (revealSecrets ? _controller.Dsk : "Present (hidden)")),
      ("UDSK (0x000F)", string.IsNullOrEmpty(_controller.Udsk) ? "Unset" : (revealSecrets ? _controller.Udsk : "Present (hidden)")),
      ("GATT Characteristics Read", _controller.GattCharacteristics.Count.ToString(CultureInfo.InvariantCulture)),
      ("Last Sync (UTC)", _controller.LastSyncUtc?.ToString("O", CultureInfo.InvariantCulture) ?? "--"),
   ];



   /// <summary>Populates the Full Device State Inspector key-value table with every decoded mug field.</summary>
   private void RebuildStateInspector()
   {
      (string Key, string Value)[] rows = BuildStateRows(RevealSecretsCheckBox.IsChecked == true);

      StateDetailsGrid.Children.Clear();
      StateDetailsGrid.RowDefinitions.Clear();
      StateDetailsGrid.ColumnDefinitions.Clear();
      StateDetailsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
      StateDetailsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

      for(int index = 0; index < rows.Length; index++)
      {
         StateDetailsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

         var keyBlock = new TextBlock { Text = rows[index].Key, FontWeight = FontWeights.SemiBold, Opacity = 0.85 };
         var valueBlock = new TextBlock { Text = rows[index].Value, IsTextSelectionEnabled = true, FontFamily = new FontFamily("Consolas") };

         Grid.SetRow(keyBlock, index);
         Grid.SetColumn(keyBlock, 0);
         Grid.SetRow(valueBlock, index);
         Grid.SetColumn(valueBlock, 1);

         StateDetailsGrid.Children.Add(keyBlock);
         StateDetailsGrid.Children.Add(valueBlock);
      }
   }



   /// <summary>Saves settings and reports any persistence failure in the status bar.</summary>
   private void SaveSettings()
   {
      if(!AppIdentity.SettingsStore.Save(_settings))
      {
         StatusText.Text = "Could not save settings.";
      }
   }



   /// <summary>Parses a #RRGGBB hex string into a WinUI <see cref="Color"/>.</summary>
   private static Color ParseColor(string hex)
   {
      ReadOnlySpan<char> span = hex.AsSpan().TrimStart('#');
      if(span.Length == 6
         && byte.TryParse(span[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r)
         && byte.TryParse(span[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g)
         && byte.TryParse(span[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
      {
         return Color.FromArgb(255, r, g, b);
      }

      return Colors.SlateGray;
   }



   /// <summary>Builds the list of known Ember characteristics for the raw GATT read/write dropdown.</summary>
   private static List<(Guid Uuid, string Label)> BuildRawCharacteristicItems()
   {
      var items = new List<(Guid, string)>();
      foreach(EmberCharacteristicKind kind in Enum.GetValues<EmberCharacteristicKind>())
      {
         Guid uuid = EmberUuids.ForCharacteristic(kind);
         items.Add((uuid, string.Create(CultureInfo.InvariantCulture, $"0x{(int)kind:X4} - {EmberUuids.GetCharacteristicName(uuid)}")));
      }

      return items;
   }



   /// <summary>Switches between Home, Devices, and Diagnostics views via <see cref="MainNavView"/>.</summary>
   private void MainNavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
   {
      string tag = (args.SelectedItemContainer as NavigationViewItem)?.Tag as string ?? "Home";
      HomeView.Visibility = string.Equals(tag, "Home", StringComparison.Ordinal) ? Visibility.Visible : Visibility.Collapsed;
      DevicesView.Visibility = string.Equals(tag, "Devices", StringComparison.Ordinal) ? Visibility.Visible : Visibility.Collapsed;
      DiagnosticsView.Visibility = string.Equals(tag, "Diagnostics", StringComparison.Ordinal) ? Visibility.Visible : Visibility.Collapsed;
   }



   /// <summary>Navigates to the Devices view from the header button.</summary>
   private void ManageDevices_Click(object sender, RoutedEventArgs e) => MainNavView.SelectedItem = NavDevicesItem;



   /// <summary>Navigates to Devices and begins a BLE advertisement scan.</summary>
   private async void HomeScan_Click(object sender, RoutedEventArgs e)
   {
      MainNavView.SelectedItem = NavDevicesItem;
      await _controller.StartScanAsync();
   }



   /// <summary>Applies a stepped value change from the bounded target NumberBox.</summary>
   private void TargetTempNumberBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
   {
      if(_suppressTargetChange || double.IsNaN(args.NewValue))
      {
         return;
      }

      // Apply button commits explicitly; inline validation keeps value bounded.
   }



   /// <summary>Writes the bounded target temperature entered in <see cref="TargetTempNumberBox"/>.</summary>
   private async void ApplyTarget_Click(object sender, RoutedEventArgs e)
   {
      if(double.IsNaN(TargetTempNumberBox.Value))
      {
         return;
      }

      double celsius = MugDashboardState.DisplayValueToTargetCelsius(TargetTempNumberBox.Value, _controller.TemperatureUnit);
      await _controller.SetTargetTemperatureCelsiusAsync(celsius);
   }



   /// <summary>Toggles heater off or resumes heating at the last active target.</summary>
   private async void HeaterToggle_Click(object sender, RoutedEventArgs e) => await _controller.ToggleHeaterAsync();



   /// <summary>Starts the user-initiated Guided Battery Endurance Calibration run.</summary>
   private async void StartCalibration_Click(object sender, RoutedEventArgs e) => await _controller.StartGuidedCalibrationAsync();



   /// <summary>Cancels an active Guided Battery Endurance Calibration run.</summary>
   private void CancelCalibration_Click(object sender, RoutedEventArgs e) => _controller.CancelGuidedCalibration();



   /// <summary>Clears stored battery endurance trials for the connected mug.</summary>
   private void ResetEndurance_Click(object sender, RoutedEventArgs e) => _controller.ResetBatteryEnduranceHistory();



   /// <summary>Applies the colour chosen in the Fluent <see cref="LedColorPicker"/>.</summary>
   private async void ApplyColorPicker_Click(object sender, RoutedEventArgs e)
   {
      Color chosen = LedColorPicker.Color;
      var emberColor = new EmberLedColor(chosen.R, chosen.G, chosen.B, 255);
      LedColorPickerButton.Flyout.Hide();
      await SaveLedAsync(emberColor);
   }



   /// <summary>Opens the system tray Quick Controls flyout.</summary>
   private void QuickControls_Click(object sender, RoutedEventArgs e) => GetOrCreateTrayFlyout().ToggleNearCursor();



   /// <summary>Hides the main window to the system tray.</summary>
   private void HideToTray_Click(object sender, RoutedEventArgs e) => AppWindow.Hide();



   /// <summary>Exits PerfectCup cleanly.</summary>
   private void Exit_Click(object sender, RoutedEventArgs e) => ExitApplication();



   /// <summary>Starts scanning for Ember BLE advertisements.</summary>
   private async void Scan_Click(object sender, RoutedEventArgs e) => await _controller.StartScanAsync();



   /// <summary>Stops an active BLE scan.</summary>
   private async void StopScan_Click(object sender, RoutedEventArgs e) => await _controller.StopScanAsync();



   /// <summary>Switches to or from the simulated demo mug.</summary>
   private async void DemoMugButton_Click(object sender, RoutedEventArgs e) => await ToggleSimulatedModeAsync();



   /// <summary>Advances the simulated mug temperature by one thermal step.</summary>
   private void SimulateStep_Click(object sender, RoutedEventArgs e) => _simulatedTransport?.SimulateThermalStep(0.5);



   /// <summary>Updates <see cref="EmberMugController.SelectedMug"/> when the user picks a discovered mug.</summary>
   private void DiscoveredMugsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
   {
      if(DiscoveredMugsList.SelectedItem is DiscoveredMug selected)
      {
         _controller.SelectedMug = selected;
         RefreshView();
      }
   }



   /// <summary>Pairs with the selected Ember mug.</summary>
   private async void Pair_Click(object sender, RoutedEventArgs e)
   {
      if(_controller.SelectedMug is { } selected)
      {
         await _controller.PairAsync(selected.BluetoothAddress);
      }
   }



   /// <summary>Connects to the selected Ember mug.</summary>
   private async void Connect_Click(object sender, RoutedEventArgs e)
   {
      if(_controller.SelectedMug is { } selected)
      {
         await _connections.ConnectAsync(selected.BluetoothAddress);
         if(_controller.IsConnected)
         {
            MainNavView.SelectedItem = NavHomeItem;
         }
      }
   }



   /// <summary>Disconnects from the active mug.</summary>
   private async void Disconnect_Click(object sender, RoutedEventArgs e) => await _connections.DisconnectAsync();



   /// <summary>Refreshes every GATT characteristic on the connected mug.</summary>
   private async void RefreshAll_Click(object sender, RoutedEventArgs e) => await _controller.RefreshAllCharacteristicsAsync();



   /// <summary>Switches mug display unit to Celsius.</summary>
   private async void UnitCelsius_Click(object sender, RoutedEventArgs e) => await _controller.SetTemperatureUnitAsync(EmberTemperatureUnit.Celsius);



   /// <summary>Switches mug display unit to Fahrenheit.</summary>
   private async void UnitFahrenheit_Click(object sender, RoutedEventArgs e) => await _controller.SetTemperatureUnitAsync(EmberTemperatureUnit.Fahrenheit);



   /// <summary>Applies the hex colour entered in <see cref="LedHexBox"/> to the mug LED.</summary>
   private async void ApplyLed_Click(object sender, RoutedEventArgs e)
   {
      if(!EmberLedColor.TryParseHex(LedHexBox.Text, out EmberLedColor color))
      {
         LedStatusText.Text = "Enter a valid #RRGGBB or #RRGGBBAA hex color.";
         return;
      }

      await SaveLedAsync(color);
   }



   /// <summary>Shows the value read back from the mug and keeps errors next to the color controls.</summary>
   private async Task SaveLedAsync(EmberLedColor color)
   {
      EmberMugController mug = _controller;
      ulong address = mug.ConnectedAddress;
      _savingLed = true;
      LedControls.IsEnabled = false;
      LedStatusText.Text = "Saving color…";
      await mug.SetLedColorAsync(color);
      _savingLed = false;
      _shownLed = null;
      RefreshView();
      if(mug == _controller && address == mug.ConnectedAddress)
      {
         LedStatusText.Text = mug.StatusMessage;
      }
   }



   /// <summary>Applies one of the quick LED colour swatch presets.</summary>
   private async void LedPreset_Click(object sender, RoutedEventArgs e)
   {
      if(sender is FrameworkElement { Tag: string hex } && EmberLedColor.TryParseHex(hex, out EmberLedColor color))
      {
         await SaveLedAsync(color);
      }
   }



   /// <summary>Writes the new mug name from <see cref="MugNameBox"/>.</summary>
   private async void RenameMug_Click(object sender, RoutedEventArgs e) => await _controller.SetMugNameAsync(MugNameBox.Text);



   /// <summary>Synchronizes the mug clock and timezone with the PC.</summary>
   private async void SyncClock_Click(object sender, RoutedEventArgs e) => await _controller.SyncDateTimeAsync();



   /// <summary>Writes a random UDSK so an unclaimed mug accepts write commands.</summary>
   private async void ClaimUdsk_Click(object sender, RoutedEventArgs e) => await _controller.ClaimMugUdskAsync();



   /// <summary>Copies the redacted full device state JSON snapshot to the clipboard.</summary>
   private void CopyDebugJson_Click(object sender, RoutedEventArgs e)
   {
      string json = _controller.BuildDebugJson();
      var package = new DataPackage();
      package.SetText(json);
      Clipboard.SetContent(package);
      StatusText.Text = "Copied redacted device state snapshot JSON to clipboard.";
   }



   /// <summary>Toggles DSK/UDSK visibility in the local inspector table.</summary>
   private void RevealSecrets_Click(object sender, RoutedEventArgs e)
   {
      RawHexBox.Text = "";
      RebuildStateInspector();
   }



   /// <summary>Reads the selected raw GATT characteristic and populates the hex input box.</summary>
   private async void RawRead_Click(object sender, RoutedEventArgs e)
   {
      int index = RawCharacteristicCombo.SelectedIndex;
      if(index < 0 || index >= _rawCharacteristicItems.Count)
      {
         return;
      }

      Guid uuid = _rawCharacteristicItems[index].Uuid;
      string? hex = await _controller.ReadRawCharacteristicAsync(uuid);
      if((uuid == EmberUuids.Dsk || uuid == EmberUuids.Udsk) && RevealSecretsCheckBox.IsChecked != true)
      {
         RawHexBox.Text = "";
         return;
      }

      if(hex is not null)
      {
         RawHexBox.Text = hex;
      }
   }



   /// <summary>Writes the entered hex bytes directly to the selected raw GATT characteristic.</summary>
   private async void RawWrite_Click(object sender, RoutedEventArgs e)
   {
      int index = RawCharacteristicCombo.SelectedIndex;
      if(index < 0 || index >= _rawCharacteristicItems.Count)
      {
         return;
      }

      await _controller.WriteRawCharacteristicHexAsync(_rawCharacteristicItems[index].Uuid, RawHexBox.Text);
   }



   /// <summary>Updates the per-user Run registry value for Start with Windows and saves.</summary>
   private void StartWithWindows_Click(object sender, RoutedEventArgs e)
   {
      bool desired = StartWithWindowsToggle.IsChecked;
      if(!StartupRegistration.Apply(desired))
      {
         StartWithWindowsToggle.IsChecked = !desired;
         StatusText.Text = "Could not update the Start with Windows registry entry.";
         return;
      }

      _settings.StartWithWindows = desired;
      SaveSettings();
   }



   /// <summary>Mutes all mug alerts without losing individual preferences.</summary>
   private void Notifications_Click(object sender, RoutedEventArgs e)
   {
      _settings.NotificationsEnabled = NotificationsToggle.IsChecked;
      BatteryMenu.IsEnabled = NotifyTargetToggle.IsEnabled = _settings.NotificationsEnabled;
      SaveSettings();
   }



   /// <summary>Saves the target-temperature toast notification preference.</summary>
   private void NotifyTarget_Click(object sender, RoutedEventArgs e)
   {
      _settings.NotifyOnTargetReached = NotifyTargetToggle.IsChecked;
      SaveSettings();
   }



   /// <summary>Saves the selected low-battery notification threshold.</summary>
   private void LowBatteryThreshold_Click(object sender, RoutedEventArgs e)
   {
      if(sender is FrameworkElement { Tag: string raw }
         && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int threshold))
      {
         _settings.LowBatteryAlertThreshold = threshold;
         SaveSettings();
      }
   }



   /// <summary>Clears the live protocol event trace.</summary>
   private void ClearEvents_Click(object sender, RoutedEventArgs e) => _controller.ClearProtocolEvents();



   /// <summary>Applies the chosen theme to both windows and saves it.</summary>
   private void Theme_Click(object sender, RoutedEventArgs e)
   {
      _settings.Theme = (string)((FrameworkElement)sender).Tag;
      WinUIShell.ApplyTheme(RootGrid, _settings.ThemeKind);
      _trayFlyout?.ApplyTheme(_settings.ThemeKind);
      SaveSettings();
   }



   /// <summary>Saves the startup splash screen preference.</summary>
   private void Splash_Click(object sender, RoutedEventArgs e)
   {
      _settings.ShowSplashScreen = SplashToggle.IsChecked;
      SaveSettings();
   }



   /// <summary>Saves the startup update check preference.</summary>
   private void UpdateCheck_Click(object sender, RoutedEventArgs e)
   {
      _settings.CheckForUpdatesOnStartup = UpdateCheckToggle.IsChecked;
      SaveSettings();
   }



   /// <summary>Saves the minimize-to-tray on close preference.</summary>
   private void CloseToTray_Click(object sender, RoutedEventArgs e)
   {
      _settings.CloseToTray = CloseToTrayToggle.IsChecked;
      SaveSettings();
   }



   /// <summary>Saves the auto-reconnect preference.</summary>
   private async void AutoReconnect_Click(object sender, RoutedEventArgs e)
   {
      _settings.AutoReconnect = AutoReconnectToggle.IsChecked;
      SaveSettings();
      await _connections.PollAsync();
   }



   /// <summary>Applies the simultaneous connection policy immediately.</summary>
   private async void MultipleMugs_Click(object sender, RoutedEventArgs e)
   {
      _settings.ConnectMultipleMugs = MultipleMugsToggle.IsChecked;
      SaveSettings();
      await _connections.PollAsync();
   }



   /// <summary>Runs the interactive update flow.</summary>
   private async void CheckForUpdates_Click(object sender, RoutedEventArgs e) => await _updates.CheckInteractivelyAsync();



   /// <summary>Opens the live activity log window, or brings the open one forward.</summary>
   private void ActivityLog_Click(object sender, RoutedEventArgs e) => LogWindow.ShowSingle(App.Log, AppIdentity.Info);



   /// <summary>Shows the About dialog.</summary>
   private async void About_Click(object sender, RoutedEventArgs e) => await AboutDialog.ShowAsync(AppIdentity.Info, Content.XamlRoot);
}
