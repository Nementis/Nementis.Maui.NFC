namespace Nementis.Maui.NFC.Platforms.Android;

/// <summary>Checks the merged application manifest for the NFC launch intent filters.</summary>
internal interface IAndroidLaunchManifestProbe {
  /// <summary>Gets whether an activity of the application resolves an <c>NDEF_DISCOVERED</c> intent.</summary>
  /// <param name="uri">The tag URI, or null for a MIME type check.</param>
  /// <param name="mimeType">The tag MIME type, or null for a URI check.</param>
  /// <returns>True or false when resolved by the package manager, or null when the check could not run.</returns>
  bool? ResolvesNdefDiscovered(string? uri, string? mimeType);
}
