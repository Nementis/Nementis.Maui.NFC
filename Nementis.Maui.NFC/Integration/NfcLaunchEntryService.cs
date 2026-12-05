using System.Collections.Immutable;
using System.Runtime.CompilerServices;

namespace Nementis.Maui.NFC;

/// <summary>The platforms on which a launch-entry reason code can be reported.</summary>
[Flags]
internal enum NfcLaunchReasonPlatforms {
  /// <summary>Reported by the Android provider.</summary>
  Android = 1,
  /// <summary>Reported by the iOS provider.</summary>
  Ios = 2,
  /// <summary>Reported by both providers.</summary>
  Both = Android | Ios
}

/// <summary>One catalogued launch-entry reason code with its diagnostic kind and reporting platforms.</summary>
/// <param name="Code">The stable reason code.</param>
/// <param name="Kind">The diagnostic kind reported with the code.</param>
/// <param name="Platforms">The platforms that report the code.</param>
internal sealed record NfcLaunchReasonCode(string Code, NfcCapabilityDiagnosticKind Kind, NfcLaunchReasonPlatforms Platforms);

/// <summary>
///   Builds the <see cref="NfcFeature.LaunchEntry"/> capability and diagnostics reported by the service and the platform
///   providers, and owns the launch-entry reason-code catalog.
/// </summary>
internal static class NfcLaunchEntryCapabilities {
  /// <summary>The reason reported when the host did not opt in through <c>NfcIntegrationOptions.LaunchEntry</c>.</summary>
  internal const string NotEnabledReason = "launch.notEnabled";
  /// <summary>The reason reported on targets that have no launch-entry implementation.</summary>
  internal const string NotImplementedReason = "launch.notImplemented";
  /// <summary>The limitation: launch entries are delivered by the system, never by background scanning of the library.</summary>
  internal const string NotBackgroundScanningReason = "launch.entry.notBackgroundScanning";
  /// <summary>The limitation: launch-entry content comes from an arbitrary tag and must be treated as untrusted input.</summary>
  internal const string UntrustedReason = "launch.entry.untrusted";
  /// <summary>The limitation: a configured <c>http</c> URI filter accepts unencrypted, spoofable links.</summary>
  internal const string SchemeInsecureReason = "launch.scheme.insecure";
  /// <summary>The limitation: entries not matching the configured filters are discarded and only reported to observers.</summary>
  internal const string FilterRejectedReason = "launch.filter.rejected";
  /// <summary>The iOS limitation: the system asks the user to confirm before opening the app from a background read.</summary>
  internal const string IosUserConfirmationRequiredReason = "ios.launch.userConfirmationRequired";
  /// <summary>The iOS limitation: background tag reading routes only by the first URI record of the message.</summary>
  internal const string IosFirstUriRecordOnlyReason = "ios.launch.firstUriRecordOnly";
  /// <summary>The iOS limitation: background tag reading exposes no tag identifier or technology.</summary>
  internal const string IosNoTagIdentityReason = "ios.launch.noTagIdentity";
  /// <summary>The iOS diagnostic reported while a library reader session
  ///   is active, when the platform suspends background reading.</summary>
  internal const string IosUnavailableDuringSessionReason = "ios.launch.unavailableDuringSession";
  /// <summary>The iOS host configuration finding: the Associated Domains entitlement does not cover the configured filters.</summary>
  internal const string IosAssociatedDomainsMissingReason = "ios.launch.associatedDomains.missing";
  /// <summary>The iOS configuration finding: a configured URI filter does not use <c>https</c>, which iOS cannot launch.</summary>
  internal const string IosSchemeUnsupportedReason = "ios.launch.scheme.unsupported";
  /// <summary>The iOS limitation: background tag reading support depends on the device model.</summary>
  internal const string IosDeviceDependentReason = "ios.launch.deviceDependent";
  /// <summary>The iOS limitation: background tag reading retains no tag, so continuing with it requires another tap.</summary>
  internal const string IosContinuationRequiresRetapReason = "ios.launch.continuation.requiresRetap";
  /// <summary>The iOS limitation: <c>TECH_DISCOVERED</c> and <c>TAG_DISCOVERED</c>
  ///   routing is not simulated (unsupported by platform).</summary>
  internal const string IosTechTagRoutingUnsupportedReason = "ios.launch.routing.techTag.unsupportedByPlatform";
  /// <summary>The Android host configuration finding: the manifest declares no NFC intent filter for the configured filters.</summary>
  internal const string AndroidManifestFilterMissingReason = "android.launch.manifest.filterMissing";

