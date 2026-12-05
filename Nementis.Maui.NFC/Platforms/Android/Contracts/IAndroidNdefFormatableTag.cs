namespace Nementis.Maui.NFC.AndroidExtensions;

/// <summary>
///   Exposes explicit Android NdefFormatable operations, never a fallback for NDEF writes.
///   Hosts own consent and should use disposable tags. Native support is tag/controller dependent;
///   enumeration cannot certify that either operation will succeed.
/// </summary>
public interface IAndroidNdefFormatableTag : INfcTagProtocol {
  /// <summary>Formats a compatible tag and writes the required initial message without retries or locking.</summary>
  /// <param name="initialMessage">The complete non-null initial message; an empty record list is invalid.</param>
  /// <param name="cancellationToken">Cancels via independent close; an in-flight format can have unknown effects.</param>
  /// <returns>A typed result preserving mutation/cleanup effects. An attempted format ends the old tag lifetime.</returns>
  /// <exception cref="ArgumentNullException">The initial message is null.</exception>
  /// <exception cref="ArgumentException">The message cannot be serialized as a complete valid NDEF message.</exception>
  /// <exception cref="ObjectDisposedException">The managed session owner has been disposed.</exception>
  Task<NfcResult> FormatAsync(NfcNdefMessage initialMessage, CancellationToken cancellationToken = default);

  /// <summary>Explicitly formats, writes the initial message and irreversibly locks the compatible tag.</summary>
  /// <param name="initialMessage">The complete non-null initial message; an empty record list is invalid.</param>
  /// <param name="cancellationToken">Cancels without claiming that partial formatting or locking was undone.</param>
  /// <returns>A typed result with combined format/lock effects; failure may mean partially completed mutation.</returns>
  /// <exception cref="ArgumentNullException">The initial message is null.</exception>
  /// <exception cref="ArgumentException">The message cannot be serialized as a complete valid NDEF message.</exception>
  /// <exception cref="ObjectDisposedException">The managed session owner has been disposed.</exception>
  Task<NfcResult> FormatReadOnlyAsync(NfcNdefMessage initialMessage, CancellationToken cancellationToken = default);
}
