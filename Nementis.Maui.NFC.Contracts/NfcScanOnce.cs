namespace Nementis.Maui.NFC;

/// <summary>
///   Runs the most common NFC workflow, "start a session → wait for one tag → run an operation → close the session",
///   with the same observable outcome on every provider. The helper is built only on the portable contracts.
/// </summary>
/// <remarks>
///   <para>
///     Use
///     <see cref="ScanOnceAsync{T}(INfcService, NfcScanOptions, Func{INfcTag, CancellationToken, Task{NfcResult{T}}}, CancellationToken)"/>
///     when one tap performs one unit of work, such as reading or writing a tag. Use
///     <see cref="INfcService.StartSessionAsync"/> directly for multi-tag, long-running or reconfigured flows, to react to
///     <see cref="INfcScanSession.Invalidated"/> while idle, or to update the prompt between steps; the session API remains
///     the complete contract and the helper does not replace it.
///   </para>
///   <para>
///     Cancellation and the timeout end the whole workflow on every platform. On iOS cancelling an operation already
///     invalidates the session; on Android it only closes the connection, so the helper then stops the session itself.
///     Either way the application observes one typed <see cref="NfcErrorCode.Cancelled"/> or
///     <see cref="NfcErrorCode.Timeout"/> result and a closed session.
///   </para>
/// </remarks>
public static class NfcScanOnceExtensions {
  /// <summary>The reason code reported when the workflow deadline elapses; it maps to <see cref="NfcReasonCodes.Timeout"/>.</summary>
  public const string TimeoutReasonCode = "scanOnce.timeout";
  /// <summary>
  ///   The reason code reported when the caller cancels before a tag is discovered; it maps to
  ///   <see cref="NfcReasonCodes.Cancelled"/>.
  /// </summary>
  public const string CancelledReasonCode = "scanOnce.cancelled";
  /// <summary>
  ///   The reason code reported when the session ends before a tag is discovered without a more specific failure; it
  ///   maps to the portable session-ended reason.
  /// </summary>
  public const string SessionEndedReasonCode = "scanOnce.session.ended";
  /// <summary>
  ///   The cleanup reason code reported when disposing the session cannot confirm resource release; it maps to
  ///   <see cref="NfcReasonCodes.ResourceFailure"/>.
  /// </summary>
  public const string ReleaseFailedReasonCode = "scanOnce.release.failed";

  /// <summary>
  ///   Starts a session, runs <paramref name="operation"/> on the first discovered tag and always closes the session,
  ///   without a workflow deadline.
  /// </summary>
  /// <typeparam name="T">The non-null value produced by a successful operation.</typeparam>
  /// <param name="service">The NFC service starting the owned session.</param>
  /// <param name="options">The discovery policy; its <see cref="NfcScanOptions.Prompt"/> supplies the final texts.</param>
  /// <param name="operation">
  ///   The work performed on the discovered tag. It receives a token that is cancelled when the caller cancels, and it
  ///   should pass that token to every tag operation.
  /// </param>
  /// <param name="cancellationToken">Ends the whole workflow, including a pending start or an operation in progress.</param>
  /// <returns>
  ///   The operation result with its effects, a typed failure if no tag was processed, or a failure carrying the
  ///   session cleanup error in <see cref="NfcOperationEffects.CleanupError"/>.
  /// </returns>
  /// <exception cref="ArgumentNullException">
  ///   The <paramref name="service"/>, <paramref name="options"/> or <paramref name="operation"/> is null.
  /// </exception>
  /// <exception cref="ArgumentException">The requested policy contains invalid or contradictory argument values.</exception>
  /// <exception cref="ObjectDisposedException">The managed service has already been disposed.</exception>
  /// <exception cref="InvalidOperationException">The operation returned a null task or a null result.</exception>
  /// <remarks>
  ///   See
  ///   <see
  ///   cref="ScanOnceAsync{T}(INfcService,NfcScanOptions,Func{INfcTag,CancellationToken,Task{NfcResult{T}}},TimeSpan,CancellationToken)"/>
  ///   for the complete behavior. Any exception thrown by <paramref name="operation"/> is rethrown unchanged after the
  ///   session has been closed.
  /// </remarks>
  public static Task<NfcResult<T>> ScanOnceAsync<T>(
    this INfcService service, NfcScanOptions options,
    Func<INfcTag, CancellationToken, Task<NfcResult<T>>> operation,
    CancellationToken cancellationToken = default) where T : notnull =>
    service.ScanOnceAsync(options, operation, Timeout.InfiniteTimeSpan, cancellationToken);

