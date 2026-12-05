using Microsoft.Extensions.Logging;

namespace Nementis.Maui.NFC;

/// <summary>
///   One native owner, shared by every integration alias. All mutations run on the owning dispatcher.
///   This façade composes the internal session state machine, mutation pipeline, capability aggregation,
///   connection arbitration and session commands.
/// </summary>
public sealed class NfcCoordinator : INfcService, INfcSessionCoordinator, INfcOperationSubmitter, IAsyncDisposable {
  private readonly NfcCapabilityAggregator _capabilities;
  private readonly NfcSessionCommands _commands;
  private readonly NfcAsyncDisposal _disposal = new();
  private readonly NfcLifecycle _lifecycle;
  private readonly NfcOperationExecutor _operations;
  private readonly NfcIntegrationOptions _options;
  private readonly NfcMutationPipeline _pipeline;
  private readonly INfcPlatformProvider _provider;
  private readonly NfcSessionStateMachine _state;

  /// <summary>Creates the single coordinator without starting discovery or requiring a native owner.</summary>
  /// <param name="provider">The target-specific discovery and capability boundary.</param>
  /// <param name="dispatcher">The ordered lifecycle and public-notification dispatcher.</param>
  /// <param name="lifecycle">The host's retained activity/window lifetimes.</param>
  /// <param name="operations">The shared operation execution and completion-observation engine.</param>
  /// <param name="options">Finite activation-deadline settings.</param>
  /// <param name="logger">The host's payload-free diagnostic logger.</param>
  /// <exception cref="ArgumentOutOfRangeException">The activation timeout is nonpositive or exceeds the supported timer range.</exception>
  public NfcCoordinator(INfcPlatformProvider provider, INfcEventDispatcher dispatcher,
                         NfcLifecycle lifecycle, NfcOperationExecutor operations, NfcIntegrationOptions options,
                         ILogger<NfcCoordinator> logger) {
    if (options.ActivationTimeout <= TimeSpan.Zero || options.ActivationTimeout.TotalMilliseconds > uint.MaxValue - 1) {
      throw new ArgumentOutOfRangeException(nameof(options), "Activation timeout must be finite and positive.");
    }

    _provider = provider;
    _lifecycle = lifecycle;
    _operations = operations;
    _options = options;
    _pipeline = new(dispatcher, logger, PublishCapabilities);
    _state = new(this, provider, lifecycle, operations, _pipeline, logger,
                  (previous, current) => CurrentSessionChanged?.Invoke(this, new NfcCurrentSessionChangedEventArgs(previous, current)));
    _commands = new(_state, provider, operations, _pipeline);
    _capabilities = new(provider.Capabilities);
    lifecycle.Changed += OnLifecycleChanged;
  }

  /// <summary>Ends owned discovery and waits for connection and native-session cleanup.</summary>
  /// <returns>Completion after confirmed release; unresolved cleanup propagates as a disposal failure.</returns>
  public ValueTask DisposeAsync() {
    return _disposal.Run(DisposeCoreAsync);
  }

  /// <inheritdoc />
  public NfcOperationSubmission<INfcScanSession> SubmitStartSession(NfcScanOptions options, CancellationToken cancellationToken = default) {
    ObjectDisposedException.ThrowIf(_state.IsDisposed, this);
    NfcScanPolicy.Validate(options);
    var sessionId = Guid.NewGuid();
    return _operations.Submit((context, token) => StartCoreAsync(context, options, token), sessionId, cancellationToken: cancellationToken);
  }

  /// <inheritdoc />
  public NfcCapabilitySnapshot Capabilities => _capabilities.Current;

  /// <inheritdoc />
  public event EventHandler<NfcCapabilitiesChangedEventArgs>? CapabilitiesChanged;

  /// <inheritdoc />
  public Task<NfcResult<INfcScanSession>> StartSessionAsync(NfcScanOptions options, CancellationToken cancellationToken = default) {
    return SubmitStartSession(options, cancellationToken).Completion;
  }

  /// <inheritdoc />
  public INfcScanSession? CurrentSession => _state.Current;

  /// <inheritdoc />
  public event EventHandler<NfcCurrentSessionChangedEventArgs>? CurrentSessionChanged;

  /// <inheritdoc />
  public Task RefreshCapabilitiesAsync() {
    return _pipeline.MutateAsync(() => ObjectDisposedException.ThrowIf(_state.IsDisposed, this));
  }

