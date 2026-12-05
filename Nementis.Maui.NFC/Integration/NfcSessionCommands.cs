namespace Nementis.Maui.NFC;

/// <summary>
///   Executes the observed operations a scan session can request. Each operation is submitted to the shared
///   <see cref="NfcOperationExecutor"/> and commits its state change through the ordered mutation pipeline.
/// </summary>
/// <param name="state">The session state machine owning activation and release.</param>
/// <param name="provider">The discovery boundary applying native presentation and configuration changes.</param>
/// <param name="operations">The shared operation execution and completion-observation engine.</param>
/// <param name="pipeline">The ordered mutation and notification pipeline.</param>
internal sealed class NfcSessionCommands(NfcSessionStateMachine state, INfcPlatformProvider provider,
  NfcOperationExecutor operations, NfcMutationPipeline pipeline) : INfcScanSessionHost {
  /// <summary>Creates the stable cancellation failure shared by session operations.</summary>
  internal static NfcError Cancelled() => new(NfcErrorCode.Cancelled, "operation.cancelled");

  /// <inheritdoc />
  public void ThrowIfDisposed() => state.ThrowIfDisposed();

  /// <inheritdoc />
  public Task<NfcResult> StopAsync(NfcScanSession session, CancellationToken token) =>
    operations.ExecuteAsync((context, cancellation) => StopCoreAsync(session, context, cancellation), session.Id, cancellationToken: token);

  /// <inheritdoc />
  public Task<NfcResult> CompleteAsync(NfcScanSession session, NfcSessionOutcome outcome, string? message,
    CancellationToken token) =>
    operations.ExecuteAsync((context, cancellation) => StopCoreAsync(session, context, cancellation,
      message is null ? null : () => PresentCompletion(session, outcome, message)), session.Id, cancellationToken: token);

  /// <inheritdoc />
  public Task<NfcResult<NfcEffectiveScanOptions>> ReconfigureAsync(NfcScanSession session, NfcScanOptions options,
    CancellationToken token) {
    NfcScanPolicy.Validate(options);
    return operations.ExecuteAsync<NfcEffectiveScanOptions>((context, cancellation) =>
      pipeline.MutateAsync(() => Reconfigure(session, options, context, cancellation)), session.Id, cancellationToken: token);
  }

  /// <inheritdoc />
  public Task<NfcResult> UpdatePromptAsync(NfcScanSession session, string message, CancellationToken token) =>
    operations.ExecuteAsync((context, cancellation) =>
      pipeline.MutateAsync(() => UpdatePrompt(session, message, context, cancellation)), session.Id, cancellationToken: token);

  /// <inheritdoc />
  public Task<NfcResult> ResumeDiscoveryAsync(NfcScanSession session, string? message, CancellationToken token) =>
    operations.ExecuteAsync((context, cancellation) =>
      pipeline.MutateAsync(() => ResumeDiscovery(session, message, context, cancellation)), session.Id, cancellationToken: token);

  /// <inheritdoc />
  public async Task DisposeSessionAsync(NfcScanSession session) {
    var error = await pipeline.MutateAsync(() => {
      session.IsDisposed = true;
      return state.End(session, NfcInvalidationReason.Disposed);
    }).ConfigureAwait(false);
    error ??= await state.WaitForResourceCleanupAsync().ConfigureAwait(false);
    if (error is not null) throw new IOException($"NFC resource release failed: {error.ReasonCode}");
  }

  /// <summary>Ends native ownership on the dispatcher, then observes RF cleanup without blocking lifecycle callbacks.</summary>
  /// <param name="session">The managed owner being stopped.</param>
  /// <param name="context">The stop correlation.</param>
  /// <param name="cancellation">Cancellation checked before changing ownership.</param>
  /// <param name="present">The final presentation applied on the dispatcher just before ending, or null for a plain stop.</param>
  /// <returns>The stop result, including unresolved native resource release.</returns>
  private async Task<NfcResult> StopCoreAsync(NfcScanSession session, NfcOperationContext context,
    CancellationToken cancellation, Action? present = null) {
    var result = await pipeline.MutateAsync(() => {
      session.ThrowIfDisposed();
      if (cancellation.IsCancellationRequested) return NfcResult.Failure(context, Cancelled());
      present?.Invoke();
      var error = state.End(session, NfcInvalidationReason.Stopped);
      return error is null ? NfcResult.Success(context)
        : NfcResult.Failure(context, error, new NfcOperationEffects(CleanupError: error));
    }).ConfigureAwait(false);
    if (!result.IsSuccess) return result;
    var cleanup = await state.WaitForResourceCleanupAsync().ConfigureAwait(false);
    return cleanup is null ? result : NfcResult.Failure(context, cleanup, new(CleanupError: cleanup));
  }

  /// <summary>
  ///   Shows the final message on the active native presentation, or delivers it to a host-rendered prompt, immediately
  ///   before the same dispatcher turn ends the session. An ended or inactive session has nothing left to present.
  /// </summary>
  private void PresentCompletion(NfcScanSession session, NfcSessionOutcome outcome, string message) {
    if (state.Current != session || state.Activation is not { } activation || session.State != NfcSessionState.Active) {
      return;
    }
    var error = provider is INfcCompletionPresentation presentation
      ? presentation.PrepareCompletion(activation, outcome, message)
      : provider.UpdatePrompt(activation, message);
    if (error is null) pipeline.Notify(() => session.RaisePromptUpdated(message));
  }

  /// <summary>Commits native configuration and affected handle invalidation together on the dispatcher.</summary>
  /// <returns>The committed effective options or typed failure retaining transactional effects.</returns>
  private NfcResult<NfcEffectiveScanOptions> Reconfigure(NfcScanSession session, NfcScanOptions options,
    NfcOperationContext context, CancellationToken token) {
    session.ThrowIfDisposed();
    if (GetReconfigurationError(session, token) is { } blocked) {
      return NfcResult<NfcEffectiveScanOptions>.Failure(context, blocked);
    }
    if (!state.Connections.TryBeginConfiguration()) {
      return NfcResult<NfcEffectiveScanOptions>.Failure(context, new(NfcErrorCode.Busy, "connection.busy"));
    }
    try {
      var prepared = provider.Prepare(options, context);
      if (!prepared.IsSuccess) return prepared;
      if (state.Activation is { } previous) {
        var replacement = state.CreateActivation(session, prepared.Value, previous.Owner);
        var error = provider.Reconfigure(previous, replacement);
        if (error is not null) {
          var resourceFailure = error.Code == NfcErrorCode.ResourceFailure;
          if (resourceFailure) {
            state.Quarantine = error;
            state.End(session, NfcInvalidationReason.ResourceFailure, error, false);
          }
          return NfcResult<NfcEffectiveScanOptions>.Failure(context, error,
            resourceFailure ? new NfcOperationEffects(CleanupError: error) : null);
        }
        state.ReplaceActivation(replacement);
      }
      state.InvalidateTags(session, NfcInvalidationReason.Reconfigured);
      session.EffectiveOptions = prepared.Value;
      return NfcResult<NfcEffectiveScanOptions>.Success(context, prepared.Value);
    }
    finally {
      state.Connections.EndConfiguration();
    }
  }

  private NfcError? GetReconfigurationError(NfcScanSession session, CancellationToken token) {
    if (token.IsCancellationRequested) return Cancelled();
    if (state.Current != session || session.State is NfcSessionState.Invalidated or NfcSessionState.Stopped) {
      return new NfcError(NfcErrorCode.SessionEnded, "session.ended");
    }
    return state.Quarantine ?? state.Connections.Error
      ?? (provider.IsConnectionBusy ? new NfcError(NfcErrorCode.Busy, "connection.busy") : null);
  }

  private NfcResult UpdatePrompt(NfcScanSession session, string message, NfcOperationContext context,
    CancellationToken token) {
    session.ThrowIfDisposed();
    if (GetPresentationError(session, token, out var activation) is { } blocked) return NfcResult.Failure(context, blocked);
    var error = provider.UpdatePrompt(activation!, message);
    if (error is not null) return NfcResult.Failure(context, error);
    pipeline.Notify(() => session.RaisePromptUpdated(message));
    return NfcResult.Success(context);
  }

  /// <summary>Invalidates the discovered tags and resumes discovery on the same activation and ownership.</summary>
  private NfcResult ResumeDiscovery(NfcScanSession session, string? message, NfcOperationContext context,
    CancellationToken token) {
    session.ThrowIfDisposed();
    if (GetPresentationError(session, token, out var activation) is { } blocked) return NfcResult.Failure(context, blocked);
    state.InvalidateTags(session, NfcInvalidationReason.Replaced);
    var error = ResumeNativeDiscovery(activation!, message);
    if (error is not null) return NfcResult.Failure(context, error);
    if (message is not null) pipeline.Notify(() => session.RaisePromptUpdated(message));
    return NfcResult.Success(context);
  }

  /// <summary>Resumes native discovery, or only updates the prompt when the provider cannot resume discovery itself.</summary>
  /// <param name="activation">The session's current activation.</param>
  /// <param name="message">The prompt text to show while discovering, or null to keep the scanning text.</param>
  /// <returns>The native failure, or null on success.</returns>
  private NfcError? ResumeNativeDiscovery(NfcSessionActivation activation, string? message) {
    if (provider is INfcDiscoveryResumption resumption) return resumption.ResumeDiscovery(activation, message);
    return message is null ? null : provider.UpdatePrompt(activation, message);
  }

  /// <summary>Requires an uncancelled request on the current, active session that still owns its activation.</summary>
  private NfcError? GetPresentationError(NfcScanSession session, CancellationToken token,
    out NfcSessionActivation? activation) {
    activation = state.Activation;
    if (token.IsCancellationRequested) return Cancelled();
    if (state.Current != session || activation is null
        || session.State is NfcSessionState.Invalidated or NfcSessionState.Stopped or NfcSessionState.Stopping) {
      return new NfcError(NfcErrorCode.SessionEnded, "session.ended");
    }
    return session.State != NfcSessionState.Active ? new NfcError(NfcErrorCode.Busy, "session.notActive") : null;
  }
}
