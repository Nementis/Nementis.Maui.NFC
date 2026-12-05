using System.Collections.Immutable;

namespace Nementis.Maui.NFC;

/// <summary>Describes implementation support independently of hardware, configuration or current availability.</summary>
public enum NfcImplementationSupport {
  /// <summary>The provider cannot yet determine how the feature is implemented.</summary>
  Unknown,
  /// <summary>The feature maps directly to a supported native operation.</summary>
  Native,
  /// <summary>The provider translates portable semantics to different native operations or framing.</summary>
  Adapted,
  /// <summary>The platform may support the feature, but the provider has not implemented it.</summary>
  NotImplemented,
  /// <summary>The platform does not expose the required feature to this provider.</summary>
  UnsupportedByPlatform
}

/// <summary>Describes whether a supported feature can currently be used and what prevents its use.</summary>
public enum NfcAvailability {
  /// <summary>The current availability has not been established.</summary>
  Unknown,
  /// <summary>The feature is currently available, subject to tag lifetime and per-operation checks.</summary>
  Ready,
  /// <summary>The device lacks the required NFC hardware.</summary>
  HardwareMissing,
  /// <summary>The required hardware or native reader option is disabled.</summary>
  Disabled,
  /// <summary>Required host permissions, entitlements or protocol configuration are missing.</summary>
  ConfigurationMissing,
  /// <summary>A suitable active scan session is required before the feature can be used.</summary>
  SessionRequired,
  /// <summary>The owning session or activity is temporarily unable to perform the operation.</summary>
  Suspended,
  /// <summary>A competing owner or operation currently holds the required resource.</summary>
  Busy,
  /// <summary>A system policy, privilege, role or entitlement restricts access.</summary>
  Restricted,
  /// <summary>A discovered tag is required; inspect its report for actual command support and limits.</summary>
  TagRequired,
  /// <summary>The implementation exists, but this tag does not supply the required technology or operation.</summary>
  TagUnsupported,
  /// <summary>The discovery lifetime ended; its immutable metadata is not a usable connection.</summary>
  TagInvalidated
}

/// <summary>Identifies a portable or platform-specific feature in a capability report.</summary>
public enum NfcFeature {
  /// <summary>Discovery of tags through a scan session.</summary>
  Discovery,
  /// <summary>Explicit live reading of NDEF data.</summary>
  NdefRead,
  /// <summary>Explicit writing of an NDEF message.</summary>
  NdefWrite,
  /// <summary>Explicit, potentially irreversible conversion of a tag to read-only NDEF access.</summary>
  NdefMakeReadOnly,
  /// <summary>Explicit formatting of a compatible tag for NDEF storage.</summary>
  NdefFormat,
  /// <summary>Portable ISO 7816 APDU operations.</summary>
  Iso7816,
  /// <summary>Portable ISO 15693 commands whose exact support must be reported separately.</summary>
  Iso15693,
  /// <summary>Portable FeliCa commands whose exact support must be reported separately.</summary>
  FeliCa,
  /// <summary>Supported MIFARE-family commands, without implying universal MIFARE Classic support.</summary>
  Mifare,
  /// <summary>Android activity-bound reader-mode discovery.</summary>
  AndroidReaderMode,
  /// <summary>Android activity-bound foreground intent dispatch.</summary>
  AndroidForegroundDispatch,
  /// <summary>Opt-in delivery of initial and subsequent Android NFC launch intents.</summary>
  AndroidIntentEntry,
  /// <summary>Exclusive, lifetime-bounded access to an Android tag technology binding.</summary>
  AndroidNativeAccess,
  /// <summary>Android native ignore/debounce and optional tag-removal callback, not universal presence detection.</summary>
  AndroidIgnore,
  /// <summary>Android adapter state, guarded public metadata and user settings navigation, not privileged radio control.</summary>
  AndroidAdapterManagement,
  /// <summary>
  ///   Portable delivery of tag entries that the operating system delivered outside an active scan session
  ///   (Android launch intents, iOS background tag reading), through <c>INfcLaunchEntryService</c>.
  /// </summary>
  LaunchEntry
}