  /// <summary>
  ///   The Android reason reported when API 36 supports the per-app tag-intent preference and the user disallowed it.
  ///   The user can change the preference through <c>AndroidNfcSettingsPage.TagIntentPreference</c> navigation.
  /// </summary>
  internal const string AndroidTagIntentRestrictedReason = "android.launch.tagIntent.restricted";

  /// <summary>Gets the catalog of the launch-entry reason codes reported as diagnostics, with kind and platforms.</summary>
  internal static ImmutableArray<NfcLaunchReasonCode> ReasonCatalog { get; } = [
    new(NotBackgroundScanningReason, NfcCapabilityDiagnosticKind.Limitation, NfcLaunchReasonPlatforms.Both),
    new(UntrustedReason, NfcCapabilityDiagnosticKind.Limitation, NfcLaunchReasonPlatforms.Both),
    new(IosUserConfirmationRequiredReason, NfcCapabilityDiagnosticKind.Limitation, NfcLaunchReasonPlatforms.Ios),
    new(IosFirstUriRecordOnlyReason, NfcCapabilityDiagnosticKind.Limitation, NfcLaunchReasonPlatforms.Ios),
    new(IosNoTagIdentityReason, NfcCapabilityDiagnosticKind.Limitation, NfcLaunchReasonPlatforms.Ios),
    new(IosUnavailableDuringSessionReason, NfcCapabilityDiagnosticKind.Limitation, NfcLaunchReasonPlatforms.Ios),
    new(IosAssociatedDomainsMissingReason, NfcCapabilityDiagnosticKind.ConfigurationRequired, NfcLaunchReasonPlatforms.Ios),
    new(IosSchemeUnsupportedReason, NfcCapabilityDiagnosticKind.ConfigurationRequired, NfcLaunchReasonPlatforms.Ios),
    new(AndroidManifestFilterMissingReason, NfcCapabilityDiagnosticKind.ConfigurationRequired, NfcLaunchReasonPlatforms.Android),
    new(AndroidTagIntentRestrictedReason, NfcCapabilityDiagnosticKind.Limitation, NfcLaunchReasonPlatforms.Android),
    new(SchemeInsecureReason, NfcCapabilityDiagnosticKind.Limitation, NfcLaunchReasonPlatforms.Both),
    new(NotEnabledReason, NfcCapabilityDiagnosticKind.ConfigurationRequired, NfcLaunchReasonPlatforms.Both),
    new(FilterRejectedReason, NfcCapabilityDiagnosticKind.Limitation, NfcLaunchReasonPlatforms.Both),
    new(IosDeviceDependentReason, NfcCapabilityDiagnosticKind.Limitation, NfcLaunchReasonPlatforms.Ios),
    new(IosContinuationRequiresRetapReason, NfcCapabilityDiagnosticKind.Limitation, NfcLaunchReasonPlatforms.Ios),
    new(IosTechTagRoutingUnsupportedReason, NfcCapabilityDiagnosticKind.Limitation, NfcLaunchReasonPlatforms.Ios)
  ];

  /// <summary>Gets the Android capability, whose availability follows the
  ///   adapter like <see cref="NfcFeature.AndroidIntentEntry"/>.</summary>
  /// <param name="enabled">Whether the host opted in to launch entries.</param>
  /// <param name="tagIntentRestricted">
  ///   Whether API 36 reports the tag-intent preference as supported but not allowed; always false below API 36.
  /// </param>
  /// <param name="adapter">The current dispatch adapter availability, or null when it is not inspected.</param>
  /// <returns>
  ///   A native capability: missing configuration when not opted in, restricted when the platform withholds tag intents,
  ///   the adapter availability when it is not ready, and otherwise ready.
  /// </returns>
  internal static NfcFeatureCapability Android(bool enabled, bool tagIntentRestricted = false,
    NfcFeatureCapability? adapter = null) {
    if (!enabled) return Native(NfcAvailability.ConfigurationMissing, NotEnabledReason);
    if (tagIntentRestricted) return Native(NfcAvailability.Restricted, AndroidTagIntentRestrictedReason);
    if (adapter is { Availability: not NfcAvailability.Ready }) return Native(adapter.Availability, adapter.ReasonCode);
    return Native(NfcAvailability.Ready, "android.launch.enabled");
  }

