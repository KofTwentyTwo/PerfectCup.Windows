/*
 * Copyright (c) 2026 James Maes
 * SPDX-License-Identifier: MIT
 */

using PerfectCup.Windows.Core.Ember;


namespace PerfectCup.Windows.Core.Bluetooth;

/// <summary>One raw GATT characteristic observation shown in the debugging window.</summary>
public sealed record GattCharacteristicSnapshot(
   Guid ServiceUuid,
   Guid CharacteristicUuid,
   string Name,
   string Properties,
   byte[] RawBytes,
   string HexValue,
   string DecodedValue,
   string? ReadError,
   DateTimeOffset UpdatedUtc)
{
   /// <summary>Hex display safe for the always-visible characteristic list.</summary>
   public string DisplayHex => IsSecret ? "[REDACTED]" : HexValue;



   /// <summary>Decoded display safe for the always-visible characteristic list.</summary>
   public string DisplayValue => IsSecret ? "[REDACTED]" : DecodedValue;



   /// <summary>Whether this row represents a mug credential.</summary>
   private bool IsSecret => CharacteristicUuid == EmberUuids.Dsk || CharacteristicUuid == EmberUuids.Udsk;
}