  /// <summary>
  ///   Starts a session, runs <paramref name="operation"/> on the first discovered tag and always closes the session,
  ///   ending the whole workflow with <see cref="NfcErrorCode.Timeout"/> when <paramref name="timeout"/> elapses.
  /// </summary>
  /// <typeparam name="T">The non-null value produced by a successful operation.</typeparam>
  /// <param name="service">The NFC service starting the owned session.</param>
  /// <param name="options">The discovery policy; its <see cref="NfcScanOptions.Prompt"/> supplies the final texts.</param>
  /// <param name="operation">
  ///   The work performed on the discovered tag. It receives a token that is cancelled when the caller cancels or the
  ///   deadline elapses, and it should pass that token to every tag operation.
  /// </param>
  /// <param name="timeout">
  ///   The positive deadline for the whole workflow, including start, waiting and the operation, or
  ///   <see cref="Timeout.InfiniteTimeSpan"/> for none.
  /// </param>
  /// <param name="cancellationToken">Ends the whole workflow, including a pending start or an operation in progress.</param>
  /// <returns>
  ///   The operation result with its effects, a typed failure if no tag was processed, or a failure carrying the
  ///   session cleanup error in <see cref="NfcOperationEffects.CleanupError"/>.
  /// </returns>
  /// <exception cref="ArgumentNullException">
  ///   The <paramref name="service"/>, <paramref name="options"/> or <paramref name="operation"/> is null.
  /// </exception>
  /// <exception cref="ArgumentOutOfRangeException">
  ///   The <paramref name="timeout"/> is neither positive nor infinite, or exceeds <see cref="int.MaxValue"/> milliseconds.
  /// </exception>
  /// <exception cref="ArgumentException">The requested policy contains invalid or contradictory argument values.</exception>
  /// <exception cref="ObjectDisposedException">The managed service has already been disposed.</exception>
  /// <exception cref="InvalidOperationException">The operation returned a null task or a null result.</exception>
  /// <remarks>
  ///   <list type="bullet">
  ///     <item>
  ///       The first tag accepted by the session's options is used; later discoveries follow the provider's policy and
  ///       never start a second operation. If the session ends before a tag arrives, its failure is returned.
  ///     </item>
  ///     <item>
  ///       Connections and views obtained by the operation remain usable until it completes; the session is stopped
  ///       and disposed only afterwards, including when the operation throws. Exceptions, including
  ///       <see cref="OperationCanceledException"/>, are rethrown unchanged after the session has been closed.
  ///     </item>
  ///     <item>
  ///       A cancelled operation result after the deadline is reported as <see cref="NfcErrorCode.Timeout"/> with
  ///       <see cref="TimeoutReasonCode"/>, keeping its context and effects; a result the operation completed despite
  ///       cancellation is preserved.
  ///     </item>
  ///     <item>
  ///       When the session implements <see cref="INfcCompletableSession"/>, it closes with
  ///       <see cref="NfcScanPrompt.Success"/> or <see cref="NfcScanPrompt.Failure"/> from its effective prompt: iOS shows
  ///       the text on the system sheet, with error styling for a failure. Android has no system sheet: the text is
  ///       raised through <see cref="INfcPromptSession.PromptUpdated"/> just before the session stops, and the host
  ///       renders it or its own completion UI from the returned result. Without completion support, the text is sent
  ///       with <see cref="INfcPromptSession.UpdatePromptAsync"/> before a plain stop. Blank texts are not shown.
  ///     </item>
  ///     <item>
  ///       The operation's mutation and verification effects are always preserved. A session cleanup failure is added as
  ///       <see cref="NfcOperationEffects.CleanupError"/>; because a successful result cannot carry a cleanup failure,
  ///       an otherwise successful operation is then reported as that cleanup failure. An operation that already reports
  ///       its own cleanup failure keeps it as the first cause.
  ///     </item>
  ///     <item>
  ///       The operation runs on the caller's synchronization context, if any, like inline application code.
  ///     </item>
  ///   </list>
  ///   On iOS, disposing an ISO 7816 connection inside the operation ends the native session immediately, so the final
  ///   text cannot be shown. As with <see cref="INfcService.StartSessionAsync"/>, a tag presented in the instant between
  ///   the start completing and the helper subscribing to discovery is not observed; physical taps arrive later.
  /// </remarks>
  public static Task<NfcResult<T>> ScanOnceAsync<T>(
    this INfcService service, NfcScanOptions options,
    Func<INfcTag, CancellationToken, Task<NfcResult<T>>> operation,
    TimeSpan timeout, CancellationToken cancellationToken = default) where T : notnull {
    ArgumentNullException.ThrowIfNull(service);
    ArgumentNullException.ThrowIfNull(options);
    ArgumentNullException.ThrowIfNull(operation);
    if (timeout != Timeout.InfiniteTimeSpan
        && (timeout <= TimeSpan.Zero || timeout.TotalMilliseconds > int.MaxValue)) {
      throw new ArgumentOutOfRangeException(nameof(timeout), timeout,
        "The timeout must be positive and at most int.MaxValue milliseconds, or Timeout.InfiniteTimeSpan.");
    }

    return RunAsync(service, options, operation, timeout, cancellationToken);
  }