  /// <summary>Gets the iOS capability; background tag reading depends on the device model and entitlement.</summary>
  /// <param name="enabled">Whether the host opted in to launch entries.</param>
  /// <returns>A native capability whose availability is unknown when opted in and otherwise missing configuration.</returns>
  internal static NfcFeatureCapability Ios(bool enabled) => new(NfcFeature.LaunchEntry,
    NfcImplementationSupport.Native, enabled ? NfcAvailability.Unknown : NfcAvailability.ConfigurationMissing,
    enabled ? IosDeviceDependentReason : NotEnabledReason);

  /// <summary>Gets the capability of targets without a launch-entry implementation.</summary>
  internal static NfcFeatureCapability NotImplemented { get; } = new(NfcFeature.LaunchEntry,
    NfcImplementationSupport.NotImplemented, NfcAvailability.Unknown, NotImplementedReason);

  /// <summary>Creates a native <see cref="NfcFeature.LaunchEntry"/> capability.</summary>
  /// <param name="availability">The current availability.</param>
  /// <param name="reasonCode">The reason code explaining the availability.</param>
  /// <returns>The native launch-entry capability.</returns>
  private static NfcFeatureCapability Native(NfcAvailability availability, string reasonCode) =>
    new(NfcFeature.LaunchEntry, NfcImplementationSupport.Native, availability, reasonCode);

  /// <summary>Gets the launch-entry diagnostics shared by Android and iOS.</summary>
  /// <param name="enabled">Whether the host opted in to launch entries.</param>
  /// <param name="options">The resolved launch-entry policy, or null when none is known.</param>
  /// <returns>The common diagnostics, all scoped to <see cref="NfcFeature.LaunchEntry"/>.</returns>
  internal static IEnumerable<NfcCapabilityDiagnostic> CommonDiagnostics(bool enabled, NfcLaunchEntryOptions? options) {
    yield return Diagnostic(NotBackgroundScanningReason);
    yield return Diagnostic(UntrustedReason);
    if (!enabled) yield return Diagnostic(NotEnabledReason);
    if (NfcLaunchEntryResolution.HasHttpScheme(options)) yield return Diagnostic(SchemeInsecureReason);
    if (enabled && NfcLaunchEntryResolution.HasFilters(options)) yield return Diagnostic(FilterRejectedReason);
  }

  /// <summary>Creates the diagnostic of a catalogued code with its catalogued kind.</summary>
  /// <param name="code">A code from <see cref="ReasonCatalog"/>.</param>
  /// <returns>The diagnostic scoped to <see cref="NfcFeature.LaunchEntry"/>.</returns>
  internal static NfcCapabilityDiagnostic Diagnostic(string code) =>
    new(code, ReasonCatalog.Single(item => item.Code == code).Kind, NfcFeature.LaunchEntry);
}

/// <summary>One buffered delivery: a projected entry or a captured input error, plus an optional native handle.</summary>
internal sealed class NfcLaunchSlot {
  private NfcLaunchSlot(NfcLaunchEntry? entry, NfcError? error, object? native) {
    Entry = entry;
    Error = error;
    Native = native;
  }

  /// <summary>Gets the projected entry, or null for a captured error.</summary>
  internal NfcLaunchEntry? Entry { get; }
  /// <summary>Gets the captured input error, or null for an entry.</summary>
  internal NfcError? Error { get; }
  /// <summary>Gets the platform handle retained with the entry (the Android <c>Tag</c>); never exposed publicly.</summary>
  internal object? Native { get; }

  /// <summary>Creates a slot for a valid entry.</summary>
  /// <param name="entry">The projected entry.</param>
  /// <param name="native">The optional retained platform handle.</param>
  /// <returns>The entry slot.</returns>
  internal static NfcLaunchSlot ForEntry(NfcLaunchEntry entry, object? native = null) =>
    new(entry ?? throw new ArgumentNullException(nameof(entry)), null, native);

  /// <summary>Creates a slot for an input error, returned once as a failure.</summary>
  /// <param name="error">The captured error.</param>
  /// <returns>The error slot.</returns>
  internal static NfcLaunchSlot ForError(NfcError error) =>
    new(null, error ?? throw new ArgumentNullException(nameof(error)), null);
}

