/*
 * Copyright (c) 2026 James Maes
 * SPDX-License-Identifier: MIT
 */

using PerfectCup.Windows.Core.Ember;
using PerfectCup.Windows.Core.Mug;


namespace PerfectCup.Windows.Core.Tests;

/// <summary>Unit tests of <see cref="MugAlertEvaluator"/> edge-triggered target and low-battery alerts.</summary>
public class MugAlertEvaluatorTests
{
   /// <summary>Target-reached alert fires once when entering TargetTemperature from Heating or Cooling.</summary>
   [Fact]
   public void TargetReached_FiresOncePerTransition()
   {
      var settings = new AppSettings { NotifyOnTargetReached = true, LowBatteryAlertThreshold = 0 };
      var evaluator = new MugAlertEvaluator();

      Assert.Empty(evaluator.Evaluate(settings, "Desk Mug", EmberLiquidState.Heating, 55.0, EmberTemperatureUnit.Fahrenheit, null));

      IReadOnlyList<MugAlert> reached = evaluator.Evaluate(settings, "Desk Mug", EmberLiquidState.TargetTemperature, 55.0, EmberTemperatureUnit.Fahrenheit, null);
      MugAlert alert = Assert.Single(reached);
      Assert.Equal(MugAlertKind.TargetTemperatureReached, alert.Kind);
      Assert.Contains("131°F", alert.Message, StringComparison.Ordinal);

      // Polling again while still at target does not repeat
      Assert.Empty(evaluator.Evaluate(settings, "Desk Mug", EmberLiquidState.TargetTemperature, 55.0, EmberTemperatureUnit.Fahrenheit, null));

      // Cooling -> TargetTemperature with unnamed mug & 0 target uses fallback phrasing
      Assert.Empty(evaluator.Evaluate(settings, "", EmberLiquidState.Cooling, 0, EmberTemperatureUnit.Celsius, null));
      IReadOnlyList<MugAlert> cooled = evaluator.Evaluate(settings, "", EmberLiquidState.TargetTemperature, 0, EmberTemperatureUnit.Celsius, null);
      Assert.Contains("your target temperature", Assert.Single(cooled).Message, StringComparison.Ordinal);

      // Disabled preference suppresses alert
      settings.NotifyOnTargetReached = false;
      evaluator.Reset();
      Assert.Empty(evaluator.Evaluate(settings, "Desk Mug", EmberLiquidState.Heating, 55.0, EmberTemperatureUnit.Celsius, null));
      Assert.Empty(evaluator.Evaluate(settings, "Desk Mug", EmberLiquidState.TargetTemperature, 55.0, EmberTemperatureUnit.Celsius, null));
   }



   /// <summary>Low-battery alert fires once off the coaster and resets after charging or crossing hysteresis.</summary>
   [Fact]
   public void LowBattery_RespectsThresholdCoasterAndHysteresis()
   {
      var settings = new AppSettings { NotifyOnTargetReached = false, LowBatteryAlertThreshold = 15 };
      var evaluator = new MugAlertEvaluator();

      // Above threshold -> no alert
      Assert.Empty(evaluator.Evaluate(settings, "Desk Mug", EmberLiquidState.Heating, 55.0, EmberTemperatureUnit.Celsius, new EmberBatteryInfo(25, false, null)));

      // At or below threshold while on coaster -> no alert
      Assert.Empty(evaluator.Evaluate(settings, "Desk Mug", EmberLiquidState.Heating, 55.0, EmberTemperatureUnit.Celsius, new EmberBatteryInfo(12, true, null)));

      // Off coaster at 15% -> fires once
      IReadOnlyList<MugAlert> first = evaluator.Evaluate(settings, "Desk Mug", EmberLiquidState.Heating, 55.0, EmberTemperatureUnit.Celsius, new EmberBatteryInfo(15, false, null));
      MugAlert alert = Assert.Single(first);
      Assert.Equal(MugAlertKind.LowBattery, alert.Kind);
      Assert.Contains("15%", alert.Message, StringComparison.Ordinal);

      // Still low -> does not repeat
      Assert.Empty(evaluator.Evaluate(settings, "Desk Mug", EmberLiquidState.Heating, 55.0, EmberTemperatureUnit.Celsius, new EmberBatteryInfo(14, false, null)));

      // Brief coaster contact, missing readings and restarting cannot repeat a warning.
      Assert.Empty(evaluator.Evaluate(settings, "Desk Mug", EmberLiquidState.Heating, 55.0, EmberTemperatureUnit.Celsius, new EmberBatteryInfo(14, true, null)));
      evaluator.Reset();
      Assert.Empty(evaluator.Evaluate(settings, "Desk Mug", EmberLiquidState.Heating, 55.0, EmberTemperatureUnit.Celsius, null));
      var restarted = new MugAlertEvaluator();
      Assert.Empty(restarted.Evaluate(settings, "Desk Mug", EmberLiquidState.Heating, 55.0, EmberTemperatureUnit.Celsius, new EmberBatteryInfo(9, false, null)));
      Assert.Single(restarted.Evaluate(settings, "Other", EmberLiquidState.Heating, 55.0, EmberTemperatureUnit.Celsius, new EmberBatteryInfo(9, false, null), 42));
      Assert.Empty(restarted.Evaluate(settings, "Desk Mug", EmberLiquidState.Heating, 55.0, EmberTemperatureUnit.Celsius, new EmberBatteryInfo(25, true, null)));
      Assert.Single(restarted.Evaluate(settings, "Desk Mug", EmberLiquidState.Heating, 55.0, EmberTemperatureUnit.Celsius, new EmberBatteryInfo(9, false, null)));
      settings.NotificationsEnabled = false;
      settings.NotifyOnTargetReached = true;
      Assert.Empty(restarted.Evaluate(settings, "Third", EmberLiquidState.TargetTemperature, 55.0, EmberTemperatureUnit.Celsius, new EmberBatteryInfo(9, false, null), 80));

      Assert.Throws<ArgumentNullException>(() => evaluator.Evaluate(null!, "Mug", EmberLiquidState.Empty, null, EmberTemperatureUnit.Celsius, null));
   }
}
