using Microsoft.Extensions.Logging;

namespace Nementis.Maui.NFC;

/// <summary>
///   Owns the exclusive session state machine: the current session, its native activation, release and quarantine.
///   Every mutating member runs on the dispatcher through <see cref="NfcMutationPipeline"/>.
/// </summary>
internal sealed class NfcSessionStateMachine {
  private readonly NfcActivationIngress _ingress;
  private readonly NfcLifecycle _lifecycle;
  private readonly object _owner;
  private readonly NfcMutationPipeline _pipeline;
  private readonly INfcPlatformProvider _provider;
  private readonly Action<NfcScanSession?, NfcScanSession?> _currentChanged;
  private NfcSessionActivation? _activation;
  private volatile NfcScanSession? _current;
  private volatile bool _disposed;
  /// <summary>Retains asynchronous native sheet/session cleanup after managed invalidation.</summary>
  private Task<NfcError?> _nativeRelease = Task.FromResult<NfcError?>(null);

  /// <summary>Creates the state machine and its coordinator-wide connection arbitration.</summary>
  /// <param name="owner">The public object reported by disposal exceptions.</param>
  /// <param name="provider">The target-specific discovery boundary.</param>
  /// <param name="lifecycle">The host's retained activity/window lifetimes.</param>
  /// <param name="operations">The shared operation execution and completion-observation engine.</param>
  /// <param name="pipeline">The ordered mutation and notification pipeline.</param>
  /// <param name="logger">The payload-free diagnostic logger.</param>
  /// <param name="currentChanged">Raises the public current-session notification for a committed change.</param>
  public NfcSessionStateMachine(object owner, INfcPlatformProvider provider, NfcLifecycle lifecycle,
    NfcOperationExecutor operations, NfcMutationPipeline pipeline, ILogger logger,
    Action<NfcScanSession?, NfcScanSession?> currentChanged) {
    _owner = owner;
    _provider = provider;
    _lifecycle = lifecycle;
    _pipeline = pipeline;
    _currentChanged = currentChanged;
    Connections = new(logger, () => pipeline.Track(pipeline.MutateAsync(() => {
      if (!_disposed) Reconcile();
    })));
    _ingress = new(this, provider, lifecycle, operations, pipeline);
  }

  /// <summary>Retains exclusive RF ownership even after a previous activity/session has ended.</summary>
  public NfcConnectionOwner Connections { get; }
  /// <summary>Gets or sets whether the owning coordinator has started disposal.</summary>
  public bool IsDisposed { get => _disposed; set => _disposed = value; }
  /// <summary>Gets the session currently owning discovery, including one whose cleanup is quarantined.</summary>
  public NfcScanSession? Current => _current;
  /// <summary>Gets the native activation owned by the current session, readable from worker threads.</summary>
  public NfcSessionActivation? Activation => Volatile.Read(ref _activation);
  /// <summary>Gets or sets the unresolved native cleanup failure that blocks new ownership.</summary>
  public NfcError? Quarantine { get; set; }
  /// <summary>Gets the managed facts restricting the provider's capability report.</summary>
  public NfcOwnershipStatus Status {
    get {
      var current = _current;
      return new(Quarantine, Connections.Error, Connections.IsBusy, !_nativeRelease.IsCompleted,
        current?.State, current?.EffectiveOptions);
    }
  }

