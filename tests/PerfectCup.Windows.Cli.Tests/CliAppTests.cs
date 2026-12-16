/*
 * Copyright (c) 2026 James Maes
 * SPDX-License-Identifier: MIT
 */

using PerfectCup.Windows.Core.Bluetooth;
using PerfectCup.Windows.Core.Ember;


namespace PerfectCup.Windows.Cli.Tests;

/// <summary>In-process tests driving every command and error branch of <see cref="CliApp"/>.</summary>
public class CliAppTests
{
   /// <summary>Keep every command in this test process away from the user's settings and history.</summary>
   static CliAppTests()
   {
      Environment.SetEnvironmentVariable("PERFECTCUP_WINDOWS_DATA_DIR", Directory.CreateTempSubdirectory("pc-cli-").FullName);
   }



   private sealed class FixedClock : TimeProvider
   {
      public override DateTimeOffset GetUtcNow() => new(2026, 12, 12, 14, 0, 0, TimeSpan.Zero);

      public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
   }



   /// <summary>Runs the CLI against an optional custom transport factory and captures stdout/stderr.</summary>
   private static async Task<(int Code, string Output, string Error)> RunAsync(
      Func<bool, IEmberBluetoothTransport>? factory,
      params string[] args)
   {
      using var output = new StringWriter();
      using var error = new StringWriter();
      int code = await CliApp.RunAsync(args, output, error, factory, new FixedClock());
      return (code, output.ToString(), error.ToString());
   }



   /// <summary>Help, version, no-args, unknown command, and null-argument checks behave as documented.</summary>
   [Fact]
   public async Task Basics_HelpVersionUnknownAndValidation()
   {
      (int noArgsCode, string noArgsOut, _) = await RunAsync(null);
      Assert.Equal(CliApp.UsageError, noArgsCode);
      Assert.Contains("Usage:", noArgsOut, StringComparison.Ordinal);

      foreach(string flag in new[] { "--help", "-h", "help" })
      {
         (int helpCode, string helpOut, _) = await RunAsync(null, flag);
         Assert.Equal(CliApp.Success, helpCode);
         Assert.Equal(CliApp.Usage() + Environment.NewLine, helpOut);
      }

      foreach(string flag in new[] { "--version", "version" })
      {
         (int verCode, string verOut, _) = await RunAsync(null, flag);
         Assert.Equal(CliApp.Success, verCode);
         Assert.StartsWith("PerfectCup ", verOut, StringComparison.Ordinal);
      }

      (int unknownCode, _, string unknownErr) = await RunAsync(null, "unknown-cmd");
      Assert.Equal(CliApp.UsageError, unknownCode);
      Assert.Contains("Unknown command 'unknown-cmd'", unknownErr, StringComparison.Ordinal);

      await Assert.ThrowsAsync<ArgumentNullException>(() => CliApp.RunAsync(null!, TextWriter.Null, TextWriter.Null));
      await Assert.ThrowsAsync<ArgumentNullException>(() => CliApp.RunAsync([], null!, TextWriter.Null));
      await Assert.ThrowsAsync<ArgumentNullException>(() => CliApp.RunAsync([], TextWriter.Null, null!));
      Assert.Equal(CliApp.Success, await Program.Main(["--version"]));

      var nullLog = new CliApp.NullActivityLog();
      Assert.Equal("", nullLog.LogDirectory);
      Assert.Equal("", nullLog.CurrentLogFilePath);
      nullLog.Error("ignored");
   }



