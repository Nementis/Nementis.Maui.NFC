using Nementis.Maui.NFC.AndroidExtensions;
using Nementis.Maui.NFC.Platforms.Android;

namespace Nementis.Maui.NFC.Tests;

/// <summary>Verifies the API 36 tag-intent preference is reported by the launch-entry capability.</summary>
public sealed class AndroidTagIntentPreferenceTests {
  private const string Restricted = "android.launch.tagIntent.restricted";

  /// <summary>Reports a restricted launch entry and a configuration diagnostic when the platform withholds tag intents.</summary>
  [Fact]
  public void RestrictedPreferenceIsReportedOnTheLaunchEntryCapability() {
    var snapshot = new AndroidReaderModeProvider(new Reader(), new Dispatch(enabled: true, restricted: true)).Capabilities;
    var row = snapshot.Features.Single(item => item.Feature == NfcFeature.LaunchEntry);
    Assert.Equal(NfcAvailability.Restricted, row.Availability);
    Assert.Equal(Restricted, row.ReasonCode);
    Assert.Contains(new NfcCapabilityDiagnostic(Restricted, NfcCapabilityDiagnosticKind.Limitation,
      NfcFeature.LaunchEntry), snapshot.Diagnostics);
  }

  /// <summary>Keeps the ready row, without diagnostic, when the preference is allowed or the check is skipped.</summary>
  [Fact]
  public void AllowedOrUncheckedPreferenceKeepsTheLaunchEntryReady() {
    var snapshot = new AndroidReaderModeProvider(new Reader(), new Dispatch(enabled: true, restricted: false)).Capabilities;
    Assert.Equal(NfcLaunchEntryCapabilities.Android(true),
      snapshot.Features.Single(item => item.Feature == NfcFeature.LaunchEntry));
    Assert.DoesNotContain(snapshot.Diagnostics, item => item.Code == Restricted);
  }

  /// <summary>Treats an adapter that does not implement the check, such as an older level, as unrestricted.</summary>
  [Fact]
  public void AdapterWithoutThePreferenceCheckIsUnrestricted() {
    IAndroidForegroundDispatchAdapter adapter = new LegacyDispatch();
    Assert.False(adapter.TagIntentRestricted);
    var snapshot = new AndroidReaderModeProvider(new Reader(), adapter).Capabilities;
    Assert.Equal(NfcAvailability.Ready, snapshot.Features.Single(item => item.Feature == NfcFeature.LaunchEntry).Availability);
  }

  /// <summary>Reports missing opt-in first, because enabling launch entries is the host's required action.</summary>
  [Fact]
  public void MissingOptInTakesPrecedenceOverTheRestriction() {
    var snapshot = new AndroidReaderModeProvider(new Reader(), new Dispatch(enabled: false, restricted: true)).Capabilities;
    var row = snapshot.Features.Single(item => item.Feature == NfcFeature.LaunchEntry);
    Assert.Equal(NfcAvailability.ConfigurationMissing, row.Availability);
    Assert.Equal("launch.notEnabled", row.ReasonCode);
    Assert.DoesNotContain(snapshot.Diagnostics, item => item.Code == Restricted);
  }

  private sealed class Reader : IAndroidReaderModeAdapter {
    public NfcFeatureCapability DiscoveryCapability { get; } = new(NfcFeature.Discovery,
      NfcImplementationSupport.Native, NfcAvailability.Ready, "test.reader.boundary");
    public NfcError? Enable(NfcSessionActivation activation, AndroidNfcReaderOptions options) => null;
    public NfcError? Disable() => null;
  }

  private sealed class Dispatch(bool enabled, bool restricted) : IAndroidForegroundDispatchAdapter {
    public NfcFeatureCapability DiscoveryCapability { get; } = new(NfcFeature.AndroidForegroundDispatch,
      NfcImplementationSupport.Native, NfcAvailability.Ready, "test.dispatch.boundary");
    public bool IntentLaunchEnabled => enabled;
    public bool TagIntentRestricted => restricted;
    public NfcError? Enable(NfcSessionActivation activation, AndroidNfcDispatchOptions options) => null;
    public NfcError? Disable(NfcInvalidationReason reason) => null;
  }

  /// <summary>Models an adapter written before the preference check existed, relying on the default member.</summary>
  private sealed class LegacyDispatch : IAndroidForegroundDispatchAdapter {
    public NfcFeatureCapability DiscoveryCapability { get; } = new(NfcFeature.AndroidForegroundDispatch,
      NfcImplementationSupport.Native, NfcAvailability.Ready, "test.dispatch.boundary");
    public bool IntentLaunchEnabled => true;
    public NfcError? Enable(NfcSessionActivation activation, AndroidNfcDispatchOptions options) => null;
    public NfcError? Disable(NfcInvalidationReason reason) => null;
  }
}
