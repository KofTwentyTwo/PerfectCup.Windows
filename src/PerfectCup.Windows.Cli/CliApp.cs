/*
 * Copyright (c) 2026 James Maes
 * SPDX-License-Identifier: MIT
 */

using System.Globalization;
using System.Reflection;
using KofTwentyTwo.AppKit;
using KofTwentyTwo.AppKit.Logging;
using PerfectCup.Windows.Bluetooth;


namespace PerfectCup.Windows.Cli;

/// <summary>
/// Scriptable command-line head for PerfectCup. Takes output streams, clock, and transport factory
/// as parameters so tests drive every path in-process at 100% coverage (K22-TEST-10).
/// Exit codes: 0 success, 1 command failed, 2 invalid arguments.
/// </summary>
internal static class CliApp
{
   internal const int Success = 0;
   internal const int Failure = 1;
   internal const int UsageError = 2;



   /// <summary>Parses <paramref name="args"/> and executes the requested Ember mug command.</summary>
   internal static async Task<int> RunAsync(
      string[] args,
      TextWriter output,
      TextWriter error,
      Func<bool, IEmberBluetoothTransport>? transportFactory = null,
      TimeProvider? time = null,
      Func<TimeSpan, Task>? delay = null)
   {
      ArgumentNullException.ThrowIfNull(args);
      ArgumentNullException.ThrowIfNull(output);
      ArgumentNullException.ThrowIfNull(error);

      if(args.Length == 0 || args[0] is "-h" or "--help" or "help")
      {
         output.WriteLine(Usage());
         return args.Length == 0 ? UsageError : Success;
      }

      Func<bool, IEmberBluetoothTransport> factory = transportFactory ?? CreateDefaultTransport;
      TimeProvider effectiveTime = time ?? TimeProvider.System;

      return args[0] switch
      {
         "--version" or "version" => PrintVersion(output),
         "scan" => await ScanAsync(args[1..], output, error, factory, effectiveTime),
         "status" => await StatusAsync(args[1..], output, error, factory, effectiveTime),
         "set-temp" => await SetTempAsync(args[1..], output, error, factory, effectiveTime),
         "heater-off" => await HeaterOffAsync(args[1..], output, error, factory, effectiveTime),
         "set-unit" => await SetUnitAsync(args[1..], output, error, factory, effectiveTime),
         "set-led" => await SetLedAsync(args[1..], output, error, factory, effectiveTime),
         "rename" => await RenameAsync(args[1..], output, error, factory, effectiveTime),
         "sync-clock" => await SyncClockAsync(args[1..], output, error, factory, effectiveTime),
         "battery-history" => await BatteryHistoryAsync(args[1..], output, error, factory, effectiveTime),
         "battery-test" => await BatteryTestAsync(args[1..], output, error, factory, effectiveTime, delay ?? Task.Delay),
         _ => Unknown(args[0], error),
      };
   }



   /// <summary>Returns CLI help text describing all commands and flags.</summary>
   internal static string Usage()
      => $"""
         {AppIdentity.Info.DisplayName} command line

         Usage:
           perfectcup-windows scan [--simulated]                      Discover paired and nearby Ember mugs
           perfectcup-windows status [--json] [--simulated]           Show connected mug telemetry (or JSON)
           perfectcup-windows set-temp <value> [--unit c|f] [--simulated]
                                                                      Set target temperature (49-63 C / 120-145 F)
           perfectcup-windows heater-off [--simulated]                Turn the mug heater off
           perfectcup-windows set-unit <c|f> [--simulated]            Switch mug display unit
           perfectcup-windows set-led <#RRGGBB> [--simulated]         Set mug LED colour
           perfectcup-windows rename <name> [--simulated]             Rename the mug (1-16 ASCII chars)
           perfectcup-windows sync-clock [--simulated]                Sync mug clock and timezone
           perfectcup-windows battery-history [--json] [--simulated]  Show observed heating endurance history
           perfectcup-windows battery-test [--reset] [--simulated]    Monitor a guided calibration until complete (or reset history)
           perfectcup-windows --version                               Print the version and commit
           perfectcup-windows --help                                  Show this help
         """;



   /// <summary>Selects <see cref="SimulatedEmberTransport"/> or the Windows BLE transport.</summary>
   private static IEmberBluetoothTransport CreateDefaultTransport(bool simulated)
      => simulated ? new SimulatedEmberTransport() : new WinRtEmberBluetoothTransport();



