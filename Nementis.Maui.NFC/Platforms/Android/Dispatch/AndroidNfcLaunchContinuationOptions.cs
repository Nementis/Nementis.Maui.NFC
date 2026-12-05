namespace Nementis.Maui.NFC.AndroidExtensions;

/// <summary>Adds Android-only criteria to <see cref="NfcLaunchContinuationOptions"/>.</summary>
/// <remarks>
///   Criteria are cumulative: <see cref="SameIdentifier"/> is checked in addition to
///   <see cref="NfcLaunchContinuationOptions.Match"/>; combine it with <see cref="NfcLaunchTagMatch.Any"/> to match by
///   identifier alone. A tag identifier can be random, cloned or forged, so it is never an authentication factor.
/// </remarks>
public sealed record AndroidNfcLaunchContinuationOptions : NfcLaunchContinuationOptions {
  /// <summary>
  ///   Gets whether the discovered tag must have the same native identifier as <see cref="NfcLaunchEntry.Snapshot"/>.
  ///   Defaults to false.
  /// </summary>
  public bool SameIdentifier { get; init; }
}

/// <summary>Plans the Android continuation session independently of native intent delivery.</summary>
internal static class AndroidLaunchContinuationPlanning {
  /// <summary>
  ///   Selects foreground dispatch, the only backend that receives the retained launch tag and the tag tapped again; an
  ///   empty dispatch filter falls back to every tag, and the shared matcher filters content in software.
  /// </summary>
  /// <param name="options">The portable or Android-specific continuation options.</param>
  /// <returns>The dispatch scan options and whether the identifier must match.</returns>
  internal static NfcLaunchContinuationPlan Plan(NfcLaunchContinuationOptions options) {
    var sameIdentifier = options is AndroidNfcLaunchContinuationOptions { SameIdentifier: true };
    return new(new AndroidNfcScanOptions {
      Backend = NfcBackend.AndroidForegroundDispatch,
      Dispatch = new(),
      Mode = options.Match == NfcLaunchTagMatch.Any ? NfcDiscoveryMode.Tag : NfcDiscoveryMode.Ndef,
      Prompt = options.Prompt
    }, sameIdentifier);
  }
}
