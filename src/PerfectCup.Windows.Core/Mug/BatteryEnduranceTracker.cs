/*
 * Copyright (c) 2026 James Maes
 * SPDX-License-Identifier: MIT
 */

using System.Globalization;
using PerfectCup.Windows.Core.Ember;


namespace PerfectCup.Windows.Core.Mug;

/// <summary>
/// Hybrid battery endurance tracker combining user-initiated Guided Calibration runs and
/// automatic Passive Session Observation. Persists validated off-coaster heating runs per mug
/// and computes a personal-baseline endurance index without fabricating hardware SOH.
/// </summary>
public sealed class BatteryEnduranceTracker
{
   /// <summary>Honest label always shown for hardware battery state-of-health.</summary>
   public const string HardwareHealthNotReported = "Not reported by mug";

   /// <summary>Minimum comparable runs required before establishing a personal baseline.</summary>
   public const int MinBaselineTrials = 3;

   /// <summary>Standard target temperature for Guided Calibration (135 °F / 57.2 °C).</summary>
   public const double CalibrationTargetCelsius = 57.2;

   /// <summary>Battery percentage at or below which a Guided Calibration run completes.</summary>
   public const int CalibrationCutoffBatteryPercent = 5;

   /// <summary>Minimum starting charge percentage required to start a qualifying run.</summary>
   public const int MinStartBatteryPercent = 90;

   /// <summary>Battery percentage at or below which a Passive Observed run completes.</summary>
   public const int PassiveCutoffBatteryPercent = 15;

   /// <summary>Minimum battery percentage drop required for a Passive Observed run.</summary>
   public const int MinPassiveDrainPercent = 25;

   /// <summary>Minimum elapsed minutes required for a Passive Observed run.</summary>
   public const double MinPassiveDurationMinutes = 10.0;

   /// <summary>Maximum allowed gap between consecutive samples before invalidating an active run.</summary>
   public const double MaxSampleGapMinutes = 5.0;

   /// <summary>Sudden temperature drop in a single sample interval treated as a cold liquid refill.</summary>
   public const double MaxRefillTempDropCelsius = 4.0;

   private readonly BatteryEnduranceStore _store;
   private BatteryEnduranceStoreData _data;
   private ActiveSession? _activeSession;
   private string _guidedMugKey = "";
   private double _guidedTargetCelsius = CalibrationTargetCelsius;



   /// <summary>Creates the tracker backed by <paramref name="store"/> and loads any persisted trials.</summary>
   public BatteryEnduranceTracker(BatteryEnduranceStore store)
   {
      ArgumentNullException.ThrowIfNull(store);
      _store = store;
      _data = store.Load();
   }



   /// <summary>Current lifecycle state of Guided Calibration.</summary>
   public GuidedCalibrationState GuidedState { get; private set; } = GuidedCalibrationState.Idle;



   /// <summary>Human-readable guidance or status message for the Guided Calibration workflow.</summary>
   public string GuidedStatusMessage { get; private set; } = "Ready. Charge to at least 90%, fill with liquid, lift off the coaster, and start a calibration run.";



   /// <summary>Whether either a Guided Calibration or Passive Observed session is currently recording.</summary>
   public bool IsRecordingSession => _activeSession is not null;



   /// <summary>Returns all persisted trials for <paramref name="mugKey"/> in chronological order.</summary>
   public IReadOnlyList<BatteryEnduranceTrial> GetTrials(string mugKey)
   {
      if(string.IsNullOrWhiteSpace(mugKey))
      {
         return [];
      }

      return _data.Trials
         .Where(trial => string.Equals(trial.MugKey, mugKey, StringComparison.OrdinalIgnoreCase))
         .ToList();
   }