   /// <summary>Every mug command succeeds cleanly in --simulated mode.</summary>
   [Fact]
   public async Task SimulatedCommands_SucceedEndToEnd()
   {
      (int scanCode, string scanOut, _) = await RunAsync(null, "scan", "--simulated");
      Assert.Equal(CliApp.Success, scanCode);
      Assert.Contains("Ember Mug 2", scanOut, StringComparison.Ordinal);

      (int statusCode, string statusOut, _) = await RunAsync(null, "status", "--simulated");
      Assert.Equal(CliApp.Success, statusCode);
      Assert.Contains("Desk Mug", statusOut, StringComparison.Ordinal);

      (int jsonCode, string jsonOut, _) = await RunAsync(null, "status", "--json", "--simulated");
      Assert.Equal(CliApp.Success, jsonCode);
      Assert.Contains("[REDACTED]", jsonOut, StringComparison.Ordinal);

      Assert.Equal(CliApp.Success, (await RunAsync(null, "set-temp", "57.5", "--unit", "c", "--simulated")).Code);
      Assert.Equal(CliApp.Success, (await RunAsync(null, "set-temp", "120", "--unit", "f", "--simulated")).Code);
      Assert.Equal(CliApp.UsageError, (await RunAsync(null, "set-temp", "NaN", "--simulated")).Code);
      Assert.Equal(CliApp.Success, (await RunAsync(null, "set-temp", "135", "--unit", "f", "--simulated")).Code);
      Assert.Equal(CliApp.Success, (await RunAsync(null, "heater-off", "--simulated")).Code);
      Assert.Equal(CliApp.Success, (await RunAsync(null, "set-unit", "c", "--simulated")).Code);
      Assert.Equal(CliApp.Success, (await RunAsync(null, "set-unit", "f", "--simulated")).Code);
      Assert.Equal(CliApp.Success, (await RunAsync(null, "set-led", "#C2410C", "--simulated")).Code);
      Assert.Equal(CliApp.Success, (await RunAsync(null, "rename", "Lab Mug", "--simulated")).Code);
      Assert.Equal(CliApp.Success, (await RunAsync(null, "sync-clock", "--simulated")).Code);

      (int histCode, string histOut, _) = await RunAsync(null, "battery-history", "--simulated");
      Assert.Equal(CliApp.Success, histCode);
      Assert.Contains("Not reported by mug", histOut, StringComparison.Ordinal);

      (int histJsonCode, string histJsonOut, _) = await RunAsync(null, "battery-history", "--json", "--simulated");
      Assert.Equal(CliApp.Success, histJsonCode);
      Assert.Contains("BatteryEndurance", histJsonOut, StringComparison.Ordinal);

      (int testCode, string testOut, _) = await RunAsync(null, "battery-test", "--simulated");
      Assert.Equal(CliApp.Success, testCode);
      Assert.Contains("Waiting for prep", testOut, StringComparison.Ordinal);

      (int resetCode, string resetOut, _) = await RunAsync(null, "battery-test", "--reset", "--simulated");
      Assert.Equal(CliApp.Success, resetCode);
      Assert.Contains("Cleared saved battery endurance history", resetOut, StringComparison.Ordinal);
   }



   /// <summary>Invalid flags, missing values, and out-of-range inputs return UsageError or Failure.</summary>
   [Fact]
   public async Task InvalidArguments_ReturnUsageOrFailureCodes()
   {
      Assert.Equal(CliApp.UsageError, (await RunAsync(null, "scan", "--bad")).Code);
      Assert.Equal(CliApp.UsageError, (await RunAsync(null, "status", "--bad")).Code);
      Assert.Equal(CliApp.UsageError, (await RunAsync(null, "set-temp")).Code);
      Assert.Equal(CliApp.UsageError, (await RunAsync(null, "set-temp", "55", "--unit", "k")).Code);
      Assert.Equal(CliApp.UsageError, (await RunAsync(null, "set-temp", "55", "--bogus")).Code);
      Assert.Equal(CliApp.Failure, (await RunAsync(null, "set-temp", "99", "--simulated")).Code);
      Assert.Equal(CliApp.UsageError, (await RunAsync(null, "heater-off", "extra")).Code);
      Assert.Equal(CliApp.UsageError, (await RunAsync(null, "set-unit")).Code);
      Assert.Equal(CliApp.UsageError, (await RunAsync(null, "set-unit", "k")).Code);
      Assert.Equal(CliApp.UsageError, (await RunAsync(null, "set-led")).Code);
      Assert.Equal(CliApp.UsageError, (await RunAsync(null, "set-led", "not-a-color")).Code);
      Assert.Equal(CliApp.UsageError, (await RunAsync(null, "rename")).Code);
      Assert.Equal(CliApp.Failure, (await RunAsync(null, "rename", "WayTooLongForAnEmberMug")).Code);
      Assert.Equal(CliApp.UsageError, (await RunAsync(null, "sync-clock", "--bad")).Code);
      Assert.Equal(CliApp.UsageError, (await RunAsync(null, "battery-history", "--bad")).Code);
      Assert.Equal(CliApp.UsageError, (await RunAsync(null, "battery-test", "--bad")).Code);
   }



   /// <summary>Commands handle empty discovery and connection failures gracefully.</summary>
   [Fact]
   public async Task NoDevicesAndFailedConnections_ReportCleanFailures()
   {
      Func<bool, IEmberBluetoothTransport> emptyFactory = _ => new EmptyTransport(failConnect: false);

      (int scanCode, string scanOut, _) = await RunAsync(emptyFactory, "scan");
      Assert.Equal(CliApp.Success, scanCode);
      Assert.Contains("No Ember mugs found.", scanOut, StringComparison.Ordinal);

      Assert.Equal(CliApp.Failure, (await RunAsync(emptyFactory, "status")).Code);
      Assert.Equal(CliApp.Failure, (await RunAsync(emptyFactory, "set-temp", "55")).Code);
      Assert.Equal(CliApp.Failure, (await RunAsync(emptyFactory, "heater-off")).Code);
      Assert.Equal(CliApp.Failure, (await RunAsync(emptyFactory, "set-unit", "c")).Code);
      Assert.Equal(CliApp.Failure, (await RunAsync(emptyFactory, "set-led", "#FFFFFF")).Code);
      Assert.Equal(CliApp.Failure, (await RunAsync(emptyFactory, "rename", "Desk")).Code);
      Assert.Equal(CliApp.Failure, (await RunAsync(emptyFactory, "sync-clock")).Code);
      Assert.Equal(CliApp.Failure, (await RunAsync(emptyFactory, "battery-history")).Code);
      Assert.Equal(CliApp.Failure, (await RunAsync(emptyFactory, "battery-test")).Code);

      (int writeCode, _, string writeErr) = await RunAsync(_ => new EmptyTransport(true, rejectWrites: true), "heater-off");
      Assert.Equal(CliApp.Failure, writeCode);
      Assert.Contains("Write refused", writeErr, StringComparison.Ordinal);

      Func<bool, IEmberBluetoothTransport> failingConnectFactory = _ => new EmptyTransport(failConnect: true);
      (int failCode, _, string failErr) = await RunAsync(failingConnectFactory, "status");
      Assert.Equal(CliApp.Failure, failCode);
      Assert.Contains("Connect refused", failErr, StringComparison.Ordinal);
   }