   /// <summary>Prints the display name and build version.</summary>
   private static int PrintVersion(TextWriter output)
   {
      output.WriteLine($"{AppIdentity.Info.DisplayName} {BuildVersion.Describe(Assembly.GetExecutingAssembly())}");
      return Success;
   }



   /// <summary>Discovers paired and nearby Ember mugs and prints each one.</summary>
   private static async Task<int> ScanAsync(
      string[] args,
      TextWriter output,
      TextWriter error,
      Func<bool, IEmberBluetoothTransport> factory,
      TimeProvider time)
   {
      if(!TryExtractSimulatedFlag(args, out bool simulated, out List<string> remaining) || remaining.Count > 0)
      {
         error.WriteLine("Usage: perfectcup-windows scan [--simulated]");
         return UsageError;
      }

      await using EmberMugController controller = CreateController(factory(simulated), time);
      if(!await ScanForMugsAsync(controller, error))
      {
         return Failure;
      }

      if(controller.DiscoveredMugs.Count == 0)
      {
         output.WriteLine("No Ember mugs found.");
         return Success;
      }

      foreach(DiscoveredMug mug in controller.DiscoveredMugs)
      {
         output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{mug.DisplayLabel} | {mug.ModelInfo.DisplayName} | RSSI {mug.Rssi} dBm | Paired: {mug.IsPaired}"));
      }

      return Success;
   }



   /// <summary>Connects to the first available Ember mug and prints status or redacted debug JSON.</summary>
   private static async Task<int> StatusAsync(
      string[] args,
      TextWriter output,
      TextWriter error,
      Func<bool, IEmberBluetoothTransport> factory,
      TimeProvider time)
   {
      bool asJson = false;
      bool simulated = false;
      foreach(string arg in args)
      {
         if(string.Equals(arg, "--json", StringComparison.Ordinal))
         {
            asJson = true;
         }
         else if(string.Equals(arg, "--simulated", StringComparison.Ordinal))
         {
            simulated = true;
         }
         else
         {
            error.WriteLine($"Unexpected argument '{arg}'. Usage: perfectcup-windows status [--json] [--simulated]");
            return UsageError;
         }
      }

      await using EmberMugController controller = CreateController(factory(simulated), time);
      if(!await ConnectFirstAvailableAsync(controller, error))
      {
         return Failure;
      }

      if(asJson)
      {
         output.WriteLine(controller.BuildDebugJson());
      }
      else
      {
         output.WriteLine($"{controller.ConsistentMugName} ({controller.ModelInfo.DisplayName})");
         output.WriteLine($"Current: {controller.CurrentTempDisplay} | Target: {controller.TargetTempDisplay} | Heater: {controller.HeaterStatusDisplay} | Liquid: {controller.LiquidSummaryDisplay}");
         output.WriteLine($"Battery charge: {controller.BatteryChargeDisplay} ({controller.BatteryCoasterDisplay}) | {controller.BatteryTemperatureDisplay} | Battery health: {controller.BatteryHealthStatus}");
         output.WriteLine($"Endurance: {controller.BatteryEndurance.HeadlineDisplay} | LED: {controller.LedColor.ToHex()} | Firmware: {controller.FirmwareDisplay}");
      }

      await controller.DisconnectAsync();
      return Success;
   }



   /// <summary>Sets the mug's target temperature in Celsius or Fahrenheit.</summary>
   private static async Task<int> SetTempAsync(
      string[] args,
      TextWriter output,
      TextWriter error,
      Func<bool, IEmberBluetoothTransport> factory,
      TimeProvider time)
   {
      if(!TryParseSetTempArgs(args, out double celsius, out bool simulated, out string? parseError))
      {
         error.WriteLine(parseError);
         return UsageError;
      }

      if(celsius is not (>= TemperaturePreset.MinCelsius and <= TemperaturePreset.MaxCelsius))
      {
         error.WriteLine($"Target temperature must be between {TemperaturePreset.MinCelsius} and {TemperaturePreset.MaxCelsius} °C (120 to 145 °F).");
         return Failure;
      }

      await using EmberMugController controller = CreateController(factory(simulated), time);
      if(!await ConnectFirstAvailableAsync(controller, error))
      {
         return Failure;
      }

      await controller.SetTargetTemperatureCelsiusAsync(celsius);
      return await FinishWriteAsync(controller, output, error);
   }