   /// <summary>Builds an honest, baseline-relative endurance summary for <paramref name="mugKey"/>.</summary>
   public BatteryEnduranceSummary BuildSummary(string mugKey)
   {
      IReadOnlyList<BatteryEnduranceTrial> trials = GetTrials(mugKey);
      int calibrated = trials.Count(trial => trial.Kind == BatteryEnduranceTrialKind.GuidedCalibration);
      int passive = trials.Count - calibrated;

      if(trials.Count == 0)
      {
         return new BatteryEnduranceSummary(
            mugKey,
            HardwareHealthNotReported,
            0,
            0,
            0,
            null,
            null,
            null,
            null,
            null,
            $"Collecting baseline (0/{MinBaselineTrials} runs)",
            $"Complete {MinBaselineTrials} uninterrupted off-coaster heating runs (or run a Guided Calibration Test) to establish your personal baseline.");
      }

      double latest = Math.Round(trials[^1].DurationMinutes, 1);
      double min = Math.Round(trials.Min(trial => trial.DurationMinutes), 1);
      double max = Math.Round(trials.Max(trial => trial.DurationMinutes), 1);

      if(trials.Count < MinBaselineTrials)
      {
         return new BatteryEnduranceSummary(
            mugKey,
            HardwareHealthNotReported,
            trials.Count,
            calibrated,
            passive,
            null,
            latest,
            min,
            max,
            null,
            string.Create(CultureInfo.InvariantCulture, $"Collecting baseline ({trials.Count}/{MinBaselineTrials} runs · last {latest:0.#} min)"),
            string.Create(CultureInfo.InvariantCulture, $"Range: {min:0.#}–{max:0.#} min · {trials.Count} run(s) ({calibrated} calibrated, {passive} observed). Need {MinBaselineTrials - trials.Count} more for personal baseline."));
      }

      return BuildEstablishedSummary(mugKey, trials, calibrated, passive, latest, min, max);
   }



   /// <summary>Builds the baseline-relative summary once at least <see cref="MinBaselineTrials"/> runs exist.</summary>
   private static BatteryEnduranceSummary BuildEstablishedSummary(
      string mugKey,
      IReadOnlyList<BatteryEnduranceTrial> trials,
      int calibrated,
      int passive,
      double latest,
      double min,
      double max)
   {
      IReadOnlyList<BatteryEnduranceTrial> baselineSource = calibrated >= MinBaselineTrials
         ? trials.Where(trial => trial.Kind == BatteryEnduranceTrialKind.GuidedCalibration).Take(MinBaselineTrials).ToList()
         : trials.Take(MinBaselineTrials).ToList();

      double baseline = Math.Round(ComputeMedian(baselineSource.Select(trial => trial.DurationMinutes).ToList()), 1);
      int indexPercent = Math.Clamp((int)Math.Round((latest / baseline) * 100.0), 1, 200);
      double deltaPercent = Math.Round(((latest - baseline) / baseline) * 100.0, 0);
      string deltaText = deltaPercent switch
      {
         > 0 => string.Create(CultureInfo.InvariantCulture, $"+{deltaPercent:0}% vs. baseline"),
         < 0 => string.Create(CultureInfo.InvariantCulture, $"{deltaPercent:0}% vs. baseline"),
         _ => "at baseline",
      };

      return new BatteryEnduranceSummary(
         mugKey,
         HardwareHealthNotReported,
         trials.Count,
         calibrated,
         passive,
         baseline,
         latest,
         min,
         max,
         indexPercent,
         string.Create(CultureInfo.InvariantCulture, $"{latest:0.#} min · {indexPercent}% of {baseline:0.#} min baseline"),
         string.Create(CultureInfo.InvariantCulture, $"Estimated endurance ({deltaText}) · Range: {min:0.#}–{max:0.#} min · {trials.Count} runs ({calibrated} calibrated, {passive} observed)."));
   }



