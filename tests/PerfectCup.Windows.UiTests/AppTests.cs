/*
 * Copyright (c) 2026 James Maes
 * SPDX-License-Identifier: MIT
 */

using FlaUI.Core.AutomationElements;


namespace PerfectCup.Windows.UiTests;

/// <summary>
/// End-to-end tests of the real PerfectCup app: the AppKit shell pieces plus live mug
/// telemetry, temperature controls, battery endurance display, and diagnostics via the simulated transport.
/// UI tests share one desktop, so they never run in parallel.
/// </summary>
[Collection("Desktop")]
public class AppTests
{
   /// <summary>Splash: shows, then dismisses itself.</summary>
   [Fact]
   public void Splash_ShowsThenDismissesItself()
   {
      using var session = new AppSession(showSplash: true);
      session.WaitForElement("AppKitSplash");
      session.WaitForElementGone("AppKitSplash", TimeSpan.FromSeconds(15));
   }



   /// <summary>About: shows the build version.</summary>
   [Fact]
   public void About_ShowsTheBuildVersion()
   {
      using var session = new AppSession();
      session.InvokeOverflowMenuItem("AboutMenuItem");
      AutomationElement version = session.WaitForElement("AboutVersionText");
      Assert.StartsWith("Version ", version.Name, StringComparison.Ordinal);
      session.ClickButton("Close");
      session.WaitForElementGone("AboutVersionText");
   }



   /// <summary>Activity log: opens a window showing the log.</summary>
   [Fact]
   public void ActivityLog_OpensAWindowShowingTheLog()
   {
      using var session = new AppSession();
      session.InvokeOverflowMenuItem("ActivityLogMenuItem");
      string title = AppIdentity.Info.DisplayName + " — Activity log";
      session.WaitFor(
         () => session.TopLevelWindows().FirstOrDefault(window => string.Equals(window.Name, title, StringComparison.Ordinal)),
         "the activity log window");
   }



   /// <summary>Theme: the choice is saved to settings.json.</summary>
   [Fact]
   public void ThemeChoice_IsSaved()
   {
      using var session = new AppSession();
      session.InvokeOverflowMenuItem("ThemeDark", subMenuAutomationId: "ThemeSubMenu");
      session.WaitFor(
         () => session.ReadSettings().Contains("\"Theme\": \"Dark\"", StringComparison.Ordinal) ? session.MainWindow : null,
         "settings.json to record the dark theme");
   }



   /// <summary>Updates: a build that was not installed by Velopack says updates need an install.</summary>
   [Fact]
   public void CheckForUpdates_InALooseBuild_SaysUpdatesNeedAnInstall()
   {
      using var session = new AppSession();
      session.InvokeOverflowMenuItem("CheckForUpdatesMenuItem");
      session.WaitFor(
         () => session.FindInApp(cf => cf.ByName("Updates are only available in installed builds.")),
         "the not-installed message");
      session.ClickButton("OK");
   }



   /// <summary>Verify that the hex field and readback agree after a preset and a custom color.</summary>
   [Fact]
   public void Led_MatchesConfirmedColor()
   {
      using var session = new AppSession();
      session.ClickElement("DemoMugButton");
      session.WaitFor(() => session.FindInApp(cf => cf.ByAutomationId("CurrentTempHeroText")) is { } text
         && text.Name.Contains("°F", StringComparison.Ordinal) ? text : null, "demo connection");
      session.WaitForElement("PersonalizationSection").Patterns.ExpandCollapse.Pattern.Expand();
      session.ClickElement("BlueLedButton");
      session.WaitFor(() => session.WaitForElement("LedHexBox") is { } box && string.Equals(box.Patterns.Value.Pattern.Value.Value, "#2563EB", StringComparison.Ordinal) ? box : null, "blue hex");
      session.EnterText("LedHexBox", "#172839");
      session.ClickElement("ApplyLedButton");
      session.WaitFor(() => session.FindInApp(cf => cf.ByName("Mug confirmed LED color #172839.")), "mug readback");
   }



   /// <summary>Master notification preference is saved separately from the individual alerts.</summary>
   [Fact]
   public void Notifications_CanBeMuted()
   {
      using var session = new AppSession();
      session.InvokeOverflowMenuItem("NotificationsToggle", "NotificationsMenu");
      session.WaitFor(() => session.ReadSettings().Contains("\"NotificationsEnabled\": false", StringComparison.Ordinal) ? session.MainWindow : null, "notification switch");
   }



   /// <summary>Simulated mug flow: connects, shows live temp and honest battery health, turns heater off, and inspects Diagnostics.</summary>
   [Fact]
   public void DemoMug_ShowsLiveTelemetryControlsAndDiagnostics()
   {
      using var session = new AppSession();

      session.ClickElement("DemoMugButton");
      session.WaitFor(
         () => session.FindInApp(cf => cf.ByAutomationId("CurrentTempHeroText")) is { } text
            && text.Name.Contains("°F", StringComparison.Ordinal)
            ? text
            : null,
         "connected mug temperature readout");

      AutomationElement health = session.WaitForElement("BatteryHealthText");
      Assert.Contains("Not reported by mug", health.Name, StringComparison.Ordinal);

      session.ClickElement("HeaterOffButton");
      session.WaitFor(
         () => session.FindInApp(cf => cf.ByAutomationId("TargetTempHeroText")) is { } text
            && string.Equals(text.Name, "Heater Off", StringComparison.Ordinal)
            ? text
            : null,
         "heater off target readout");

      session.ClickElement("NavDiagnosticsItem");
      session.WaitForElement("StateCopyJsonButton");
      session.WaitForElement("ClearEventsButton");
      session.ClickElement("RawReadButton");
      session.WaitFor(
         () => session.FindInApp(cf => cf.ByAutomationId("RawHexBox")) is { } box && !string.IsNullOrWhiteSpace(box.Patterns.Value.PatternOrDefault?.Value.ValueOrDefault) ? box : null,
         "raw GATT hex value populated after read");
   }
}



/// <summary>UI tests share one desktop, so the collection never runs in parallel.</summary>
[CollectionDefinition("Desktop", DisableParallelization = true)]
public class DesktopCollectionDefinition
{
}
