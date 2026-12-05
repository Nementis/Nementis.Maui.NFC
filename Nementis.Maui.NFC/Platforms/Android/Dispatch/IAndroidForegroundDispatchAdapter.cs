using Nementis.Maui.NFC.AndroidExtensions;

namespace Nementis.Maui.NFC.Platforms.Android;

/// <summary>Defines short native dispatch registration calls, sharing the reader provider's ownership gate.</summary>
internal interface IAndroidForegroundDispatchAdapter {
  /// <summary>Gets permission and adapter availability without enabling foreground dispatch.</summary>
  NfcFeatureCapability DiscoveryCapability { get; }
  /// <summary>Gets whether the host explicitly enabled initial/background-entry intent buffering.</summary>
  bool IntentLaunchEnabled { get; }
  /// <summary>
  ///   Gets whether API 36 supports the per-app tag-intent preference and the user disallowed it, so manifest-routed
  ///   NFC intents are withheld. False below API 36, where the check is skipped.
  /// </summary>
  bool TagIntentRestricted => false;
  /// <summary>Acquires dispatch for one resumed activity and generation.</summary>
  /// <param name="activation">The common discovery and invalidation ingress.</param>
  /// <param name="options">The already validated exact native filters.</param>
  /// <returns>An acquisition failure, ResourceFailure for uncertain release, or null on success.</returns>
  NfcError? Enable(NfcSessionActivation activation, AndroidNfcDispatchOptions options);
  /// <summary>Disarms intent delivery and confirms native release, retaining ownership if cleanup fails.</summary>
  /// <param name="reason">Whether release suspends the same session or ends/reconfigures its delivery lifetime.</param>
  /// <returns>A resource failure, or null after confirmed release.</returns>
  NfcError? Disable(NfcInvalidationReason reason);
}