  /// <summary>Throws when the owning coordinator has been disposed.</summary>
  /// <exception cref="ObjectDisposedException">The coordinator is disposed.</exception>
  public void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, _owner);

  /// <summary>Gets the condition preventing a new session from starting.</summary>
  /// <returns>A busy, cleanup or quarantine failure, or null when a session can start.</returns>
  public NfcError? GetStartBlocker() {
    if (_current is not null || Quarantine is not null) {
      return Quarantine ?? new NfcError(NfcErrorCode.Busy, "session.busy");
    }
    return !_nativeRelease.IsCompleted ? new(NfcErrorCode.Busy, "session.cleanup.pending") : Connections.Error;
  }

  /// <summary>Makes a prepared session current and attempts activation.</summary>
  /// <param name="session">The prepared session.</param>
  public void Begin(NfcScanSession session) {
    SetCurrent(session);
    Reconcile();
  }

  /// <summary>Ends the current session when the native backend became unavailable, then reconciles ownership.</summary>
  public void Revalidate() {
    if (_current is { } session) {
      var prepared = _provider.Prepare(session.EffectiveOptions.Requested, session.StartContext);
      if (!prepared.IsSuccess && prepared.Error!.Code is NfcErrorCode.NotAvailable
            or NfcErrorCode.Configuration or NfcErrorCode.Unsupported) {
        End(session, NfcInvalidationReason.SystemEnded, prepared.Error);
      }
    }
    Reconcile();
  }

  /// <summary>Acquires the eligible native owner once and confirms activation immediately only for synchronous providers.</summary>
  public void Reconcile() {
    if (_current is not { } session || Quarantine is not null) return;
    var owner = _lifecycle.Current;
    if (_activation is not null && _provider.RequiresOwner
        && (_activation.Owner != owner.Owner || session.OwnerGeneration != owner.Generation)) {
      var error = Release(NfcInvalidationReason.OwnerChanged);
      if (error is not null) {
        End(session, NfcInvalidationReason.ResourceFailure, error, false);
        return;
      }
      SetState(session, NfcSessionState.Suspended);
    }

    if (_activation is not null || Connections.IsBusy || (_provider.RequiresOwner && owner.Owner is null)) return;
    session.OwnerGeneration = owner.Generation;
    var activation = _ingress.Create(session, session.EffectiveOptions, owner.Owner);
    _activation = activation;
    var activationError = _provider.Activate(activation);
    if (activationError is not null) {
      // Activate must undo partial acquisition on failure, or explicitly report ResourceFailure.
      if (activationError.Code != NfcErrorCode.ResourceFailure) _activation = null;
      else Quarantine = activationError;
      End(session, NfcInvalidationReason.ResourceFailure, activationError, false);
      return;
    }

    if (!_provider.RequiresActivationConfirmation) ConfirmActivation(session, activation.Generation);
  }

  /// <summary>Commits native readiness only while the original startup still owns the activation.</summary>
  /// <param name="session">The pending managed session.</param>
  /// <param name="generation">The native activation being confirmed.</param>
  public void ConfirmActivation(NfcScanSession session, long generation) {
    if (_disposed || _current != session || _activation?.Generation != generation
        || session.State is not (NfcSessionState.Starting or NfcSessionState.Suspended)) return;
    SetState(session, NfcSessionState.Active);
    session.Startup.TrySetResult(NfcResult<INfcScanSession>.Success(session.StartContext, session));
  }

  /// <summary>Creates a replacement activation for the same owner, without committing it.</summary>
  /// <param name="session">The owning session.</param>
  /// <param name="options">The prepared replacement configuration.</param>
  /// <param name="owner">The owner of the activation being replaced.</param>
  /// <returns>The new generation-bound activation.</returns>
  public NfcSessionActivation CreateActivation(NfcScanSession session, NfcEffectiveScanOptions options, NfcOwner? owner) =>
    _ingress.Create(session, options, owner);

  /// <summary>Commits a replacement activation after the provider accepted it.</summary>
  /// <param name="replacement">The activation now owning native discovery.</param>
  public void ReplaceActivation(NfcSessionActivation replacement) => _activation = replacement;

  /// <summary>Publishes a discovery through the session's filters, replacing previously discovered tags.</summary>
  /// <param name="session">The current, generation-validated session.</param>
  /// <param name="tag">The unique discovery lifetime, optionally retaining platform-native operations.</param>
  public void PublishDiscovery(NfcScanSession session, NfcDiscoveredTag tag) {
    var options = session.EffectiveOptions.Requested;
    if (!NfcScanPolicy.TryMatch(options, tag.Snapshot, out var matched)) return;
    InvalidateTags(session, NfcInvalidationReason.Replaced);
    session.Tags.Add(tag);
    _pipeline.Notify(() => session.RaiseTagDiscovered(new NfcTagDiscoveredEventArgs(tag, options.Mode, matched)));
  }

  /// <summary>Commits invalid tag lifetimes before queuing their ordered public notifications.</summary>
  /// <param name="session">The session whose activation no longer owns discovery handles.</param>
  /// <param name="reason">The lifecycle or configuration condition ending the handles.</param>
  public void InvalidateTags(NfcScanSession session, NfcInvalidationReason reason) {
    foreach (var tag in session.Tags.Where(candidate => candidate.Invalidate(reason))) {
      _pipeline.Notify(() => tag.RaiseInvalidated(reason));
    }
    session.Tags.Clear();
    if (Connections.IsBusy) _pipeline.Track(CompleteConnectionCleanupAsync());
  }

  /// <summary>Ends the managed session and discovery lifetimes before ordered invalidation notifications.</summary>
  /// <param name="session">The session to end if it still owns the coordinator.</param>
  /// <param name="reason">The lifecycle or native terminal condition.</param>
  /// <param name="cause">The known failure causing termination, if any.</param>
  /// <param name="release">Whether to attempt native release rather than retaining an existing quarantine.</param>
  /// <returns>The cleanup failure, or null when no cleanup obligation remains.</returns>
  public NfcError? End(NfcScanSession session, NfcInvalidationReason reason, NfcError? cause = null, bool release = true) {
    if (_current != session) return null;
    SetState(session, NfcSessionState.Stopping);
    InvalidateTags(session, reason);
    var cleanup = release ? Release(reason) : Quarantine;
    var error = cause ?? cleanup;
    if (cleanup is null) SetCurrent(null);
    SetState(session, error is null ? NfcSessionState.Stopped : NfcSessionState.Invalidated);
    session.Startup.TrySetResult(NfcResult<INfcScanSession>.Failure(session.StartContext,
      error ?? new NfcError(NfcErrorCode.SessionEnded, "session.ended"),
      cleanup is null ? null : new NfcOperationEffects(CleanupError: cleanup)));
    if (!session.InvalidationPublished) {
      session.InvalidationPublished = true;
      _pipeline.Notify(() => session.RaiseInvalidated(reason, error));
    }
    return cleanup;
  }

  /// <summary>Confirms native callback-based invalidation and RF worker exit before reporting release success.</summary>
  /// <returns>The cleanup failure, or null after both ownership obligations have completed.</returns>
  public async Task<NfcError?> WaitForResourceCleanupAsync() {
    var native = await _nativeRelease.ConfigureAwait(false);
    var connection = await Connections.WaitForCleanupAsync().ConfigureAwait(false);
    var error = native ?? connection;
    if (error is not null) await _pipeline.MutateAsync(() => Quarantine = error).ConfigureAwait(false);
    return error;
  }

  /// <summary>Invalidates current tag handles and confirms native release, retaining quarantine on failure.</summary>
  /// <param name="reason">The condition ending native ownership.</param>
  /// <returns>A synchronous cleanup failure, or null while any asynchronous release obligation is independently observed.</returns>
  private NfcError? Release(NfcInvalidationReason reason) {
    if (_activation is null) return null;
    if (_current is { } session) InvalidateTags(session, reason);
    var error = _provider.Deactivate(_activation, reason);
    if (error is not null) {
      Quarantine = new NfcError(NfcErrorCode.ResourceFailure, error.ReasonCode, error.NativeDomain, error.NativeCode);
      return Quarantine;
    }
    _activation = null;
    Quarantine = null;
    _nativeRelease = _provider.WaitForDeactivationAsync();
    _pipeline.Track(ObserveNativeReleaseAsync(_nativeRelease));
    return null;
  }

  private void SetState(NfcScanSession session, NfcSessionState state) {
    var previous = session.State;
    if (previous == state) return;
    session.State = state;
    _pipeline.Notify(() => session.RaiseStateChanged(previous, state));
  }

  private void SetCurrent(NfcScanSession? session) {
    var previous = _current;
    _current = session;
    _pipeline.Notify(() => _currentChanged(previous, session));
  }

  /// <summary>Refreshes resource status and resumes a still-requested scan only after cleanup is confirmed.</summary>
  /// <returns>Completion of bounded cleanup observation and ordered state reconciliation.</returns>
  private async Task CompleteConnectionCleanupAsync() {
    await Connections.WaitForCleanupAsync().ConfigureAwait(false);
    await _pipeline.MutateAsync(() => {
      if (!_disposed) Reconcile();
    }).ConfigureAwait(false);
  }

  /// <summary>Surfaces pending/failed native sheet cleanup even when a cancelled startup no longer awaits disposal.</summary>
  /// <param name="release">The exact native release obligation requested by this generation.</param>
  /// <returns>Completion of native cleanup observation and ordered capability refresh.</returns>
  private async Task ObserveNativeReleaseAsync(Task<NfcError?> release) {
    var error = await release.ConfigureAwait(false);
    await _pipeline.MutateAsync(() => {
      if (ReferenceEquals(_nativeRelease, release) && error is not null) Quarantine = error;
    }).ConfigureAwait(false);
  }
}
