namespace Nementis.Maui.NFC;

/// <summary>
///   Links launch-from-tag reason codes and build warnings to their entry in the diagnostics reference of the usage guide
///   (<c>Documentation/how-to/Launch-From-Tag.md</c>).
/// </summary>
public static class NfcLaunchGuide {
  /// <summary>The address of the launch-from-tag usage guide.</summary>
  // The published guide address is part of the public contract, not environment configuration.
  public const string Url =
    "https://github.com/Nementis/Nementis.Maui.NFC/blob/main/Documentation/how-to/Launch-From-Tag.md"; // NOSONAR S1075

  /// <summary>
  ///   Gets the anchor of a launch code in the guide's diagnostics reference: the code in lowercase with dots replaced by
  ///   hyphens, for example <c>ios-launch-associateddomains-missing</c> or <c>nfc1702</c>.
  /// </summary>
  /// <param name="code">
  ///   A launch reason code (<c>launch.*</c>, <c>ios.launch.*</c>, <c>android.launch.*</c>) or a launch build warning
  ///   (<c>NFC1700</c>–<c>NFC1709</c>).
  /// </param>
  /// <returns>The anchor without <c>#</c>, or null when the code is not a launch code.</returns>
  public static string? GetAnchor(string? code) =>
    code is not null && IsLaunchCode(code) ? code.ToLowerInvariant().Replace('.', '-') : null;

  /// <summary>Gets the absolute link to the guide entry of a launch code.</summary>
  /// <param name="code">A launch reason code or build warning; see <see cref="GetAnchor"/>.</param>
  /// <returns>The guide address with the code's anchor, or null when the code is not a launch code.</returns>
  public static string? GetHelpLink(string? code) => GetAnchor(code) is { } anchor ? $"{Url}#{anchor}" : null;

  private static bool IsLaunchCode(string code) =>
    !string.IsNullOrWhiteSpace(code)
    && (code.StartsWith("launch.", StringComparison.Ordinal)
      || code.StartsWith("ios.launch.", StringComparison.Ordinal)
      || code.StartsWith("android.launch.", StringComparison.Ordinal)
      || (code.Length == 7 && code.StartsWith("NFC170", StringComparison.OrdinalIgnoreCase) && char.IsAsciiDigit(code[6])));
}
