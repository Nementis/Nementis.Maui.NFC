using System.Collections.Immutable;

namespace Nementis.Maui.NFC.Platforms.Android;

/// <summary>Implements addressed ISO 15693 frames only; Android appends CRC and no option/EOF handshake is inferred.</summary>
internal static class Iso15693Codec {
  /// <summary>Validates the deliberately restricted flag set before native acquisition.</summary>
  /// <param name="flags">The single-subcarrier data-rate selection.</param>
  /// <exception cref="ArgumentOutOfRangeException">Unsupported request bits are set.</exception>
  internal static void ValidateFlags(NfcIso15693RequestOptions flags) {
    if ((flags & ~NfcIso15693RequestOptions.HighDataRate) != 0) throw new ArgumentOutOfRangeException(nameof(flags));
  }

  /// <summary>Frames an addressed standard or manufacturer command using Android's discovery UID byte order.</summary>
  /// <param name="uid">The eight UID bytes in on-air least-significant-byte-first order.</param>
  /// <param name="command">The validated standard or manufacturer command.</param>
  /// <param name="flags">The validated data-rate selection; addressed mode is always added.</param>
  /// <param name="parameters">Parameters excluding flags, command, manufacturer, UID and CRC.</param>
  /// <param name="manufacturer">The custom-command manufacturer, or null for a standard command.</param>
  /// <returns>The complete Android NfcV request, without CRC.</returns>
  /// <exception cref="NfcConnectionException">UID/addressing metadata is missing or the requested manufacturer does not match.</exception>
  internal static byte[] Encode(ImmutableArray<byte> uid, byte command, NfcIso15693RequestOptions flags,
    ReadOnlySpan<byte> parameters, byte? manufacturer = null) {
    if (uid.Length != 8 || uid[7] != 0xE0)
      throw new NfcConnectionException(new(NfcErrorCode.Unsupported, "iso15693.uid.invalid"));
    if (manufacturer is { } code && uid[6] != code)
      throw new NfcConnectionException(new(NfcErrorCode.Unsupported, "iso15693.manufacturer.mismatch"));
    var frame = new List<byte> { (byte)((byte)flags | 0x20), command };
    if (manufacturer is { } value) frame.Add(value);
    frame.AddRange(uid);
    frame.AddRange(parameters.ToArray());
    return frame.ToArray();
  }

  /// <summary>Preserves flags and tag error bytes, while validating the selected standard command's successful shape.</summary>
  /// <param name="response">The complete response without CRC.</param>
  /// <param name="command">The submitted command; custom payloads remain uninterpreted.</param>
  /// <returns>The exact flags, optional tag error and remaining data.</returns>
  /// <exception cref="NfcConnectionException">Flags, an error byte or required standard-command data are missing/invalid.</exception>
  internal static NfcIso15693Response Decode(byte[] response, byte command) {
    if (response.Length == 0 || ((response[0] & 1) != 0 && response.Length < 2)
      || ((response[0] & 1) == 0 && (command == 0x20 && response.Length is < 2 or > 33
        || command == 0x21 && response.Length != 1)))
      throw new NfcConnectionException(new(NfcErrorCode.InvalidData, "iso15693.response.invalid"));
    var error = (response[0] & 1) != 0;
    return new(response[0], error ? response[1] : null,
      response.AsSpan(error ? 2 : 1).ToArray().ToImmutableArray());
  }
}