   /// <summary>Starts or arms a user-initiated Guided Calibration test for the specified mug.</summary>
   public void StartGuidedCalibration(string mugKey, string mugName, double targetTempCelsius = CalibrationTargetCelsius)
   {
      ArgumentException.ThrowIfNullOrWhiteSpace(mugKey);
      _activeSession = null;
      _guidedMugKey = mugKey;
      string effectiveName = string.IsNullOrWhiteSpace(mugName) ? "Ember Mug" : mugName;
      _guidedTargetCelsius = Math.Clamp(targetTempCelsius, TemperaturePreset.MinCelsius, TemperaturePreset.MaxCelsius);
      GuidedState = GuidedCalibrationState.WaitingForPrep;
      GuidedStatusMessage = string.Create(
         CultureInfo.InvariantCulture,
         $"Guided test armed for {effectiveName} (target {_guidedTargetCelsius:0.#} °C). Charge to at least {MinStartBatteryPercent}%, fill with liquid, and lift off the coaster to begin.");
   }



   /// <summary>Cancels any armed or running Guided Calibration test.</summary>
   public void CancelGuidedCalibration()
   {
      if(_activeSession?.Kind == BatteryEnduranceTrialKind.GuidedCalibration)
      {
         _activeSession = null;
      }

      GuidedState = GuidedCalibrationState.Cancelled;
      GuidedStatusMessage = "Guided calibration test cancelled.";
   }



   /// <summary>Invalidates any in-progress session when the mug disconnects.</summary>
   public void HandleDisconnect()
   {
      if(GuidedState is GuidedCalibrationState.Running or GuidedCalibrationState.WaitingForPrep)
      {
         GuidedState = GuidedCalibrationState.Invalidated;
         GuidedStatusMessage = "Guided calibration invalidated: mug disconnected before cutoff.";
      }

      _activeSession = null;
   }



   /// <summary>
   /// Feeds one live telemetry observation into both the Guided Calibration workflow and the
   /// automatic Passive Session Observer. Returns the newly persisted trial if a run completed.
   /// </summary>
   public BatteryEnduranceTrial? Observe(
      string mugKey,
      string mugName,
      DateTimeOffset timestampUtc,
      double? currentTempCelsius,
      double? targetTempCelsius,
      EmberLiquidState liquidState,
      EmberBatteryInfo? battery)
   {
      if(string.IsNullOrWhiteSpace(mugKey) || battery is not { } batteryInfo)
      {
         return null;
      }

      string effectiveName = string.IsNullOrWhiteSpace(mugName) ? "Ember Mug" : mugName;
      bool hasLiquid = liquidState is EmberLiquidState.Heating or EmberLiquidState.Cooling or EmberLiquidState.TargetTemperature;
      bool heaterActive = targetTempCelsius is > 0;

      if(_activeSession is not null)
      {
         if(_activeSession.Kind == BatteryEnduranceTrialKind.GuidedCalibration && heaterActive && targetTempCelsius != _guidedTargetCelsius)
         {
            InvalidateActiveSession("target temperature changed");
            return null;
         }

         hasLiquid |= !heaterActive && liquidState == EmberLiquidState.WarmNoTempControl;
         return AdvanceActiveSession(mugKey, effectiveName, timestampUtc, currentTempCelsius, hasLiquid, heaterActive, batteryInfo);
      }

      if(GuidedState == GuidedCalibrationState.WaitingForPrep
         && string.Equals(mugKey, _guidedMugKey, StringComparison.OrdinalIgnoreCase))
      {
         return TryStartGuidedSession(mugKey, timestampUtc, currentTempCelsius, targetTempCelsius, hasLiquid, heaterActive, batteryInfo);
      }

      if(!batteryInfo.OnChargingBase && batteryInfo.Percent >= MinStartBatteryPercent && hasLiquid && heaterActive)
      {
         _activeSession = new ActiveSession(
            mugKey,
            BatteryEnduranceTrialKind.PassiveObserved,
            timestampUtc,
            targetTempCelsius!.Value,
            batteryInfo.Percent,
            currentTempCelsius,
            batteryInfo.TemperatureCelsius);
      }

      return null;
   }