/// <summary>Describes how a provider can interrupt an in-flight native operation.</summary>
public enum NfcCancellationSupport {
  /// <summary>The provider has not established the cancellation mechanism.</summary>
  Unknown,
  /// <summary>The native operation supports cancellation directly.</summary>
  Native,
  /// <summary>The provider interrupts I/O by closing its native connection independently.</summary>
  SoftwareClose,
  /// <summary>Cancellation invalidates the owning native session and its tag handles.</summary>
  SessionInvalidation,
  /// <summary>The provider cannot interrupt the native operation using a supported mechanism.</summary>
  Unsupported
}

/// <summary>Describes one feature's implementation, current availability and cancellation mechanism.</summary>
/// <param name="Feature">The portable or platform-specific feature being described.</param>
/// <param name="Support">The implementation classification, independent of current availability.</param>
/// <param name="Availability">The feature's current usability or the condition preventing use.</param>
/// <param name="ReasonCode">The stable reason identifier used for host-localized diagnostics.</param>
/// <param name="Cancellation">The supported mechanism for interrupting an in-flight operation.</param>
public sealed record NfcFeatureCapability(
  NfcFeature Feature, NfcImplementationSupport Support, NfcAvailability Availability,
  string ReasonCode, NfcCancellationSupport Cancellation = NfcCancellationSupport.Unknown) {
  /// <summary>
  ///   Gets the portable reason code used by cross-platform consumers for localization and shared control flow.
  ///   The platform-specific <see cref="ReasonCode"/> remains available for diagnostics.
  /// </summary>
  public string PortableReasonCode => NfcReasonCodes.FromCapability(Feature, Support, Availability, ReasonCode);
}

/// <summary>Classifies a diagnostic independently of feature implementation and transient availability.</summary>
public enum NfcCapabilityDiagnosticKind {
  /// <summary>Documents a behavioral constraint, not an operation failure.</summary>
  Limitation,
  /// <summary>Identifies a known host configuration action required for the scoped feature.</summary>
  ConfigurationRequired,
  /// <summary>Configuration cannot be certified by inspection; native authorization or device validation is still required.</summary>
  RequiresValidation
}

/// <summary>Provides stable, host-localizable diagnostics without native handles or localized exception parsing.</summary>
/// <param name="Code">The nonempty stable reason or limitation code.</param>
/// <param name="Kind">Whether this is a limitation, known configuration failure or unverified requirement.</param>
/// <param name="Feature">The affected feature, or null for a provider-wide diagnostic.</param>
public sealed record NfcCapabilityDiagnostic(string Code, NfcCapabilityDiagnosticKind Kind, NfcFeature? Feature = null) {
  /// <summary>
  ///   Gets the link to the entry of <see cref="Code"/> in the diagnostics reference of the launch-from-tag guide, with
  ///   its meaning, platform and corrective action, or null when the code is not a launch-entry code.
  /// </summary>
  public string? HelpLink => NfcLaunchGuide.GetHelpLink(Code);
}

/// <summary>Describes discovery behavior without implying universal tag support or performing RF work.</summary>
/// <param name="Backends">Implemented backends, independent of hardware and configuration availability.</param>
/// <param name="ProtocolFilterApplication">How exact portable protocol criteria are matched.</param>
/// <param name="SystemUiRequired">Whether native discovery requires system-owned presentation.</param>
/// <param name="NdefDataProvenance">Discovery-message provenance when supplied; not a promise that a message exists.</param>
/// <param name="NdefStatusProvenance">Discovery-status provenance when inspected; not a live preflight guarantee.</param>
/// <param name="ActiveBackend">The active discovery backend, or null while starting, suspended or after session termination.</param>
/// <remarks>Without an active session these values describe the provider defaults; effective session options take precedence.</remarks>
public sealed record NfcDiscoveryCapability(ImmutableArray<NfcBackend> Backends,
  NfcFilterApplication ProtocolFilterApplication, bool SystemUiRequired,
  NfcDataProvenance NdefDataProvenance, NfcDataProvenance NdefStatusProvenance, NfcBackend? ActiveBackend = null);

/// <summary>
///   Stores a copied, read-only capability report with unique features ordered by their feature identifiers.
///   Inspecting the report does not start scanning or perform tag I/O.
/// </summary>
public sealed class NfcCapabilitySnapshot {
  /// <summary>Gets the immutable feature reports ordered by <see cref="NfcFeature"/>.</summary>
  public ImmutableArray<NfcFeatureCapability> Features { get; }
  /// <summary>Gets copied, deduplicated diagnostics ordered by feature, kind and ordinal code.</summary>
  public ImmutableArray<NfcCapabilityDiagnostic> Diagnostics { get; }
  /// <summary>Gets shared discovery behavior, or null for tag-only or unsupported-provider reports.</summary>
  public NfcDiscoveryCapability? Discovery { get; }

