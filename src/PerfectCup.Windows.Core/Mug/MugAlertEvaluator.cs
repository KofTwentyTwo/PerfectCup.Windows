/*
 * Copyright (c) 2026 James Maes
 * SPDX-License-Identifier: MIT
 */

using System.Globalization;
using PerfectCup.Windows.Core.Ember;


namespace PerfectCup.Windows.Core.Mug;

/// <summary>
/// Edge-triggered notification evaluator that raises target-reached and low-battery alerts once per
/// transition without repeating on subsequent telemetry polls.
/// </summary>
public sealed class MugAlertEvaluator
{
   private EmberLiquidState _previousLiquidState = EmberLiquidState.Unknown;



   /// <summary>Clears transition state when disconnecting from a mug.</summary>
   public void Reset()
   {
      _previousLiquidState = EmberLiquidState.Unknown;
   }



   /// <summary>Evaluates the latest telemetry against user notification preferences and returns any new alerts.</summary>
   public IReadOnlyList<MugAlert> Evaluate(
      AppSettings settings,
      string mugName,
      EmberLiquidState liquidState,
      double? targetTempCelsius,
      EmberTemperatureUnit unit,
      EmberBatteryInfo? battery,
      ulong address = 0)
   {
      ArgumentNullException.ThrowIfNull(settings);

      var alerts = new List<MugAlert>();
      string label = string.IsNullOrWhiteSpace(mugName) ? "Ember Mug" : mugName;

      EvaluateTargetReached(settings, label, liquidState, targetTempCelsius, unit, alerts);
      EvaluateLowBattery(settings, label, battery, alerts, address);

      _previousLiquidState = liquidState;
      return alerts;
   }



   /// <summary>Fires once when the mug transitions from active heating or cooling to <see cref="EmberLiquidState.TargetTemperature"/>.</summary>
   private void EvaluateTargetReached(
      AppSettings settings,
      string label,
      EmberLiquidState liquidState,
      double? targetTempCelsius,
      EmberTemperatureUnit unit,
      List<MugAlert> alerts)
   {
      bool enteredTarget = liquidState == EmberLiquidState.TargetTemperature
         && _previousLiquidState is EmberLiquidState.Heating or EmberLiquidState.Cooling;

      if(settings.NotificationsEnabled && settings.NotifyOnTargetReached && enteredTarget)
      {
         string tempText = targetTempCelsius is > 0
            ? EmberProtocolCodec.FormatTemperature(targetTempCelsius.Value, unit, includeDecimal: false)
            : "your target temperature";
         alerts.Add(new MugAlert(
            MugAlertKind.TargetTemperatureReached,
            $"{label} is ready",
            $"Your drink has reached {tempText}."));
      }
   }



   /// <summary>Fires once per discharge cycle when battery drops to or below the configured threshold off the coaster.</summary>
   private static void EvaluateLowBattery(
      AppSettings settings,
      string label,
      EmberBatteryInfo? battery,
      List<MugAlert> alerts,
      ulong address)
   {
      int threshold = settings.LowBatteryAlertThreshold;
      if(threshold <= 0 || battery is not { } info)
      {
         return;
      }

      // A coaster contact, missing sample or reconnect is not evidence of a recharge.
      if(info.Percent > threshold + 2)
      {
         settings.LowBatteryWarnings.Remove(address);
         return;
      }

      if(settings.NotificationsEnabled && !info.OnChargingBase && info.Percent <= threshold && settings.LowBatteryWarnings.Add(address))
      {
         alerts.Add(new MugAlert(
            MugAlertKind.LowBattery,
            $"{label} battery low",
            string.Create(CultureInfo.InvariantCulture, $"Battery is at {info.Percent}%. Place your mug on its charging coaster.")));
      }
   }
}
