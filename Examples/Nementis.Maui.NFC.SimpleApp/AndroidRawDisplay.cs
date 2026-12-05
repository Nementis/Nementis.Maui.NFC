using System.Globalization;
using Nementis.Maui.NFC.AndroidExtensions;

namespace Nementis.Maui.NFC.SimpleApp;

/// <summary>Formats explicit Android raw metadata and validates user input without inventing native commands.</summary>
internal static class AndroidRawDisplay {
  /// <summary>Decodes complete hexadecimal bytes with optional whitespace, never adding headers, flags, CRC or payload.</summary>
  /// <param name="text">The caller's command text, without 0x prefixes or separators other than whitespace.</param>
  /// <returns>The exact command bytes supplied by the user.</returns>
  /// <exception cref="FormatException">The command is empty, contains nonhexadecimal characters or has an incomplete byte.</exception>
  internal static byte[] ParseCommand(string? text) {
    var compact = string.Concat((text ?? "").Where(character => !char.IsWhiteSpace(character)));
    if (compact.Length == 0) throw new FormatException("Enter a tag-specific command; no default command is supplied.");
    return Convert.FromHexString(compact);
  }

  /// <summary>Validates an optional positive millisecond value without substituting a hidden native or software timeout.</summary>
  /// <param name="text">The user input, or blank for no requested value.</param>
  /// <returns>The positive requested duration, or null when no value was supplied.</returns>
  /// <exception cref="FormatException">The nonblank input is not a strictly positive 32-bit millisecond value.</exception>
  internal static int? ParseMilliseconds(string? text) {
    if (string.IsNullOrWhiteSpace(text)) return null;
    if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value <= 0) {
      throw new FormatException("Timeouts must be positive whole milliseconds, or blank to leave them unchanged.");
    }
    return value;
  }

  /// <summary>Shows every implemented typed metadata field without treating protocol statuses as transport errors.</summary>
  /// <param name="metadata">The exact technology's copied native metadata.</param>
  /// <returns>Technology-specific metadata with explicit native timeout absence and no RF-presence promise.</returns>
  internal static string DescribeMetadata(AndroidNfcRawMetadata metadata) {
    var common = $"Technology: {metadata.Technology}\nMax request: {metadata.MaxTransceiveLength} bytes"
      + $"\nNative timeout: {(metadata.NativeTimeoutMilliseconds is { } value ? $"{value} ms" : "Not exposed by Android")}";
    return common + (metadata switch {
      AndroidIsoDepMetadata iso => $"\nExtended-length APDU device support: {iso.IsExtendedLengthApduSupported}"
        + $"\nHistorical bytes: {Hex(iso.HistoricalBytes)}\nHigh-layer response: {Hex(iso.HighLayerResponse)}",
      AndroidNfcAMetadata a => $"\nATQA: {Hex(a.Atqa)}\nSAK: {a.Sak:X4}",
      AndroidNfcBMetadata b => $"\nApplication data: {Hex(b.ApplicationData)}\nProtocol info: {Hex(b.ProtocolInfo)}",
      AndroidNfcFMetadata f => $"\nManufacturer: {Hex(f.Manufacturer)}\nSystem code: {Hex(f.SystemCode)}",
      AndroidNfcVMetadata v => $"\nDSFID: {v.DsfId:X2}\nDiscovery response flags: {v.ResponseFlags:X2}",
      AndroidMifareClassicMetadata classic => $"\nNative Classic type: {classic.NativeType}\nSize: {classic.SizeBytes} bytes"
        + $"\nSectors: {classic.SectorCount}\nBlocks: {classic.BlockCount} (16 bytes each)",
      AndroidMifareUltralightMetadata ultralight => $"\nNative Ultralight type hint: {ultralight.NativeType}"
        + "\nPage size: 4 bytes. ReadPages returns 4 pages. Capacity/writable ranges are tag-dependent.",
      _ => ""
    });
  }

  /// <summary>Distinguishes absent activation data from an empty native metadata buffer.</summary>
  /// <param name="bytes">The immutable native metadata or null for absence.</param>
  /// <returns>The exact hexadecimal data, an empty-data marker, or an absence marker.</returns>
  private static string Hex(System.Collections.Immutable.ImmutableArray<byte>? bytes) =>
    bytes is not { } value ? "Not supplied" : value.IsEmpty ? "(empty)" : Convert.ToHexString(value.AsSpan());
}
