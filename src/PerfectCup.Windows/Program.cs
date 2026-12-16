/*
 * Copyright (c) 2026 James Maes
 * SPDX-License-Identifier: MIT
 */

using System.Security.Cryptography;
using System.Text;
using Microsoft.UI.Dispatching;
using Microsoft.Windows.AppLifecycle;
using Velopack;


namespace PerfectCup.Windows;

/// <summary>
/// Custom entry point (DISABLE_XAML_GENERATED_MAIN) so Velopack handles install/update/uninstall
/// hooks first, followed by single-instance activation and WinUI startup.
/// </summary>
public static class Program
{
   /// <summary>Whether this launch was started with <c>--minimized</c> (for example, from Windows sign-in).</summary>
   internal static bool StartMinimized { get; private set; }



   /// <summary>Runs Velopack hooks, enforces single-instance activation per data directory, then starts WinUI.</summary>
   [STAThread]
   private static void Main(string[] args)
   {
      VelopackApp.Build().Run();
      StartMinimized = args.Any(arg => string.Equals(arg, "--minimized", StringComparison.OrdinalIgnoreCase));

      WinRT.ComWrappersSupport.InitializeComWrappers();

      if(TryRedirectToRunningInstance())
      {
         return;
      }

      Microsoft.UI.Xaml.Application.Start(callbackParams =>
      {
         SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
         _ = new App();
      });
   }



   /// <summary>
   /// Registers a per-data-directory single-instance key. If another instance already owns it,
   /// redirects activation to that instance and returns true so the duplicate exits immediately.
   /// </summary>
   private static bool TryRedirectToRunningInstance()
   {
      try
      {
         string key = BuildInstanceKey();
         var instance = AppInstance.FindOrRegisterForKey(key);
         if(!instance.IsCurrent)
         {
            AppActivationArguments args = AppInstance.GetCurrent().GetActivatedEventArgs();
            instance.RedirectActivationToAsync(args).AsTask().GetAwaiter().GetResult();
            return true;
         }

         instance.Activated += (_, _) => App.ActivateExistingMainWindow();
         return false;
      }
      catch(Exception)
      {
         // If AppLifecycle registration is unavailable in a restricted environment, proceed normally.
         return false;
      }
   }



   /// <summary>Derives a stable key scoped to the active data folder so isolated UI tests never collide.</summary>
   private static string BuildInstanceKey()
   {
      byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(AppIdentity.Paths.DataRoot.ToUpperInvariant()));
      return $"{AppIdentity.Info.Id}-{Convert.ToHexString(hash.AsSpan(0, 6))}";
   }
}
