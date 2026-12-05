using Microsoft.Extensions.DependencyInjection;
using Nementis.Maui.NFC.AndroidExtensions;
using Nementis.Maui.NFC.Configuration;
using Nementis.Maui.NFC.Platforms.Android;
using Nementis.Maui.NFC.Platforms.iOS;

namespace Nementis.Maui.NFC.Tests;

/// <summary>Snapshots the launch-entry capability rows, diagnostics and reason-code catalog.</summary>
public sealed class LaunchEntryCapabilitySnapshotTests {
  private static readonly NfcLaunchEntryOptions Filtered = new() {
    UriFilters = [new("http", "example.com", null), new("custom", "example.com", null)]
  };
  private static readonly ManifestProbe MissingFilters = new(static (_, _) => false);
  private static readonly NfcLaunchHostConfiguration MissingDomains =
    NfcLaunchHostConfiguration.Create(string.Empty, "ios.launch.associatedDomains.missing");

  /// <summary>Android reports ready, missing configuration or restricted with the matching diagnostics.</summary>
  /// <param name="enabled">Whether the host opted in to launch entries.</param>
  /// <param name="restricted">Whether API 36 withholds tag intents.</param>
  /// <param name="availability">The expected launch-entry availability.</param>
  /// <param name="reason">The expected launch-entry reason code.</param>
  [Theory]
  [InlineData(true, false, NfcAvailability.Ready, "android.launch.enabled")]
  [InlineData(false, false, NfcAvailability.ConfigurationMissing, "launch.notEnabled")]
  [InlineData(true, true, NfcAvailability.Restricted, "android.launch.tagIntent.restricted")]
  public void AndroidRowFollowsOptInAndRestriction(bool enabled, bool restricted, NfcAvailability availability, string reason) {
    var snapshot = new AndroidReaderModeProvider(new Reader(), new Dispatch(enabled, restricted)).Capabilities;

    var row = Row(snapshot, NfcFeature.LaunchEntry);
    Assert.Equal(new NfcFeatureCapability(NfcFeature.LaunchEntry, NfcImplementationSupport.Native, availability, reason), row);
    Assert.Equal(enabled ? availability : NfcAvailability.ConfigurationMissing,
      Row(snapshot, NfcFeature.AndroidIntentEntry).Availability);
    Assert.Equal(!enabled, Codes(snapshot).Contains("launch.notEnabled"));
    Assert.Equal(restricted && enabled, Codes(snapshot).Contains("android.launch.tagIntent.restricted"));
    Assert.Contains("launch.entry.notBackgroundScanning", Codes(snapshot));
    Assert.Contains("launch.entry.untrusted", Codes(snapshot));
  }

  /// <summary>A disabled or missing adapter makes the launch entry and the intent entry report the same availability.</summary>
  /// <param name="availability">The adapter availability.</param>
  /// <param name="reason">The adapter reason code.</param>
  [Theory]
  [InlineData(NfcAvailability.Disabled, "android.adapter.disabled")]
  [InlineData(NfcAvailability.HardwareMissing, "android.adapter.missing")]
  public void AndroidRowFollowsTheAdapter(NfcAvailability availability, string reason) {
    var dispatch = new Dispatch(true, false, availability, reason);
    var snapshot = new AndroidReaderModeProvider(new Reader(), dispatch).Capabilities;

    var launch = Row(snapshot, NfcFeature.LaunchEntry);
    var intent = Row(snapshot, NfcFeature.AndroidIntentEntry);
    Assert.Equal((availability, reason), (launch.Availability, launch.ReasonCode));
    Assert.Equal((availability, reason), (intent.Availability, intent.ReasonCode));
  }

  /// <summary>The intent entry reports the denied preference when the adapter is ready but tag intents are withheld.</summary>
  [Fact]
  public void AndroidIntentEntryReportsTheDeniedPreference() {
    var snapshot = new AndroidReaderModeProvider(new Reader(), new Dispatch(true, true)).Capabilities;

    var intent = Row(snapshot, NfcFeature.AndroidIntentEntry);
    Assert.Equal((NfcAvailability.Restricted, "android.intent.preference.denied"), (intent.Availability, intent.ReasonCode));
  }

  /// <summary>Filters and host-configuration findings add their Android diagnostics only when the launch entry is enabled.</summary>
  /// <param name="enabled">Whether the host opted in to launch entries.</param>
  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public void AndroidFiltersAndManifestFindingAreReported(bool enabled) {
    var codes = Codes(new AndroidReaderModeProvider(new Reader(), new Dispatch(enabled, false), Filtered, MissingFilters).Capabilities);

    Assert.Contains("launch.scheme.insecure", codes);
    Assert.Equal(enabled, codes.Contains("launch.filter.rejected"));
    Assert.Equal(enabled, codes.Contains("android.launch.manifest.filterMissing"));
  }