   /// <summary>Turns the mug heater off.</summary>
   private static async Task<int> HeaterOffAsync(
      string[] args,
      TextWriter output,
      TextWriter error,
      Func<bool, IEmberBluetoothTransport> factory,
      TimeProvider time)
   {
      if(!TryExtractSimulatedFlag(args, out bool simulated, out List<string> remaining) || remaining.Count > 0)
      {
         error.WriteLine("Usage: perfectcup-windows heater-off [--simulated]");
         return UsageError;
      }

      await using EmberMugController controller = CreateController(factory(simulated), time);
      if(!await ConnectFirstAvailableAsync(controller, error))
      {
         return Failure;
      }

      await controller.SetTargetTemperatureCelsiusAsync(0);
      return await FinishWriteAsync(controller, output, error);
   }



   /// <summary>Switches the mug's temperature display unit.</summary>
   private static async Task<int> SetUnitAsync(
      string[] args,
      TextWriter output,
      TextWriter error,
      Func<bool, IEmberBluetoothTransport> factory,
      TimeProvider time)
   {
      if(!TryExtractSimulatedFlag(args, out bool simulated, out List<string> remaining) || remaining.Count != 1)
      {
         error.WriteLine("Usage: perfectcup-windows set-unit <c|f> [--simulated]");
         return UsageError;
      }

      EmberTemperatureUnit? unit = remaining[0].ToUpperInvariant() switch
      {
         "C" or "CELSIUS" => EmberTemperatureUnit.Celsius,
         "F" or "FAHRENHEIT" => EmberTemperatureUnit.Fahrenheit,
         _ => null,
      };
      if(unit is null)
      {
         error.WriteLine("Unit must be 'c' or 'f'.");
         return UsageError;
      }

      await using EmberMugController controller = CreateController(factory(simulated), time);
      if(!await ConnectFirstAvailableAsync(controller, error))
      {
         return Failure;
      }

      await controller.SetTemperatureUnitAsync(unit.Value);
      return await FinishWriteAsync(controller, output, error);
   }



   /// <summary>Sets the mug's LED RGBA colour.</summary>
   private static async Task<int> SetLedAsync(
      string[] args,
      TextWriter output,
      TextWriter error,
      Func<bool, IEmberBluetoothTransport> factory,
      TimeProvider time)
   {
      if(!TryExtractSimulatedFlag(args, out bool simulated, out List<string> remaining) || remaining.Count != 1)
      {
         error.WriteLine("Usage: perfectcup-windows set-led <#RRGGBB> [--simulated]");
         return UsageError;
      }

      if(!EmberLedColor.TryParseHex(remaining[0], out EmberLedColor color))
      {
         error.WriteLine($"Invalid hex colour '{remaining[0]}'. Expected #RRGGBB or #RRGGBBAA.");
         return UsageError;
      }

      await using EmberMugController controller = CreateController(factory(simulated), time);
      if(!await ConnectFirstAvailableAsync(controller, error))
      {
         return Failure;
      }

      await controller.SetLedColorAsync(color);
      return await FinishWriteAsync(controller, output, error);
   }



   /// <summary>Renames the mug after validating the 1..16 character ASCII allowlist.</summary>
   private static async Task<int> RenameAsync(
      string[] args,
      TextWriter output,
      TextWriter error,
      Func<bool, IEmberBluetoothTransport> factory,
      TimeProvider time)
   {
      if(!TryExtractSimulatedFlag(args, out bool simulated, out List<string> remaining) || remaining.Count != 1)
      {
         error.WriteLine("Usage: perfectcup-windows rename <name> [--simulated]");
         return UsageError;
      }

      if(!EmberProtocolCodec.IsValidMugName(remaining[0]))
      {
         error.WriteLine("Mug name must be 1 to 16 allowed ASCII characters.");
         return Failure;
      }

      await using EmberMugController controller = CreateController(factory(simulated), time);
      if(!await ConnectFirstAvailableAsync(controller, error))
      {
         return Failure;
      }

      await controller.SetMugNameAsync(remaining[0]);
      return await FinishWriteAsync(controller, output, error);
   }



   /// <summary>Synchronizes the mug clock and timezone with the host PC.</summary>
   private static async Task<int> SyncClockAsync(
      string[] args,
      TextWriter output,
      TextWriter error,
      Func<bool, IEmberBluetoothTransport> factory,
      TimeProvider time)
   {
      if(!TryExtractSimulatedFlag(args, out bool simulated, out List<string> remaining) || remaining.Count > 0)
      {
         error.WriteLine("Usage: perfectcup-windows sync-clock [--simulated]");
         return UsageError;
      }

      await using EmberMugController controller = CreateController(factory(simulated), time);
      if(!await ConnectFirstAvailableAsync(controller, error))
      {
         return Failure;
      }

      await controller.SyncDateTimeAsync();
      return await FinishWriteAsync(controller, output, error);
   }