  /// <summary>Owns the deadline and the session for one workflow, closing the session on every path.</summary>
  /// <typeparam name="T">The non-null value produced by a successful operation.</typeparam>
  /// <param name="service">The validated NFC service.</param>
  /// <param name="options">The validated discovery policy.</param>
  /// <param name="operation">The validated operation.</param>
  /// <param name="timeout">The validated workflow deadline.</param>
  /// <param name="cancellationToken">The caller's cancellation.</param>
  /// <returns>The workflow outcome, including any cleanup failure.</returns>
  private static async Task<NfcResult<T>> RunAsync<T>(
    INfcService service, NfcScanOptions options, Func<INfcTag, CancellationToken, Task<NfcResult<T>>> operation,
    TimeSpan timeout, CancellationToken cancellationToken) where T : notnull {
    using var deadline = new CancellationTokenSource();
    using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
    if (timeout != Timeout.InfiniteTimeSpan) deadline.CancelAfter(timeout);
    var workflow = new Workflow(deadline.Token, cancellationToken, linked.Token);

    var started = await service.StartSessionAsync(options, workflow.Token);
    if (!started.IsSuccess) {
      return NfcResult<T>.Failure(started.Context, workflow.Classify(started.Error!), started.Effects);
    }

    var session = started.Value;
    NfcResult<T> result;
    try {
      result = await RunSessionAsync(session, operation, workflow);
    }
    catch {
      await CloseAsync(session, NfcSessionOutcome.Failure);
      throw;
    }

    var cleanup = await CloseAsync(session, result.IsSuccess ? NfcSessionOutcome.Success : NfcSessionOutcome.Failure);
    return cleanup is null ? result : WithCleanup(result, cleanup);
  }

  /// <summary>Waits for the first discovered tag, then runs the operation while the session is still owned.</summary>
  /// <typeparam name="T">The non-null value produced by a successful operation.</typeparam>
  /// <param name="session">The active session owned by the workflow.</param>
  /// <param name="operation">The work performed on the discovered tag.</param>
  /// <param name="workflow">The workflow cancellation state.</param>
  /// <returns>The operation result, or the failure that prevented a tag from being processed.</returns>
  /// <exception cref="InvalidOperationException">The operation returned a null task or a null result.</exception>
  private static async Task<NfcResult<T>> RunSessionAsync<T>(
    INfcScanSession session, Func<INfcTag, CancellationToken, Task<NfcResult<T>>> operation, Workflow workflow)
    where T : notnull {
    var waiting = new TaskCompletionSource<(INfcTag? Tag, NfcError? Error)>(
      TaskCreationOptions.RunContinuationsAsynchronously);
    EventHandler<NfcTagDiscoveredEventArgs> discovered = (_, args) => waiting.TrySetResult((args.Tag, null));
    EventHandler<NfcInvalidatedEventArgs> ended = (_, args) =>
      waiting.TrySetResult((null, args.Error ?? new(NfcErrorCode.SessionEnded, SessionEndedReasonCode)));
    session.TagDiscovered += discovered;
    session.Invalidated += ended;
    (INfcTag? Tag, NfcError? Error) first;
    try {
      using var registration = workflow.Token.Register(() =>
        waiting.TrySetResult((null, new(NfcErrorCode.Cancelled, CancelledReasonCode))));
      if (session.State is NfcSessionState.Stopped or NfcSessionState.Invalidated) {
        waiting.TrySetResult((null, new(NfcErrorCode.SessionEnded, SessionEndedReasonCode)));
      }

      first = await waiting.Task;
    }
    finally {
      session.TagDiscovered -= discovered;
      session.Invalidated -= ended;
    }

    if (first.Tag is not { } tag) {
      return NfcResult<T>.Failure(NfcOperationContext.Create(session.Id), workflow.Classify(first.Error!));
    }

    var pending = operation(tag, workflow.Token)
      ?? throw new InvalidOperationException("The single-tap operation returned a null task.");
    var result = await pending
      ?? throw new InvalidOperationException("The single-tap operation returned a null result.");
    return result.Error is { Code: NfcErrorCode.Cancelled } && workflow.TimedOut
      ? NfcResult<T>.Failure(result.Context, workflow.Classify(result.Error), result.Effects)
      : result;
  }

