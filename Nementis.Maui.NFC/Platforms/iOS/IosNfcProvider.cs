using Nementis.Maui.NFC.IosExtensions;

// The obsolete IosNfcScanOptions messages remain supported until removal, with NfcScanOptions.Prompt taking precedence.
#pragma warning disable CS0618
namespace Nementis.Maui.NFC.Platforms.iOS;

/// <summary>Owns user-initiated Core NFC sessions; system invalidation never starts another sheet automatically.</summary>
/// <param name="api">The native Core NFC boundary or a deterministic completion-driven test boundary.</param>
/// <param name="launchEntryEnabled">Whether the host opted in to background tag reading launch entries.</param>
/// <param name="launchEntry">The resolved launch-entry policy used for launch diagnostics.</param>
/// <param name="hostConfiguration">
///   The Associated Domains validated at build time, or null when the build embedded no validation.
/// </param>
internal sealed class IosNfcProvider(
  IIosNfcReaderApi api, bool launchEntryEnabled = false, NfcLaunchEntryOptions? launchEntry = null,
  Configuration.NfcLaunchHostConfiguration? hostConfiguration = null)
  : INfcPlatformProvider, INfcDiscoveryResumption, INfcCompletionPresentation {
  /// <summary>Protects retained native resources and cross-queue callback identity.</summary>
  private readonly object _gate = new();
  /// <summary>Retains resources until didInvalidate, not merely until InvalidateSession returns.</summary>
  private ReaderLifetime? _reader;
  /// <summary>Retains the most recent release obligation even after native invalidation clears the reader.</summary>
  private Task _release = Task.CompletedTask;
  /// <summary>Retains native-only radio or authorization diagnostics until a subsequent reader actually activates.</summary>
  private NfcError? _nativeAvailabilityError;

  /// <inheritdoc />
  public bool RequiresOwner => false;
  /// <inheritdoc />
  public bool RequiresActivationConfirmation => true;
  /// <inheritdoc />
  public bool IsConnectionBusy { get { lock (_gate) return _reader?.Activation.TagContext?.Connections.IsBusy == true; } }
  /// <inheritdoc />
  public NfcCapabilitySnapshot Capabilities => new(Enum.GetValues<NfcFeature>().Select(FeatureCapability),
    GetDiagnostics(), new([NfcBackend.IosNdefSession, NfcBackend.IosTagSession],
      NfcFilterApplication.Software, true, NfcDataProvenance.NotInspected, NfcDataProvenance.Cached));

  /// <summary>Classifies native implementation independently of host configuration and current connection ownership.</summary>
  /// <param name="feature">The shared feature to inspect.</param>
  /// <returns>A truthful implementation, availability and cancellation report without native presentation.</returns>
  private NfcFeatureCapability FeatureCapability(NfcFeature feature) {
    if (feature == NfcFeature.LaunchEntry) return NfcLaunchEntryCapabilities.Ios(launchEntryEnabled);
    var supported = IsNdefSessionFeature(feature)
      || feature is NfcFeature.Iso7816 or NfcFeature.Iso15693 or NfcFeature.FeliCa or NfcFeature.Mifare;
    if (!supported) return UnsupportedCapability(feature);
    var error = ConfigurationError(feature);
    var available = IsNdefSessionFeature(feature) ? api.NdefReadingAvailable || api.TagReadingAvailable : api.TagReadingAvailable;
    bool sessionActive;
    NfcError? nativeError;
    lock (_gate) {
      sessionActive = _reader is { Ending: false };
      nativeError = _nativeAvailabilityError;
    }
    error ??= nativeError;
    var (availability, reasonCode) = ClassifyAvailability(feature, available, error, GetConnectionError(), sessionActive);
    return new NfcFeatureCapability(feature,
      feature == NfcFeature.Mifare ? NfcImplementationSupport.Adapted : NfcImplementationSupport.Native,
      availability, reasonCode, NfcCancellationSupport.SessionInvalidation);
  }

  /// <summary>Gets whether an NDEF reader session can serve a feature, as an alternative to a tag reader session.</summary>
  /// <param name="feature">The shared feature to inspect.</param>
  /// <returns>True for discovery and the NDEF read, write and make-read-only operations.</returns>
  private static bool IsNdefSessionFeature(NfcFeature feature) => feature is NfcFeature.Discovery or NfcFeature.NdefRead
    or NfcFeature.NdefWrite or NfcFeature.NdefMakeReadOnly;

  /// <summary>Reports a feature that Core NFC cannot provide or this library does not implement on iOS.</summary>
  /// <param name="feature">The unsupported shared feature.</param>
  /// <returns>A platform-unsupported report for Android-only features and NDEF formatting, otherwise not implemented.</returns>
  private static NfcFeatureCapability UnsupportedCapability(NfcFeature feature) {
    var byPlatform = feature.ToString().StartsWith("Android", StringComparison.Ordinal) || feature == NfcFeature.NdefFormat;
    return new NfcFeatureCapability(feature,
      byPlatform ? NfcImplementationSupport.UnsupportedByPlatform : NfcImplementationSupport.NotImplemented,
      NfcAvailability.Unknown, byPlatform ? "ios.feature.unsupportedByPlatform" : "ios.feature.notImplemented",
      NfcCancellationSupport.Unsupported);
  }

  /// <summary>Validates the host configuration that the native session serving a feature requires.</summary>
  /// <param name="feature">A feature implemented by Core NFC sessions.</param>
  /// <returns>The configuration failure, or null when the inspectable configuration is sufficient.</returns>
  private NfcError? ConfigurationError(NfcFeature feature) {
    var error = api.Configuration.Validate(NfcBackend.IosTagSession,
      feature == NfcFeature.FeliCa ? IosNfcPollingOptions.Iso14443 | IosNfcPollingOptions.Iso15693 | IosNfcPollingOptions.Iso18092
        : IosNfcPollingOptions.Iso14443 | IosNfcPollingOptions.Iso15693, []);
    if (IsNdefSessionFeature(feature)) {
      var ndefError = api.Configuration.Validate(NfcBackend.IosNdefSession, 0, []);
      error = api.NdefReadingAvailable ? ndefError : error;
    }
    if (feature == NfcFeature.Iso7816 && api.Configuration.ApplicationIdentifiers.IsDefaultOrEmpty)
      error = new(NfcErrorCode.Configuration, "ios.configuration.iso7816.selectIdentifiers");
    return error;
  }

  /// <summary>Classifies current availability in precedence order: hardware, configuration, session and connection state.</summary>
  /// <param name="feature">A feature implemented by Core NFC sessions.</param>
  /// <param name="available">Whether Core NFC reports reading availability for the feature's session types.</param>
  /// <param name="error">The configuration or retained native availability failure, or null.</param>
  /// <param name="connectionError">The competing-connection or cleanup failure, or null.</param>
  /// <param name="sessionActive">Whether a native reader session is active and not ending.</param>
  /// <returns>The availability and its stable reason code.</returns>
  private static (NfcAvailability Availability, string ReasonCode) ClassifyAvailability(NfcFeature feature, bool available,
    NfcError? error, NfcError? connectionError, bool sessionActive) {
    if (!available) return (NfcAvailability.HardwareMissing, "ios.coreNfc.readingUnavailable");
    if (error is not null) {
      return (error.ReasonCode == "ios.native.radioDisabled" ? NfcAvailability.Disabled : NfcAvailability.ConfigurationMissing,
        error.ReasonCode);
    }
    if (feature == NfcFeature.Discovery) return (NfcAvailability.Ready, "ios.session.ready");
    if (connectionError is not null) {
      return (connectionError.Code == NfcErrorCode.ResourceFailure ? NfcAvailability.Restricted : NfcAvailability.Busy,
        connectionError.ReasonCode);
    }
    return (sessionActive ? NfcAvailability.TagRequired : NfcAvailability.SessionRequired, "ios.session.tagRequired");
  }

  /// <summary>Reads the current shared resource restriction without retaining a native reader outside its lock.</summary>
  /// <returns>A competing-connection or cleanup failure, or null when no connection is reserved.</returns>
  private NfcError? GetConnectionError() {
    lock (_gate) return _reader?.Activation.TagContext?.Connections.Error;
  }

  /// <summary>Reports all inspectable host requirements while explicitly declining to certify signed authorization.</summary>
  /// <returns>Deterministic shared diagnostics; no session or tag I/O is started.</returns>
  private IEnumerable<NfcCapabilityDiagnostic> GetDiagnostics() {
    yield return new("capabilities.limits.perTagAndOperation", NfcCapabilityDiagnosticKind.Limitation);
    yield return new("ios.entitlements.nativeAuthorizationRequired", NfcCapabilityDiagnosticKind.RequiresValidation);
    yield return new("ios.systemSheet.userInitiated", NfcCapabilityDiagnosticKind.Limitation, NfcFeature.Discovery);
    yield return new("ios.filters.exact.software", NfcCapabilityDiagnosticKind.Limitation, NfcFeature.Discovery);
    yield return new("ios.session.oneSelectedTag", NfcCapabilityDiagnosticKind.Limitation, NfcFeature.Discovery);
    yield return new("ios.session.nativeDurationLimited", NfcCapabilityDiagnosticKind.Limitation, NfcFeature.Discovery);
    yield return new("ios.reconfigure.stopAndStartRequired", NfcCapabilityDiagnosticKind.Limitation, NfcFeature.Discovery);
    yield return new("ios.ndef.discoveryData.notRead", NfcCapabilityDiagnosticKind.Limitation, NfcFeature.NdefRead);
    yield return new("ios.cancellation.invalidatesSession.mutationMayBeUnknown", NfcCapabilityDiagnosticKind.Limitation);
    yield return new("ios.iso7816.configuredAidsOnly", NfcCapabilityDiagnosticKind.Limitation, NfcFeature.Iso7816);
    yield return new("ndef.readOnly.irreversible", NfcCapabilityDiagnosticKind.Limitation, NfcFeature.NdefMakeReadOnly);
    yield return new("protocol.experimental", NfcCapabilityDiagnosticKind.RequiresValidation, NfcFeature.Iso15693);
    yield return new("protocol.experimental", NfcCapabilityDiagnosticKind.RequiresValidation, NfcFeature.FeliCa);
    yield return new("mifare.ultralight.lockPages.irreversible", NfcCapabilityDiagnosticKind.Limitation, NfcFeature.Mifare);
    var config = api.Configuration;
    if (string.IsNullOrWhiteSpace(config.UsageDescription))
      yield return new("ios.configuration.NFCReaderUsageDescription", NfcCapabilityDiagnosticKind.ConfigurationRequired);
    // Background tag reading needs no Core NFC reader entitlement, so an entry-only host that declares no
    // formats gets no provider-wide finding; the reader feature rows and session starts still report it.
    if (!config.DeclaredFormats.SetEquals(["TAG"]) && !(launchEntryEnabled && config.DeclaredFormats.IsEmpty))
      yield return new("ios.configuration.readerSessionFormats.declarationAndEntitlement",
        NfcCapabilityDiagnosticKind.ConfigurationRequired);
    if (config.HasInvalidProtocolIdentifiers)
      yield return new("ios.configuration.protocolIdentifiers.invalid", NfcCapabilityDiagnosticKind.ConfigurationRequired);
    if (config.ApplicationIdentifiers.IsDefaultOrEmpty)
      yield return new("ios.configuration.iso7816.selectIdentifiers", NfcCapabilityDiagnosticKind.ConfigurationRequired,
        NfcFeature.Iso7816);
    if (config.SystemCodes.IsDefaultOrEmpty)
      yield return new("ios.configuration.felica.systemCodes", NfcCapabilityDiagnosticKind.ConfigurationRequired, NfcFeature.FeliCa);
    NfcError? nativeError;
    bool sessionActive;
    lock (_gate) {
      nativeError = _nativeAvailabilityError;
      sessionActive = _reader is { Ending: false };
    }
    if (nativeError?.Code == NfcErrorCode.Configuration)
      yield return new(nativeError.ReasonCode, NfcCapabilityDiagnosticKind.ConfigurationRequired);
    if (NfcLaunchEntryResolution.HasNonHttpsScheme(launchEntry))
      yield return NfcLaunchEntryCapabilities.Diagnostic(NfcLaunchEntryCapabilities.IosSchemeUnsupportedReason);
    foreach (var diagnostic in NfcLaunchEntryCapabilities.CommonDiagnostics(launchEntryEnabled, launchEntry))
      yield return diagnostic;
    if (launchEntryEnabled && hostConfiguration?.IsAssociatedDomainsMissing(launchEntry) == true)
      yield return NfcLaunchEntryCapabilities.Diagnostic(NfcLaunchEntryCapabilities.IosAssociatedDomainsMissingReason);
    // The system confirms before opening the app, routes by the first URI record only, and exposes no tag identity.
    yield return NfcLaunchEntryCapabilities.Diagnostic(NfcLaunchEntryCapabilities.IosUserConfirmationRequiredReason);
    yield return NfcLaunchEntryCapabilities.Diagnostic(NfcLaunchEntryCapabilities.IosFirstUriRecordOnlyReason);
    yield return NfcLaunchEntryCapabilities.Diagnostic(NfcLaunchEntryCapabilities.IosNoTagIdentityReason);
    yield return NfcLaunchEntryCapabilities.Diagnostic(NfcLaunchEntryCapabilities.IosDeviceDependentReason);
    // Background tag reading hands over no tag, so continuing with a launch entry always needs another tap on the sheet.
    yield return NfcLaunchEntryCapabilities.Diagnostic(NfcLaunchEntryCapabilities.IosContinuationRequiresRetapReason);
    // Background tag reading routes only by the first URI record, so technology/any-tag routing is never simulated.
    yield return NfcLaunchEntryCapabilities.Diagnostic(NfcLaunchEntryCapabilities.IosTechTagRoutingUnsupportedReason);
    // CoreNFC disables background tag reading while a reader session is active, so no launch entry can arrive meanwhile.
    if (sessionActive)
      yield return NfcLaunchEntryCapabilities.Diagnostic(NfcLaunchEntryCapabilities.IosUnavailableDuringSessionReason);
  }

  /// <inheritdoc />
  public NfcResult<NfcEffectiveScanOptions> Prepare(NfcScanOptions options, NfcOperationContext context) {
    var native = ResolveOptions(options);
    var texts = ResolveTexts(options);
    var backend = native.Backend ?? (options.Mode == NfcDiscoveryMode.Ndef
      ? NfcBackend.IosNdefSession : NfcBackend.IosTagSession);
    if (backend is not (NfcBackend.IosNdefSession or NfcBackend.IosTagSession)
        || string.IsNullOrWhiteSpace(texts.Scanning) || string.IsNullOrWhiteSpace(texts.MultipleTags)
        || string.IsNullOrWhiteSpace(texts.Connected) || native.Polling == 0
        || (native.Polling & ~(IosNfcPollingOptions.Iso14443 | IosNfcPollingOptions.Iso15693 | IosNfcPollingOptions.Iso18092)) != 0)
      throw new ArgumentException("Core NFC backend, polling and localized messages must be valid.", nameof(options));
    NfcConnectionLease<IIosNfcTag>.ValidateTimeout(native.OperationTimeout);
    if (backend == NfcBackend.IosNdefSession && RequiresTagBackend(options, native.Polling))
      return NfcResult<NfcEffectiveScanOptions>.Failure(context,
        new(NfcErrorCode.Unsupported, "ios.ndefSession.requiresTagBackendForRequestedPolicy"));
    if (backend == NfcBackend.IosTagSession && options.Protocols.Any(protocol => PollingExcludes(native.Polling, protocol)))
      return NfcResult<NfcEffectiveScanOptions>.Failure(context,
        new(NfcErrorCode.Configuration, "ios.polling.excludesRequestedProtocol"));
    if (!(backend == NfcBackend.IosNdefSession ? api.NdefReadingAvailable : api.TagReadingAvailable))
      return NfcResult<NfcEffectiveScanOptions>.Failure(context,
        new(NfcErrorCode.NotAvailable, "ios.coreNfc.readingUnavailable"));
    if (api.Configuration.Validate(backend, native.Polling, options.Protocols) is { } error)
      return NfcResult<NfcEffectiveScanOptions>.Failure(context, error);
    return NfcResult<NfcEffectiveScanOptions>.Success(context, new(options, backend,
      NfcFilterApplication.Software, true, true,
      ["ios.systemSheet.userInitiated", "ios.multipleTags.removeExtras",
        "ios.cancellation.invalidatesSession", "ios.entitlements.nativeAuthorizationRequired",
        "ios.protocols.configurationDependent", "ios.reconfigure.stopAndStartRequired", "ios.session.oneSelectedTag"]) {
      Prompt = new(texts.Scanning, texts.MultipleTags, texts.Connected,
        options.Prompt?.Success, options.Prompt?.Failure)
    });
  }

  /// <inheritdoc />
  public NfcError? Activate(NfcSessionActivation activation) {
    var requested = activation.Options.Requested;
    var lifetime = new ReaderLifetime(activation, ResolveOptions(requested), ResolveTexts(requested));
    lock (_gate) {
      if (_reader is not null) return new(NfcErrorCode.Busy, "ios.session.nativeReleasePending");
      _reader = lifetime;
      _release = lifetime.Released.Task;
    }
    lifetime.Native = api.Create(activation.Options.Backend, lifetime.Options, lifetime.Texts.Scanning,
      () => {
        lock (_gate) {
          if (!ReferenceEquals(_reader, lifetime) || lifetime.Ending) return;
          _nativeAvailabilityError = null;
        }
        activation.Activated?.Invoke();
      },
      tags => {
        if (IsCurrent(lifetime)) activation.TrackWork?.Invoke(DetectAsync(lifetime, tags));
      }, error => DidInvalidate(lifetime, error));
    lifetime.Native.Begin();
    return null;
  }

  /// <inheritdoc />
  public NfcError? Deactivate(NfcSessionActivation activation, NfcInvalidationReason reason) {
    ReaderLifetime? lifetime;
    lock (_gate) {
      lifetime = _reader;
      if (lifetime is null) return null;
      if (lifetime.Activation.Generation != activation.Generation)
        return new(NfcErrorCode.ResourceFailure, "ios.session.ownerMismatch");
    }
    RequestInvalidation(lifetime);
    return null;
  }

  /// <inheritdoc />
  public async Task<NfcError?> WaitForDeactivationAsync() {
    Task release;
    lock (_gate) release = _release;
    try {
      await release.WaitAsync(NfcConnectionOwner.CleanupTimeout).ConfigureAwait(false);
      return null;
    }
    catch (TimeoutException) {
      return new(NfcErrorCode.ResourceFailure, "ios.session.invalidationCallback.pending");
    }
  }

  /// <inheritdoc />
  public NfcError? Reconfigure(NfcSessionActivation previous, NfcSessionActivation replacement) =>
    new(NfcErrorCode.Unsupported, "ios.reconfigure.stopAndStartRequired");

  /// <inheritdoc />
  public NfcError? UpdatePrompt(NfcSessionActivation activation, string message) {
    ReaderLifetime? lifetime;
    lock (_gate) {
      lifetime = _reader;
      if (lifetime is null || lifetime.Ending || lifetime.Activation.Generation != activation.Generation)
        return new(NfcErrorCode.SessionEnded, "session.ended");
    }
    lifetime.Native!.SetAlertMessage(message);
    return null;
  }

  /// <inheritdoc />
  /// <remarks>
  ///   A success message replaces the sheet text, so the following plain invalidation closes the sheet with success
  ///   styling; a failure message is retained for <c>invalidateSessionWithErrorMessage:</c>, which shows error styling.
  /// </remarks>
  public NfcError? PrepareCompletion(NfcSessionActivation activation, NfcSessionOutcome outcome, string message) {
    ReaderLifetime? lifetime;
    lock (_gate) {
      lifetime = _reader;
      if (lifetime is null || lifetime.Ending || lifetime.Activation.Generation != activation.Generation)
        return new(NfcErrorCode.SessionEnded, "session.ended");
      if (outcome == NfcSessionOutcome.Failure) {
        lifetime.FailureMessage = message;
        return null;
      }
    }
    lifetime.Native!.SetAlertMessage(message);
    return null;
  }

  /// <inheritdoc />
  /// <remarks>Core NFC keeps the sheet open but stops at the selected tag; restarting polling admits the next detection.</remarks>
  public NfcError? ResumeDiscovery(NfcSessionActivation activation, string? message) {
    ReaderLifetime? lifetime;
    lock (_gate) {
      lifetime = _reader;
      if (lifetime is null || lifetime.Ending || lifetime.Activation.Generation != activation.Generation)
        return new(NfcErrorCode.SessionEnded, "session.ended");
      lifetime.Selected = false;
    }
    lifetime.Native!.RestartPolling(message ?? lifetime.Texts.Scanning);
    return null;
  }

  /// <summary>Inspects a single selected tag without invalidating its still-usable session after discovery.</summary>
  /// <param name="lifetime">The exact reader generation.</param>
  /// <param name="tags">All native candidates from this detection callback.</param>
  /// <returns>Completion of connection/status inspection and one accepted discovery ingress.</returns>
  private async Task DetectAsync(ReaderLifetime lifetime, IIosNfcTag[] tags) {
    if (Interlocked.CompareExchange(ref lifetime.Detecting, 1, 0) != 0) return;
    try {
      if (!IsCurrent(lifetime) || lifetime.Selected) return;
      if (tags.Length != 1) {
        if (tags.Length > 1) lifetime.Native!.RestartPolling(lifetime.Texts.MultipleTags);
        return;
      }
      var native = tags[0];
      var services = lifetime.Activation.TagContext!;
      var discovery = new IosNfcTag(services, native, this, lifetime, api.Configuration);
      var status = await discovery.InspectAsync().ConfigureAwait(false);
      if (!status.IsSuccess) {
        if (IsCurrent(lifetime)) {
          lifetime.Activation.Invalidate(NfcInvalidationReason.SystemEnded, status.Error);
          RequestInvalidation(lifetime);
        }
        return;
      }
      if (!IsCurrent(lifetime)) return;
      discovery.SetDiscoveryStatus(status.Value);
      var options = lifetime.Activation.Options.Requested;
      if ((!options.Protocols.IsEmpty && !options.Protocols.Overlaps(discovery.Snapshot.Protocols))
          || (options.Mode == NfcDiscoveryMode.Ndef && status.Value.Support != NfcNdefSupport.Supported
            && options.NonNdefPolicy == NfcNonNdefPolicy.Ignore)) {
        lifetime.Native!.RestartPolling(lifetime.Texts.Scanning);
        return;
      }
      lifetime.Selected = true;
      lifetime.Native!.SetAlertMessage(lifetime.Texts.Connected);
      lifetime.Activation.DiscoverNative?.Invoke(discovery);
    }
    finally { Volatile.Write(ref lifetime.Detecting, 0); }
  }

  /// <summary>Gets whether native callbacks still belong to the retained, non-ending reader.</summary>
  /// <param name="lifetime">The callback's original native lifetime.</param>
  /// <returns>True while new native work may be admitted.</returns>
  private bool IsCurrent(ReaderLifetime lifetime) {
    lock (_gate) return ReferenceEquals(_reader, lifetime) && !lifetime.Ending;
  }

  /// <summary>Requests invalidation once, retaining ownership until the native delegate confirms it.</summary>
  /// <param name="lifetime">The exact reader being ended.</param>
  /// <remarks>A prepared failure message closes the sheet with error styling instead of the current alert text.</remarks>
  internal void RequestInvalidation(ReaderLifetime lifetime) {
    string? failure;
    lock (_gate) {
      if (!ReferenceEquals(_reader, lifetime) || lifetime.Ending) return;
      lifetime.Ending = true;
      failure = lifetime.FailureMessage;
    }
    if (failure is null) lifetime.Native!.Invalidate();
    else lifetime.Native!.Invalidate(failure);
  }

  /// <summary>Commits actual native release before notifying managed session invalidation.</summary>
  /// <param name="lifetime">The callback's reader identity.</param>
  /// <param name="error">The native terminal condition.</param>
  private void DidInvalidate(ReaderLifetime lifetime, NfcError error) {
    lock (_gate) {
      if (!ReferenceEquals(_reader, lifetime)) return;
      _reader = null;
      lifetime.Ending = true;
      if (error.Code == NfcErrorCode.Configuration || error.ReasonCode == "ios.native.radioDisabled")
        _nativeAvailabilityError = error;
    }
    lifetime.Released.TrySetResult();
    lifetime.Activation.Invalidate(NfcInvalidationReason.SystemEnded, error);
    lifetime.Native?.Dispose();
  }

  /// <summary>Returns native options without broadening a derived policy from a different platform.</summary>
  /// <param name="options">The portable or iOS-specific scan policy.</param>
  /// <returns>The exact iOS policy or documented portable defaults.</returns>
  /// <exception cref="ArgumentException">A different platform's derived policy was supplied.</exception>
  private static IosNfcScanOptions ResolveOptions(NfcScanOptions options) {
    if (options is IosNfcScanOptions ios) return ios;
    if (options.GetType() != typeof(NfcScanOptions))
      throw new ArgumentException("Use portable or iOS scan options.", nameof(options));
    return new() { Mode = options.Mode, NonNdefPolicy = options.NonNdefPolicy, Protocols = options.Protocols };
  }

  /// <summary>Gets whether a scan policy needs a tag reader session because an NDEF reader session cannot honour it.</summary>
  /// <param name="options">The requested portable or iOS-specific scan policy.</param>
  /// <param name="polling">The resolved native polling families.</param>
  /// <returns>True unless the policy is an NDEF-only scan with default polling that ignores incompatible tags.</returns>
  private static bool RequiresTagBackend(NfcScanOptions options, IosNfcPollingOptions polling) =>
    options.Mode != NfcDiscoveryMode.Ndef || options.Protocols.Any(protocol => protocol != NfcProtocol.Ndef)
      || options.NonNdefPolicy == NfcNonNdefPolicy.NotifyIncompatible
      || polling != (IosNfcPollingOptions.Iso14443 | IosNfcPollingOptions.Iso15693);

  /// <summary>Gets whether the native polling families exclude every tag that can provide a requested protocol.</summary>
  /// <param name="polling">The resolved native polling families.</param>
  /// <param name="protocol">One requested protocol.</param>
  /// <returns>True when the protocol's radio family is not polled; protocols without a single family are never excluded.</returns>
  private static bool PollingExcludes(IosNfcPollingOptions polling, NfcProtocol protocol) => protocol switch {
    NfcProtocol.Iso7816 or NfcProtocol.Mifare => !polling.HasFlag(IosNfcPollingOptions.Iso14443),
    NfcProtocol.Iso15693 => !polling.HasFlag(IosNfcPollingOptions.Iso15693),
    NfcProtocol.FeliCa => !polling.HasFlag(IosNfcPollingOptions.Iso18092),
    _ => false
  };

  /// <summary>Resolves the system-sheet texts; a non-null prompt text takes precedence over the library default.</summary>
  /// <param name="options">The scan policy carrying the optional prompt.</param>
  /// <returns>The texts shown on the native sheet before detection, for multiple tags and after connection.</returns>
  private static SheetTexts ResolveTexts(NfcScanOptions options) => new(
    options.Prompt?.Scanning ?? NfcScanPrompt.DefaultScanning,
    options.Prompt?.MultipleTags ?? NfcScanPrompt.DefaultMultipleTags,
    options.Prompt?.Connected ?? NfcScanPrompt.DefaultConnected);

  /// <summary>Holds the resolved localized texts of one native system sheet.</summary>
  /// <param name="Scanning">The instruction displayed before detection and after polling restarts.</param>
  /// <param name="MultipleTags">The instruction displayed when more than one tag is detected.</param>
  /// <param name="Connected">The status displayed after a tag has been selected.</param>
  internal sealed record SheetTexts(string Scanning, string MultipleTags, string Connected);

  /// <summary>Retains one native session, release callback and generation without substituting tags or restarting sheets.</summary>
  /// <param name="activation">The owning coordinator activation.</param>
  /// <param name="options">The immutable native polling and deadline policy.</param>
  /// <param name="texts">The resolved localized texts of the native sheet.</param>
  internal sealed class ReaderLifetime(NfcSessionActivation activation, IosNfcScanOptions options, SheetTexts texts) {
    /// <summary>Gets the exact managed generation and discovery ingress.</summary>
    internal NfcSessionActivation Activation { get; } = activation;
    /// <summary>Gets immutable options for this native sheet.</summary>
    internal IosNfcScanOptions Options { get; } = options;
    /// <summary>Gets the resolved localized texts of this native sheet.</summary>
    internal SheetTexts Texts { get; } = texts;
    /// <summary>Gets or sets the retained native session and delegate lifetime.</summary>
    internal IIosNfcReaderSession? Native { get; set; }
    /// <summary>Completes only on actual native invalidation.</summary>
    internal TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    /// <summary>Gets or sets whether native invalidation has been requested or observed.</summary>
    internal volatile bool Ending;
    /// <summary>Retains the first accepted selection until this sheet ends; no native reconnect occurs under app I/O.</summary>
    internal bool Selected { get; set; }
    /// <summary>Gets or sets the prepared error-styled final message shown when this sheet is invalidated, if any.</summary>
    internal string? FailureMessage { get; set; }
    /// <summary>Rejects overlapping native detection callbacks while connection/status inspection is pending.</summary>
    internal int Detecting;
  }
}
