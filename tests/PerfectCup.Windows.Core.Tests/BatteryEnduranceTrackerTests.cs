/*
 * Copyright (c) 2026 James Maes
 * SPDX-License-Identifier: MIT
 */

using PerfectCup.Windows.Core.Ember;
using PerfectCup.Windows.Core.Mug;


namespace PerfectCup.Windows.Core.Tests;

/// <summary>Unit tests for the hybrid battery endurance store, tracker, guided calibration, and passive observer.</summary>
public sealed class BatteryEnduranceTrackerTests : IDisposable
{
   private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "pcw-endurance-" + Guid.NewGuid().ToString("N"));



   /// <inheritdoc/>
   public void Dispose()
   {
      if(Directory.Exists(_tempDir))
      {
         Directory.Delete(_tempDir, recursive: true);
      }
   }



   /// <summary>Store returns an empty document when missing or corrupt, and round-trips sanitized trials atomically.</summary>
   [Fact]
   public void Store_HandlesMissingCorruptAndValidFiles()
   {
      string path = Path.Combine(_tempDir, "nested", "battery-endurance.json");
      var store = new BatteryEnduranceStore(path);
      Assert.Equal(path, store.FilePath);
      Assert.Empty(store.Load().Trials);

      Directory.CreateDirectory(Path.GetDirectoryName(path)!);
      File.WriteAllText(path, "{ invalid json");
      Assert.Empty(store.Load().Trials);

      var data = new BatteryEnduranceStoreData
      {
         SchemaVersion = 99,
         Trials =
         [
            null!,
            new BatteryEnduranceTrial { MugKey = "", DurationMinutes = 50 },
            new BatteryEnduranceTrial
            {
               MugKey = "AA:BB:CC:DD:EE:FF",
               MugName = null!,
               DurationMinutes = 68.5,
               TargetTempCelsius = 999,
               StartBatteryPercent = 120,
               EndBatteryPercent = -5,
               PeakBatteryTempCelsius = 150,
            },
            new BatteryEnduranceTrial
            {
               MugKey = "AA:BB:CC:DD:EE:FF",
               MugName = "White",
               DurationMinutes = double.NaN,
               TargetTempCelsius = double.NaN,
               PeakBatteryTempCelsius = 41.2,
            },
         ],
      };

      Assert.True(store.Save(data));
      BatteryEnduranceStoreData reloaded = store.Load();
      Assert.Equal(1, reloaded.SchemaVersion);
      BatteryEnduranceTrial single = Assert.Single(reloaded.Trials);
      Assert.Equal("AA:BB:CC:DD:EE:FF", single.MugKey);
      Assert.Equal("", single.MugName);
      Assert.Equal(TemperaturePreset.MaxCelsius, single.TargetTempCelsius);
      Assert.Equal(100, single.StartBatteryPercent);
      Assert.Equal(0, single.EndBatteryPercent);
      Assert.Null(single.PeakBatteryTempCelsius);
   }



   /// <summary>Store trims beyond MaxStoredTrials and handles I/O save failures without throwing.</summary>
   [Fact]
   public void Store_TrimsHistoryAndHandlesSaveFailure()
   {
      string path = Path.Combine(_tempDir, "trim", "battery-endurance.json");
      var store = new BatteryEnduranceStore(path);
      var huge = new BatteryEnduranceStoreData();
      for(int index = 0; index < BatteryEnduranceStoreData.MaxStoredTrials + 5; index++)
      {
         huge.Trials.Add(new BatteryEnduranceTrial { MugKey = "MUG1", DurationMinutes = 60 + index });
      }

      Assert.True(store.Save(huge));
      Assert.Equal(BatteryEnduranceStoreData.MaxStoredTrials, store.Load().Trials.Count);

      var badStore = new BatteryEnduranceStore(_tempDir);
      Assert.False(badStore.Save(new BatteryEnduranceStoreData()));
   }



   /// <summary>Guided calibration enforces prep preconditions, tracks running progress, and records verified completion.</summary>
   [Fact]
   public void GuidedCalibration_PrepRunAndCompletion()
   {
      BatteryEnduranceTracker tracker = CreateTracker();
      DateTimeOffset start = new(2026, 12, 13, 10, 0, 0, TimeSpan.Zero);
      string mugKey = "AA:BB:CC:DD:EE:01";

      Assert.Empty(tracker.GetTrials(""));
      Assert.Null(tracker.Observe("", "White", start, 55, 57.2, EmberLiquidState.Heating, new EmberBatteryInfo(95, false, 38)));
      Assert.Null(tracker.Observe(mugKey, "White", start, 55, 57.2, EmberLiquidState.Heating, null));

      tracker.StartGuidedCalibration(mugKey, "White");
      Assert.Equal(GuidedCalibrationState.WaitingForPrep, tracker.GuidedState);

      // Prep checks: on coaster, low battery, empty, heater off.
      Assert.Null(tracker.Observe(mugKey, "White", start, 55, 57.2, EmberLiquidState.Heating, new EmberBatteryInfo(100, true, 35)));
      Assert.Contains("lift mug off coaster", tracker.GuidedStatusMessage, StringComparison.OrdinalIgnoreCase);

      Assert.Null(tracker.Observe(mugKey, "White", start.AddMinutes(1), 55, 57.2, EmberLiquidState.Heating, new EmberBatteryInfo(80, false, 35)));
      Assert.Contains("charge to at least 90%", tracker.GuidedStatusMessage, StringComparison.OrdinalIgnoreCase);

      Assert.Null(tracker.Observe(mugKey, "White", start.AddMinutes(2), 55, 57.2, EmberLiquidState.Empty, new EmberBatteryInfo(96, false, 35)));
      Assert.Contains("fill the mug", tracker.GuidedStatusMessage, StringComparison.OrdinalIgnoreCase);

      Assert.Null(tracker.Observe(mugKey, "White", start.AddMinutes(3), 55, 0, EmberLiquidState.Heating, new EmberBatteryInfo(96, false, 35)));
      Assert.Contains("heater is off", tracker.GuidedStatusMessage, StringComparison.OrdinalIgnoreCase);

      // All prep met -> starts running.
      Assert.Null(tracker.Observe(mugKey, "White", start.AddMinutes(4), 55, 57.2, EmberLiquidState.Heating, new EmberBatteryInfo(96, false, 36)));
      Assert.Equal(GuidedCalibrationState.Running, tracker.GuidedState);
      Assert.True(tracker.IsRecordingSession);

      // Mid-run observation updates peak battery temp and progress message.
      Assert.Null(tracker.Observe(mugKey, "White", start.AddMinutes(8), 57.0, 57.2, EmberLiquidState.TargetTemperature, new EmberBatteryInfo(60, false, 41.5)));
      Assert.Contains("Calibration running", tracker.GuidedStatusMessage, StringComparison.Ordinal);

      // Reaches 5% cutoff -> completes and persists trial.
      BatteryEnduranceTrial? completed = tracker.Observe(mugKey, "White", start.AddMinutes(12), 56.8, 57.2, EmberLiquidState.TargetTemperature, new EmberBatteryInfo(5, false, 40.0));
      Assert.NotNull(completed);
      Assert.Equal(BatteryEnduranceTrialKind.GuidedCalibration, completed.Kind);
      Assert.Equal(8.0, completed.DurationMinutes);
      Assert.Equal(41.5, completed.PeakBatteryTempCelsius);
      Assert.Equal(GuidedCalibrationState.Completed, tracker.GuidedState);
      Assert.False(tracker.IsRecordingSession);
   }



   /// <summary>Guided calibration invalidates cleanly on coaster docking, emptying, cold refill, stale gap, early heater off, disconnect, mug switch, or cancel.</summary>
   [Fact]
   public void GuidedCalibration_InvalidationAndCancellationPaths()
   {
      DateTimeOffset t0 = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);
      string mug = "AA:BB:CC:DD:EE:02";

      // 1. Coaster docking
      BatteryEnduranceTracker tracker = StartRunningGuided(mug, t0);
      Assert.Null(tracker.Observe(mug, "White", t0.AddMinutes(2), 57, 57.2, EmberLiquidState.TargetTemperature, new EmberBatteryInfo(90, true, null)));
      Assert.Equal(GuidedCalibrationState.Invalidated, tracker.GuidedState);

      // 2. Empty mug
      tracker = StartRunningGuided(mug, t0);
      Assert.Null(tracker.Observe(mug, "White", t0.AddMinutes(2), 57, 57.2, EmberLiquidState.Empty, new EmberBatteryInfo(90, false, null)));
      Assert.Equal(GuidedCalibrationState.Invalidated, tracker.GuidedState);

      // 3. Cold refill (temp drops >= 4C without battery drop)
      tracker = StartRunningGuided(mug, t0);
      Assert.Null(tracker.Observe(mug, "White", t0.AddMinutes(2), 50, 57.2, EmberLiquidState.Heating, new EmberBatteryInfo(96, false, null)));
      Assert.Equal(GuidedCalibrationState.Invalidated, tracker.GuidedState);

      // 4. Stale telemetry gap (> 5 min)
      tracker = StartRunningGuided(mug, t0);
      Assert.Null(tracker.Observe(mug, "White", t0.AddMinutes(10), 57, 57.2, EmberLiquidState.TargetTemperature, new EmberBatteryInfo(80, false, null)));
      Assert.Equal(GuidedCalibrationState.Invalidated, tracker.GuidedState);

      // 5. Early heater off above 15%
      tracker = StartRunningGuided(mug, t0);
      Assert.Null(tracker.Observe(mug, "White", t0.AddMinutes(2), 57, 0, EmberLiquidState.Cooling, new EmberBatteryInfo(85, false, null)));
      Assert.Equal(GuidedCalibrationState.Invalidated, tracker.GuidedState);

      // 6. Switched mug
      tracker = StartRunningGuided(mug, t0);
      Assert.Null(tracker.Observe("OTHER-MUG", "Black", t0.AddMinutes(2), 57, 57.2, EmberLiquidState.TargetTemperature, new EmberBatteryInfo(85, false, null)));
      Assert.Equal(GuidedCalibrationState.Invalidated, tracker.GuidedState);

      // 7. Disconnect
      tracker = StartRunningGuided(mug, t0);
      tracker.HandleDisconnect();
      Assert.Equal(GuidedCalibrationState.Invalidated, tracker.GuidedState);

      // 8. Cancel
      tracker = StartRunningGuided(mug, t0);
      tracker.CancelGuidedCalibration();
      Assert.Equal(GuidedCalibrationState.Cancelled, tracker.GuidedState);
   }



   /// <summary>Passive observer records qualifying uninterrupted runs and ignores short or interrupted sessions.</summary>
   [Fact]
   public void PassiveObserver_RecordsQualifyingRunsAndIgnoresShortOnes()
   {
      BatteryEnduranceTracker tracker = CreateTracker();
      DateTimeOffset t0 = new(2026, 12, 13, 14, 0, 0, TimeSpan.Zero);
      string mug = "AA:BB:CC:DD:EE:03";

      // Start passive session at 95% off coaster.
      Assert.Null(tracker.Observe(mug, "", t0, 55, 55, EmberLiquidState.TargetTemperature, new EmberBatteryInfo(95, false, null)));
      Assert.True(tracker.IsRecordingSession);

      // Short heater-off (< 10 min) is discarded without recording.
      Assert.Null(tracker.Observe(mug, "", t0.AddMinutes(3), 55, 0, EmberLiquidState.Cooling, new EmberBatteryInfo(90, false, null)));
      Assert.False(tracker.IsRecordingSession);
      Assert.Empty(tracker.GetTrials(mug));

      // Qualifying passive run completing at <= 15% battery after >= 10 min and >= 25% drain.
      DateTimeOffset t1 = t0.AddMinutes(10);
      Assert.Null(tracker.Observe(mug, "White", t1, 55, 55, EmberLiquidState.TargetTemperature, new EmberBatteryInfo(95, false, 37)));
      Assert.Null(tracker.Observe(mug, "White", t1.AddMinutes(4), 55, 55, EmberLiquidState.TargetTemperature, new EmberBatteryInfo(70, false, 39)));
      Assert.Null(tracker.Observe(mug, "White", t1.AddMinutes(8), 55, 55, EmberLiquidState.TargetTemperature, new EmberBatteryInfo(40, false, 40)));
      BatteryEnduranceTrial? passive1 = tracker.Observe(mug, "White", t1.AddMinutes(12), 55, 55, EmberLiquidState.TargetTemperature, new EmberBatteryInfo(15, false, 41));
      Assert.NotNull(passive1);
      Assert.Equal(BatteryEnduranceTrialKind.PassiveObserved, passive1.Kind);

      // Qualifying passive run completing when heater turns off after >= 25% drain and >= 10 min.
      DateTimeOffset t2 = t1.AddMinutes(20);
      Assert.Null(tracker.Observe(mug, "White", t2, 55, 55, EmberLiquidState.TargetTemperature, new EmberBatteryInfo(92, false, null)));
      Assert.Null(tracker.Observe(mug, "White", t2.AddMinutes(4), 55, 55, EmberLiquidState.TargetTemperature, new EmberBatteryInfo(75, false, null)));
      Assert.Null(tracker.Observe(mug, "White", t2.AddMinutes(8), 55, 55, EmberLiquidState.TargetTemperature, new EmberBatteryInfo(60, false, null)));
      BatteryEnduranceTrial? passive2 = tracker.Observe(mug, "White", t2.AddMinutes(12), 55, 0, EmberLiquidState.WarmNoTempControl, new EmberBatteryInfo(50, false, null));
      Assert.NotNull(passive2);
      Assert.Equal(2, tracker.GetTrials(mug).Count);
   }



   /// <summary>Summary reports collecting baseline before 3 trials, then median baseline, index, delta, and reset.</summary>
   [Fact]
   public void BuildSummary_ComputesBaselineIndexDeltaAndReset()
   {
      BatteryEnduranceTracker tracker = CreateTracker();
      string mug = "AA:BB:CC:DD:EE:04";

      BatteryEnduranceSummary empty = tracker.BuildSummary(mug);
      Assert.Equal(BatteryEnduranceTracker.HardwareHealthNotReported, empty.HardwareHealthStatus);
      Assert.Null(empty.BaselineMinutes);
      Assert.Contains("0/3", empty.HeadlineDisplay, StringComparison.Ordinal);

      Assert.False(tracker.RecordTrial(new BatteryEnduranceTrial { MugKey = "", DurationMinutes = 50 }));

      Assert.True(tracker.RecordTrial(new BatteryEnduranceTrial { MugKey = mug, Kind = BatteryEnduranceTrialKind.PassiveObserved, DurationMinutes = 70 }));
      Assert.True(tracker.RecordTrial(new BatteryEnduranceTrial { MugKey = mug, Kind = BatteryEnduranceTrialKind.PassiveObserved, DurationMinutes = 80 }));
      BatteryEnduranceSummary two = tracker.BuildSummary(mug);
      Assert.Contains("2/3", two.HeadlineDisplay, StringComparison.Ordinal);
      Assert.Null(two.BaselineMinutes);

      // Third trial establishes baseline (median of 70, 80, 75 = 75); latest = 75 -> at baseline.
      Assert.True(tracker.RecordTrial(new BatteryEnduranceTrial { MugKey = mug, Kind = BatteryEnduranceTrialKind.PassiveObserved, DurationMinutes = 75 }));
      BatteryEnduranceSummary three = tracker.BuildSummary(mug);
      Assert.Equal(75.0, three.BaselineMinutes);
      Assert.Equal(100, three.EnduranceIndexPercent);
      Assert.Contains("at baseline", three.DetailDisplay, StringComparison.Ordinal);

      // Shorter latest run -> negative delta.
      Assert.True(tracker.RecordTrial(new BatteryEnduranceTrial { MugKey = mug, Kind = BatteryEnduranceTrialKind.GuidedCalibration, DurationMinutes = 60 }));
      BatteryEnduranceSummary shorter = tracker.BuildSummary(mug);
      Assert.Equal(80, shorter.EnduranceIndexPercent);
      Assert.Contains("-20% vs. baseline", shorter.DetailDisplay, StringComparison.Ordinal);

      // Add two more calibrated runs so calibrated baseline is preferred (median of 60, 64, 68 = 64), latest 72 -> positive delta.
      Assert.True(tracker.RecordTrial(new BatteryEnduranceTrial { MugKey = mug, Kind = BatteryEnduranceTrialKind.GuidedCalibration, DurationMinutes = 64 }));
      Assert.True(tracker.RecordTrial(new BatteryEnduranceTrial { MugKey = mug, Kind = BatteryEnduranceTrialKind.GuidedCalibration, DurationMinutes = 68 }));
      Assert.True(tracker.RecordTrial(new BatteryEnduranceTrial { MugKey = mug, Kind = BatteryEnduranceTrialKind.PassiveObserved, DurationMinutes = 72 }));
      BatteryEnduranceSummary longer = tracker.BuildSummary(mug);
      Assert.Equal(64.0, longer.BaselineMinutes);
      Assert.Contains("+12% vs. baseline", longer.DetailDisplay, StringComparison.Ordinal);

      // Reset clears active session and trials for this mug only.
      Assert.False(tracker.ResetForMug(""));
      _ = tracker.Observe(mug, "White", new DateTimeOffset(2026, 12, 13, 18, 0, 0, TimeSpan.Zero), 55, 55, EmberLiquidState.TargetTemperature, new EmberBatteryInfo(95, false, null));
      Assert.True(tracker.IsRecordingSession);
      Assert.True(tracker.RecordTrial(new BatteryEnduranceTrial { MugKey = "OTHER", DurationMinutes = 65 }));
      Assert.True(tracker.ResetForMug(mug));
      Assert.False(tracker.IsRecordingSession);
      Assert.Empty(tracker.GetTrials(mug));
      Assert.Single(tracker.GetTrials("OTHER"));
   }



   /// <summary>Concurrent clients cannot restore cleared trials. Failed writes never signal completion.</summary>
   [Fact]
   public void History_RefreshesBeforeSaveAndReportsFailures()
   {
      var store = new BatteryEnduranceStore(Path.Combine(_tempDir, "shared.json"));
      var desktop = new BatteryEnduranceTracker(store);
      Assert.True(desktop.RecordTrial(new BatteryEnduranceTrial { MugKey = "A", DurationMinutes = 65 }));
      Assert.True(new BatteryEnduranceTracker(store).ResetForMug("A"));
      Assert.True(desktop.RecordTrial(new BatteryEnduranceTrial { MugKey = "B", DurationMinutes = 73 }));
      Assert.Empty(new BatteryEnduranceTracker(store).GetTrials("A"));

      DateTimeOffset now = DateTimeOffset.UtcNow;
      BatteryEnduranceTracker changed = StartRunningGuided("A", now);
      Assert.Null(changed.Observe("A", "Cup", now.AddMinutes(1), 57, 50, EmberLiquidState.Heating, new EmberBatteryInfo(50, false, 36)));
      Assert.Equal(GuidedCalibrationState.Invalidated, changed.GuidedState);

      string blocker = Path.Combine(_tempDir, "blocker");
      File.WriteAllText(blocker, "");
      var unavailable = new BatteryEnduranceTracker(new BatteryEnduranceStore(Path.Combine(blocker, "data.json")));
      unavailable.StartGuidedCalibration("A", "Cup");
      _ = unavailable.Observe("A", "Cup", now, 57, 57.2, EmberLiquidState.Heating, new EmberBatteryInfo(95, false, 36));
      Assert.Null(unavailable.Observe("A", "Cup", now.AddMinutes(4), 57, 57.2, EmberLiquidState.Heating, new EmberBatteryInfo(5, false, 36)));
      Assert.Equal(GuidedCalibrationState.Invalidated, unavailable.GuidedState);
      Assert.Empty(unavailable.GetTrials("A"));
   }



   /// <summary>Helper creating a tracker backed by a fresh temp file.</summary>
   private BatteryEnduranceTracker CreateTracker()
      => new(new BatteryEnduranceStore(Path.Combine(_tempDir, Guid.NewGuid().ToString("N") + ".json")));



   /// <summary>Helper creating a tracker already in GuidedCalibrationState.Running.</summary>
   private BatteryEnduranceTracker StartRunningGuided(string mugKey, DateTimeOffset start)
   {
      BatteryEnduranceTracker tracker = CreateTracker();
      tracker.StartGuidedCalibration(mugKey, "");
      _ = tracker.Observe(mugKey, "White", start, 57.0, 57.2, EmberLiquidState.TargetTemperature, new EmberBatteryInfo(96, false, 38));
      Assert.Equal(GuidedCalibrationState.Running, tracker.GuidedState);
      return tracker;
   }
}