  /// <summary>iOS reports a device-dependent or missing configuration row and its permanent limitations.</summary>
  /// <param name="enabled">Whether the host opted in to launch entries.</param>
  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public void IosRowAndLimitationsFollowOptIn(bool enabled) {
    var snapshot = new IosNfcProvider(new IosBaselineTests.ReaderApi(), enabled).Capabilities;

    Assert.Equal(NfcLaunchEntryCapabilities.Ios(enabled), Row(snapshot, NfcFeature.LaunchEntry));
    var codes = Codes(snapshot);
    foreach (var code in new[] {
      "launch.entry.notBackgroundScanning", "launch.entry.untrusted", "ios.launch.userConfirmationRequired",
      "ios.launch.firstUriRecordOnly", "ios.launch.noTagIdentity", "ios.launch.deviceDependent"
    })
      Assert.Contains(code, codes);
    Assert.Equal(!enabled, codes.Contains("launch.notEnabled"));
    Assert.DoesNotContain("ios.launch.unavailableDuringSession", codes);
  }

  /// <summary>Filters and the Associated Domains finding add their iOS diagnostics.</summary>
  [Fact]
  public void IosFiltersAndAssociatedDomainsFindingAreReported() {
    var codes = Codes(new IosNfcProvider(new IosBaselineTests.ReaderApi(), true, Filtered, MissingDomains).Capabilities);

    foreach (var code in new[] {
      "ios.launch.scheme.unsupported", "launch.scheme.insecure", "launch.filter.rejected",
      "ios.launch.associatedDomains.missing"
    })
      Assert.Contains(code, codes);
  }

  /// <summary>
  ///   An entry-only host declares no reader formats and gets no provider-wide reader finding, while the launch row stays
  ///   unchanged and the reader rows still report the missing declaration.
  /// </summary>
  /// <param name="enabled">Whether the host opted in to launch entries.</param>
  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public void IosEntryOnlyHostNeedsNoReaderSessionFormats(bool enabled) {
    const string formats = "ios.configuration.readerSessionFormats.declarationAndEntitlement";
    var api = new IosBaselineTests.ReaderApi();
    api.Configuration = api.Configuration with { DeclaredFormats = [] };

    var snapshot = new IosNfcProvider(api, enabled).Capabilities;

    Assert.Equal(NfcLaunchEntryCapabilities.Ios(enabled), Row(snapshot, NfcFeature.LaunchEntry));
    Assert.Equal(!enabled, snapshot.Diagnostics.Any(item => item.Code == formats));
    Assert.Equal(formats, Row(snapshot, NfcFeature.NdefRead).ReasonCode);
    api.Configuration = api.Configuration with { DeclaredFormats = ["NDEF"] };
    Assert.Contains(new IosNfcProvider(api, enabled).Capabilities.Diagnostics, item => item.Code == formats);
  }

  /// <summary>Targets without a launch-entry implementation report it as not implemented rather than unsupported.</summary>
  [Fact]
  public void PortableTargetReportsNotImplemented() {
    var row = Row(new UnavailableNfcPlatformProvider().Capabilities, NfcFeature.LaunchEntry);

    Assert.Equal(NfcLaunchEntryCapabilities.NotImplemented, row);
    Assert.Equal("launch.notImplemented", row.ReasonCode);
  }

  /// <summary>Every provider reports exactly its catalogued launch-entry codes with their catalogued kinds.</summary>
  /// <returns>Completion of the session-bound iOS snapshot.</returns>
  [Fact]
  public async Task ProvidersReportExactlyTheCatalog() {
    var android = new[] {
      new AndroidReaderModeProvider(new Reader(), new Dispatch(false, false), Filtered, MissingFilters).Capabilities,
      new AndroidReaderModeProvider(new Reader(), new Dispatch(true, true), Filtered, MissingFilters).Capabilities
    }.SelectMany(LaunchDiagnostics);
    await using var host = new IosBaselineTests.Host(true);
    await host.StartAsync();
    var ios = new[] {
      new IosNfcProvider(new IosBaselineTests.ReaderApi(), false, Filtered).Capabilities,
      new IosNfcProvider(new IosBaselineTests.ReaderApi(), true, Filtered, MissingDomains).Capabilities,
      host.Service.Capabilities
    }.SelectMany(LaunchDiagnostics);

    AssertCatalog(android, NfcLaunchReasonPlatforms.Android);
    AssertCatalog(ios, NfcLaunchReasonPlatforms.Ios);
  }

