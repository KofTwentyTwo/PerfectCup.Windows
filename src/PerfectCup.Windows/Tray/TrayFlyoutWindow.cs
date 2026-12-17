/*
 * Copyright (c) 2026 James Maes
 * SPDX-License-Identifier: MIT
 */

using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using KofTwentyTwo.AppKit.WinUI;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;


namespace PerfectCup.Windows.Tray;

/// <summary>
/// Compact borderless quick-control flyout opened from the Windows system tray icon.
/// Displays connection state, current and target temperature, battery, presets, and quick actions.
/// </summary>
public sealed class TrayFlyoutWindow : Window
{
   private const int FlyoutLogicalWidth = 340;
   private const int FlyoutLogicalHeight = 368;
   private const uint MonitorDefaultToNearest = 2;

   private readonly MugConnections _connections;
   private readonly EmberMugController _controller;
   private readonly Action _openDebugWindow;
   private readonly Action _toggleSimulatedMode;
   private readonly Action _requestExit;

   private readonly Grid _rootGrid;
   private readonly Ellipse _statusDot = new() { Width = 10, Height = 10, VerticalAlignment = VerticalAlignment.Center };
   private readonly TextBlock _headerTitle = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
   private readonly TextBlock _batteryText = new() { FontSize = 12, Opacity = 0.78, VerticalAlignment = VerticalAlignment.Center };
   private readonly TextBlock _tempText = new() { FontSize = 40, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center };
   private readonly TextBlock _liquidStateText = new() { FontSize = 13, Opacity = 0.85, HorizontalAlignment = HorizontalAlignment.Center };
   private readonly TextBlock _targetText = new() { FontSize = 13, Opacity = 0.78, HorizontalAlignment = HorizontalAlignment.Center };
   private readonly Button _decreaseTempButton = new() { Content = "-", MinWidth = 56, HorizontalAlignment = HorizontalAlignment.Stretch };
   private readonly Button _increaseTempButton = new() { Content = "+", MinWidth = 56, HorizontalAlignment = HorizontalAlignment.Stretch };
   private readonly Button _heaterOffButton = new() { Content = "Heater Off", HorizontalAlignment = HorizontalAlignment.Stretch };
   private readonly Button _unitToggleButton = new() { Content = "°F / °C", MinWidth = 64 };
   private readonly StackPanel _presetsPanel = new() { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Stretch };
   private readonly Button _primaryConnectionButton = new() { Content = "Scan", HorizontalAlignment = HorizontalAlignment.Stretch };
   private readonly Button _demoMugButton = new() { Content = "Demo Mug", HorizontalAlignment = HorizontalAlignment.Stretch };
   private readonly TextBlock _footerStatusText = new() { FontSize = 11, Opacity = 0.72, TextTrimming = TextTrimming.CharacterEllipsis };
   private bool _allowClose;



   /// <summary>Builds the tray flyout UI and binds it to <paramref name="connections"/>.</summary>
   public TrayFlyoutWindow(
      MugConnections connections,
      Action openDebugWindow,
      Action toggleSimulatedMode,
      Action requestExit)
   {
      ArgumentNullException.ThrowIfNull(connections);
      ArgumentNullException.ThrowIfNull(openDebugWindow);
      ArgumentNullException.ThrowIfNull(toggleSimulatedMode);
      ArgumentNullException.ThrowIfNull(requestExit);

      _connections = connections;
      _controller = connections.Active;
      _openDebugWindow = openDebugWindow;
      _toggleSimulatedMode = toggleSimulatedMode;
      _requestExit = requestExit;

      Title = "PerfectCup Quick Controls";
      SystemBackdrop = new MicaBackdrop();

      _rootGrid = new Grid { Children = { BuildContentStack() } };
      Content = _rootGrid;

      ConfigurePresenter();
      WireEvents();
      RefreshView();
   }



   /// <summary>Applies the active AppKit theme to the flyout root element.</summary>
   public void ApplyTheme(KofTwentyTwo.AppKit.Settings.AppTheme theme)
      => WinUIShell.ApplyTheme(_rootGrid, theme);



