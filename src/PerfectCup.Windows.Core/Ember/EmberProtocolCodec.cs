/*
 * Copyright (c) 2026 James Maes
 * SPDX-License-Identifier: MIT
 */

using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;


namespace PerfectCup.Windows.Core.Ember;

/// <summary>
/// Stateless binary encoder and decoder for the Ember Mug Bluetooth LE GATT protocol.
/// Every decoder treats incoming BLE bytes as untrusted input and rejects malformed payloads without throwing.
/// </summary>
public static partial class EmberProtocolCodec
{
   private const byte Mug3Generation = 5;
   private const byte UnsetTimezoneOffset = 0x80;
   private const int MaxMugNameLength = 16;

   [GeneratedRegex(@"^[A-Za-z0-9,.\[\]#\(\)!""';:\|\-_+<>%= ]{1,16}\z", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant)]
   private static partial Regex ValidMugNamePattern();



   /// <summary>Decodes a 2-byte little-endian temperature in hundredths of a degree Celsius.</summary>
   public static double? DecodeTemperatureCelsius(ReadOnlySpan<byte> data)
   {
      if(data.Length < 2)
      {
         return null;
      }

      ushort raw = BinaryPrimitives.ReadUInt16LittleEndian(data[0..2]);
      return Math.Round(raw * 0.01, 2);
   }



   /// <summary>
   /// Encodes a target temperature in Celsius (either 0 for heater off, or 49.0..63.0°C)
   /// into the 2-byte little-endian payload expected by characteristic 0x0003.
   /// </summary>
   public static byte[] EncodeTargetTemperatureCelsius(double celsius)
   {
      if(celsius is not (0 or >= TemperaturePreset.MinCelsius and <= TemperaturePreset.MaxCelsius))
      {
         throw new ArgumentOutOfRangeException(
            nameof(celsius),
            celsius,
            $"Target temperature must be 0 (off) or between {TemperaturePreset.MinCelsius} and {TemperaturePreset.MaxCelsius} °C.");
      }

      ushort raw = (ushort)Math.Round(celsius * 100.0, MidpointRounding.AwayFromZero);
      byte[] bytes = new byte[2];
      BinaryPrimitives.WriteUInt16LittleEndian(bytes, raw);
      return bytes;
   }



   /// <summary>Converts Celsius to Fahrenheit.</summary>
   public static double CelsiusToFahrenheit(double celsius) => (celsius * 9.0 / 5.0) + 32.0;



   /// <summary>Converts Fahrenheit to Celsius.</summary>
   public static double FahrenheitToCelsius(double fahrenheit) => (fahrenheit - 32.0) * 5.0 / 9.0;



   /// <summary>Formats a Celsius value in the requested display unit.</summary>
   public static string FormatTemperature(double celsius, EmberTemperatureUnit unit, bool includeDecimal = true)
   {
      double display = unit == EmberTemperatureUnit.Fahrenheit ? CelsiusToFahrenheit(celsius) : celsius;
      string suffix = unit == EmberTemperatureUnit.Fahrenheit ? "°F" : "°C";
      return includeDecimal
         ? string.Create(CultureInfo.InvariantCulture, $"{display:0.0}{suffix}")
         : string.Create(CultureInfo.InvariantCulture, $"{Math.Round(display, MidpointRounding.AwayFromZero):0}{suffix}");
   }



   /// <summary>Decodes the temperature unit characteristic (0 = Celsius, 1 = Fahrenheit).</summary>
   public static EmberTemperatureUnit? DecodeTemperatureUnit(ReadOnlySpan<byte> data)
   {
      if(data.Length < 1)
      {
         return null;
      }

      return data[0] == 1 ? EmberTemperatureUnit.Fahrenheit : EmberTemperatureUnit.Celsius;
   }



   /// <summary>Encodes the temperature unit byte for characteristic 0x0004.</summary>
   public static byte[] EncodeTemperatureUnit(EmberTemperatureUnit unit) => [(byte)unit];



