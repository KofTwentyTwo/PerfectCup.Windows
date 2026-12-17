/*
 * Copyright (c) 2026 James Maes
 * SPDX-License-Identifier: MIT
 */

using KofTwentyTwo.AppKit.Settings;


namespace PerfectCup.Windows.Core;

/// <summary>
/// The app's preferences: AppKit's shell settings (theme, splash, update checks) plus
/// PerfectCup's Bluetooth, tray, startup, notification, polling, and temperature-preset settings.
/// </summary>
public sealed class AppSettings : ShellSettings
{
   /// <summary>Minimum polling interval in seconds.</summary>
   public const int MinPollIntervalSeconds = 5;

   /// <summary>Maximum polling interval in seconds.</summary>
   public const int MaxPollIntervalSeconds = 300;

   /// <summary>Allowed low-battery toast notification thresholds (0 disables the alert).</summary>
   public static IReadOnlyList<int> AllowedLowBatteryThresholds { get; } = [0, 5, 10, 15, 20];



   /// <summary>Bluetooth address of the last connected mug (0 when unset).</summary>
   public ulong LastDeviceAddress { get; set; }

   /// <summary>Display name of the last connected mug.</summary>
   public string LastDeviceName { get; set; } = "";

   /// <summary>Last known GATT names indexed by Bluetooth address.</summary>
   public IDictionary<ulong, string> MugNames { get; set; } = new Dictionary<ulong, string>();

   /// <summary>Whether the app should automatically connect to nearby Windows-paired mugs.</summary>
   public bool AutoReconnect { get; set; } = true;

   /// <summary>Keep other paired mugs connected while controlling one at a time.</summary>
   public bool ConnectMultipleMugs { get; set; }

   /// <summary>Whether closing the debug window hides it to the system tray instead of exiting.</summary>
   public bool CloseToTray { get; set; } = true;

   /// <summary>Whether PerfectCup starts minimized to the system tray when signing in to Windows.</summary>
   public bool StartWithWindows { get; set; }

   /// <summary>Master switch for mug notifications.</summary>
   public bool NotificationsEnabled { get; set; } = true;

   /// <summary>Windows-paired addresses already warned during the current low charge.</summary>
   public ISet<ulong> LowBatteryWarnings { get; set; } = new HashSet<ulong>();

   /// <summary>Whether to raise a Windows toast notification when the drink reaches target temperature.</summary>
   public bool NotifyOnTargetReached { get; set; } = true;

   /// <summary>Battery percentage threshold for low-battery notifications (0 = Off, 5, 10, 15, or 20).</summary>
   public int LowBatteryAlertThreshold { get; set; } = 15;

   /// <summary>How often to refresh mug telemetry while connected, in seconds.</summary>
   public int PollIntervalSeconds { get; set; } = 15;

   /// <summary>Named temperature presets shown in the tray flyout and debug window.</summary>
   public IList<TemperaturePreset> Presets { get; set; } = CreateDefaultPresets();



   /// <summary>Creates the standard Latte / Coffee / Tea presets.</summary>
   public static IList<TemperaturePreset> CreateDefaultPresets() =>
   [
      new() { Name = "Latte", TemperatureCelsius = 52.0 },
      new() { Name = "Coffee", TemperatureCelsius = 55.0 },
      new() { Name = "Tea", TemperatureCelsius = 60.0 },
   ];



   /// <summary>Repairs shell settings and normalizes PerfectCup's own values.</summary>
   public override void Sanitize()
   {
      base.Sanitize();
      LastDeviceName ??= "";
      MugNames ??= new Dictionary<ulong, string>();
      LowBatteryWarnings ??= new HashSet<ulong>();
      PollIntervalSeconds = Math.Clamp(PollIntervalSeconds, MinPollIntervalSeconds, MaxPollIntervalSeconds);
      if(!AllowedLowBatteryThresholds.Contains(LowBatteryAlertThreshold))
      {
         LowBatteryAlertThreshold = 15;
      }

      Presets = Presets?.OfType<TemperaturePreset>().ToList() ?? [];
      if(Presets.Count == 0)
      {
         Presets = CreateDefaultPresets();
      }
      else
      {
         foreach(TemperaturePreset preset in Presets)
         {
            preset.Sanitize();
         }
      }
   }
}
