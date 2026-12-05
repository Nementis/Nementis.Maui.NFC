namespace Nementis.Maui.NFC;

/// <summary>A truthful default until the target's native backends are implemented.</summary>
internal sealed class UnavailableNfcPlatformProvider : INfcPlatformProvider {
  public bool RequiresOwner => true;
  public bool IsConnectionBusy => false;

  public NfcCapabilitySnapshot Capabilities {
    get {
#if ANDROID
      var availability = GetAndroidAvailability();
      var reason = availability switch {
        NfcAvailability.ConfigurationMissing => "android.permission.nfc.missing",
        NfcAvailability.HardwareMissing => "adapter.hardware.missing",
        NfcAvailability.Disabled => "adapter.disabled",
        _ => "provider.notImplemented"
      };
      return Create(NfcImplementationSupport.NotImplemented, availability, reason);
#elif IOS
      var availability = CoreNFC.NFCReaderSession.ReadingAvailable
        ? NfcAvailability.Unknown : NfcAvailability.Restricted;
      return Create(NfcImplementationSupport.NotImplemented, availability,
        availability == NfcAvailability.Restricted ? "ios.reading.unavailable" : "provider.notImplemented");
#else
      return Create(NfcImplementationSupport.UnsupportedByPlatform, NfcAvailability.Unknown, "platform.unsupported");
#endif
    }
  }

#if ANDROID
  /// <summary>Reads the NFC permission and adapter state of the current Android application.</summary>
  /// <returns>Missing configuration without permission, missing hardware without an adapter, otherwise the radio state.</returns>
  private static NfcAvailability GetAndroidAvailability() {
    var context = global::Android.App.Application.Context;
    if (context.CheckCallingOrSelfPermission(global::Android.Manifest.Permission.Nfc)
      != global::Android.Content.PM.Permission.Granted) {
      return NfcAvailability.ConfigurationMissing;
    }
    if (global::Android.Nfc.NfcAdapter.GetDefaultAdapter(context) is not { } adapter) return NfcAvailability.HardwareMissing;
    return adapter.IsEnabled ? NfcAvailability.Unknown : NfcAvailability.Disabled;
  }
#endif

  private static NfcCapabilitySnapshot Create(
    NfcImplementationSupport support, NfcAvailability availability, string reason) =>
    new(Enum.GetValues<NfcFeature>().Select(feature =>
#if IOS
      feature is NfcFeature.AndroidReaderMode or NfcFeature.AndroidForegroundDispatch
        or NfcFeature.AndroidIntentEntry or NfcFeature.AndroidNativeAccess
        ? new NfcFeatureCapability(feature, NfcImplementationSupport.UnsupportedByPlatform,
          NfcAvailability.Unknown, "platform.unsupported") :
#endif
#if !ANDROID && !IOS
      // Launch entries are a portable feature that this target does not implement, not one it cannot support.
      feature == NfcFeature.LaunchEntry ? NfcLaunchEntryCapabilities.NotImplemented :
#endif
      new NfcFeatureCapability(feature, support, availability, reason)));

  public NfcResult<NfcEffectiveScanOptions> Prepare(NfcScanOptions options, NfcOperationContext context) {
    var discovery = Capabilities.Features.Single(feature => feature.Feature == NfcFeature.Discovery);
    var code = discovery.Availability switch {
      NfcAvailability.ConfigurationMissing => NfcErrorCode.Configuration,
      NfcAvailability.HardwareMissing or NfcAvailability.Disabled or NfcAvailability.Restricted =>
        NfcErrorCode.NotAvailable,
      _ => NfcErrorCode.Unsupported
    };
    return NfcResult<NfcEffectiveScanOptions>.Failure(context, new(code, discovery.ReasonCode));
  }

  public NfcError? Activate(NfcSessionActivation activation) =>
    new(NfcErrorCode.Unsupported, "provider.notImplemented");
  public NfcError? Deactivate(NfcSessionActivation activation, NfcInvalidationReason reason) =>
    new(NfcErrorCode.ResourceFailure, "provider.noActivation");
  public NfcError? Reconfigure(NfcSessionActivation previous, NfcSessionActivation replacement) =>
    new(NfcErrorCode.Unsupported, "provider.notImplemented");
}
