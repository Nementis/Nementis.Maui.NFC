namespace Nementis.Maui.NFC;

/// <summary>Contains a launch-tag NDEF message and its exact serialized size.</summary>
/// <param name="Message">The ordered message: https URI record, payload records, then the optional Android Application Record.</param>
/// <param name="SerializedLength">The canonical wire size in bytes, for checking tag capacity before writing.</param>
public sealed record NfcLaunchTagMessage(NfcNdefMessage Message, int SerializedLength);

/// <summary>
///   Builds the NDEF layout that launches an app from the same physical tag on iOS and Android.
///   With an Android Application Record, Android ignores other apps' filters and opens the store when the app is missing;
///   without it, Android may show a chooser unless App Links are verified for the link's domain.
///   On iOS the Android Application Record has no effect; for a missing app, serve a web fallback page on the same URL.
/// </summary>
public static class NfcLaunchTag {

  /// <summary>
  ///   Creates a message with the https URI record first (iOS universal link and Android NDEF_DISCOVERED/App Links),
  ///   then the optional payload records, then the optional Android Application Record last.
  /// </summary>
  /// <param name="universalLink">An absolute https link with a host.</param>
  /// <param name="payload">Optional application records placed between the URI and the Android Application Record.</param>
  /// <param name="androidPackage">The Android package name for the Android Application Record, or null to omit it.</param>
  /// <returns>The message and its serialized length.</returns>
  /// <exception cref="ArgumentNullException">The link is null, or the payload contains a null record.</exception>
  /// <exception cref="ArgumentException">The link is not an absolute https URI, or the package name is invalid.</exception>
  public static NfcLaunchTagMessage CreateMessage(string universalLink, IEnumerable<NfcNdefRecord>? payload = null,
    string? androidPackage = null) {
    ArgumentNullException.ThrowIfNull(universalLink);

    if (!Uri.TryCreate(universalLink, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.Host.Length == 0) {
      throw new ArgumentException("The launch link must be an absolute https URI with a host.", nameof(universalLink));
    }

    var records = new List<NfcNdefRecord> { NfcNdefRtd.CreateUriRecord(universalLink) };

    if (payload is not null) {
      foreach (var record in payload) {
        records.Add(record ?? throw new ArgumentNullException(nameof(payload), "Payload cannot contain null records."));
      }
    }

    if (androidPackage is not null) {
      records.Add(NfcNdefRtd.CreateAndroidApplicationRecord(androidPackage));
    }

    var message = new NfcNdefMessage(records);
    return new NfcLaunchTagMessage(message, NfcNdefSerializer.GetSerializedLength(message));
  }

}