   /// <summary>Persists a completed trial directly and trims store history if needed.</summary>
   public bool RecordTrial(BatteryEnduranceTrial trial)
   {
      ArgumentNullException.ThrowIfNull(trial);
      trial.Sanitize();
      if(string.IsNullOrWhiteSpace(trial.MugKey) || trial.DurationMinutes <= 0.0)
      {
         return false;
      }

      return SaveChanges(data => data.Trials.Add(trial));
   }



   /// <summary>Clears all recorded endurance trials for <paramref name="mugKey"/>.</summary>
   public bool ResetForMug(string mugKey)
   {
      if(string.IsNullOrWhiteSpace(mugKey))
      {
         return false;
      }

      if(_activeSession is not null && string.Equals(_activeSession.MugKey, mugKey, StringComparison.OrdinalIgnoreCase))
      {
         _activeSession = null;
      }

      if(string.Equals(mugKey, _guidedMugKey, StringComparison.OrdinalIgnoreCase))
      {
         CancelGuidedCalibration();
      }

      return SaveChanges(data => data.Trials = data.Trials.Where(trial => !string.Equals(trial.MugKey, mugKey, StringComparison.OrdinalIgnoreCase)).ToList());
   }



   /// <summary>Reload under a per-user lock so a stale desktop session cannot undo a CLI reset.</summary>
   private bool SaveChanges(Action<BatteryEnduranceStoreData> change)
   {
      BatteryEnduranceStoreData? saved = _store.Update(change);
      _data = saved ?? _data;
      return saved is not null;
   }



   /// <summary>Starts the guided timer once all prep preconditions are met.</summary>
   private BatteryEnduranceTrial? TryStartGuidedSession(
      string mugKey,
      DateTimeOffset timestampUtc,
      double? currentTempCelsius,
      double? targetTempCelsius,
      bool hasLiquid,
      bool heaterActive,
      EmberBatteryInfo battery)
   {
      if(battery.OnChargingBase)
      {
         GuidedStatusMessage = string.Create(CultureInfo.InvariantCulture, $"Waiting for prep: lift mug off coaster (battery {battery.Percent}%).");
         return null;
      }

      if(battery.Percent < MinStartBatteryPercent)
      {
         GuidedStatusMessage = string.Create(CultureInfo.InvariantCulture, $"Waiting for prep: charge to at least {MinStartBatteryPercent}% first (currently {battery.Percent}%).");
         return null;
      }

      if(!hasLiquid)
      {
         GuidedStatusMessage = "Waiting for prep: fill the mug with liquid so heating can begin.";
         return null;
      }

      if(!heaterActive || targetTempCelsius != _guidedTargetCelsius)
      {
         GuidedStatusMessage = "Waiting for prep: heater is off or set to a different target temperature.";
         return null;
      }

      _activeSession = new ActiveSession(
         mugKey,
         BatteryEnduranceTrialKind.GuidedCalibration,
         timestampUtc,
         targetTempCelsius!.Value,
         battery.Percent,
         currentTempCelsius,
         battery.TemperatureCelsius);
      GuidedState = GuidedCalibrationState.Running;
      GuidedStatusMessage = string.Create(
         CultureInfo.InvariantCulture,
         $"Calibration running from {battery.Percent}% battery at {targetTempCelsius.Value:0.#} °C. Keep off coaster until {CalibrationCutoffBatteryPercent}%.");
      return null;
   }



