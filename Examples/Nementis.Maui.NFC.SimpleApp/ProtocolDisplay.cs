using System.Collections.Immutable;
using System.Globalization;

namespace Nementis.Maui.NFC.SimpleApp;

/// <summary>Validates semantic portable-protocol input and displays protocol status independently of transport success.</summary>
internal static class ProtocolDisplay {
  /// <summary>Parses exact hex bytes, permitting whitespace but never inventing padding or protocol framing.</summary>
  /// <param name="text">User-supplied hex; null is permitted only when empty data is allowed.</param>
  /// <param name="length">The required byte count, or null to accept any count including zero.</param>
  /// <returns>The copied bytes in user-specified order.</returns>
  /// <exception cref="FormatException">Hex is malformed or does not match the required byte count.</exception>
  internal static byte[] ParseBytes(string? text, int? length = null) {
    var bytes = Convert.FromHexString(string.Concat((text ?? "").Where(character => !char.IsWhiteSpace(character))));
    if (length is { } required && bytes.Length != required)
      throw new FormatException($"Enter exactly {required} bytes in hexadecimal.");
    return bytes;
  }

  /// <summary>Parses a semantic ISO 7816 command without accepting a raw Android frame or an encoded Lc/Le field.</summary>
  /// <param name="header">Exactly four bytes: CLA, INS, P1 and P2.</param>
  /// <param name="data">Optional hex data; Lc is constructed by the library.</param>
  /// <param name="expectedLength">Optional decimal Le from 1-65536; empty means absent, not zero.</param>
  /// <returns>The immutable semantic command, conservatively declared potentially mutating.</returns>
  /// <exception cref="FormatException">A header, data or semantic length is invalid.</exception>
  internal static NfcApduCommand ParseApdu(string? header, string? data, string? expectedLength) {
    var bytes = ParseBytes(header, 4);
    var payload = ParseBytes(data);
    if (payload.Length > 65535) throw new FormatException("APDU data must not exceed 65535 bytes.");
    int? expected = string.IsNullOrWhiteSpace(expectedLength) ? null : ParseNumber(expectedLength, 65536);
    if (expected == 0) throw new FormatException("Le must be 1-65536, or empty to omit it.");
    return new(bytes[0], bytes[1], bytes[2], bytes[3], payload.ToImmutableArray(), expected);
  }

  /// <summary>Parses an explicit decimal block/page address without guessing a default.</summary>
  /// <param name="text">The decimal integer.</param>
  /// <param name="maximum">The inclusive command-specific maximum.</param>
  /// <returns>The requested address or length.</returns>
  /// <exception cref="FormatException">Input is absent, signed, malformed or outside the permitted range.</exception>
  internal static int ParseNumber(string? text, int maximum) =>
    int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value >= 0 && value <= maximum
      ? value : throw new FormatException($"Enter a decimal number from 0 through {maximum}.");

  /// <summary>Shows copied APDU data and both status bytes without treating
  ///   9000 or transport success as universal application success.</summary>
  /// <param name="response">The structured response.</param>
  /// <returns>Hex data and the exact status word, with an explicit no-replay explanation.</returns>
  internal static string Describe(NfcApduResponse response) =>
    $"Data: {Convert.ToHexString(response.Data.AsSpan())}\nSW1/SW2: {response.Sw1:X2}{response.Sw2:X2}"
    + "\nApplication interprets this status. No 61xx/6Cxx follow-up was sent.";

  /// <summary>Shows all ISO 15693 response fields, including a tag rejection on a successful native transport.</summary>
  /// <param name="response">The unmodified response flags, optional error and data.</param>
  /// <returns>Protocol status and hex data without an optimistic write-success message.</returns>
  internal static string Describe(NfcIso15693Response response) =>
    $"Flags: {response.Flags:X2}; tag error: {(response.ErrorCode is { } error ? error.ToString("X2") : "none")}"
    + $"\nData: {Convert.ToHexString(response.Data.AsSpan())}";

  /// <summary>Shows both FeliCa status flags rather than collapsing a tag failure to transport success.</summary>
  /// <param name="response">The tag's status and ordered block data.</param>
  /// <returns>Both flags and the complete copied data.</returns>
  internal static string Describe(NfcFeliCaResponse response) =>
    $"StatusFlag1/2: {response.StatusFlag1:X2}/{response.StatusFlag2:X2}"
    + $"\nData: {Convert.ToHexString(response.Data.AsSpan())}";

  /// <summary>Shows the exact selected command set, native limit and outstanding experimental evidence.</summary>
  /// <param name="capabilities">The queried protocol-specific report.</param>
  /// <returns>A user-visible, side-effect-free description without hidden defaults or claims of iOS implementation.</returns>
  internal static string Describe(NfcProtocolCapabilities capabilities) =>
    $"{capabilities.Support}; experimental: {capabilities.IsExperimental}; "
    + $"maximum complete request: {capabilities.MaxCommandBytes?.ToString() ?? "not reported"}"
    + $"\nExtended APDU device support: {capabilities.ExtendedLengthApduSupported?.ToString() ?? "unknown / not applicable"}"
    + $"\nCommands: {string.Join(", ", capabilities.Commands)}\nLimitations: {string.Join(", ", capabilities.Limitations)}";
}
