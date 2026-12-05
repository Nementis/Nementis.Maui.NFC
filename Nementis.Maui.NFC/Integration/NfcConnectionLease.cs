using Microsoft.Extensions.Logging;

namespace Nementis.Maui.NFC;

/// <summary>Retains one technology across commands and arbitrates completion against cancellation and invalidation.</summary>
/// <typeparam name="TNative">The exact native boundary retained for synchronous or completion-based worker commands.</typeparam>
/// <param name="owner">The coordinator-wide exclusive reservation.</param>
/// <param name="factory">Creates the transport on the acquisition worker.</param>
/// <param name="mapError">Maps only expected native failures.</param>
/// <param name="acquisition">The owning session/tag identities.</param>
/// <param name="callbacks">Reads committed tag validity and reports invalidation and detected loss of this discovery lifetime.</param>
/// <param name="logger">
///   Logs sanitized reasons rather than commands or native exception messages; only an unclassified programming fault
///   raised after commitment is logged with its exception.
/// </param>
internal sealed class NfcConnectionLease<TNative>(
  NfcConnectionOwner owner, Func<INfcAsyncConnectionTransport<TNative>> factory,
  Func<Exception, NfcError?> mapError, NfcOperationContext acquisition,
  NfcConnectionCallbacks callbacks, ILogger logger) : INfcConnectionLifetime {
  /// <summary>Protects commitment, callback admission and release-task publication.</summary>
  private readonly object _gate = new();
  /// <summary>Signals transport publication even if lookup/connect fails or cancellation precedes worker entry.</summary>
  private readonly TaskCompletionSource _nativeReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
  /// <summary>Stores the single created technology; no operation substitutes another native tag.</summary>
  private INfcAsyncConnectionTransport<TNative>? _transport;
  /// <summary>Tracks the worker exit separately from the application's potentially earlier cancelled result.</summary>
  private Task _worker = Task.CompletedTask;
  /// <summary>Identifies the admitted command, or null between sequential commands.</summary>
  private PendingOperation? _pending;
  /// <summary>Stores the first lifetime-ending failure.</summary>
  private NfcError? _terminal;
  /// <summary>Retains cleanup failures even after an earlier cancellation result was committed.</summary>
  private NfcError? _cleanupError;
  /// <summary>Publishes one idempotent cleanup task before any close or subscriber code can reenter.</summary>
  private Task<NfcError?>? _cleanup;
  /// <summary>Prevents a racing cleanup timer from reintroducing failure after confirmed release.</summary>
  private bool _released;
  /// <summary>Records native connect admission before its call can race independent cancellation close.</summary>
  private bool _connectAttempted;
  /// <summary>Distinguishes an established connection from connect still able to complete after an interrupting close.</summary>
  private bool _connectFinished;

  /// <summary>Gets the opaque connection identity.</summary>
  internal Guid Id { get; } = Guid.NewGuid();
  /// <summary>Gets the acquisition's session identity.</summary>
  internal Guid SessionId => acquisition.SessionId!.Value;
  /// <inheritdoc />
  public Guid TagId => acquisition.TagId!.Value;
  /// <summary>Gets lifetime validity, not guaranteed RF presence.</summary>
  internal bool IsValid { get { lock (_gate) return _terminal is null; } }
  /// <inheritdoc />
  public NfcError? CleanupError { get { lock (_gate) return _cleanupError; } }

  /// <summary>Connects the reserved technology and returns this lease only after native success.</summary>
  /// <param name="context">The acquisition correlation.</param>
  /// <param name="timeout">The optional software acquisition deadline.</param>
  /// <param name="token">Cancels and closes independently of connect.</param>
  /// <returns>The committed lease acquisition outcome.</returns>
  internal Task<NfcResult<NfcConnectionLease<TNative>>> OpenAsync(
    NfcOperationContext context, TimeSpan? timeout, CancellationToken token) =>
    RunAsync(context, async _ => {
      var transport = factory();
      lock (_gate) {
        _transport = transport;
        _nativeReady.TrySetResult();
        if (_terminal is { } error) throw new NfcConnectionException(error);
        _connectAttempted = true;
      }
      try {
        await transport.ConnectAsync().ConfigureAwait(false);
      }
      finally {
        lock (_gate) _connectFinished = true;
      }
      return this;
    }, false, timeout, opening: true, tracked: false, token);

  /// <summary>Admits one command immediately, rejecting competition rather than queuing callbacks.</summary>
  /// <typeparam name="T">The callback's non-null result type.</typeparam>
  /// <param name="context">The allocated operation correlation.</param>
  /// <param name="operation">The synchronous callback borrowing the retained native technology.</param>
  /// <param name="mayMutate">Whether interruption can leave uncertain tag effects.</param>
  /// <param name="timeout">The optional software operation deadline.</param>
  /// <param name="token">Cancels by independently closing the retained technology.</param>
  /// <returns>The single committed command outcome.</returns>
  internal Task<NfcResult<T>> ExecuteAsync<T>(NfcOperationContext context, Func<TNative, T> operation,
    bool mayMutate, TimeSpan? timeout, CancellationToken token) where T : notnull {
    ArgumentNullException.ThrowIfNull(operation);
    return RunAsync(context, _ => Task.FromResult(operation(_transport!.Native)), mayMutate, timeout,
      opening: false, tracked: false, token);
  }

  /// <summary>Runs a compound operation with precisely reported mutation and verification milestones.</summary>
  /// <typeparam name="T">The callback's non-null result type.</typeparam>
  /// <param name="context">The single public operation correlation.</param>
  /// <param name="operation">The synchronous worker callback, which reports effects before and after native mutation.</param>
  /// <param name="token">Cancels through independent native close.</param>
  /// <param name="timeout">The optional software deadline, independent of native technology timeouts.</param>
  /// <returns>The committed result, retaining milestones reached before interruption.</returns>
  internal Task<NfcResult<T>> ExecuteTrackedAsync<T>(NfcOperationContext context,
    Func<TNative, NfcOperationProgress, T> operation, CancellationToken token, TimeSpan? timeout = null) where T : notnull =>
    RunAsync(context, progress => Task.FromResult(operation(_transport!.Native, progress!)),
      false, timeout, opening: false, tracked: true, token);

  /// <summary>Awaits a native completion-based compound command under the same commitment and ownership gate.</summary>
  /// <typeparam name="T">The copied non-null response type.</typeparam>
  /// <param name="context">The public operation correlation.</param>
  /// <param name="operation">The awaited native command reporting mutation milestones.</param>
  /// <param name="token">Cancels through the transport's native interruption mechanism.</param>
  /// <param name="timeout">An optional software deadline.</param>
  /// <returns>The single committed outcome, independently of late native completion.</returns>
  internal Task<NfcResult<T>> ExecuteCompletionAsync<T>(NfcOperationContext context,
    Func<TNative, NfcOperationProgress, Task<T>> operation, CancellationToken token, TimeSpan? timeout = null)
    where T : notnull =>
    RunAsync(context, progress => operation(_transport!.Native, progress!),
      false, timeout, opening: false, tracked: true, token);

  /// <summary>Validates deadlines before any reservation or native side effect.</summary>
  /// <param name="timeout">Null for no software deadline, otherwise a finite positive timer duration.</param>
  /// <exception cref="ArgumentOutOfRangeException">The duration is nonpositive or exceeds the supported timer range.</exception>
  internal static void ValidateTimeout(TimeSpan? timeout) {
    if (timeout is { } duration && (duration <= TimeSpan.Zero || duration.TotalMilliseconds > uint.MaxValue - 1)) {
      throw new ArgumentOutOfRangeException(nameof(timeout), "A deadline must be finite and positive.");
    }
  }

  /// <summary>Runs one worker while cancellation and completion race under the same commitment lock.</summary>
  /// <typeparam name="T">The committed value type.</typeparam>
  /// <param name="context">The operation correlation.</param>
  /// <param name="operation">The native work, including any awaited completion and effect milestones.</param>
  /// <param name="mayMutate">Whether starting the callback makes effects uncertain.</param>
  /// <param name="timeout">The optional software deadline.</param>
  /// <param name="opening">Whether this is the one acquisition worker responsible for publishing transport readiness.</param>
  /// <param name="tracked">Whether the callback reports finer effects than whole-callback mutation.</param>
  /// <param name="token">The caller's cancellation request, handled by invalidation rather than cancelling worker scheduling.</param>
  /// <returns>The operation outcome, possibly before native cleanup finishes.</returns>
  private async Task<NfcResult<T>> RunAsync<T>(NfcOperationContext context, Func<NfcOperationProgress?, Task<T>> operation,
    bool mayMutate, TimeSpan? timeout, bool opening, bool tracked, CancellationToken token) where T : notnull {
    ValidateTimeout(timeout);
    var pending = new PendingOperation<T>(context, mayMutate);
    var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    if (Admit(pending, exited.Task, opening, tracked, out var admissionError) is { } rejection) {
      return NfcResult<T>.Failure(context, rejection);
    }
    if (admissionError is not null) Invalidate(NfcInvalidationReason.SystemEnded, admissionError);
    using var cancellation = token.Register(() => InvalidateCore(NfcInvalidationReason.Stopped,
      new(NfcErrorCode.Cancelled, "connection.cancelled"), pending));
    using var deadline = StartDeadline(timeout, pending);
    // Even pre-cancelled work must enter finally to publish readiness and worker exit for cleanup.
    _ = Task.Run(() => RunWorkerAsync(context, operation, pending, opening, exited), CancellationToken.None);
    var result = await pending.Completion.Task.ConfigureAwait(false);
    if (!result.IsSuccess && pending.NativeFailure
      && result.Error!.Code is not (NfcErrorCode.Cancelled or NfcErrorCode.Timeout)) {
      var cleanup = await WaitForCleanupAsync().ConfigureAwait(false);
      if (cleanup is not null) return NfcResult<T>.Failure(context, cleanup, result.Effects with { CleanupError = cleanup });
    }
    return result;
  }

  /// <summary>Admits one worker under the commitment lock, rejecting competition rather than queuing it.</summary>
  /// <param name="pending">The submission to publish as the admitted command.</param>
  /// <param name="worker">The worker exit awaited by cleanup.</param>
  /// <param name="opening">Whether this is the acquisition worker, which is admitted even after a lifetime failure.</param>
  /// <param name="tracked">Whether the callback reports finer effects than whole-callback mutation.</param>
  /// <param name="admissionError">The lease or tag lifetime failure already committed at admission, if any.</param>
  /// <returns>The rejection failure, or null when the worker was admitted.</returns>
  private NfcError? Admit(PendingOperation pending, Task worker, bool opening, bool tracked, out NfcError? admissionError) {
    lock (_gate) {
      admissionError = _terminal ?? callbacks.LifetimeError();
      if (admissionError is not null && !opening) return admissionError;
      if (_pending is not null) return new(NfcErrorCode.Busy, "connection.command.busy");
      _pending = pending;
      _worker = worker;
      if (tracked) pending.Progress = new(_gate, () => _terminal ?? callbacks.LifetimeError());
      return null;
    }
  }

  /// <summary>Starts the optional software deadline of one admitted operation.</summary>
  /// <param name="timeout">The validated deadline, or null for none.</param>
  /// <param name="pending">The submission that the deadline interrupts unless it has already committed.</param>
  /// <returns>The deadline timer, or null when no deadline applies.</returns>
  private Timer? StartDeadline(TimeSpan? timeout, PendingOperation pending) {
    if (timeout is not { } duration) return null;
    return new Timer(_ => InvalidateCore(NfcInvalidationReason.SystemEnded,
      new(NfcErrorCode.Timeout, "connection.deadline"), pending), null, duration, Timeout.InfiniteTimeSpan);
  }

  /// <summary>Runs one admitted worker, committing its value or classifying its failure, then publishes its exit.</summary>
  /// <typeparam name="T">The committed value type.</typeparam>
  /// <param name="context">The operation correlation.</param>
  /// <param name="operation">The native work, including any awaited completion and effect milestones.</param>
  /// <param name="pending">The admitted submission.</param>
  /// <param name="opening">Whether this worker must publish transport readiness.</param>
  /// <param name="exited">Signals worker exit to cleanup.</param>
  /// <returns>Completion of the worker, which never faults.</returns>
  private async Task RunWorkerAsync<T>(NfcOperationContext context, Func<NfcOperationProgress?, Task<T>> operation,
    PendingOperation<T> pending, bool opening, TaskCompletionSource exited) where T : notnull {
    try {
      if (!TryStart(pending)) return;
      var value = await operation(pending.Progress).ConfigureAwait(false);
      ArgumentNullException.ThrowIfNull(value);
      lock (_gate) {
        pending.Completed = true;
        if (ReferenceEquals(_pending, pending)) _pending = null;
        pending.Completion.TrySetResult(NfcResult<T>.Success(context, value, pending.Effects));
      }
    }
    catch (Exception exception) {
      Fail(pending, exception);
    }
    finally {
      if (opening) _nativeReady.TrySetResult();
      lock (_gate) {
        if (ReferenceEquals(_pending, pending)) _pending = null;
      }
      exited.TrySetResult();
    }
  }

  /// <summary>Marks the worker as started unless the lease or tag lifetime has already ended.</summary>
  /// <param name="pending">The admitted submission.</param>
  /// <returns>False when an earlier interruption already committed the result.</returns>
  /// <exception cref="NfcConnectionException">The tag lifetime ended before the native callback could start.</exception>
  private bool TryStart(PendingOperation pending) {
    lock (_gate) {
      if (_terminal is not null) return false;
      if (callbacks.LifetimeError() is { } error) throw new NfcConnectionException(error);
      pending.Started = true;
      return true;
    }
  }

  /// <summary>Classifies a worker failure and invalidates the lease with it.</summary>
  /// <param name="pending">The admitted submission.</param>
  /// <param name="exception">The exception thrown by the worker.</param>
  private void Fail(PendingOperation pending, Exception exception) {
    // Preserve programming faults as exceptions; only classified native boundary failures become results.
    var error = exception is NfcConnectionException boundary ? boundary.Error : mapError(exception);
    lock (_gate) {
      pending.NativeFailure = error is not null;
      if (error is null && pending.IsCompleted) {
        logger.LogError(exception, "NFC worker faulted after commitment; domain {Domain}.", exception.GetType().FullName);
      }
      else if (error is null) pending.ProgrammingFailure = exception;
    }
    if (error?.Code == NfcErrorCode.TagLost) callbacks.TagLost(error);
    Invalidate(error?.Code == NfcErrorCode.TagLost ? NfcInvalidationReason.TagLost
      : NfcInvalidationReason.SystemEnded, error ?? new(NfcErrorCode.IoFailure, "connection.callback.failed"));
  }

  /// <inheritdoc />
  public void Invalidate(NfcInvalidationReason reason, NfcError error) => InvalidateCore(reason, error);

  /// <summary>Atomically interrupts a lifetime, or only an operation whose cancellation still precedes commitment.</summary>
  /// <param name="reason">The condition ending access.</param>
  /// <param name="error">The terminal failure to commit.</param>
  /// <param name="expected">The specific cancellation/deadline submission, or null for unconditional lifetime end.</param>
  private void InvalidateCore(NfcInvalidationReason reason, NfcError error, PendingOperation? expected = null) {
    TaskCompletionSource<NfcError?>? release = null;
    bool notify;
    lock (_gate) {
      if (expected is not null && expected.IsCompleted) return;
      notify = _terminal is null;
      _terminal ??= error;
      _pending?.Interrupt(_terminal);
      if (_cleanup is null) {
        release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _cleanup = release.Task;
      }
    }
    if (release is not null) _ = ReleaseAsync(release);
    if (notify) callbacks.Invalidated(reason, error);
  }

  /// <summary>Closes the transport on an independent worker, then waits for the interrupted worker before releasing the gate.</summary>
  /// <param name="completion">The already published release completion.</param>
  /// <returns>Completion of all tracked native release work.</returns>
  private async Task ReleaseAsync(TaskCompletionSource<NfcError?> completion) {
    using var deadline = new Timer(_ => ReportPendingCleanup(), null, NfcConnectionOwner.CleanupTimeout, Timeout.InfiniteTimeSpan);
    NfcError failure;
    try {
      await _nativeReady.Task.ConfigureAwait(false);
      bool closeOverlapsConnect;
      lock (_gate) closeOverlapsConnect = _connectAttempted && !_connectFinished;
      await Task.Run(async () => {
        if (_transport is null) return;
        if (_terminal?.Code is NfcErrorCode.Cancelled or NfcErrorCode.Timeout
          or NfcErrorCode.TagLost or NfcErrorCode.SessionEnded or NfcErrorCode.IoFailure)
          _transport.Interrupt(_terminal);
        await _transport.CloseAsync().ConfigureAwait(false);
      }).ConfigureAwait(false);
      Task worker;
      lock (_gate) worker = _worker;
      await worker.ConfigureAwait(false);
      // Connect can finish after the interrupting close. Confirm release again after it can no longer reconnect.
      if (closeOverlapsConnect && _transport is not null)
        await Task.Run(_transport.CloseAsync).ConfigureAwait(false);
      _transport?.Dispose();
      lock (_gate) {
        _cleanupError = null;
        _released = true;
      }
      owner.Released(this);
      completion.TrySetResult(null);
      return;
    }
    catch (Exception exception) {
      var native = mapError(exception);
      failure = new NfcError(NfcErrorCode.ResourceFailure, "connection.close.failed",
        native?.NativeDomain ?? exception.GetType().FullName, native?.NativeCode);
    }
    lock (_gate) _cleanupError = failure;
    owner.CleanupChanged();
    // Logged from the classified failure: native exception messages are not logged.
    logger.LogWarning("NFC cleanup failed: {Reason}; native domain {Domain}.", failure.ReasonCode, failure.NativeDomain);
    completion.TrySetResult(failure);
  }

  /// <summary>Exposes unresolved native work even when the caller never awaits close after a prompt cancellation.</summary>
  private void ReportPendingCleanup() {
    lock (_gate) {
      if (_released || _cleanup?.IsCompleted == true || _cleanupError is not null) return;
      _cleanupError = new(NfcErrorCode.ResourceFailure, "connection.cleanup.pending");
    }
    owner.CleanupChanged();
    logger.LogWarning("NFC cleanup is unresolved; session {SessionId}, connection {ConnectionId}.", SessionId, Id);
  }

  /// <inheritdoc />
  public async Task<NfcError?> WaitForCleanupAsync() {
    Task<NfcError?>? cleanup;
    lock (_gate) cleanup = _cleanup;
    if (cleanup is null) return null;
    try {
      return await cleanup.WaitAsync(NfcConnectionOwner.CleanupTimeout).ConfigureAwait(false);
    }
    catch (TimeoutException) {
      bool finished;
      lock (_gate) {
        finished = cleanup.IsCompleted;
        if (!finished) _cleanupError ??= new(NfcErrorCode.ResourceFailure, "connection.cleanup.pending");
      }
      if (finished) return await cleanup.ConfigureAwait(false);
      owner.CleanupChanged();
      return CleanupError;
    }
  }

  /// <summary>Stores command commitment independently of native worker exit.</summary>
  /// <param name="mayMutate">Whether a started command may have modified the tag.</param>
  private abstract class PendingOperation(bool mayMutate) {
    /// <summary>Gets or sets precise compound-operation effects, when the adapter reports native milestones.</summary>
    internal NfcOperationProgress? Progress { get; set; }
    /// <summary>Gets or sets whether the native callback began before interruption.</summary>
    internal bool Started { get; set; }
    /// <summary>Gets or sets whether the native callback returned successfully before commitment.</summary>
    internal bool Completed { get; set; }
    /// <summary>Gets or sets whether native failure, rather than asynchronous lifecycle invalidation, ended work.</summary>
    internal bool NativeFailure { get; set; }
    /// <summary>Gets or sets a callback programming fault that must propagate without NFC error translation.</summary>
    internal Exception? ProgrammingFailure { get; set; }
    /// <summary>Gets whether the result has already won the commitment race.</summary>
    internal abstract bool IsCompleted { get; }
    /// <summary>Gets the strongest effect known at the instant the result commits.</summary>
    internal NfcOperationEffects Effects => Progress?.Effects ?? new(GetMutation());
    /// <summary>Attempts to commit the lifetime-ending failure once.</summary>
    /// <param name="error">The cancellation, deadline or invalidation outcome.</param>
    internal abstract void Interrupt(NfcError error);

    /// <summary>Derives the whole-callback mutation disposition when no finer milestones were reported.</summary>
    /// <returns>Not attempted before a mutating callback started, otherwise completed or unknown.</returns>
    private NfcMutationDisposition GetMutation() {
      if (!mayMutate || !Started) return NfcMutationDisposition.NotAttempted;
      return Completed ? NfcMutationDisposition.Completed : NfcMutationDisposition.OutcomeUnknown;
    }
  }

  /// <summary>Stores the typed completion source for exactly one admitted worker.</summary>
  /// <typeparam name="T">The non-null successful value type.</typeparam>
  /// <param name="context">The command's correlation.</param>
  /// <param name="mayMutate">Whether interruption can leave uncertain effects.</param>
  private sealed class PendingOperation<T>(NfcOperationContext context, bool mayMutate) : PendingOperation(mayMutate)
    where T : notnull {
    /// <summary>Gets the committed result, never the native worker's completion task.</summary>
    internal TaskCompletionSource<NfcResult<T>> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    /// <inheritdoc />
    internal override bool IsCompleted => Completion.Task.IsCompleted;
    /// <inheritdoc />
    internal override void Interrupt(NfcError error) {
      if (ProgrammingFailure is { } exception) Completion.TrySetException(exception);
      else {
        var effects = Effects;
        if (effects.Verification is { State: NfcVerificationState.Unavailable, Error: null }) {
          effects = effects with { Verification = new(NfcVerificationState.Unavailable, error) };
        }
        Completion.TrySetResult(NfcResult<T>.Failure(context, error, effects));
      }
    }
  }
}

