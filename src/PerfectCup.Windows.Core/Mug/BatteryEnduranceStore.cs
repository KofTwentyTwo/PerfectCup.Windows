/*
 * Copyright (c) 2026 James Maes
 * SPDX-License-Identifier: MIT
 */

using System.Text.Json;


namespace PerfectCup.Windows.Core.Mug;

/// <summary>
/// Atomic, non-throwing JSON store for persistent per-mug battery endurance trials.
/// Shared by both the WinUI desktop app and the CLI companion via <see cref="AppIdentity.Paths"/>.
/// </summary>
public sealed class BatteryEnduranceStore
{
   private readonly string _filePath;



   /// <summary>Creates a store backed by <paramref name="filePath"/>.</summary>
   public BatteryEnduranceStore(string filePath)
   {
      ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
      _filePath = filePath;
   }



   /// <summary>Full path to the backing JSON file.</summary>
   public string FilePath => _filePath;



   /// <summary>Loads and sanitizes persisted endurance data, returning an empty document on missing or corrupt files.</summary>
   public BatteryEnduranceStoreData Load()
   {
      try
      {
         if(!File.Exists(_filePath))
         {
            return new BatteryEnduranceStoreData();
         }

         string json = File.ReadAllText(_filePath);
         BatteryEnduranceStoreData data = JsonSerializer.Deserialize(json, AppSettingsContext.Default.BatteryEnduranceStoreData)
            ?? new BatteryEnduranceStoreData();
         data.Sanitize();
         return data;
      }
      catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException)
      {
         return new BatteryEnduranceStoreData();
      }
   }



   /// <summary>Serializes writers across processes and applies the change to the latest saved data.</summary>
   internal BatteryEnduranceStoreData? Update(Action<BatteryEnduranceStoreData> change)
   {
      try
      {
         string path = Path.GetFullPath(_filePath);
         Directory.CreateDirectory(Path.GetDirectoryName(path)!);
         using var gate = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
         BatteryEnduranceStoreData data = Load();
         change(data);
         return Save(data) ? data : null;
      }
      catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
      {
         return null;
      }
   }



   /// <summary>Atomically writes <paramref name="data"/> to disk, returning false on I/O failure without throwing.</summary>
   public bool Save(BatteryEnduranceStoreData data)
   {
      ArgumentNullException.ThrowIfNull(data);
      data.Sanitize();

      try
      {
         string? directory = Path.GetDirectoryName(_filePath);
         if(!string.IsNullOrEmpty(directory))
         {
            Directory.CreateDirectory(directory);
         }

         string tempPath = _filePath + ".tmp";
         string json = JsonSerializer.Serialize(data, AppSettingsContext.Default.BatteryEnduranceStoreData);
         File.WriteAllText(tempPath, json);
         File.Move(tempPath, _filePath, overwrite: true);
         return true;
      }
      catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
      {
         return false;
      }
   }
}
