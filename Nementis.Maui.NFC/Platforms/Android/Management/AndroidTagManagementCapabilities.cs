namespace Nementis.Maui.NFC.Platforms.Android;

/// <summary>Reports explicit destructive capability without confusing skipped inspection with unsupported tags.</summary>
internal static class AndroidTagManagementCapabilities {
  /// <summary>Classifies one implemented management operation from immutable native discovery metadata.</summary>
  /// <param name="feature">The explicit format, read-only or native ignore operation.</param>
  /// <param name="snapshot">The actual technology/status snapshot; no RF inspection is performed here.</param>
  /// <returns>A truthful tag-dependent capability with its actual cancellation mechanism.</returns>
  /// <exception cref="ArgumentOutOfRangeException">The feature is not one of these management operations.</exception>
  internal static NfcFeatureCapability Get(NfcFeature feature, NfcTagSnapshot snapshot) {
    if (feature == NfcFeature.AndroidIgnore) return new(feature, NfcImplementationSupport.Native,
      NfcAvailability.Ready, "android.ignore.nativeLimitations", NfcCancellationSupport.Unsupported);
    if (feature is not (NfcFeature.NdefFormat or NfcFeature.NdefMakeReadOnly))
      throw new ArgumentOutOfRangeException(nameof(feature));
    var (availability, reason) = feature == NfcFeature.NdefFormat
      ? GetFormatAvailability(snapshot) : GetReadOnlyAvailability(snapshot);
    return new(feature, NfcImplementationSupport.Native, availability, reason, NfcCancellationSupport.SoftwareClose);
  }

  /// <summary>Prioritizes the exact formatting technology over otherwise uninspected NDEF status.</summary>
  /// <param name="snapshot">The immutable native discovery metadata.</param>
  /// <returns>The formatting availability and its stable reason code.</returns>
  private static (NfcAvailability Availability, string Reason) GetFormatAvailability(NfcTagSnapshot snapshot) {
    if (snapshot.Technologies.Contains("android.nfc.tech.NdefFormatable"))
      return (NfcAvailability.Ready, "android.ndef.format.tagDependent");
    if (snapshot.NdefStatus.Support is NfcNdefSupport.NotInspected or NfcNdefSupport.Unknown)
      return (NfcAvailability.Unknown, "android.ndef.notInspected");
    return (NfcAvailability.TagUnsupported, "android.ndef.format.unavailable");
  }

  /// <summary>Distinguishes uninspected, unsupported, already-locked and lock-capable NDEF discoveries.</summary>
  /// <param name="snapshot">The immutable native discovery metadata.</param>
  /// <returns>The read-only operation availability and its stable reason code.</returns>
  private static (NfcAvailability Availability, string Reason) GetReadOnlyAvailability(NfcTagSnapshot snapshot) {
    if (snapshot.NdefStatus.Support is NfcNdefSupport.NotInspected or NfcNdefSupport.Unknown)
      return (NfcAvailability.Unknown, "android.ndef.notInspected");
    if (!snapshot.Protocols.Contains(NfcProtocol.Ndef))
      return (NfcAvailability.TagUnsupported, "android.ndef.unsupported");
    if (snapshot.NdefStatus.IsWritable == false)
      return (NfcAvailability.TagUnsupported, "ndef.readOnly.alreadyReadOnly");
    return snapshot.NdefStatus.CanMakeReadOnly switch {
      true => (NfcAvailability.Ready, "android.ndef.readOnly.status.cached"),
      false => (NfcAvailability.TagUnsupported, "ndef.readOnly.notSupported"),
      null => (NfcAvailability.Unknown, "ndef.readOnly.unknown")
    };
  }
}