   /// <summary>Prints persisted heating endurance history and baseline summary for the connected mug.</summary>
   private static async Task<int> BatteryHistoryAsync(
      string[] args,
      TextWriter output,
      TextWriter error,
      Func<bool, IEmberBluetoothTransport> factory,
      TimeProvider time)
   {
      bool asJson = false;
      bool simulated = false;
      foreach(string arg in args)
      {
         if(string.Equals(arg, "--json", StringComparison.Ordinal))
         {
            asJson = true;
         }
         else if(string.Equals(arg, "--simulated", StringComparison.Ordinal))
         {
            simulated = true;
         }
         else
         {
            error.WriteLine($"Unexpected argument '{arg}'. Usage: perfectcup-windows battery-history [--json] [--simulated]");
            return UsageError;
         }
      }

      await using EmberMugController controller = CreateController(factory(simulated), time);
      if(!await ConnectFirstAvailableAsync(controller, error))
      {
         return Failure;
      }

      if(asJson)
      {
         output.WriteLine(controller.BuildDebugJson());
      }
      else
      {
         BatteryEnduranceSummary summary = controller.BatteryEndurance;
         output.WriteLine($"{controller.ConsistentMugName} — Battery Health & Endurance");
         output.WriteLine($"Battery charge: {controller.BatteryChargeDisplay} ({controller.BatteryCoasterDisplay}) | {controller.BatteryTemperatureDisplay}");
         output.WriteLine($"Hardware battery health: {summary.HardwareHealthStatus}");
         output.WriteLine($"Observed endurance: {summary.HeadlineDisplay}");
         output.WriteLine(summary.DetailDisplay);
      }

      await controller.DisconnectAsync();
      return Success;
   }



   /// <summary>Arms a Guided Battery Endurance Calibration run or resets stored endurance history for the mug.</summary>
   private static async Task<int> BatteryTestAsync(
      string[] args,
      TextWriter output,
      TextWriter error,
      Func<bool, IEmberBluetoothTransport> factory,
      TimeProvider time,
      Func<TimeSpan, Task> delay)
   {
      bool reset = false;
      bool simulated = false;
      foreach(string arg in args)
      {
         if(string.Equals(arg, "--reset", StringComparison.Ordinal))
         {
            reset = true;
         }
         else if(string.Equals(arg, "--simulated", StringComparison.Ordinal))
         {
            simulated = true;
         }
         else
         {
            error.WriteLine($"Unexpected argument '{arg}'. Usage: perfectcup-windows battery-test [--reset] [--simulated]");
            return UsageError;
         }
      }

      await using EmberMugController controller = CreateController(factory(simulated), time);
      if(!await ConnectFirstAvailableAsync(controller, error))
      {
         return Failure;
      }

      if(reset)
      {
         bool saved = controller.ResetBatteryEnduranceHistory();
         (saved ? output : error).WriteLine(controller.StatusMessage);
         return saved ? Success : Failure;
      }

      if(!await controller.StartGuidedCalibrationAsync())
      {
         error.WriteLine(controller.StatusMessage);
         return Failure;
      }

      output.WriteLine(controller.GuidedCalibrationMessage);
      if(simulated)
      {
         return Success;
      }

      while(controller.GuidedCalibrationState is GuidedCalibrationState.WaitingForPrep or GuidedCalibrationState.Running)
      {
         await delay(TimeSpan.FromSeconds(15));
         await controller.RefreshAllCharacteristicsAsync();
         if(!controller.IsConnected || !controller.LastBatteryReadSucceeded)
         {
            error.WriteLine("Lost battery telemetry during calibration.");
            return Failure;
         }

         output.WriteLine(controller.GuidedCalibrationMessage);
      }

      return controller.GuidedCalibrationState == GuidedCalibrationState.Completed ? Success : Failure;
   }



   /// <summary>Propagates the write outcome before disconnect clears the status.</summary>
   private static async Task<int> FinishWriteAsync(EmberMugController controller, TextWriter output, TextWriter error)
   {
      bool success = controller.LastWriteSucceeded;
      (success ? output : error).WriteLine(controller.StatusMessage);
      await controller.DisconnectAsync();
      return success ? Success : Failure;
   }