   /// <summary>Decodes the liquid state byte from characteristic 0x0008.</summary>
   public static EmberLiquidState DecodeLiquidState(ReadOnlySpan<byte> data)
   {
      if(data.Length < 1)
      {
         return EmberLiquidState.Unknown;
      }

      return data[0] switch
      {
         0 => EmberLiquidState.Standby,
         1 => EmberLiquidState.Empty,
         2 => EmberLiquidState.Filling,
         3 => EmberLiquidState.ColdNoTempControl,
         4 => EmberLiquidState.Cooling,
         5 => EmberLiquidState.Heating,
         6 => EmberLiquidState.TargetTemperature,
         7 => EmberLiquidState.WarmNoTempControl,
         _ => EmberLiquidState.Unknown,
      };
   }



   /// <summary>Returns a user-facing label for a liquid state.</summary>
   public static string FormatLiquidState(EmberLiquidState state) => state switch
   {
      EmberLiquidState.Standby => "Standby",
      EmberLiquidState.Empty => "Empty",
      EmberLiquidState.Filling => "Filling",
      EmberLiquidState.ColdNoTempControl => "Cold (No Control)",
      EmberLiquidState.Cooling => "Cooling",
      EmberLiquidState.Heating => "Heating",
      EmberLiquidState.TargetTemperature => "At Target",
      EmberLiquidState.WarmNoTempControl => "Warm (No Control)",
      _ => "Unknown",
   };



   /// <summary>Decodes the raw liquid level integer from characteristic 0x0005.</summary>
   public static int? DecodeLiquidLevel(ReadOnlySpan<byte> data)
   {
      if(data.Length < 1)
      {
         return null;
      }

      return data[0];
   }



   /// <summary>Converts raw liquid level (0..30 on standard mugs, 0..100 on travel mugs) to a percentage.</summary>
   public static int LiquidLevelToPercent(int rawLevel, EmberDeviceType deviceType)
   {
      int maxLevel = deviceType == EmberDeviceType.TravelMug ? 100 : 30;
      double scaled = Math.Clamp(rawLevel, 0, maxLevel) * 100.0 / maxLevel;
      return (int)Math.Round(scaled, MidpointRounding.AwayFromZero);
   }



   /// <summary>Decodes a UTF-8 mug name from characteristic 0x0001, stripping trailing null bytes.</summary>
   public static string DecodeMugName(ReadOnlySpan<byte> data)
   {
      if(data.Length == 0)
      {
         return "";
      }

      return Encoding.UTF8.GetString(data).TrimEnd('\0');
   }



   /// <summary>Checks whether a mug name conforms to Ember's 1..16 character ASCII allowlist.</summary>
   public static bool IsValidMugName(string? name)
      => !string.IsNullOrWhiteSpace(name) && name.Length <= MaxMugNameLength && ValidMugNamePattern().IsMatch(name);



   /// <summary>Encodes a validated mug name for characteristic 0x0001.</summary>
   public static byte[] EncodeMugName(string name)
   {
      if(!IsValidMugName(name))
      {
         throw new ArgumentException("Mug name must be 1 to 16 allowed ASCII characters.", nameof(name));
      }

      return Encoding.UTF8.GetBytes(name);
   }



   /// <summary>Decodes the 5-byte Unix timestamp + signed timezone hour offset from characteristic 0x0006.</summary>
   public static DateTimeOffset? DecodeDateTimeZone(ReadOnlySpan<byte> data)
   {
      if(data.Length < 4)
      {
         return null;
      }

      uint unixSeconds = BinaryPrimitives.ReadUInt32LittleEndian(data[0..4]);
      if(unixSeconds == 0)
      {
         return null;
      }

      var utc = DateTimeOffset.FromUnixTimeSeconds(unixSeconds);
      if(data.Length < 5 || data[4] == UnsetTimezoneOffset)
      {
         return utc;
      }

      sbyte offsetHours = unchecked((sbyte)data[4]);
      if(offsetHours is < -14 or > 14)
      {
         return utc;
      }

      return utc.ToOffset(TimeSpan.FromHours(offsetHours));
   }