   /// <summary>Shows the flyout positioned near the system tray cursor, or hides it if already visible.</summary>
   public void ToggleNearCursor()
   {
      if(AppWindow.IsVisible)
      {
         HideFlyout();
         return;
      }

      PositionNearCursor();
      RefreshView();
      AppWindow.Show();
      Activate();
      SetForegroundWindow(WindowNative.GetWindowHandle(this));
   }



   /// <summary>Hides the flyout without destroying it.</summary>
   public void HideFlyout()
   {
      if(AppWindow.IsVisible)
      {
         AppWindow.Hide();
      }
   }



   /// <summary>Permanently closes the flyout during application shutdown.</summary>
   public void ForceClose()
   {
      _allowClose = true;
      _controller.PropertyChanged -= OnControllerPropertyChanged;
      Close();
   }



   /// <summary>Assembles the vertical stack of header, temperature readout, controls, presets, and footer.</summary>
   private StackPanel BuildContentStack()
   {
      var contentStack = new StackPanel { Spacing = 10, Padding = new Thickness(14) };
      contentStack.Children.Add(BuildHeaderGrid());
      contentStack.Children.Add(BuildReadoutPanel());
      contentStack.Children.Add(BuildControlsGrid());
      contentStack.Children.Add(_presetsPanel);
      contentStack.Children.Add(BuildActionGrid());
      contentStack.Children.Add(_footerStatusText);
      return contentStack;
   }



   /// <summary>Builds the top row with connection dot, mug name, battery, and Debug button.</summary>
   private Grid BuildHeaderGrid()
   {
      var debugButton = new Button { Content = "Debug", Padding = new Thickness(10, 4, 10, 4) };
      debugButton.Click += (_, _) =>
      {
         HideFlyout();
         _openDebugWindow();
      };

      var headerGrid = new Grid { ColumnSpacing = 8 };
      headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
      headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
      headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
      headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
      Grid.SetColumn(_statusDot, 0);
      Grid.SetColumn(_headerTitle, 1);
      Grid.SetColumn(_batteryText, 2);
      Grid.SetColumn(debugButton, 3);
      headerGrid.Children.Add(_statusDot);
      headerGrid.Children.Add(_headerTitle);
      headerGrid.Children.Add(_batteryText);
      headerGrid.Children.Add(debugButton);
      return headerGrid;
   }



   /// <summary>Builds the central temperature, liquid-state, and target readout card.</summary>
   private StackPanel BuildReadoutPanel()
   {
      var readoutPanel = new StackPanel
      {
         Spacing = 2,
         Padding = new Thickness(12, 14, 12, 14),
         CornerRadius = new CornerRadius(8),
         Background = new SolidColorBrush(Color.FromArgb(24, 128, 128, 128)),
      };
      readoutPanel.Children.Add(_tempText);
      readoutPanel.Children.Add(_liquidStateText);
      readoutPanel.Children.Add(_targetText);
      return readoutPanel;
   }



   /// <summary>Builds the temperature adjustment, heater-off, and unit toggle control row.</summary>
   private Grid BuildControlsGrid()
   {
      _decreaseTempButton.Click += async (_, _) => await _controller.AdjustTargetTemperatureAsync(-1);
      _increaseTempButton.Click += async (_, _) => await _controller.AdjustTargetTemperatureAsync(1);
      _heaterOffButton.Click += async (_, _) => await _controller.SetTargetTemperatureCelsiusAsync(0);
      _unitToggleButton.Click += async (_, _) =>
      {
         EmberTemperatureUnit next = _controller.TemperatureUnit == EmberTemperatureUnit.Fahrenheit
            ? EmberTemperatureUnit.Celsius
            : EmberTemperatureUnit.Fahrenheit;
         await _controller.SetTemperatureUnitAsync(next);
      };

      var controlsGrid = new Grid { ColumnSpacing = 6 };
      controlsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
      controlsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
      controlsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
      controlsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
      Grid.SetColumn(_decreaseTempButton, 0);
      Grid.SetColumn(_increaseTempButton, 1);
      Grid.SetColumn(_heaterOffButton, 2);
      Grid.SetColumn(_unitToggleButton, 3);
      controlsGrid.Children.Add(_decreaseTempButton);
      controlsGrid.Children.Add(_increaseTempButton);
      controlsGrid.Children.Add(_heaterOffButton);
      controlsGrid.Children.Add(_unitToggleButton);
      return controlsGrid;
   }