/// <summary>
///   The single, process-local launch-entry buffer shared by the platform inboxes, <see cref="NfcLaunchEntryService"/> and
///   the Android dispatch drain. It keeps one latest slot per owner, holds owners weakly, and is created before DI.
/// </summary>
internal sealed class NfcLaunchEntryBuffer {
  /// <summary>Bounds the rejection notifications retained before the service attaches.</summary>
  private const int MaxQueuedRejections = 16;
  private readonly Lock _gate = new();
  private readonly ConditionalWeakTable<object, Pending> _pending = new();
  private readonly ConditionalWeakTable<object, Retained> _retained = new();
  private Action? _rejectionSink;
  private int _queuedRejections;
  private long _sequence;

  /// <summary>
  ///   Gets or sets the acceptance predicate applied to entries (not errors) before buffering. It accepts every entry
  ///   until the portable launch filters are configured; a rejected entry is not buffered and is reported once.
  /// </summary>
  internal Func<NfcLaunchEntry, bool> Accept { get; set; } = static _ => true;

  /// <summary>Occurs after a slot was buffered, outside the buffer lock and on the capturing thread.</summary>
  internal event Action? Buffered;

  /// <summary>Replaces the owner's pending slot unless the entry is rejected by <see cref="Accept"/>.</summary>
  /// <param name="owner">The native owner (activity, application or scene).</param>
  /// <param name="slot">The entry or error to buffer.</param>
  /// <returns>True when buffered, false when a filter rejected the entry.</returns>
  internal bool Buffer(object owner, NfcLaunchSlot slot) {
    ArgumentNullException.ThrowIfNull(owner);
    ArgumentNullException.ThrowIfNull(slot);
    if (slot.Entry is { } entry && !Accept(entry)) {
      Reject();
      return false;
    }
    lock (_gate) {
      _pending.AddOrUpdate(owner, new(slot, ++_sequence));
    }
    Buffered?.Invoke();
    return true;
  }

  /// <summary>Removes and returns the owner's pending slot exactly once.</summary>
  /// <param name="owner">The owner whose slot is requested.</param>
  /// <returns>The slot, or null when none is pending.</returns>
  internal NfcLaunchSlot? Take(object owner) {
    ArgumentNullException.ThrowIfNull(owner);
    lock (_gate) {
      if (!_pending.TryGetValue(owner, out var pending)) return null;
      _pending.Remove(owner);
      return pending.Slot;
    }
  }

  /// <summary>
  ///   Takes the preferred owner's slot, otherwise the most recently buffered living owner's slot. A native handle taken
  ///   with an entry stays retained for <see cref="TryTakeRetained"/> until replaced or the owner is discarded.
  /// </summary>
  /// <param name="preferred">The currently resumed owner, or null.</param>
  /// <returns>The slot, or null when nothing is pending.</returns>
  internal NfcLaunchSlot? TakePreferred(object? preferred) {
    lock (_gate) {
      if (preferred is not null && _pending.TryGetValue(preferred, out var own)) {
        _pending.Remove(preferred);
        Retain(preferred, own.Slot);
        return own.Slot;
      }
      KeyValuePair<object, Pending>? latest = null;
      foreach (var pending in _pending) {
        if (latest is null || pending.Value.Sequence > latest.Value.Value.Sequence) latest = pending;
      }
      if (latest is not { } found) return null;
      _pending.Remove(found.Key);
      Retain(found.Key, found.Value.Slot);
      return found.Value.Slot;
    }
  }

  /// <summary>Removes and returns the native handle retained with a consumed entry exactly once.</summary>
  /// <param name="entryId">The identity of the consumed entry.</param>
  /// <returns>The retained handle, or null when it was never retained, already taken, replaced or discarded.</returns>
  internal object? TryTakeRetained(Guid entryId) {
    lock (_gate) {
      foreach (var retained in _retained) {
        if (retained.Value.EntryId != entryId) continue;
        _retained.Remove(retained.Key);
        return retained.Value.Native;
      }
      return null;
    }
  }

  /// <summary>Discards the owner's pending slot and retained handle when the owner is destroyed.</summary>
  /// <param name="owner">The destroyed owner.</param>
  internal void Discard(object owner) {
    ArgumentNullException.ThrowIfNull(owner);
    lock (_gate) {
      _pending.Remove(owner);
      _retained.Remove(owner);
    }
  }