  /// <inheritdoc />
  public Task WhenIdleAsync() {
    return _pipeline.WhenIdleAsync();
  }

  /// <summary>Prepares one exclusive session and awaits owner/native readiness
  ///   without equating a presentation request with activation.</summary>
  /// <param name="context">The start operation correlation and allocated session identity.</param>
  /// <param name="options">The exact requested scan policy.</param>
  /// <param name="token">Cancels pending startup while native cleanup remains independently observed.</param>
  /// <returns>The committed startup result, or a typed preparation, ownership or readiness failure.</returns>
  private async Task<NfcResult<INfcScanSession>> StartCoreAsync(NfcOperationContext context, NfcScanOptions options,
    CancellationToken token) {
    var preparation = await _pipeline.MutateAsync(() => {
      ObjectDisposedException.ThrowIf(_state.IsDisposed, this);

      if (_state.GetStartBlocker() is { } blocker) {
        return NfcResult<NfcScanSession>.Failure(context, blocker);
      }

      if (token.IsCancellationRequested) {
        return NfcResult<NfcScanSession>.Failure(context, NfcSessionCommands.Cancelled());
      }

      var prepared = _provider.Prepare(options, context);

      if (!prepared.IsSuccess) {
        return NfcResult<NfcScanSession>.Failure(context, prepared.Error!, prepared.Effects);
      }

      var session = new NfcScanSession(_commands, context, prepared.Value);
      _state.Begin(session);
      return NfcResult<NfcScanSession>.Success(context, session);
    }).ConfigureAwait(false);

    if (!preparation.IsSuccess) {
      return NfcResult<INfcScanSession>.Failure(context, preparation.Error!, preparation.Effects);
    }

    var pending = preparation.Value;

    try {
      return await pending.Startup.Task.WaitAsync(_options.ActivationTimeout, token).ConfigureAwait(false);
    }
    catch (OperationCanceledException) when (token.IsCancellationRequested) {
      await AbortStartAsync(pending, NfcSessionCommands.Cancelled()).ConfigureAwait(false);
    }
    catch (TimeoutException) {
      await AbortStartAsync(pending, new NfcError(NfcErrorCode.Timeout, "session.owner.timeout")).ConfigureAwait(false);
    }

    return await pending.Startup.Task.ConfigureAwait(false);
  }

  private Task AbortStartAsync(NfcScanSession session, NfcError error) {
    return _pipeline.MutateAsync(() => {
      // A committed activation wins over a cancellation/timeout continuation arriving later.
      if (!session.Startup.Task.IsCompleted) {
        _state.End(session, NfcInvalidationReason.Stopped, error);
      }
    });
  }

  /// <summary>Reconciles ownership and native availability using the active session's actual backend policy.</summary>
  /// <param name="sender">The lifecycle or adapter-state source.</param>
  /// <param name="args">The native lifecycle/capability refresh notification.</param>
  private void OnLifecycleChanged(object? sender, EventArgs args) {
    _pipeline.Track(_pipeline.MutateAsync(() => {
      if (!_state.IsDisposed) {
        _state.Revalidate();
      }
    }));
  }

  /// <summary>Publishes deduplicated capability snapshots including retained connection and native-release restrictions.</summary>
  private void PublishCapabilities() {
    if (_capabilities.TryUpdate(_provider.Capabilities, _state.Status, out var previous)) {
      var current = _capabilities.Current;
      _pipeline.Notify(() => CapabilitiesChanged?.Invoke(this, new NfcCapabilitiesChangedEventArgs(previous, current)));
    }
  }

  /// <summary>Unsubscribes lifecycle ingress, ends managed ownership and
  ///   awaits native/connection cleanup before disposal completes.</summary>
  /// <returns>Completion after confirmed resource release and previously tracked notifications.</returns>
  /// <exception cref="IOException">Native discovery or connection release could not be confirmed.</exception>
  private async Task DisposeCoreAsync() {
    var error = await _pipeline.MutateAsync(() => {
      _state.IsDisposed = true;
      _lifecycle.Changed -= OnLifecycleChanged;

      if (_state.Current is { } session) {
        session.IsDisposed = true;
        return _state.End(session, NfcInvalidationReason.Disposed);
      }

      return null;
    }).ConfigureAwait(false);
    error ??= await _state.WaitForResourceCleanupAsync().ConfigureAwait(false);

    if (error is not null) {
      throw new IOException($"NFC resource release failed: {error.ReasonCode}");
    }

    await WhenIdleAsync().ConfigureAwait(false);
  }
}
