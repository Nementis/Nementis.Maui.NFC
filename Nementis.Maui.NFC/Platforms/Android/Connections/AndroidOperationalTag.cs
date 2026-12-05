using Nementis.Maui.NFC.AndroidExtensions;

namespace Nementis.Maui.NFC.Platforms.Android;

/// <summary>
///   Composes Android operational capabilities and protocol views independently of the native tag handle.
///   Derived types supply only the exact native technology seams, so portable hosts exercise the same composition.
/// </summary>
/// <param name="context">The activity-free session and connection ownership services.</param>
/// <param name="snapshot">The immutable discovery data.</param>
internal abstract class AndroidOperationalTag(NfcTagContext context, NfcTagSnapshot snapshot)
  : NfcDiscoveredTag(context.SessionId, snapshot) {
  /// <summary>Gets the session and connection services shared by every view of this discovery.</summary>
  protected NfcTagContext Context => context;

  /// <summary>Gets native NDEF, portable command-set and exclusive native access support for the actual discovery.</summary>
  public override NfcCapabilitySnapshot Capabilities => ReportCapabilities(_capabilities, context);

  /// <summary>Retains native discovery facts without claiming that the operational lifetime remains ready forever.</summary>
  private readonly NfcCapabilitySnapshot _capabilities = DiscoverCapabilities(snapshot);

  /// <inheritdoc />
  public override TProtocol? GetProtocol<TProtocol>() where TProtocol : class {
    context.ThrowIfDisposed();
    var portable = AndroidPortableProtocols.GetProtocol<TProtocol>(this, context, CreateRawTechnology, MapError);
    if (portable is not null) return portable;
    if ((typeof(TProtocol) == typeof(INfcNdefTag) || typeof(TProtocol) == typeof(INfcNdefReadOnlyTag))
      && Snapshot.Protocols.Contains(NfcProtocol.Ndef)) {
      return new NfcNdefTag(this, context, CreateNdefTechnology, MapError) as TProtocol;
    }
    if (typeof(TProtocol) == typeof(IAndroidNdefFormatableTag) && Snapshot.Technologies.Contains("android.nfc.tech.NdefFormatable")) {
      return new AndroidNdefFormatableTag(this, context, CreateFormatableTechnology, MapError) as TProtocol;
    }
    if (typeof(TProtocol) == typeof(IAndroidNfcIgnoreTag)) {
      return new AndroidNfcIgnoreTag(this, context, Ignore, MapAdapterError) as TProtocol;
    }
    return null;
  }

  /// <summary>Builds the discovery-time feature reports together with the platform's documented limitations.</summary>
  /// <param name="snapshot">The immutable discovery data.</param>
  /// <returns>The native discovery facts reported before the operational lifetime is applied.</returns>
  private static NfcCapabilitySnapshot DiscoverCapabilities(NfcTagSnapshot snapshot) => new(
    Enum.GetValues<NfcFeature>().Where(IsReportedFeature).Select(feature => DiscoverCapability(feature, snapshot)),
    [new("capabilities.limits.perTagAndOperation", NfcCapabilityDiagnosticKind.Limitation),
      new("android.ndef.discoveryAndStatus.cached", NfcCapabilityDiagnosticKind.Limitation),
      // Android's getNdefMessage returns null both for an empty NDEF area and for a failed (NACKed) native read.
      new("android.ndef.read.nullAmbiguous", NfcCapabilityDiagnosticKind.Limitation, NfcFeature.NdefRead),
      new("android.cancellation.closesConnection.mutationMayBeUnknown", NfcCapabilityDiagnosticKind.Limitation)]);

  /// <summary>Identifies the features an Android operational discovery reports.</summary>
  /// <param name="feature">The feature being inspected.</param>
  /// <returns>True for portable protocol, NDEF, tag management and exclusive native access features.</returns>
  private static bool IsReportedFeature(NfcFeature feature) => AndroidPortableProtocols.IsFeature(feature)
    || feature is NfcFeature.NdefRead or NfcFeature.NdefWrite or NfcFeature.NdefFormat
      or NfcFeature.NdefMakeReadOnly or NfcFeature.AndroidIgnore or NfcFeature.AndroidNativeAccess;

  /// <summary>Reports one discovery-time feature from the native technology list and the cached NDEF status.</summary>
  /// <param name="feature">A feature accepted by <see cref="IsReportedFeature"/>.</param>
  /// <param name="snapshot">The immutable discovery data.</param>
  /// <returns>The feature report for this discovery.</returns>
  private static NfcFeatureCapability DiscoverCapability(NfcFeature feature, NfcTagSnapshot snapshot) {
    if (AndroidPortableProtocols.IsFeature(feature)) return AndroidPortableProtocols.Capability(feature, snapshot);
    return feature switch {
      NfcFeature.NdefFormat or NfcFeature.NdefMakeReadOnly or NfcFeature.AndroidIgnore =>
        AndroidTagManagementCapabilities.Get(feature, snapshot),
      NfcFeature.NdefRead or NfcFeature.NdefWrite => DiscoverNdefCapability(feature, snapshot),
      _ => new NfcFeatureCapability(feature, NfcImplementationSupport.Native, NfcAvailability.Ready,
        "android.connection.exclusive", NfcCancellationSupport.SoftwareClose)
    };
  }

  /// <summary>Reports native NDEF read or write support from the cached discovery-time NDEF status.</summary>
  /// <param name="feature">Either <see cref="NfcFeature.NdefRead"/> or <see cref="NfcFeature.NdefWrite"/>.</param>
  /// <param name="snapshot">The immutable discovery data.</param>
  /// <returns>The NDEF feature report; uninspected status is reported as unknown rather than guessed.</returns>
  private static NfcFeatureCapability DiscoverNdefCapability(NfcFeature feature, NfcTagSnapshot snapshot) {
    var (availability, reasonCode) = NdefAvailability(feature, snapshot);
    return new(feature, NfcImplementationSupport.Native, availability, reasonCode, NfcCancellationSupport.SoftwareClose);
  }

  /// <summary>Classifies cached NDEF availability and its diagnostic reason code.</summary>
  /// <param name="feature">Either <see cref="NfcFeature.NdefRead"/> or <see cref="NfcFeature.NdefWrite"/>.</param>
  /// <param name="snapshot">The immutable discovery data.</param>
  /// <returns>The availability and the reason code explaining it.</returns>
  private static (NfcAvailability Availability, string ReasonCode) NdefAvailability(NfcFeature feature, NfcTagSnapshot snapshot) {
    if (snapshot.NdefStatus.Support is NfcNdefSupport.NotInspected or NfcNdefSupport.Unknown) {
      return (NfcAvailability.Unknown, "android.ndef.notInspected");
    }
    if (!snapshot.Protocols.Contains(NfcProtocol.Ndef)) return (NfcAvailability.TagUnsupported, "android.ndef.unsupported");
    if (feature == NfcFeature.NdefWrite && snapshot.NdefStatus.IsWritable == false) {
      return (NfcAvailability.TagUnsupported, "ndef.write.readOnly");
    }
    return (NfcAvailability.Ready, "android.ndef.status.cached");
  }

  /// <summary>Commits lifetime end before scheduling independent connection close.</summary>
  /// <param name="reason">The lifecycle or replacement condition ending this discovery.</param>
  /// <param name="error">The detected native failure, if any.</param>
  /// <returns>True only for the first lifetime transition.</returns>
  internal override bool Invalidate(NfcInvalidationReason reason, NfcError? error = null) {
    if (!base.Invalidate(reason, error)) return false;
    context.Connections.Invalidate(Id, reason, LifetimeError!);
    return true;
  }

  /// <summary>Looks up one exact raw technology; called only under connection reservation on a worker.</summary>
  /// <param name="technology">The exact Android technology requested by a portable protocol view.</param>
  /// <returns>The owned transport for that technology.</returns>
  protected abstract INfcConnectionTransport<IAndroidNfcRawTechnology> CreateRawTechnology(AndroidNfcRawTechnology technology);

  /// <summary>Looks up the native NDEF technology; called only under connection reservation on a worker.</summary>
  /// <returns>The owned NDEF transport.</returns>
  protected abstract INfcConnectionTransport<INfcNdefTechnology> CreateNdefTechnology();

  /// <summary>Looks up the native NDEF-formatable technology; called only under connection reservation on a worker.</summary>
  /// <returns>The owned formatable transport.</returns>
  protected abstract INfcConnectionTransport<IAndroidNdefFormatableTechnology> CreateFormatableTechnology();

  /// <summary>Submits the native ignore request for this exact discovery.</summary>
  /// <param name="debounceMilliseconds">The native removal debounce.</param>
  /// <param name="removed">The callback invoked when the platform reports removal.</param>
  /// <returns>True when the platform accepted the request.</returns>
  protected abstract bool Ignore(int debounceMilliseconds, Action removed);

  /// <summary>Classifies native boundary failures, leaving programming exceptions observable.</summary>
  /// <param name="exception">The exception raised by a native operation.</param>
  /// <returns>A typed failure, or null for an unclassified exception.</returns>
  protected abstract NfcError? MapError(Exception exception);

  /// <summary>Classifies failures of adapter-level calls made for this discovery, such as the native ignore request.</summary>
  /// <param name="exception">The exception raised by a native adapter operation.</param>
  /// <returns>A typed failure, or null for an unclassified exception.</returns>
  protected virtual NfcError? MapAdapterError(Exception exception) => MapError(exception);
}