  /// <summary>Attaches the observer reporting sink and flushes rejections captured before DI resolution.</summary>
  /// <param name="sink">Invoked once per rejected entry; it never receives the entry data.</param>
  internal void AttachRejectionSink(Action sink) {
    ArgumentNullException.ThrowIfNull(sink);
    int queued;
    lock (_gate) {
      _rejectionSink = sink;
      queued = _queuedRejections;
      _queuedRejections = 0;
    }
    for (var index = 0; index < queued; index++) sink();
  }

  private void Reject() {
    Action? sink;
    lock (_gate) {
      sink = _rejectionSink;
      if (sink is null) _queuedRejections = Math.Min(_queuedRejections + 1, MaxQueuedRejections);
    }
    sink?.Invoke();
  }

  private sealed record Pending(NfcLaunchSlot Slot, long Sequence);

  private sealed record Retained(Guid EntryId, object Native);

  // Only an entry's own handle is retained; an error or handle-less entry clears an older retention of the same owner.
  private void Retain(object owner, NfcLaunchSlot slot) {
    if (slot is { Entry: { CanContinueWithTag: true } entry, Native: { } native }) _retained.AddOrUpdate(owner, new(entry.Id, native));
    else _retained.Remove(owner);
  }
}

/// <summary>Groups the dependencies of <see cref="INfcLaunchEntryService.ContinueWithTagAsync"/>.</summary>
/// <param name="Sessions">Resolves the session service lazily, or returns null when continuation is not available.</param>
/// <param name="Platform">The platform continuation adapter, or null for an NDEF session that always needs a tap.</param>
internal sealed record NfcLaunchContinuationServices(
  Func<INfcService?> Sessions, INfcLaunchContinuationPlatform? Platform = null);

/// <summary>
///   Delivers buffered launch entries to shared code without requiring or starting a session. Consumption is serialized
///   on the configured dispatcher, published through the common operation executor, and shares the platform buffer.
/// </summary>
internal sealed class NfcLaunchEntryService : INfcLaunchEntryService {
  /// <summary>The reason reported to operation observers for entries rejected by launch filters.</summary>
  internal const string FilterRejectedReason = NfcLaunchEntryCapabilities.FilterRejectedReason;
  private readonly NfcLaunchEntryBuffer? _buffer;
  private readonly NfcFeatureCapability _capability;
  private readonly Func<NfcFeatureCapability?>? _currentCapability;
  private readonly Func<object?> _currentOwner;
  private readonly INfcEventDispatcher _dispatcher;
  private readonly NfcOperationExecutor _operations;
  private readonly Func<INfcService?> _sessions;
  private readonly INfcLaunchContinuationPlatform _continuation;

  /// <summary>Creates the DI-owned service over the pre-DI buffer.</summary>
  /// <param name="buffer">The shared buffer, or null when the host did not opt in or the target has no implementation.</param>
  /// <param name="capability">The reported <see cref="NfcFeature.LaunchEntry"/> capability.</param>
  /// <param name="currentOwner">Returns the currently resumed native owner, or null.</param>
  /// <param name="dispatcher">The configured event dispatcher.</param>
  /// <param name="operations">The common operation completion engine.</param>
  /// <param name="continuation">
  ///   The session service and platform adapter used by continuation, or null when continuation is not available.
  /// </param>
  /// <param name="currentCapability">
  ///   Returns the provider's current launch-entry capability, or null to fall back to <paramref name="capability"/>.
  /// </param>
  internal NfcLaunchEntryService(NfcLaunchEntryBuffer? buffer, NfcFeatureCapability capability,
    Func<object?> currentOwner, INfcEventDispatcher dispatcher, NfcOperationExecutor operations,
    NfcLaunchContinuationServices? continuation = null, Func<NfcFeatureCapability?>? currentCapability = null) {
    _buffer = buffer;
    _capability = capability ?? throw new ArgumentNullException(nameof(capability));
    _currentCapability = currentCapability;
    _currentOwner = currentOwner ?? throw new ArgumentNullException(nameof(currentOwner));
    _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    _operations = operations ?? throw new ArgumentNullException(nameof(operations));
    _sessions = continuation?.Sessions ?? (() => null);
    _continuation = continuation?.Platform ?? NfcDefaultLaunchContinuationPlatform.Instance;
    if (buffer is null) return;
    buffer.Buffered += OnBuffered;
    buffer.AttachRejectionSink(ReportRejected);
  }

