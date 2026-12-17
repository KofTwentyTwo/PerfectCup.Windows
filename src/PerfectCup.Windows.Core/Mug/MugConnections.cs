/*
 * Copyright (c) 2026 James Maes
 * SPDX-License-Identifier: MIT
 */

using PerfectCup.Windows.Core.Bluetooth;


namespace PerfectCup.Windows.Core.Mug;

/// <summary>Maintains one independent session per connected mug. Only the active session receives user commands.</summary>
public sealed class MugConnections(EmberMugController initial, AppSettings settings, Func<EmberMugController> createSession) : IAsyncDisposable
{
   private readonly List<EmberMugController> _others = [];
   private readonly HashSet<ulong> _paused = [];
   private bool _loadedPaired;
   private readonly SemaphoreSlim _gate = new(1, 1);
   private readonly CancellationTokenSource _shutdown = new();



   /// <summary>Raised when the controls need to bind to a different mug or the list changes.</summary>
   public event EventHandler? Changed;



   /// <summary>Session shown in the foreground, including while disconnected.</summary>
   public EmberMugController Active { get; private set; } = initial;



   /// <summary>Live sessions in display order.</summary>
   public IEnumerable<EmberMugController> Connected => _others.Prepend(Active).Where(session => session.IsConnected);



   /// <summary>Refreshes live sessions and retries Windows-paired mugs even after a cold start or failed attempt.</summary>
   public async Task PollAsync()
   {
      if(!await _gate.WaitAsync(0))
      {
         return;
      }

      CancellationToken token = _shutdown.Token;
      try
      {
         foreach(EmberMugController session in Connected.ToArray())
         {
            await session.RefreshAllCharacteristicsAsync(token);
         }

         if(Active.IsSimulated || Active.IsScanning)
         {
            return;
         }

         foreach(EmberMugController session in _others.Where(item => !item.IsConnected).ToArray())
         {
            _others.Remove(session);
            await session.DisposeAsync();
            Changed?.Invoke(this, EventArgs.Empty);
         }

         if(!Active.IsConnected && _others.Count > 0)
         {
            await ActivateAsync(_others[0]);
         }

         if(!settings.ConnectMultipleMugs)
         {
            await CloseOthersAsync();
         }

         if((_loadedPaired && !settings.AutoReconnect) || (Active.IsConnected && !settings.ConnectMultipleMugs))
         {
            return;
         }

         await ConnectPairedAsync(token);
      }
      catch(OperationCanceledException) when(token.IsCancellationRequested)
      {
         // Normal shutdown while Windows is waiting on a Bluetooth operation.
      }
      finally
      {
         _gate.Release();
      }
   }



   /// <summary>Tries available candidates with a bounded wait per mug.</summary>
   private async Task ConnectPairedAsync(CancellationToken token)
   {
      // Discovery rows can outlive a Windows pairing. Only use this fresh enumeration.
      IReadOnlyList<DiscoveredMug> paired = await Active.LoadPairedDevicesAsync(token);
      _loadedPaired = true;
      foreach(DiscoveredMug mug in paired.DistinctBy(item => item.BluetoothAddress)
         .OrderByDescending(item => item.BluetoothAddress == settings.LastDeviceAddress))
      {
         ulong address = mug.BluetoothAddress;
         if(!settings.AutoReconnect || Active.IsScanning || (Active.IsConnected && !settings.ConnectMultipleMugs))
         {
            break;
         }

         if(_paused.Contains(address) || Connected.Any(item => item.ConnectedAddress == address))
         {
            continue;
         }

         using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
         attempt.CancelAfter(TimeSpan.FromSeconds(20));
         EmberMugController session = Active.IsConnected ? createSession() : Active;
         try
         {
            await session.ConnectAsync(address, remember: session == Active, attempt.Token);
         }
         catch(OperationCanceledException) when(!token.IsCancellationRequested)
         {
            await session.DisconnectAsync(cancellationToken: token);
         }
         finally
         {
            if(session != Active)
            {
               if(session.IsConnected)
               {
                  _others.Add(session);
                  Changed?.Invoke(this, EventArgs.Empty);
               }
               else
               {
                  await session.DisposeAsync();
               }
            }
         }
      }
   }



   /// <summary>Switches to an open session without dropping it or starts a manual connection.</summary>
   public async Task ConnectAsync(ulong address)
   {
      await _gate.WaitAsync();
      try
      {
         _paused.Remove(address);
         EmberMugController? existing = Connected.FirstOrDefault(session => session.ConnectedAddress == address);
         if(existing is not null)
         {
            if(existing != Active)
            {
               await ActivateAsync(existing);
            }
         }
         else if(Active.IsConnected && settings.ConnectMultipleMugs && !Active.IsSimulated)
         {
            EmberMugController session = createSession();
            await session.ConnectAsync(address, remember: false);
            if(session.IsConnected)
            {
               await ActivateAsync(session);
            }
            else
            {
               Active.StatusMessage = session.StatusMessage;
               await session.DisposeAsync();
            }
         }
         else
         {
            await Active.ConnectAsync(address);
         }
      }
      finally
      {
         _gate.Release();
      }
   }



   /// <summary>Honors an explicit disconnect until manual reconnection or the next app launch.</summary>
   public async Task DisconnectAsync()
   {
      EmberMugController requested = Active;
      await _gate.WaitAsync();
      try
      {
         _paused.Add(requested.ConnectedAddress);
         await requested.DisconnectAsync();
         if(_others.FirstOrDefault(item => item.IsConnected) is { } next)
         {
            await ActivateAsync(next);
         }
      }
      finally
      {
         _gate.Release();
      }
   }



   /// <summary>Closes physical sessions before entering the demo, then resumes discovery on return.</summary>
   public async Task SwitchTransportAsync(IEmberBluetoothTransport transport)
   {
      await _gate.WaitAsync();
      try
      {
         await CloseOthersAsync();
         await Active.SwitchTransportAsync(transport);
         if(Active.IsSimulated)
         {
            await Active.ConnectAsync(SimulatedEmberTransport.DefaultAddress);
         }
      }
      finally
      {
         _gate.Release();
      }

      await PollAsync();
   }



   /// <inheritdoc/>
   public async ValueTask DisposeAsync()
   {
      await _shutdown.CancelAsync();
      await _gate.WaitAsync();
      await CloseOthersAsync();
      await Active.DisposeAsync();
      _gate.Dispose();
      _shutdown.Dispose();
   }



   /// <summary>Moves foreground controls and preference to a live session.</summary>
   private async Task ActivateAsync(EmberMugController session)
   {
      _others.Remove(session);
      EmberMugController previous = Active;
      Active = session;
      if(previous.IsConnected)
      {
         _others.Add(previous);
      }
      else
      {
         await previous.DisposeAsync();
      }

      Active.RememberActiveMug();
      Changed?.Invoke(this, EventArgs.Empty);
      await Active.LoadPairedDevicesAsync();
   }



   /// <summary>Releases extra Bluetooth handles when multiple connections are disabled.</summary>
   private async Task CloseOthersAsync()
   {
      if(_others.Count == 0)
      {
         return;
      }

      foreach(EmberMugController session in _others)
      {
         await session.DisposeAsync();
      }

      _others.Clear();
      Changed?.Invoke(this, EventArgs.Empty);
   }
}
