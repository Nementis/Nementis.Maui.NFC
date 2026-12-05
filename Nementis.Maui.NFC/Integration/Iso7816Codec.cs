using System.Collections.Immutable;

namespace Nementis.Maui.NFC;

/// <summary>Encodes ISO 7816 cases 1-4 without transport-specific fragmentation or response replay.</summary>
internal static class Iso7816Codec {
  /// <summary>Validates and encodes the shortest representation preserving the supplied semantic lengths.</summary>
  /// <param name="command">The immutable header, data and optional semantic Le.</param>
  /// <returns>The complete command, including big-endian extended lengths when needed.</returns>
  /// <exception cref="ArgumentNullException">The command is null.</exception>
  /// <exception cref="ArgumentException">Data is uninitialized, exceeds 65535 bytes, or Le is outside 1-65536.</exception>
  internal static byte[] Encode(NfcApduCommand command) {
    ArgumentNullException.ThrowIfNull(command);
    if (command.Data.IsDefault || command.Data.Length > 65535
      || command.ExpectedResponseLength is < 1 or > 65536)
      throw new ArgumentException("APDU data must be initialized and at most 65535 bytes; Le must be 1-65536.", nameof(command));
    var frame = new List<byte> { command.Class, command.Instruction, command.P1, command.P2 };
    var extended = IsExtended(command);
    if (extended) frame.Add(0);
    if (!command.Data.IsEmpty) {
      if (extended) frame.Add((byte)(command.Data.Length >> 8));
      frame.Add((byte)command.Data.Length);
      frame.AddRange(command.Data);
    }
    if (command.ExpectedResponseLength is { } expected) {
      if (extended) frame.Add((byte)(expected >> 8));
      frame.Add((byte)expected);
    }
    return frame.ToArray();
  }

  /// <summary>Determines whether Lc exceeds 255 or Le exceeds 256.</summary>
  /// <param name="command">The already validated command.</param>
  /// <returns>True when extended encoding is required.</returns>
  internal static bool IsExtended(NfcApduCommand command) =>
    command.Data.Length > 255 || command.ExpectedResponseLength > 256;

  /// <summary>Separates only the final two status bytes; no status triggers another command.</summary>
  /// <param name="response">The complete native ISO-DEP response.</param>
  /// <returns>Copied data and exact SW1/SW2, including 61xx and 6Cxx.</returns>
  /// <exception cref="NfcConnectionException">The response has no complete status word or exceeds protocol limits.</exception>
  internal static NfcApduResponse Decode(byte[] response) {
    if (response.Length is < 2 or > 65538)
      throw new NfcConnectionException(new(NfcErrorCode.InvalidData, "iso7816.response.invalid"));
    return new(response.AsSpan(0, response.Length - 2).ToArray().ToImmutableArray(), response[^2], response[^1]);
  }
}