  /// <summary>Maps each launch-entry reason code to its documented portable code.</summary>
  /// <param name="code">The launch-entry reason code.</param>
  /// <param name="portable">The expected portable code.</param>
  [Theory]
  [InlineData("launch.notEnabled", NfcReasonCodes.ConfigurationMissing)]
  [InlineData("ios.launch.scheme.unsupported", NfcReasonCodes.ConfigurationMissing)]
  [InlineData("ios.launch.associatedDomains.missing", NfcReasonCodes.ConfigurationMissing)]
  [InlineData("android.launch.manifest.filterMissing", NfcReasonCodes.ConfigurationMissing)]
  [InlineData("ios.launch.routing.techTag.unsupportedByPlatform", NfcReasonCodes.UnsupportedByPlatform)]
  [InlineData("launch.entry.notBackgroundScanning", NfcReasonCodes.Generic)]
  [InlineData("launch.entry.untrusted", NfcReasonCodes.Generic)]
  [InlineData("launch.scheme.insecure", NfcReasonCodes.Generic)]
  [InlineData("launch.filter.rejected", NfcReasonCodes.Generic)]
  [InlineData("ios.launch.userConfirmationRequired", NfcReasonCodes.Generic)]
  [InlineData("ios.launch.firstUriRecordOnly", NfcReasonCodes.Generic)]
  [InlineData("ios.launch.noTagIdentity", NfcReasonCodes.Generic)]
  [InlineData("ios.launch.unavailableDuringSession", NfcReasonCodes.Generic)]
  [InlineData("ios.launch.deviceDependent", NfcReasonCodes.Generic)]
  [InlineData("ios.launch.continuation.requiresRetap", NfcReasonCodes.Generic)]
  [InlineData("android.launch.tagIntent.restricted", NfcReasonCodes.Generic)]
  public void CatalogCodesHavePortableMappings(string code, string portable) {
    Assert.Contains(NfcLaunchEntryCapabilities.ReasonCatalog, item => item.Code == code);
    Assert.True(NfcReasonCodes.TryGetPortableReasonCode(code, out var actual));
    Assert.Equal(portable, actual);
  }

  /// <summary>A configuration rejection still maps to missing configuration through its error code.</summary>
  [Fact]
  public void FilterRejectionErrorMapsThroughItsErrorCode() =>
    Assert.Equal(NfcReasonCodes.ConfigurationMissing,
      NfcReasonCodes.FromError(NfcErrorCode.Configuration, "launch.filter.rejected"));

  /// <summary>The service reports the provider's live row and falls back to its static row without one.</summary>
  [Fact]
  public void ServiceCapabilityFollowsTheProvider() {
    NfcFeatureCapability? current = null;
    var dispatcher = new NfcEventDispatcher();
    var service = new NfcLaunchEntryService(null, NfcLaunchEntryCapabilities.Android(true), () => null, dispatcher,
      new(dispatcher, []), currentCapability: () => current);

    Assert.Equal(NfcLaunchEntryCapabilities.Android(true), service.Capability);
    current = NfcLaunchEntryCapabilities.Android(true, true);
    Assert.Equal(NfcAvailability.Restricted, service.Capability.Availability);
  }

  private static NfcFeatureCapability Row(NfcCapabilitySnapshot snapshot, NfcFeature feature) =>
    snapshot.Features.Single(item => item.Feature == feature);

  private static List<string> Codes(NfcCapabilitySnapshot snapshot) =>
    LaunchDiagnostics(snapshot).Select(item => item.Code).ToList();

  private static IEnumerable<NfcCapabilityDiagnostic> LaunchDiagnostics(NfcCapabilitySnapshot snapshot) =>
    snapshot.Diagnostics.Where(item => item.Feature == NfcFeature.LaunchEntry);

  private static void AssertCatalog(IEnumerable<NfcCapabilityDiagnostic> reported, NfcLaunchReasonPlatforms platform) {
    var expected = NfcLaunchEntryCapabilities.ReasonCatalog.Where(item => item.Platforms.HasFlag(platform))
      .Select(item => (item.Code, item.Kind)).OrderBy(item => item.Code, StringComparer.Ordinal);
    var actual = reported.Select(item => (item.Code, item.Kind)).Distinct().OrderBy(item => item.Code, StringComparer.Ordinal);
    Assert.Equal(expected, actual);
  }

  private sealed class Reader : IAndroidReaderModeAdapter {
    public NfcFeatureCapability DiscoveryCapability { get; } = new(NfcFeature.Discovery,
      NfcImplementationSupport.Native, NfcAvailability.Ready, "test.reader.boundary");
    public NfcError? Enable(NfcSessionActivation activation, AndroidNfcReaderOptions options) => null;
    public NfcError? Disable() => null;
  }

  private sealed class Dispatch(bool enabled, bool restricted,
    NfcAvailability availability = NfcAvailability.Ready, string reason = "test.dispatch.boundary")
    : IAndroidForegroundDispatchAdapter {
    public NfcFeatureCapability DiscoveryCapability { get; } = new(NfcFeature.AndroidForegroundDispatch,
      NfcImplementationSupport.Native, availability, reason);
    public bool IntentLaunchEnabled => enabled;
    public bool TagIntentRestricted => restricted;
    public NfcError? Enable(NfcSessionActivation activation, AndroidNfcDispatchOptions options) => null;
    public NfcError? Disable(NfcInvalidationReason invalidation) => null;
  }

  /// <summary>Answers the package-manager manifest check deterministically.</summary>
  /// <param name="resolves">Maps a URI or MIME type check to its result.</param>
  internal sealed class ManifestProbe(Func<string?, string?, bool?> resolves) : IAndroidLaunchManifestProbe {
    /// <summary>Gets the URIs and MIME types checked so far.</summary>
    public List<string> Checked { get; } = [];
    /// <inheritdoc />
    public bool? ResolvesNdefDiscovered(string? uri, string? mimeType) {
      Checked.Add(uri ?? mimeType!);
      return resolves(uri, mimeType);
    }
  }
}