   /// <summary>Headless calibration polls until cutoff or a lost connection, and reports adapter and write failures.</summary>
   [Fact]
   public async Task GuidedTest_MonitorsUntilCutoffOrFailure()
   {
      var mug = new SimulatedEmberTransport();
      using var output = new StringWriter();
      int samples = 0;
      int result = await CliApp.RunAsync(["battery-test"], output, TextWriter.Null, _ => mug, new FixedClock(), async _ =>
      {
         Assert.True(++samples <= 2);
         await mug.WriteCharacteristicAsync(EmberUuids.Battery, [(byte)(samples == 1 ? 95 : 5), 0]);
      });
      Assert.Equal(CliApp.Success, result);
      Assert.Contains("calibration complete", output.ToString(), StringComparison.Ordinal);
      var lost = new SimulatedEmberTransport();
      Assert.Equal(CliApp.Failure, await CliApp.RunAsync(["battery-test"], TextWriter.Null, TextWriter.Null, _ => lost, new FixedClock(), _ =>
      {
         lost.SimulateConnectionDrop();
         return Task.CompletedTask;
      }));
      Assert.Equal(CliApp.Failure, (await RunAsync(_ => new EmptyTransport(true, rejectWrites: true), "battery-test")).Code);
      Assert.Equal(CliApp.Failure, (await RunAsync(_ => new EmptyTransport(false, failScan: true), "scan")).Code);
      Assert.Equal(CliApp.Failure, (await RunAsync(_ => new EmptyTransport(false, failScan: true), "status")).Code);
   }



   /// <summary>Minimal test transport covering zero-device scans and connection errors.</summary>
   private sealed class EmptyTransport(bool failConnect, bool rejectWrites = false, bool failScan = false) : IEmberBluetoothTransport
   {
      public event EventHandler<DiscoveredMugEventArgs>? DeviceDiscovered;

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

      public bool IsScanning { get; private set; }

      public bool IsConnected => false;

      public Task<IReadOnlyList<DiscoveredMug>> GetPairedDevicesAsync(CancellationToken cancellationToken = default)
         => Task.FromResult<IReadOnlyList<DiscoveredMug>>([]);

      public Task StartScanningAsync(CancellationToken cancellationToken = default)
      {
         if(failScan)
         {
            throw new InvalidOperationException("No adapter");
         }

         IsScanning = true;
         if(failConnect)
         {
            DeviceDiscovered?.Invoke(this, new DiscoveredMugEventArgs(new DiscoveredMug(
               0x112233445566UL,
               "Unreachable Mug",
               -80,
               false,
               Core.Ember.EmberModelInfo.Unknown,
               [],
               null,
               "",
               DateTimeOffset.UtcNow)));
         }

         return Task.CompletedTask;
      }

      public Task StopScanningAsync(CancellationToken cancellationToken = default)
      {
         IsScanning = false;
         return Task.CompletedTask;
      }

      public Task<bool> PairAsync(ulong bluetoothAddress, CancellationToken cancellationToken = default)
         => Task.FromResult(false);

      public Task ConnectAsync(ulong bluetoothAddress, CancellationToken cancellationToken = default)
         => rejectWrites ? Task.CompletedTask : throw new InvalidOperationException("Connect refused");

      public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

      public Task<IReadOnlyList<GattCharacteristicSnapshot>> ReadAllCharacteristicsAsync(CancellationToken cancellationToken = default)
         => Task.FromResult<IReadOnlyList<GattCharacteristicSnapshot>>([]);

      public Task<byte[]?> ReadCharacteristicAsync(Guid characteristicUuid, CancellationToken cancellationToken = default)
         => Task.FromResult<byte[]?>(null);

      public Task WriteCharacteristicAsync(Guid characteristicUuid, byte[] payload, CancellationToken cancellationToken = default)
         => rejectWrites ? throw new InvalidOperationException("Write refused") : Task.CompletedTask;

      public ValueTask DisposeAsync() => ValueTask.CompletedTask;
   }
}