  /// <summary>Initializes a capability snapshot by copying, validating and deterministically ordering its reports.</summary>
  /// <param name="features">The non-null sequence of non-null reports with distinct feature identifiers.</param>
  /// <param name="diagnostics">Optional stable diagnostics; equal entries are coalesced.</param>
  /// <param name="discovery">Optional provider discovery behavior; its backend list is normalized.</param>
  /// <exception cref="ArgumentNullException">The <paramref name="features"/> sequence is null.</exception>
  /// <exception cref="ArgumentException">A report is null, a feature is duplicated, or a diagnostic code is blank.</exception>
  public NfcCapabilitySnapshot(IEnumerable<NfcFeatureCapability> features,
    IEnumerable<NfcCapabilityDiagnostic>? diagnostics = null, NfcDiscoveryCapability? discovery = null) {
    ArgumentNullException.ThrowIfNull(features);
    var copy = features.ToImmutableArray();
    if (copy.Any(feature => feature is null) || copy.Select(feature => feature.Feature).Distinct().Count() != copy.Length) {
      throw new ArgumentException("Features must be non-null and unique.", nameof(features));
    }
    Features = copy.OrderBy(feature => feature.Feature).ToImmutableArray();
    var diagnosticCopy = diagnostics?.ToImmutableArray() ?? [];
    if (diagnosticCopy.Any(diagnostic => diagnostic is null || string.IsNullOrWhiteSpace(diagnostic.Code))) {
      throw new ArgumentException("Diagnostics require non-null entries and nonempty codes.", nameof(diagnostics));
    }
    Diagnostics = diagnosticCopy.Distinct().OrderBy(diagnostic => diagnostic.Feature)
      .ThenBy(diagnostic => diagnostic.Kind).ThenBy(diagnostic => diagnostic.Code, StringComparer.Ordinal).ToImmutableArray();
    Discovery = discovery is null ? null : discovery with { Backends = Normalize(discovery.Backends) };
  }

  /// <summary>Removes duplicate backends and orders them, treating a default array as empty.</summary>
  /// <param name="backends">The provider-supplied backends.</param>
  /// <returns>The distinct backends, ordered by value.</returns>
  private static ImmutableArray<NfcBackend> Normalize(ImmutableArray<NfcBackend> backends) =>
    backends.IsDefault ? [] : backends.Distinct().Order().ToImmutableArray();

  /// <summary>Compares report contents rather than collection identities, suppressing duplicate semantic notifications.</summary>
  /// <param name="other">The report to compare, or null.</param>
  /// <returns>True when features, diagnostics and discovery behavior describe the same observable capabilities.</returns>
  public bool SemanticallyEquals(NfcCapabilitySnapshot? other) =>
    other is not null && Features.SequenceEqual(other.Features) && Diagnostics.SequenceEqual(other.Diagnostics)
      && (Discovery is null ? other.Discovery is null
        : other.Discovery is { } discovery
          && Discovery.Backends.SequenceEqual(discovery.Backends)
          && Discovery.ProtocolFilterApplication == discovery.ProtocolFilterApplication
          && Discovery.SystemUiRequired == discovery.SystemUiRequired
          && Discovery.NdefDataProvenance == discovery.NdefDataProvenance
          && Discovery.NdefStatusProvenance == discovery.NdefStatusProvenance
          && Discovery.ActiveBackend == discovery.ActiveBackend);
}

/// <summary>Provides the immutable capability reports before and after a committed capability change.</summary>
/// <param name="previous">The capability snapshot before the change.</param>
/// <param name="current">The capability snapshot after the change.</param>
public sealed class NfcCapabilitiesChangedEventArgs(
  NfcCapabilitySnapshot previous, NfcCapabilitySnapshot current) : EventArgs {
  /// <summary>Gets the immutable report that preceded the capability change.</summary>
  public NfcCapabilitySnapshot Previous { get; } = previous;
  /// <summary>Gets the immutable report that describes the committed capability change.</summary>
  public NfcCapabilitySnapshot Current { get; } = current;
}
