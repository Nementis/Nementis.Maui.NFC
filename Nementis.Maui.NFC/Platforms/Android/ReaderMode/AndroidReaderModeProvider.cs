using Nementis.Maui.NFC.AndroidExtensions;

namespace Nementis.Maui.NFC.Platforms.Android;

/// <summary>Separates reader-mode ownership from short, activity-bound native API calls.</summary>
internal interface IAndroidReaderModeAdapter {
  /// <summary>Gets current hardware/configuration availability without activating the reader.</summary>
  NfcFeatureCapability DiscoveryCapability { get; }
  /// <summary>Enables one retained callback; ordinary failures certify that partial acquisition was released.</summary>
  /// <param name="activation">The generation-bound owner and discovery callbacks.</param>
  /// <param name="options">The validated reader options to apply exactly.</param>
  /// <returns>A typed acquisition failure, or null after successful registration.</returns>
  NfcError? Enable(NfcSessionActivation activation, AndroidNfcReaderOptions options);
  /// <summary>Releases the retained reader, returning ResourceFailure if release cannot be confirmed.</summary>
  /// <returns>A cleanup error, or null after release.</returns>
  NfcError? Disable();
}

/// <summary>Arbitrates mutually exclusive Android reader/dispatch transports and transactional activation ownership.</summary>
/// <param name="adapter">The native lifecycle adapter, or an explicit test boundary.</param>
/// <param name="dispatch">The dispatch lifecycle adapter; null only in reader-only test hosts.</param>
/// <param name="launchEntry">The resolved launch-entry policy used for launch diagnostics.</param>
/// <param name="manifestProbe">
///   The package-manager check of the manifest NFC intent filters for the launch-entry filters, or null when not inspected.
/// </param>
internal sealed class AndroidReaderModeProvider(
  IAndroidReaderModeAdapter adapter, IAndroidForegroundDispatchAdapter? dispatch = null,
  NfcLaunchEntryOptions? launchEntry = null, IAndroidLaunchManifestProbe? manifestProbe = null) : INfcPlatformProvider {
  /// <summary>Stores the activation whose native resources remain owned, including after uncertain cleanup.</summary>
  private NfcSessionActivation? _activation;
  /// <summary>Caches the manifest check, which cannot change while the installed package runs.</summary>
  private bool? _manifestFilterMissing;

  /// <summary>
  ///   Gets whether the package manager resolves no <c>NDEF_DISCOVERED</c> activity for a launch-entry filter;
  ///   an inconclusive check reports nothing.
  /// </summary>
  private bool ManifestFilterMissing => _manifestFilterMissing ??= manifestProbe is not null && launchEntry is not null
    && (NfcLaunchEntryResolution.EnumerateLaunchUris(launchEntry).Any(uri => manifestProbe.ResolvesNdefDiscovered(uri, null) == false)
      || NfcLaunchEntryResolution.EnumerateMimeTypes(launchEntry)
        .Any(mime => manifestProbe.ResolvesNdefDiscovered(null, mime.Trim()) == false));
  /// <summary>Tracks the transport still requiring cleanup, including failed cross-backend replacement.</summary>
  private bool _dispatchOwned;

  /// <inheritdoc />
  public bool RequiresOwner => true;
  /// <inheritdoc />
  public bool IsConnectionBusy => _activation?.TagContext?.Connections.IsBusy == true;
  /// <inheritdoc />
  public NfcCapabilitySnapshot Capabilities => CreateCapabilities();

  /// <summary>Projects every feature from the current reader, dispatch, launch-entry and connection state.</summary>
  /// <returns>A snapshot of native support, availability, diagnostics and backend metadata.</returns>
  private NfcCapabilitySnapshot CreateCapabilities() {
    var discovery = _dispatchOwned && _activation is not null && dispatch is not null
      ? dispatch.DiscoveryCapability : adapter.DiscoveryCapability;
    var launch = NfcLaunchEntryCapabilities.Android(dispatch?.IntentLaunchEnabled == true,
      dispatch?.TagIntentRestricted == true, dispatch?.DiscoveryCapability);
    return new(Enum.GetValues<NfcFeature>().Select(feature => GetCapability(feature, discovery, launch)),
      GetDiagnostics(discovery),
      new(dispatch is null ? [NfcBackend.AndroidReaderMode]
          : [NfcBackend.AndroidReaderMode, NfcBackend.AndroidForegroundDispatch],
        NfcFilterApplication.Software, false, NfcDataProvenance.Cached, NfcDataProvenance.Cached));
  }

  /// <summary>Projects one feature without reporting unimplemented or unconfigured transports as available.</summary>
  /// <param name="feature">The feature to describe.</param>
  /// <param name="discovery">The availability of the transport currently used for discovery.</param>
  /// <param name="launch">The Android launch-entry capability.</param>
  /// <returns>The truthful capability of the feature.</returns>
  private NfcFeatureCapability GetCapability(NfcFeature feature, NfcFeatureCapability discovery, NfcFeatureCapability launch) =>
    feature switch {
      NfcFeature.AndroidAdapterManagement => new(feature, NfcImplementationSupport.Native, NfcAvailability.Ready,
        "android.management.publicOnly", NfcCancellationSupport.Unsupported),
      NfcFeature.LaunchEntry => launch,
      NfcFeature.AndroidNativeAccess or NfcFeature.NdefRead or NfcFeature.NdefWrite or NfcFeature.NdefMakeReadOnly
        or NfcFeature.NdefFormat or NfcFeature.AndroidIgnore or NfcFeature.Iso7816 or NfcFeature.Iso15693
        or NfcFeature.FeliCa or NfcFeature.Mifare => GetConnectionCapability(feature, discovery),
      NfcFeature.AndroidForegroundDispatch when dispatch is not null => dispatch.DiscoveryCapability with { Feature = feature },
      NfcFeature.AndroidIntentEntry when dispatch is not null => GetIntentEntryCapability(dispatch, launch),
      NfcFeature.AndroidReaderMode => adapter.DiscoveryCapability with { Feature = feature },
      NfcFeature.Discovery => discovery with { Feature = feature },
      _ => new(feature, NfcImplementationSupport.NotImplemented, NfcAvailability.Unknown, "provider.notImplemented")
    };

  /// <summary>Projects a tag-connection feature, which always requires a discovered tag of an active session.</summary>
  /// <param name="feature">The connection-bound feature.</param>
  /// <param name="discovery">The availability of the transport currently used for discovery.</param>
  /// <returns>The connection capability, restricted after an unconfirmed connection release.</returns>
  private NfcFeatureCapability GetConnectionCapability(NfcFeature feature, NfcFeatureCapability discovery) {
    var support = feature is NfcFeature.Iso15693 or NfcFeature.FeliCa
      ? NfcImplementationSupport.Adapted : NfcImplementationSupport.Native;
    var reason = _activation?.TagContext?.Connections.Error?.ReasonCode
      ?? (discovery.Availability == NfcAvailability.Ready ? "android.connection.tagRequired" : discovery.ReasonCode);
    var cancellation = feature == NfcFeature.AndroidIgnore
      ? NfcCancellationSupport.Unsupported : NfcCancellationSupport.SoftwareClose;
    return new(feature, support, GetConnectionAvailability(discovery), reason, cancellation);
  }

  /// <summary>Orders connection availability from cleanup failure through busy, discovery and session state.</summary>
  /// <param name="discovery">The availability of the transport currently used for discovery.</param>
  /// <returns>The most restrictive applicable connection availability.</returns>
  private NfcAvailability GetConnectionAvailability(NfcFeatureCapability discovery) {
    if (_activation?.TagContext?.Connections.Error?.Code == NfcErrorCode.ResourceFailure) {
      return NfcAvailability.Restricted;
    }
    if (IsConnectionBusy) {
      return NfcAvailability.Busy;
    }
    if (discovery.Availability != NfcAvailability.Ready) {
      return discovery.Availability;
    }
    return _activation is null ? NfcAvailability.SessionRequired : NfcAvailability.TagRequired;
  }

  /// <summary>Projects intent entry, which requires launch opt-in and the per-app tag-intent preference.</summary>
  /// <param name="dispatchAdapter">The configured dispatch lifecycle adapter.</param>
  /// <param name="launch">The Android launch-entry capability.</param>
  /// <returns>The intent-entry capability with an explicit reason when launch is disabled or denied.</returns>
  private static NfcFeatureCapability GetIntentEntryCapability(
    IAndroidForegroundDispatchAdapter dispatchAdapter, NfcFeatureCapability launch) {
    var capability = dispatchAdapter.DiscoveryCapability;
    if (!dispatchAdapter.IntentLaunchEnabled) {
      return capability with {
        Feature = NfcFeature.AndroidIntentEntry,
        Availability = NfcAvailability.ConfigurationMissing,
        ReasonCode = "android.intent.launch.notEnabled"
      };
    }
    return capability with {
      Feature = NfcFeature.AndroidIntentEntry,
      Availability = launch.Availability,
      ReasonCode = launch.Availability == capability.Availability ? capability.ReasonCode : "android.intent.preference.denied"
    };
  }

  /// <summary>Discloses native constraints and actionable host configuration without scanning or reporting tag limits globally.</summary>
  /// <param name="discovery">The currently inspected reader availability.</param>
  /// <returns>Stable configuration and behavioral diagnostics for shared consumers.</returns>
  private IEnumerable<NfcCapabilityDiagnostic> GetDiagnostics(NfcFeatureCapability discovery) {
    yield return new("capabilities.limits.perTagAndOperation", NfcCapabilityDiagnosticKind.Limitation);
    yield return new("android.ndef.discoveryAndStatus.cached", NfcCapabilityDiagnosticKind.Limitation, NfcFeature.NdefRead);
    yield return new("android.ndef.read.nullAmbiguous", NfcCapabilityDiagnosticKind.Limitation, NfcFeature.NdefRead);
    yield return new("android.filters.exact.software", NfcCapabilityDiagnosticKind.Limitation, NfcFeature.Discovery);
    yield return new("android.reader.activityBound", NfcCapabilityDiagnosticKind.Limitation, NfcFeature.AndroidReaderMode);
    yield return new("android.reader.cardEmulationAffected", NfcCapabilityDiagnosticKind.Limitation, NfcFeature.AndroidReaderMode);
    yield return new("android.cancellation.closesConnection.mutationMayBeUnknown", NfcCapabilityDiagnosticKind.Limitation);
    yield return new("android.ignore.notUniversalPresence", NfcCapabilityDiagnosticKind.Limitation, NfcFeature.AndroidIgnore);
    yield return new("android.management.noOrdinaryAppRadioControl", NfcCapabilityDiagnosticKind.Limitation,
      NfcFeature.AndroidAdapterManagement);
    foreach (var feature in new[] { NfcFeature.Iso15693, NfcFeature.FeliCa })
      yield return new("protocol.experimental", NfcCapabilityDiagnosticKind.RequiresValidation, feature);
    if (discovery.Availability == NfcAvailability.ConfigurationMissing)
      yield return new(discovery.ReasonCode, NfcCapabilityDiagnosticKind.ConfigurationRequired, NfcFeature.Discovery);
    if (dispatch is not null) {
      if (dispatch.DiscoveryCapability is { Availability: NfcAvailability.ConfigurationMissing } unavailable)
        yield return new(unavailable.ReasonCode, NfcCapabilityDiagnosticKind.ConfigurationRequired, NfcFeature.AndroidForegroundDispatch);
      if (!dispatch.IntentLaunchEnabled)
        yield return new("android.intent.launch.notEnabled", NfcCapabilityDiagnosticKind.ConfigurationRequired,
          NfcFeature.AndroidIntentEntry);
      yield return new("android.intent.entry.notBackgroundScanning", NfcCapabilityDiagnosticKind.Limitation, NfcFeature.AndroidIntentEntry);
      if (dispatch.IntentLaunchEnabled && dispatch.TagIntentRestricted)
        yield return NfcLaunchEntryCapabilities.Diagnostic(NfcLaunchEntryCapabilities.AndroidTagIntentRestrictedReason);
    }
    var launchEnabled = dispatch?.IntentLaunchEnabled == true;
    foreach (var diagnostic in NfcLaunchEntryCapabilities.CommonDiagnostics(launchEnabled, launchEntry))
      yield return diagnostic;
    if (launchEnabled && ManifestFilterMissing)
      yield return NfcLaunchEntryCapabilities.Diagnostic(NfcLaunchEntryCapabilities.AndroidManifestFilterMissingReason);
  }

  /// <inheritdoc />
  public NfcResult<NfcEffectiveScanOptions> Prepare(NfcScanOptions options, NfcOperationContext context) {
    if (options is AndroidNfcScanOptions android && android.Backend != NfcBackend.AndroidReaderMode) {
      return PrepareDispatch(android, context);
    }
    var reader = GetReaderOptions(options);
    Validate(options, reader);
    var capability = adapter.DiscoveryCapability;
    if (capability.Availability != NfcAvailability.Ready) {
      return Unavailable(context, capability);
    }
    return NfcResult<NfcEffectiveScanOptions>.Success(context, new(
      options, NfcBackend.AndroidReaderMode, GetFilterApplication(options),
      !reader.SkipNdefCheck, false, reader.SkipNdefCheck
        ? ["android.reader.polling.deviceDependent", "android.reader.ndef.notInspected",
          NfcScanPrompt.HostRenderedLimitation]
        : ["android.reader.polling.deviceDependent", NfcScanPrompt.HostRenderedLimitation]) {
      Prompt = options.Prompt ?? new()
    });
  }

  /// <summary>Validates and projects a foreground-dispatch request against the configured dispatch transport.</summary>
  /// <param name="options">The Android-specific request selecting a non-reader backend.</param>
  /// <param name="context">The operation correlation.</param>
  /// <returns>The effective dispatch options, or a typed unsupported/unavailable failure.</returns>
  /// <exception cref="ArgumentException">The backend is unknown or the dispatch options are invalid.</exception>
  /// <exception cref="ArgumentNullException">The dispatch options are null.</exception>
  private NfcResult<NfcEffectiveScanOptions> PrepareDispatch(AndroidNfcScanOptions options, NfcOperationContext context) {
    if (options.Backend != NfcBackend.AndroidForegroundDispatch) {
      throw new ArgumentException("Select Android reader mode or foreground dispatch.", nameof(options));
    }
    ArgumentNullException.ThrowIfNull(options.Dispatch);
    options.Dispatch.Validate();
    if (dispatch is null) {
      return NfcResult<NfcEffectiveScanOptions>.Failure(context,
        new(NfcErrorCode.Unsupported, "android.dispatch.notImplemented"));
    }
    var available = dispatch.DiscoveryCapability;
    if (available.Availability != NfcAvailability.Ready) {
      return Unavailable(context, available);
    }
    return NfcResult<NfcEffectiveScanOptions>.Success(context, new(
      options, NfcBackend.AndroidForegroundDispatch, GetFilterApplication(options),
      true, false, ["android.dispatch.activityBound", "android.dispatch.nativeFilters.independent",
        NfcScanPrompt.HostRenderedLimitation]) {
      Prompt = options.Prompt ?? new()
    });
  }

  /// <summary>Maps an unavailable transport to a configuration or availability failure.</summary>
  /// <param name="context">The operation correlation.</param>
  /// <param name="capability">The inspected, not ready, transport capability.</param>
  /// <returns>A failure carrying the capability's stable reason.</returns>
  private static NfcResult<NfcEffectiveScanOptions> Unavailable(NfcOperationContext context, NfcFeatureCapability capability) =>
    NfcResult<NfcEffectiveScanOptions>.Failure(context, new(
      capability.Availability == NfcAvailability.ConfigurationMissing
        ? NfcErrorCode.Configuration : NfcErrorCode.NotAvailable, capability.ReasonCode));

  /// <summary>Applies portable filters natively only when no protocol or NDEF criterion requires software filtering.</summary>
  /// <param name="options">The portable discovery intent and criteria.</param>
  /// <returns>Native for unfiltered tag discovery; otherwise Software.</returns>
  private static NfcFilterApplication GetFilterApplication(NfcScanOptions options) =>
    options.Protocols.IsEmpty && options.Mode != NfcDiscoveryMode.Ndef
      ? NfcFilterApplication.Native : NfcFilterApplication.Software;

  /// <inheritdoc />
  public NfcError? Activate(NfcSessionActivation activation) {
    if (_activation is not null) {
      return new(NfcErrorCode.Busy, "android.reader.busy");
    }
    _dispatchOwned = activation.Options.Backend == NfcBackend.AndroidForegroundDispatch;
    var error = _dispatchOwned
      ? dispatch!.Enable(activation, ((AndroidNfcScanOptions)activation.Options.Requested).Dispatch)
      : adapter.Enable(activation, GetReaderOptions(activation.Options.Requested));
    if (error is null || error.Code == NfcErrorCode.ResourceFailure) {
      _activation = activation;
    }
    return error;
  }

  /// <inheritdoc />
  public NfcError? Deactivate(NfcSessionActivation activation, NfcInvalidationReason reason) {
    if (_activation?.Generation != activation.Generation) {
      return new(NfcErrorCode.ResourceFailure, "android.reader.owner.mismatch");
    }
    var error = _dispatchOwned ? dispatch!.Disable(reason) : adapter.Disable();
    if (error is null) {
      _activation = null;
    }
    return error;
  }

  /// <inheritdoc />
  public NfcError? Reconfigure(NfcSessionActivation previous, NfcSessionActivation replacement) {
    var release = Deactivate(previous, NfcInvalidationReason.Reconfigured);
    if (release is not null) {
      return release;
    }
    var error = Activate(replacement);
    if (error is null) {
      return null;
    }
    // The coordinator retains the previous activation on failure, including quarantine cleanup.
    if (error.Code == NfcErrorCode.ResourceFailure) {
      _activation = previous;
      return error;
    }
    var rollback = Activate(previous);
    if (rollback is not null) {
      _activation = previous;
      return new(NfcErrorCode.ResourceFailure, "android.reader.rollback.failed",
        rollback.NativeDomain, rollback.NativeCode);
    }
    return error;
  }

  /// <summary>Reads Android-specific options, using documented defaults for portable callers.</summary>
  /// <param name="options">The portable or Android-specific immutable scan policy.</param>
  /// <returns>The exact native reader request.</returns>
  private static AndroidNfcReaderOptions GetReaderOptions(NfcScanOptions options) =>
    options is AndroidNfcScanOptions android ? android.Reader
      ?? throw new ArgumentException("Reader options cannot be null.", nameof(options)) : new();

  /// <summary>Rejects invalid native flags, delays and contradictory NDEF inspection policies.</summary>
  /// <param name="options">The portable discovery intent and criteria.</param>
  /// <param name="reader">The native reader configuration to validate.</param>
  /// <exception cref="ArgumentException">The native options are invalid or require NDEF while skipping its check.</exception>
  private static void Validate(NfcScanOptions options, AndroidNfcReaderOptions reader) {
    if (reader.PollingTechnologies == AndroidNfcPollingTechnologies.None
      || (reader.PollingTechnologies & ~AndroidNfcPollingTechnologies.All) != 0
      || reader.PresenceCheckDelayMilliseconds < 0
      || (reader.SkipNdefCheck && (options.Mode == NfcDiscoveryMode.Ndef
        || options.Protocols.Contains(NfcProtocol.Ndef)))) {
      throw new ArgumentException("Reader flags, presence delay or NDEF inspection policy are contradictory.", nameof(options));
    }
  }
}
