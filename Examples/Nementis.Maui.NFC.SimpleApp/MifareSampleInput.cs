using System.Globalization;

namespace Nementis.Maui.NFC.SimpleApp;

/// <summary>Validates explicit typed-operation input without choosing credentials, payloads or addresses for the user.</summary>
internal static class MifareSampleInput {
  /// <summary>Parses an explicitly supplied native address or nonnegative value using invariant decimal syntax.</summary>
  /// <param name="text">The user-supplied decimal integer.</param>
  /// <param name="maximum">The maximum permitted value, inclusive; physical tag limits are checked separately.</param>
  /// <returns>The exact requested value without a hidden default.</returns>
  /// <exception cref="FormatException">Input is absent, negative, malformed or larger than the accepted range.</exception>
  internal static int ParseNumber(string? text, int maximum = int.MaxValue) {
    if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value < 0 || value > maximum)
      throw new FormatException($"Enter an explicit whole number from 0 through {maximum}.");
    return value;
  }

  /// <summary>Decodes exactly the caller's complete hexadecimal bytes without supplying keys, padding or command framing.</summary>
  /// <param name="text">The user-supplied hexadecimal bytes, with optional whitespace.</param>
  /// <param name="length">The required credential, block or page byte count.</param>
  /// <returns>The exact newly allocated bytes; credential callers must clear this buffer after use.</returns>
  /// <exception cref="FormatException">Input contains invalid hex or does not match the required byte count.</exception>
  internal static byte[] ParseBytes(string? text, int length) {
    var bytes = Convert.FromHexString(string.Concat((text ?? "").Where(character => !char.IsWhiteSpace(character))));
    if (bytes.Length != length) {
      System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes);
      throw new FormatException($"Enter exactly {length} bytes in hexadecimal.");
    }
    return bytes;
  }
}