   /// <summary>Encodes a <see cref="DateTimeOffset"/> into the 5-byte payload expected by characteristic 0x0006.</summary>
   public static byte[] EncodeDateTimeZone(DateTimeOffset value)
   {
      long unixSeconds = Math.Clamp(value.ToUnixTimeSeconds(), 0L, uint.MaxValue);
      int offsetHours = Math.Clamp((int)Math.Truncate(value.Offset.TotalHours), -14, 14);
      byte[] bytes = new byte[5];
      BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0, 4), (uint)unixSeconds);
      bytes[4] = unchecked((byte)(sbyte)offsetHours);
      return bytes;
   }



   /// <summary>Decodes the DSK (characteristic 0x000E) as base64 text.</summary>
   public static string DecodeDsk(ReadOnlySpan<byte> data)
      => data.Length == 0 ? "" : Convert.ToBase64String(data);



   /// <summary>Decodes the UDSK (characteristic 0x000F), returning null when unset (empty or all zero bytes).</summary>
   public static string? DecodeUdsk(ReadOnlySpan<byte> data)
   {
      if(data.Length == 0)
      {
         return null;
      }

      bool allZero = true;
      foreach(byte value in data)
      {
         if(value != 0)
         {
            allZero = false;
            break;
         }
      }

      return allZero ? null : Convert.ToBase64String(data);
   }



   /// <summary>Encodes a UDSK string using Ember's base64-encoded UTF-8 format.</summary>
   public static byte[] EncodeUdsk(string udsk)
   {
      ArgumentException.ThrowIfNullOrWhiteSpace(udsk);
      string encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(udsk));
      return Encoding.UTF8.GetBytes(encoded);
   }



   /// <summary>Decodes the Travel Mug audio volume level from characteristic 0x0009.</summary>
   public static EmberVolumeLevel? DecodeVolumeLevel(ReadOnlySpan<byte> data)
   {
      if(data.Length < 1)
      {
         return null;
      }

      return data[0] switch
      {
         0 => EmberVolumeLevel.Low,
         1 => EmberVolumeLevel.Medium,
         2 => EmberVolumeLevel.High,
         _ => null,
      };
   }



   /// <summary>Encodes a Travel Mug volume level byte for characteristic 0x0009.</summary>
   public static byte[] EncodeVolumeLevel(EmberVolumeLevel level) => [(byte)level];



   /// <summary>Decodes the battery voltage byte from control register data (characteristic 0x0011).</summary>
   public static int? DecodeBatteryVoltage(ReadOnlySpan<byte> data)
      => data.Length < 1 ? null : data[0];



   /// <summary>Decodes the push event identifier from characteristic 0x0012.</summary>
   public static EmberPushEventKind DecodePushEvent(ReadOnlySpan<byte> data)
   {
      if(data.Length < 1)
      {
         return EmberPushEventKind.Unknown;
      }

      return data[0] switch
      {
         1 => EmberPushEventKind.BatteryChanged,
         2 => EmberPushEventKind.ChargerConnected,
         3 => EmberPushEventKind.ChargerDisconnected,
         4 => EmberPushEventKind.TargetTemperatureChanged,
         5 => EmberPushEventKind.DrinkTemperatureChanged,
         6 => EmberPushEventKind.AuthInfoNotFound,
         7 => EmberPushEventKind.LiquidLevelChanged,
         8 => EmberPushEventKind.LiquidStateChanged,
         9 => EmberPushEventKind.BatteryVoltageStateChanged,
         _ => EmberPushEventKind.Unknown,
      };
   }



   /// <summary>Formats a 48-bit Bluetooth address as colon-separated uppercase hex bytes.</summary>
   public static string FormatBluetoothAddress(ulong address)
      => string.Create(
         CultureInfo.InvariantCulture,
         $"{(address >> 40) & 0xFF:X2}:{(address >> 32) & 0xFF:X2}:{(address >> 24) & 0xFF:X2}:{(address >> 16) & 0xFF:X2}:{(address >> 8) & 0xFF:X2}:{address & 0xFF:X2}");



   /// <summary>Formats raw bytes as space-separated uppercase hex pairs.</summary>
   public static string FormatHex(ReadOnlySpan<byte> data)
   {
      if(data.Length == 0)
      {
         return "";
      }

      var builder = new StringBuilder((data.Length * 3) - 1);
      for(int index = 0; index < data.Length; index++)
      {
         if(index > 0)
         {
            builder.Append(' ');
         }

         builder.Append(CultureInfo.InvariantCulture, $"{data[index]:X2}");
      }

      return builder.ToString();
   }



   /// <summary>
   /// Parses a hex byte string (space, colon, hyphen, or unseparated uppercase/lowercase hex pairs)
   /// into raw bytes for interactive GATT writes. Rejects empty, odd-length, oversized (&gt; 64 bytes), or non-hex input.
   /// </summary>
   public static bool TryParseHexBytes(string? hexText, out byte[] bytes)
   {
      bytes = [];
      if(string.IsNullOrWhiteSpace(hexText))
      {
         return false;
      }

      var hexDigits = new StringBuilder(hexText.Length);
      foreach(char ch in hexText)
      {
         if(ch is ' ' or ':' or '-' or '\t')
         {
            continue;
         }

         if(!Uri.IsHexDigit(ch))
         {
            return false;
         }

         hexDigits.Append(ch);
      }

      if(hexDigits.Length == 0 || (hexDigits.Length & 1) != 0 || hexDigits.Length > 128)
      {
         return false;
      }

      string normalized = hexDigits.ToString();
      byte[] parsed = new byte[normalized.Length / 2];
      for(int index = 0; index < parsed.Length; index++)
      {
         parsed[index] = byte.Parse(normalized.AsSpan(index * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
      }

      bytes = parsed;
      return true;
   }



   /// <summary>
   /// Identifies the Ember model and enclosure colour from BLE advertisement manufacturer data,
   /// advertised service UUIDs, and local device name.
   /// </summary>
   public static EmberModelInfo DecodeModelInfo(
      ushort? companyId,
      ReadOnlySpan<byte> manufacturerData,
      IReadOnlyList<Guid> serviceUuids,
      string? localName)
   {
      if(companyId is EmberUuids.EmberCompanyId or EmberUuids.TestingCompanyId && manufacturerData.Length > 0)
      {
         if(manufacturerData.Length < 4)
         {
            int signedId = ReadBigEndianSignedInt(manufacturerData);
            EmberDeviceModel model = ResolveModelFromSingleId(signedId, serviceUuids);
            EmberDeviceColour colour = ResolveColourFromId(signedId);
            return new EmberModelInfo(model, colour);
         }

         int modelId = manufacturerData[1];
         int generation = manufacturerData[2];
         int colourId = manufacturerData[3];
         return new EmberModelInfo(
            ResolveModelFromIdAndGeneration(modelId, generation),
            ResolveColourFromId(colourId));
      }

      return new EmberModelInfo(GuessModelFromName(localName, serviceUuids), EmberDeviceColour.Unknown);
   }



   /// <summary>Produces a human-readable summary of a raw GATT characteristic payload for the debugger.</summary>
   public static string DescribeCharacteristicValue(Guid characteristicUuid, ReadOnlySpan<byte> data, EmberTemperatureUnit unit = EmberTemperatureUnit.Celsius)
   {
      if(data.Length == 0)
      {
         return "(empty)";
      }

      return EmberUuids.TryGetCharacteristicKind(characteristicUuid) switch
      {
         EmberCharacteristicKind.MugName => DecodeMugName(data),
         EmberCharacteristicKind.CurrentTemperature or EmberCharacteristicKind.TargetTemperature
            => DecodeTemperatureCelsius(data) is { } temp
               ? temp == 0 ? "Off (0.0°C)" : FormatTemperature(temp, unit)
               : FormatHex(data),
         EmberCharacteristicKind.TemperatureUnit
            => DecodeTemperatureUnit(data) == EmberTemperatureUnit.Fahrenheit ? "Fahrenheit (°F)" : "Celsius (°C)",
         EmberCharacteristicKind.LiquidLevel
            => DecodeLiquidLevel(data) is { } level
               ? string.Create(CultureInfo.InvariantCulture, $"{level} (raw)")
               : FormatHex(data),
         EmberCharacteristicKind.DateTimeAndZone
            => DecodeDateTimeZone(data) is { } timestamp
               ? timestamp.ToString("O", CultureInfo.InvariantCulture)
               : FormatHex(data),
         EmberCharacteristicKind.Battery
            => EmberBatteryInfo.TryFromBytes(data) is { } battery
               ? battery.TemperatureCelsius is { } batteryTemp
                  ? string.Create(CultureInfo.InvariantCulture, $"{battery.Percent}% ({(battery.OnChargingBase ? "Charging" : "Battery")}, {batteryTemp:0.0}°C)")
                  : string.Create(CultureInfo.InvariantCulture, $"{battery.Percent}% ({(battery.OnChargingBase ? "Charging" : "Battery")})")
               : FormatHex(data),
         EmberCharacteristicKind.LiquidState => FormatLiquidState(DecodeLiquidState(data)),
         EmberCharacteristicKind.Volume
            => DecodeVolumeLevel(data) is { } volume ? volume.ToString() : FormatHex(data),
         EmberCharacteristicKind.Firmware
            => EmberFirmwareInfo.TryFromBytes(data) is { } fw
               ? string.Create(CultureInfo.InvariantCulture, $"FW {fw.FirmwareVersion} / HW {fw.HardwareVersion} / BL {fw.BootloaderVersion}")
               : FormatHex(data),
         EmberCharacteristicKind.MugId
            => EmberMugMeta.TryFromBytes(data) is { } meta
               ? string.Create(CultureInfo.InvariantCulture, $"ID {meta.MugId}, S/N {meta.SerialNumber}")
               : FormatHex(data),
         EmberCharacteristicKind.Dsk => DecodeDsk(data),
         EmberCharacteristicKind.Udsk => DecodeUdsk(data) ?? "(unset)",
         EmberCharacteristicKind.ControlRegisterData
            => DecodeBatteryVoltage(data) is { } voltage
               ? string.Create(CultureInfo.InvariantCulture, $"Byte0={voltage} ({FormatHex(data)})")
               : FormatHex(data),
         EmberCharacteristicKind.PushEvent => DecodePushEvent(data).ToString(),
         EmberCharacteristicKind.LedColor
            => EmberLedColor.TryFromBytes(data) is { } led ? led.ToRgbaHex() : FormatHex(data),
         _ => FormatHex(data),
      };
   }



   /// <summary>Reads 1 to 3 bytes as a signed big-endian integer for short Ember manufacturer payloads.</summary>
   private static int ReadBigEndianSignedInt(ReadOnlySpan<byte> data)
   {
      int value = (sbyte)data[0];
      for(int index = 1; index < data.Length; index++)
      {
         value = (value << 8) | data[index];
      }

      return value;
   }



   /// <summary>Maps a colour identifier from BLE advertisement bytes to an <see cref="EmberDeviceColour"/>.</summary>
   private static EmberDeviceColour ResolveColourFromId(int colourId) => colourId switch
   {
      -127 or -63 or 1 or 14 or 65 => EmberDeviceColour.Black,
      -126 or -62 or 2 or 130 => EmberDeviceColour.White,
      -120 or -117 or -56 or -53 or 8 or 11 => EmberDeviceColour.Red,
      -131 or -125 or -61 or 3 or 51 or 83 => EmberDeviceColour.Copper,
      -124 or -60 => EmberDeviceColour.RoseGold,
      -123 or -59 => EmberDeviceColour.StainlessSteel,
      -122 => EmberDeviceColour.Gold,
      -57 => EmberDeviceColour.Blue,
      -55 => EmberDeviceColour.Grey,
      -52 => EmberDeviceColour.SageGreen,
      -51 => EmberDeviceColour.Sandstone,
      _ => EmberDeviceColour.Unknown,
   };



   /// <summary>Maps legacy 1-3 byte manufacturer payloads and service UUIDs to an Ember model.</summary>
   private static EmberDeviceModel ResolveModelFromSingleId(int modelId, IReadOnlyList<Guid> serviceUuids)
   {
      if(ContainsTravelMugService(serviceUuids))
      {
         return EmberDeviceModel.TravelMug12Oz;
      }

      return modelId switch
      {
         1 or 2 or 3 => EmberDeviceModel.Mug1TenOz,
         65 => EmberDeviceModel.Mug1FourteenOz,
         -51 or -59 or -63 or -61 or -62 or 120 => EmberDeviceModel.Mug2FourteenOz,
         -60 => EmberDeviceModel.Cup6Oz,
         -127 or -126 or -125 or -124 or -123 or -122 or -120 or -117 or -57 or -56 or -55 or -53 or -52 or 83 or 131 => EmberDeviceModel.Mug2TenOz,
         _ => EmberDeviceModel.Unknown,
      };
   }



   /// <summary>Maps 4+ byte manufacturer model and generation bytes to an Ember model.</summary>
   private static EmberDeviceModel ResolveModelFromIdAndGeneration(int modelId, int generation) => (modelId, generation) switch
   {
      (1, Mug3Generation) => EmberDeviceModel.Mug3TenOz,
      (2, Mug3Generation) => EmberDeviceModel.Mug3FourteenOz,
      (1, < 2) => EmberDeviceModel.Mug1TenOz,
      (1, >= 2) => EmberDeviceModel.Mug2TenOz,
      (2 or 120, < 2) => EmberDeviceModel.Mug1FourteenOz,
      (2 or 120, >= 2) => EmberDeviceModel.Mug2FourteenOz,
      (3, _) => EmberDeviceModel.TravelMug12Oz,
      (8, _) => EmberDeviceModel.Cup6Oz,
      (9, _) => EmberDeviceModel.Tumbler16Oz,
      _ => EmberDeviceModel.Unknown,
   };



   /// <summary>Fallback model inference from advertised service UUIDs and local device name.</summary>
   private static EmberDeviceModel GuessModelFromName(string? localName, IReadOnlyList<Guid> serviceUuids)
   {
      if(ContainsTravelMugService(serviceUuids))
      {
         return EmberDeviceModel.TravelMug12Oz;
      }

      if(string.IsNullOrWhiteSpace(localName))
      {
         return EmberDeviceModel.Unknown;
      }

      if(localName.Contains("Travel", StringComparison.OrdinalIgnoreCase))
      {
         return EmberDeviceModel.TravelMug12Oz;
      }

      if(localName.Contains("Cup", StringComparison.OrdinalIgnoreCase))
      {
         return EmberDeviceModel.Cup6Oz;
      }

      return EmberDeviceModel.Unknown;
   }



   /// <summary>Returns whether any advertised service UUID identifies an Ember Travel Mug.</summary>
   private static bool ContainsTravelMugService(IReadOnlyList<Guid> serviceUuids)
   {
      foreach(Guid uuid in serviceUuids)
      {
         if(uuid == EmberUuids.TravelMugService || uuid == EmberUuids.TravelMugServiceAlt)
         {
            return true;
         }
      }

      return false;
   }
}