   /// <summary>Builds the bottom Scan/Connect, Demo Mug, and Exit action bar.</summary>
   private Grid BuildActionGrid()
   {
      _primaryConnectionButton.Click += async (_, _) => await OnPrimaryConnectionClickedAsync();
      _demoMugButton.Click += (_, _) => _toggleSimulatedMode();

      var exitButton = new Button { Content = "Exit" };
      exitButton.Click += (_, _) => _requestExit();

      var actionGrid = new Grid { ColumnSpacing = 6 };
      actionGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
      actionGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
      actionGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
      Grid.SetColumn(_primaryConnectionButton, 0);
      Grid.SetColumn(_demoMugButton, 1);
      Grid.SetColumn(exitButton, 2);
      actionGrid.Children.Add(_primaryConnectionButton);
      actionGrid.Children.Add(_demoMugButton);
      actionGrid.Children.Add(exitButton);
      return actionGrid;
   }



   /// <summary>Wires auto-hide deactivation, close interception, and controller change notifications.</summary>
   private void WireEvents()
   {
      Activated += (_, args) =>
      {
         if(args.WindowActivationState == WindowActivationState.Deactivated)
         {
            HideFlyout();
         }
      };

      AppWindow.Closing += (_, args) =>
      {
         if(!_allowClose)
         {
            args.Cancel = true;
            HideFlyout();
         }
      };

      _controller.PropertyChanged += OnControllerPropertyChanged;
   }



   /// <summary>Configures the borderless always-on-top popover presenter.</summary>
   private void ConfigurePresenter()
   {
      if(AppWindow.Presenter is OverlappedPresenter presenter)
      {
         presenter.IsAlwaysOnTop = true;
         presenter.IsResizable = false;
         presenter.IsMaximizable = false;
         presenter.IsMinimizable = false;
         presenter.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
      }

      try
      {
         AppWindow.IsShownInSwitchers = false;
      }
      catch(NotImplementedException)
      {
         // Some Windows App SDK / OS builds do not implement IsShownInSwitchers on unpackaged windows.
      }

      this.ResizeForDpi(FlyoutLogicalWidth, FlyoutLogicalHeight);
   }



   /// <summary>Positions the flyout cleanly inside the active monitor's work area near the system tray.</summary>
   private void PositionNearCursor()
   {
      this.ResizeForDpi(FlyoutLogicalWidth, FlyoutLogicalHeight);
      SizeInt32 size = AppWindow.Size;

      GetCursorPos(out Point cursor);
      nint monitor = MonitorFromPoint(cursor, MonitorDefaultToNearest);
      var info = new MonitorInfo { CbSize = (uint)Marshal.SizeOf<MonitorInfo>() };
      if(!GetMonitorInfo(monitor, ref info))
      {
         return;
      }

      const int Margin = 12;
      int x = Math.Clamp(cursor.X - (size.Width / 2), info.RcWork.Left + Margin, info.RcWork.Right - size.Width - Margin);
      int y = Math.Clamp(cursor.Y - size.Height - Margin, info.RcWork.Top + Margin, info.RcWork.Bottom - size.Height - Margin);
      AppWindow.Move(new PointInt32(x, y));
   }



   /// <summary>Populates the quick preset buttons from <see cref="EmberMugController.Presets"/>.</summary>
   private void RebuildPresets()
   {
      _presetsPanel.Children.Clear();
      foreach(TemperaturePreset preset in _controller.Presets)
      {
         string tempLabel = EmberProtocolCodec.FormatTemperature(preset.TemperatureCelsius, _controller.TemperatureUnit, includeDecimal: false);
         var button = new Button
         {
            Content = $"{preset.Name} {tempLabel}",
            Padding = new Thickness(10, 6, 10, 6),
            IsEnabled = _controller.IsConnected,
         };
         TemperaturePreset captured = preset;
         button.Click += async (_, _) => await _controller.ApplyPresetAsync(captured);
         _presetsPanel.Children.Add(button);
      }
   }



