namespace Nementis.Maui.NFC.Platforms.Android;

/// <summary>
///   Classifies Android discovery independently of native adapter state, so portable tests and the generated
///   capability matrix report the same implementation and cancellation values as the device.
/// </summary>
internal static class AndroidDiscoveryClassification {
  /// <summary>Creates the Android discovery report for an inspected availability.</summary>
  /// <param name="availability">The native permission, hardware and adapter state.</param>
  /// <param name="reason">The stable reason code for <paramref name="availability"/>.</param>
  /// <returns>A native discovery report whose cancellation ends the owned reader or dispatch session.</returns>
  internal static NfcFeatureCapability Create(NfcAvailability availability, string reason) =>
    new(NfcFeature.Discovery, NfcImplementationSupport.Native, availability, reason,
      NfcCancellationSupport.SessionInvalidation);
}
