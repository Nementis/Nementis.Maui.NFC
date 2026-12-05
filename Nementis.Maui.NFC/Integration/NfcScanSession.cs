namespace Nementis.Maui.NFC;

/// <summary>Executes the operations requested by a scan session against its owning coordinator.</summary>
internal interface INfcScanSessionHost {
  /// <summary>Throws when the owning coordinator has been disposed.</summary>
  void ThrowIfDisposed();
  /// <summary>Stops the session and confirms resource release.</summary>
  Task<NfcResult> StopAsync(NfcScanSession session, CancellationToken token);
  /// <summary>Presents an optional final message, then stops the session.</summary>
  Task<NfcResult> CompleteAsync(NfcScanSession session, NfcSessionOutcome outcome, string? message, CancellationToken token);
  /// <summary>Replaces the session's scan policy transactionally.</summary>
  Task<NfcResult<NfcEffectiveScanOptions>> ReconfigureAsync(NfcScanSession session, NfcScanOptions options, CancellationToken token);
  /// <summary>Updates the user-facing prompt of the active session.</summary>
  Task<NfcResult> UpdatePromptAsync(NfcScanSession session, string message, CancellationToken token);
  /// <summary>Invalidates discovered tags and resumes discovery on the same activation.</summary>
  Task<NfcResult> ResumeDiscoveryAsync(NfcScanSession session, string? message, CancellationToken token);
  /// <summary>Ends the session for disposal and confirms resource release.</summary>
  Task DisposeSessionAsync(NfcScanSession session);
}

internal sealed class NfcScanSession(
  INfcScanSessionHost coordinator, NfcOperationContext startContext,
  NfcEffectiveScanOptions effectiveOptions)
  : INfcScanSession, INfcPromptSession, INfcDiscoveryResumeSession, INfcCompletableSession {
  private readonly NfcAsyncDisposal _disposal = new();
  private volatile NfcSessionState _state = NfcSessionState.Starting;
  private volatile NfcEffectiveScanOptions _effectiveOptions = effectiveOptions;

  internal NfcOperationContext StartContext { get; } = startContext;
  internal TaskCompletionSource<NfcResult<INfcScanSession>> Startup { get; } =
    new(TaskCreationOptions.RunContinuationsAsynchronously);
  internal long OwnerGeneration { get; set; }
  /// <summary>Records immediate native suspension before queued coordinator invalidation can run.</summary>
  internal long SuspendedGeneration;
  internal bool InvalidationPublished { get; set; }
  /// <summary>Gets discovery handles owned by the current activation; only the dispatcher mutates this list.</summary>
  internal List<NfcDiscoveredTag> Tags { get; } = [];
  internal volatile bool IsDisposed;
  /// <summary>Gets whether any subscriber currently observes discovery, letting tests publish only to a listening workflow.</summary>
  internal bool HasDiscoverySubscribers => TagDiscovered is not null;
  public Guid Id { get; } = startContext.SessionId
    ?? throw new ArgumentException("A session identity is required.", nameof(startContext));
  public NfcSessionState State { get => _state; internal set => _state = value; }
  public NfcEffectiveScanOptions EffectiveOptions { get => _effectiveOptions; internal set => _effectiveOptions = value; }
  public event EventHandler<NfcSessionStateChangedEventArgs>? StateChanged;
  public event EventHandler<NfcTagDiscoveredEventArgs>? TagDiscovered;
  public event EventHandler<NfcInvalidatedEventArgs>? Invalidated;
  public event EventHandler<NfcPromptUpdatedEventArgs>? PromptUpdated;

  public Task<NfcResult> UpdatePromptAsync(string message, CancellationToken cancellationToken = default) {
    ArgumentException.ThrowIfNullOrWhiteSpace(message);
    ThrowIfDisposed();
    return coordinator.UpdatePromptAsync(this, message, cancellationToken);
  }

  public Task<NfcResult> StopAsync(CancellationToken cancellationToken = default) {
    ThrowIfDisposed();
    return coordinator.StopAsync(this, cancellationToken);
  }

  public Task<NfcResult> CompleteAsync(
    NfcSessionOutcome outcome, string? message, CancellationToken cancellationToken = default) {
    if (!Enum.IsDefined(outcome)) throw new ArgumentException("The session outcome is undefined.", nameof(outcome));
    if (message is not null) ArgumentException.ThrowIfNullOrWhiteSpace(message);
    ThrowIfDisposed();
    return coordinator.CompleteAsync(this, outcome, message, cancellationToken);
  }

  public Task<NfcResult> ResumeDiscoveryAsync(string? message, CancellationToken cancellationToken = default) {
    if (message is not null) ArgumentException.ThrowIfNullOrWhiteSpace(message);
    ThrowIfDisposed();
    return coordinator.ResumeDiscoveryAsync(this, message, cancellationToken);
  }

  public Task<NfcResult<NfcEffectiveScanOptions>> ReconfigureAsync(
    NfcScanOptions options, CancellationToken cancellationToken = default) {
    ThrowIfDisposed();
    return coordinator.ReconfigureAsync(this, options, cancellationToken);
  }

  public ValueTask DisposeAsync() => _disposal.Run(() => coordinator.DisposeSessionAsync(this));

  internal void ThrowIfDisposed() {
    ObjectDisposedException.ThrowIf(IsDisposed, this);
    coordinator.ThrowIfDisposed();
  }
  internal void RaiseStateChanged(NfcSessionState previous, NfcSessionState current) =>
    StateChanged?.Invoke(this, new(Id, previous, current));
  internal void RaiseInvalidated(NfcInvalidationReason reason, NfcError? error) =>
    Invalidated?.Invoke(this, new(Id, null, reason, error));
  internal void RaiseTagDiscovered(NfcTagDiscoveredEventArgs args) => TagDiscovered?.Invoke(this, args);
  internal void RaisePromptUpdated(string message) => PromptUpdated?.Invoke(this, new(Id, message));
}