   /// <summary>Updates all flyout labels and control states from <see cref="_controller"/>.</summary>
   private void RefreshView()
   {
      bool connected = _controller.IsConnected;
      _statusDot.Fill = new SolidColorBrush(ParseColor(_controller.TrayStatus.AccentHex));
      _headerTitle.Text = connected
         ? (string.IsNullOrWhiteSpace(_controller.MugName) ? _controller.ModelInfo.DisplayName : _controller.MugName)
         : _controller.ConnectionState.ToString();

      _batteryText.Text = _controller.Battery is { } battery
         ? string.Create(CultureInfo.InvariantCulture, $"{battery.Percent}%{(battery.OnChargingBase ? " Chg" : "")}")
         : "";

      _tempText.Text = !connected
         ? "Disconnected"
         : _controller.LiquidState is EmberLiquidState.Empty or EmberLiquidState.Standby
            ? _controller.LiquidStateDisplay
            : _controller.CurrentTempDisplay;

      _liquidStateText.Text = connected
         ? _controller.LiquidStateDisplay
         : (_controller.SelectedMug is { } selected ? $"Ready: {selected.DisplayLabel}" : "No Ember mug connected");

      _targetText.Text = connected
         ? $"Target: {_controller.TargetTempDisplay}"
         : "Click Scan or Demo Mug to connect";

      _decreaseTempButton.IsEnabled = connected;
      _increaseTempButton.IsEnabled = connected;
      _heaterOffButton.IsEnabled = connected;
      _unitToggleButton.IsEnabled = connected;
      _unitToggleButton.Content = _controller.TemperatureUnit == EmberTemperatureUnit.Fahrenheit ? "°F" : "°C";

      _primaryConnectionButton.Content = connected
         ? "Disconnect"
         : (_controller.SelectedMug is not null ? "Connect" : (_controller.IsScanning ? "Stop Scan" : "Scan"));
      _demoMugButton.Content = _controller.IsSimulated ? "Real BLE" : "Demo Mug";
      _footerStatusText.Text = _controller.StatusMessage;

      RebuildPresets();
   }



   /// <summary>Handles the Connect / Disconnect / Scan quick button.</summary>
   private async Task OnPrimaryConnectionClickedAsync()
   {
      if(_controller.IsConnected)
      {
         await _connections.DisconnectAsync();
      }
      else if(_controller.SelectedMug is { } selected)
      {
         await _connections.ConnectAsync(selected.BluetoothAddress);
      }
      else if(_controller.IsScanning)
      {
         await _controller.StopScanAsync();
      }
      else
      {
         await _controller.StartScanAsync();
      }
   }



   /// <summary>Refreshes the flyout whenever controller state changes.</summary>
   private void OnControllerPropertyChanged(object? sender, PropertyChangedEventArgs e)
   {
      if(DispatcherQueue.HasThreadAccess)
      {
         RefreshView();
      }
      else
      {
         DispatcherQueue.TryEnqueue(RefreshView);
      }
   }



   /// <summary>Converts a #RRGGBB hex string into a WinUI <see cref="Color"/>.</summary>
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



   [StructLayout(LayoutKind.Sequential)]
   private struct Point
   {
      public int X;
      public int Y;
   }



   [StructLayout(LayoutKind.Sequential)]
   private struct Rect
   {
      public int Left;
      public int Top;
      public int Right;
      public int Bottom;
   }



   [StructLayout(LayoutKind.Sequential)]
   private struct MonitorInfo
   {
      public uint CbSize;
      public Rect RcMonitor;
      public Rect RcWork;
      public uint DwFlags;
   }



   [DllImport("user32.dll", SetLastError = true)]
   [return: MarshalAs(UnmanagedType.Bool)]
   private static extern bool GetCursorPos(out Point lpPoint);

   [DllImport("user32.dll")]
   private static extern nint MonitorFromPoint(Point pt, uint dwFlags);

   [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW", SetLastError = true)]
   [return: MarshalAs(UnmanagedType.Bool)]
   private static extern bool GetMonitorInfo(nint hMonitor, ref MonitorInfo lpmi);

   [DllImport("user32.dll", SetLastError = true)]
   [return: MarshalAs(UnmanagedType.Bool)]
   private static extern bool SetForegroundWindow(nint hWnd);
}