  /// <summary>
  ///   Stops the session with its final text, then disposes it, converting every release failure into a cleanup error
  ///   instead of an exception so the operation's own outcome or exception is never hidden.
  /// </summary>
  /// <param name="session">The session owned by the workflow.</param>
  /// <param name="outcome">The workflow outcome selecting the final text and its styling.</param>
  /// <returns>The cleanup failure, or null when release was confirmed.</returns>
  private static async Task<NfcError?> CloseAsync(INfcScanSession session, NfcSessionOutcome outcome) {
    NfcError? cleanup = null;
    try {
      var prompt = session.EffectiveOptions.Prompt;
      var message = outcome == NfcSessionOutcome.Success ? prompt.Success : prompt.Failure;
      if (string.IsNullOrWhiteSpace(message)) message = null;
      NfcResult stopped;
      if (session is INfcCompletableSession completable) {
        stopped = await completable.CompleteAsync(outcome, message, CancellationToken.None);
      }
      else {
        if (message is not null && session is INfcPromptSession prompting && session.State == NfcSessionState.Active) {
          // Best effort: a prompt that cannot be shown never prevents the stop.
          _ = await prompting.UpdatePromptAsync(message, CancellationToken.None);
        }

        stopped = await session.StopAsync(CancellationToken.None);
      }

      if (!stopped.IsSuccess) cleanup = stopped.Effects.CleanupError ?? stopped.Error;
    }
    catch (ObjectDisposedException) {
      // The operation disposed the session itself; disposal below reports any unconfirmed release.
    }

    try {
      await session.DisposeAsync();
    }
    catch (IOException) {
      cleanup ??= new(NfcErrorCode.ResourceFailure, ReleaseFailedReasonCode);
    }
    catch (ObjectDisposedException) {
      // The owning service has already been disposed together with its sessions.
    }

    return cleanup;
  }

  /// <summary>Adds a session cleanup failure without discarding the operation's effects or its own failure.</summary>
  /// <typeparam name="T">The non-null value produced by a successful operation.</typeparam>
  /// <param name="result">The operation outcome.</param>
  /// <param name="cleanup">The session cleanup failure.</param>
  /// <returns>A failed result carrying <paramref name="cleanup"/> as its cleanup error.</returns>
  private static NfcResult<T> WithCleanup<T>(NfcResult<T> result, NfcError cleanup) where T : notnull {
    if (result.IsSuccess) {
      return NfcResult<T>.Failure(result.Context, cleanup, result.Effects with { CleanupError = cleanup });
    }

    return result.Effects.CleanupError is null
      ? NfcResult<T>.Failure(result.Context, result.Error!, result.Effects with { CleanupError = cleanup })
      : result;
  }

  /// <summary>Distinguishes the workflow deadline from caller cancellation for one workflow.</summary>
  /// <param name="deadline">The token cancelled when the workflow timeout elapses.</param>
  /// <param name="caller">The caller's own cancellation.</param>
  /// <param name="token">The combined token passed to the session start and the operation.</param>
  private sealed class Workflow(CancellationToken deadline, CancellationToken caller, CancellationToken token) {
    /// <summary>Gets the combined token that ends the whole workflow.</summary>
    internal CancellationToken Token { get; } = token;
    /// <summary>Gets whether the deadline, not the caller, ended the workflow.</summary>
    internal bool TimedOut => deadline.IsCancellationRequested && !caller.IsCancellationRequested;

    /// <summary>Reports a cancellation caused by the deadline as a timeout and keeps every other failure.</summary>
    /// <param name="error">The committed failure.</param>
    /// <returns>A timeout failure, or <paramref name="error"/> unchanged.</returns>
    internal NfcError Classify(NfcError error) =>
      error.Code == NfcErrorCode.Cancelled && TimedOut ? new(NfcErrorCode.Timeout, TimeoutReasonCode) : error;
  }
}