   /// <summary>Validates continuity of an active run and completes or invalidates it.</summary>
   private BatteryEnduranceTrial? AdvanceActiveSession(
      string mugKey,
      string mugName,
      DateTimeOffset timestampUtc,
      double? currentTempCelsius,
      bool hasLiquid,
      bool heaterActive,
      EmberBatteryInfo battery)
   {
      ActiveSession session = _activeSession!;
      string? invalidationReason = CheckSessionInvalidation(session, mugKey, timestampUtc, currentTempCelsius, hasLiquid, battery);
      if(invalidationReason is not null)
      {
         InvalidateActiveSession(invalidationReason);
         return null;
      }

      if(battery.TemperatureCelsius is { } batTemp)
      {
         session.PeakBatteryTempCelsius = session.PeakBatteryTempCelsius is { } existingPeak
            ? Math.Max(existingPeak, batTemp)
            : batTemp;
      }

      session.LastSampleUtc = timestampUtc;
      session.LastBatteryPercent = battery.Percent;
      session.LastTempCelsius = currentTempCelsius;

      double elapsedMinutes = (timestampUtc - session.StartedUtc).TotalMinutes;
      int drainedPercent = session.StartBatteryPercent - battery.Percent;

      return session.Kind == BatteryEnduranceTrialKind.GuidedCalibration
         ? EvaluateGuidedCompletion(mugName, timestampUtc, heaterActive, battery.Percent, elapsedMinutes)
         : EvaluatePassiveCompletion(mugName, timestampUtc, heaterActive, battery.Percent, drainedPercent, elapsedMinutes);
   }



   /// <summary>Checks whether an active run was broken by mug switch, telemetry gap, coaster, emptying, or cold refill.</summary>
   private static string? CheckSessionInvalidation(
      ActiveSession session,
      string mugKey,
      DateTimeOffset timestampUtc,
      double? currentTempCelsius,
      bool hasLiquid,
      EmberBatteryInfo battery)
   {
      if(!string.Equals(session.MugKey, mugKey, StringComparison.OrdinalIgnoreCase))
      {
         return "switched to a different mug";
      }

      double gapMinutes = (timestampUtc - session.LastSampleUtc).TotalMinutes;
      if(gapMinutes < 0.0 || gapMinutes > MaxSampleGapMinutes)
      {
         return "telemetry gap exceeded 5 minutes";
      }

      if(battery.OnChargingBase)
      {
         return "mug was placed on the coaster";
      }

      if(!hasLiquid)
      {
         return "mug became empty";
      }

      if(session.LastTempCelsius is { } previousTemp
         && currentTempCelsius is { } nowTemp
         && (previousTemp - nowTemp) >= MaxRefillTempDropCelsius
         && battery.Percent >= session.LastBatteryPercent)
      {
         return "cold liquid refill detected";
      }

      return null;
   }



   /// <summary>Evaluates completion or early termination for a Guided Calibration session.</summary>
   private BatteryEnduranceTrial? EvaluateGuidedCompletion(
      string mugName,
      DateTimeOffset timestampUtc,
      bool heaterActive,
      int batteryPercent,
      double elapsedMinutes)
   {
      if(batteryPercent <= CalibrationCutoffBatteryPercent || (!heaterActive && batteryPercent <= PassiveCutoffBatteryPercent))
      {
         return CompleteActiveSession(mugName, timestampUtc, batteryPercent, elapsedMinutes);
      }

      if(!heaterActive)
      {
         InvalidateActiveSession("heater was turned off early");
         return null;
      }

      GuidedStatusMessage = string.Create(
         CultureInfo.InvariantCulture,
         $"Calibration running: {elapsedMinutes:0.#} min elapsed · battery {batteryPercent}% (target cutoff {CalibrationCutoffBatteryPercent}%).");
      return null;
   }



   /// <summary>Evaluates completion for a Passive Observed heating session.</summary>
   private BatteryEnduranceTrial? EvaluatePassiveCompletion(
      string mugName,
      DateTimeOffset timestampUtc,
      bool heaterActive,
      int batteryPercent,
      int drainedPercent,
      double elapsedMinutes)
   {
      bool meetsPassiveThresholds = drainedPercent >= MinPassiveDrainPercent && elapsedMinutes >= MinPassiveDurationMinutes;
      if(!heaterActive)
      {
         if(meetsPassiveThresholds)
         {
            return CompleteActiveSession(mugName, timestampUtc, batteryPercent, elapsedMinutes);
         }

         _activeSession = null;
         return null;
      }

      return batteryPercent <= PassiveCutoffBatteryPercent && meetsPassiveThresholds
         ? CompleteActiveSession(mugName, timestampUtc, batteryPercent, elapsedMinutes)
         : null;
   }