   /// <summary>Collects a bounded scan and preserves adapter failures.</summary>
   private static async Task<bool> ScanForMugsAsync(EmberMugController controller, TextWriter error)
   {
      await controller.StartScanAsync();
      if(!controller.IsScanning)
      {
         error.WriteLine(controller.StatusMessage);
         return false;
      }

      await controller.StopScanAsync();
      return true;
   }



   /// <summary>Parses set-temp positional value and optional --unit and --simulated flags.</summary>
   private static bool TryParseSetTempArgs(string[] args, out double celsius, out bool simulated, out string? error)
   {
      celsius = 0;
      simulated = false;
      error = null;
      string? valueArg = null;
      bool fahrenheit = false;

      for(int index = 0; index < args.Length; index++)
      {
         if(string.Equals(args[index], "--simulated", StringComparison.Ordinal))
         {
            simulated = true;
         }
         else if(string.Equals(args[index], "--unit", StringComparison.Ordinal) && index + 1 < args.Length)
         {
            string unitArg = args[++index];
            if(string.Equals(unitArg, "f", StringComparison.OrdinalIgnoreCase))
            {
               fahrenheit = true;
            }
            else if(!string.Equals(unitArg, "c", StringComparison.OrdinalIgnoreCase))
            {
               error = "Unit must be 'c' or 'f'.";
               return false;
            }
         }
         else if(valueArg is null && !args[index].StartsWith("--", StringComparison.Ordinal))
         {
            valueArg = args[index];
         }
         else
         {
            error = $"Unexpected argument '{args[index]}'. Usage: perfectcup-windows set-temp <value> [--unit c|f] [--simulated]";
            return false;
         }
      }

      if(valueArg is null || !double.TryParse(valueArg, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) || !double.IsFinite(parsed))
      {
         error = "Usage: perfectcup-windows set-temp <value> [--unit c|f] [--simulated]";
         return false;
      }

      celsius = fahrenheit && parsed is >= 120 and <= 145
         ? MugDashboardState.DisplayValueToTargetCelsius(parsed, EmberTemperatureUnit.Fahrenheit)
         : fahrenheit ? double.NaN : parsed;
      return true;
   }



   /// <summary>Separates the optional --simulated switch from positional arguments.</summary>
   private static bool TryExtractSimulatedFlag(string[] args, out bool simulated, out List<string> remaining)
   {
      simulated = false;
      remaining = [];
      foreach(string arg in args)
      {
         if(string.Equals(arg, "--simulated", StringComparison.Ordinal))
         {
            simulated = true;
         }
         else if(arg.StartsWith("--", StringComparison.Ordinal))
         {
            return false;
         }
         else
         {
            remaining.Add(arg);
         }
      }

      return true;
   }



   /// <summary>Creates a headless <see cref="EmberMugController"/> using a quiet null log.</summary>
   private static EmberMugController CreateController(IEmberBluetoothTransport transport, TimeProvider time)
      => new(transport, AppIdentity.SettingsStore.Load(), AppIdentity.SettingsStore, new NullActivityLog(), time);



   /// <summary>Discovers paired/nearby mugs and connects to the first available mug.</summary>
   private static async Task<bool> ConnectFirstAvailableAsync(EmberMugController controller, TextWriter error)
   {
      await controller.LoadPairedDevicesAsync();
      if(controller.DiscoveredMugs.Count == 0)
      {
         if(!await ScanForMugsAsync(controller, error))
         {
            return false;
         }
      }

      if(controller.DiscoveredMugs.Count == 0)
      {
         error.WriteLine("No Ember mug found. Ensure your mug is powered on and paired, or pass --simulated.");
         return false;
      }

      await controller.ConnectAsync(controller.DiscoveredMugs[0].BluetoothAddress);
      if(!controller.IsConnected)
      {
         error.WriteLine(controller.StatusMessage);
         return false;
      }

      return true;
   }



   /// <summary>Reports an unrecognized command.</summary>
   private static int Unknown(string command, TextWriter error)
   {
      error.WriteLine($"Unknown command '{command}'. Run 'perfectcup-windows --help'.");
      return UsageError;
   }



   /// <summary>No-op activity log keeping CLI execution clean of file side effects.</summary>
   internal sealed class NullActivityLog : IActivityLog
   {
      public string LogDirectory => "";

      public string CurrentLogFilePath => "";

      public void Info(string message)
      {
      }

      public void Warning(string message)
      {
      }

      public void Error(string message, Exception? exception = null)
      {
      }
   }
}