/// <summary>Commits compound-operation milestones under the same gate as cancellation and result commitment.</summary>
/// <param name="gate">The owning lease's commitment lock.</param>
/// <param name="interruption">Reads the committed lease or tag lifetime failure while the lock is held.</param>
internal sealed class NfcOperationProgress(object gate, Func<NfcError?> interruption) {
  /// <summary>Stores only facts known before the operation's final result commits.</summary>
  private NfcOperationEffects _effects = new();
  /// <summary>Gets an immutable snapshot of the strongest currently known effects.</summary>
  internal NfcOperationEffects Effects { get { lock (gate) return _effects; } }

  /// <summary>Rejects a later native phase after cancellation, invalidation or detected loss has committed.</summary>
  /// <exception cref="NfcConnectionException">The owning lease or tag lifetime has ended.</exception>
  internal void ThrowIfInterrupted() {
    lock (gate) {
      if (interruption() is { } error) throw new NfcConnectionException(error);
    }
  }

  /// <summary>Records uncertain mutation immediately before the native write, never during validation.</summary>
  /// <exception cref="NfcConnectionException">Interruption already prevents transmission.</exception>
  internal void BeginMutation() {
    lock (gate) {
      ThrowIfInterrupted();
      _effects = _effects with { Mutation = NfcMutationDisposition.OutcomeUnknown };
    }
  }

  /// <summary>Records native write success independently of later read-back or cleanup failures.</summary>
  internal void CompleteMutation() {
    lock (gate) _effects = _effects with { Mutation = NfcMutationDisposition.Completed };
  }

  /// <summary>Records that the tag explicitly refused a transmitted mutation, so no data reached the tag.</summary>
  internal void RejectMutation() {
    lock (gate) _effects = _effects with { Mutation = NfcMutationDisposition.NotAttempted };
  }

  /// <summary>Records the explicit verification policy and its independently established outcome.</summary>
  /// <param name="verification">The requested, matched, mismatched or unavailable read-back result.</param>
  internal void SetVerification(NfcVerification verification) {
    lock (gate) _effects = _effects with { Verification = verification };
  }
}