   /// <summary>Finalizes and persists the active run as a verified endurance trial.</summary>
   private BatteryEnduranceTrial? CompleteActiveSession(string mugName, DateTimeOffset endedUtc, int endBatteryPercent, double elapsedMinutes)
   {
      ActiveSession session = _activeSession!;
      _activeSession = null;

      var trial = new BatteryEnduranceTrial
      {
         MugKey = session.MugKey,
         MugName = mugName,
         Kind = session.Kind,
         StartedUtc = session.StartedUtc,
         EndedUtc = endedUtc,
         DurationMinutes = Math.Round(Math.Max(elapsedMinutes, 0.1), 1),
         TargetTempCelsius = session.TargetTempCelsius,
         StartBatteryPercent = session.StartBatteryPercent,
         EndBatteryPercent = endBatteryPercent,
         PeakBatteryTempCelsius = session.PeakBatteryTempCelsius,
      };

      if(!RecordTrial(trial))
      {
         if(session.Kind == BatteryEnduranceTrialKind.GuidedCalibration)
         {
            GuidedState = GuidedCalibrationState.Invalidated;
            GuidedStatusMessage = "Could not save the calibration result.";
         }

         return null;
      }

      if(session.Kind == BatteryEnduranceTrialKind.GuidedCalibration)
      {
         GuidedState = GuidedCalibrationState.Completed;
         GuidedStatusMessage = string.Create(
            CultureInfo.InvariantCulture,
            $"Guided calibration complete: {trial.DurationMinutes:0.#} min ({trial.StartBatteryPercent}% → {trial.EndBatteryPercent}%).");
      }

      return trial;
   }



   /// <summary>Aborts the active session and updates guided status when applicable.</summary>
   private void InvalidateActiveSession(string reason)
   {
      if(_activeSession?.Kind == BatteryEnduranceTrialKind.GuidedCalibration)
      {
         GuidedState = GuidedCalibrationState.Invalidated;
         GuidedStatusMessage = $"Guided calibration invalidated: {reason}.";
      }

      _activeSession = null;
   }



   /// <summary>Computes the statistical median of a non-empty list of durations.</summary>
   private static double ComputeMedian(List<double> values)
   {
      values.Sort();
      int middle = values.Count / 2;
      return values.Count % 2 == 1
         ? values[middle]
         : (values[middle - 1] + values[middle]) / 2.0;
   }



   /// <summary>Mutable in-progress tracking state for a single heating run.</summary>
   private sealed class ActiveSession
   {
      internal ActiveSession(
         string mugKey,
         BatteryEnduranceTrialKind kind,
         DateTimeOffset startedUtc,
         double targetTempCelsius,
         int startBatteryPercent,
         double? initialTempCelsius,
         double? initialBatteryTempCelsius)
      {
         MugKey = mugKey;
         Kind = kind;
         StartedUtc = startedUtc;
         LastSampleUtc = startedUtc;
         TargetTempCelsius = targetTempCelsius;
         StartBatteryPercent = startBatteryPercent;
         LastBatteryPercent = startBatteryPercent;
         LastTempCelsius = initialTempCelsius;
         PeakBatteryTempCelsius = initialBatteryTempCelsius;
      }

      internal string MugKey { get; }

      internal BatteryEnduranceTrialKind Kind { get; }

      internal DateTimeOffset StartedUtc { get; }

      internal DateTimeOffset LastSampleUtc { get; set; }

      internal double TargetTempCelsius { get; }

      internal int StartBatteryPercent { get; }

      internal int LastBatteryPercent { get; set; }

      internal double? LastTempCelsius { get; set; }

      internal double? PeakBatteryTempCelsius { get; set; }
   }
}