  /// <inheritdoc />
  public NfcFeatureCapability Capability =>
    _currentCapability?.Invoke() is { Feature: NfcFeature.LaunchEntry } current ? current : _capability;

  /// <inheritdoc />
  public event EventHandler? EntryAvailable;

  /// <inheritdoc />
  public Task<NfcResult<NfcLaunchEntry?>> TakePendingAsync(CancellationToken cancellationToken = default) =>
    _operations.ExecuteAsync<NfcLaunchEntry?>(async (context, token) => {
      if (_buffer is null) return NfcResult<NfcLaunchEntry?>.Failure(context, Unavailable());
      NfcResult<NfcLaunchEntry?>? result = null;
      await _dispatcher.DispatchAsync(() => result = token.IsCancellationRequested
        ? NfcResult<NfcLaunchEntry?>.Failure(context, new(NfcErrorCode.Cancelled, "operation.cancelled"))
        : Take(context)).ConfigureAwait(false);
      return result!;
    }, cancellationToken: cancellationToken);

  /// <inheritdoc />
  public Task<NfcResult<INfcLaunchContinuation>> ContinueWithTagAsync(
    NfcLaunchEntry entry, NfcLaunchContinuationOptions options, CancellationToken cancellationToken = default) {
    ArgumentNullException.ThrowIfNull(entry);
    ArgumentNullException.ThrowIfNull(options);
    if (!Enum.IsDefined(options.Match))
      throw new ArgumentOutOfRangeException(nameof(options), options.Match, "The launch tag match is not defined.");
    if (options.Timeout != Timeout.InfiniteTimeSpan
      && (options.Timeout <= TimeSpan.Zero || options.Timeout.TotalMilliseconds > uint.MaxValue - 1))
      throw new ArgumentOutOfRangeException(nameof(options), options.Timeout,
        "The continuation timeout must be positive and finite, or infinite.");
    if (options.MismatchMessage is { } mismatch && string.IsNullOrWhiteSpace(mismatch))
      throw new ArgumentException("The mismatch message cannot be empty or whitespace.", nameof(options));
    return _operations.ExecuteAsync<INfcLaunchContinuation>((context, token) => ContinueAsync(context, entry, options, token),
      cancellationToken: cancellationToken);
  }

  /// <summary>Runs an admitted continuation, or fails when launch entry or the session service is unavailable.</summary>
  /// <param name="context">The operation correlation.</param>
  /// <param name="entry">The consumed launch entry.</param>
  /// <param name="options">The validated continuation options.</param>
  /// <param name="token">The caller's cancellation.</param>
  /// <returns>The owned continuation or a typed failure.</returns>
  private Task<NfcResult<INfcLaunchContinuation>> ContinueAsync(NfcOperationContext context, NfcLaunchEntry entry,
    NfcLaunchContinuationOptions options, CancellationToken token) {
    if (_buffer is null) return Task.FromResult(NfcResult<INfcLaunchContinuation>.Failure(context, Unavailable()));
    if (_sessions() is not { } sessions) {
      return Task.FromResult(NfcResult<INfcLaunchContinuation>.Failure(context,
        new(NfcErrorCode.Unsupported, NfcLaunchEntryCapabilities.NotImplementedReason)));
    }
    return NfcLaunchContinuationRunner.RunAsync(context, sessions, _dispatcher, _continuation, entry, options, token);
  }

  private NfcError Unavailable() => Capability.Support == NfcImplementationSupport.NotImplemented
    ? new(NfcErrorCode.Unsupported, NfcLaunchEntryCapabilities.NotImplementedReason)
    : new(NfcErrorCode.Configuration, NfcLaunchEntryCapabilities.NotEnabledReason);

  private NfcResult<NfcLaunchEntry?> Take(NfcOperationContext context) {
    var slot = _buffer!.TakePreferred(_currentOwner());
    return slot?.Error is { } error
      ? NfcResult<NfcLaunchEntry?>.Failure(context, error)
      : NfcResult<NfcLaunchEntry?>.SuccessOrNull(context, slot?.Entry);
  }

  private void OnBuffered() => _ = _dispatcher.DispatchAsync(() => EntryAvailable?.Invoke(this, EventArgs.Empty));

  private void ReportRejected() => _ = _operations.ExecuteAsync((context, _) =>
    Task.FromResult(NfcResult.Failure(context, new(NfcErrorCode.Configuration, FilterRejectedReason))));
}
