using System.Collections.Immutable;

namespace Nementis.Maui.NFC.Tests;

/// <summary>
///   Verifies the provider-independent orchestration of the single-tap workflow against contract-only fakes, including
///   sessions that implement neither optional completion interface.
/// </summary>
public sealed class NfcScanOnceTests {
  /// <summary>A session without completion support receives the final text as a prompt update, then a plain stop.</summary>
  /// <param name="succeed">Whether the operation reports success or a typed failure.</param>
  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public async Task PromptSessionShowsFinalTextThenStops(bool succeed) {
    var session = new FakeSession { Prompt = new(Success: "Done", Failure: "Failed") };

    var result = await RunAsync(session, (tag, _) => Task.FromResult(succeed ? Ok(tag) : Rejected(tag)));

    Assert.Equal(succeed, result.IsSuccess);
    Assert.Equal([succeed ? "prompt:Done" : "prompt:Failed", "stop", "dispose"], session.Calls);
  }

  /// <summary>A session already ended by the operation is stopped without a final prompt update.</summary>
  [Fact]
  public async Task EndedPromptSessionIsStoppedWithoutPrompt() {
    var session = new FakeSession { Prompt = new(Success: "Done") };

    var result = await RunAsync(session, (tag, _) => {
      session.State = NfcSessionState.Invalidated;
      return Task.FromResult(Ok(tag));
    });

    Assert.True(result.IsSuccess, result.Error?.ReasonCode);
    Assert.Equal(["stop", "dispose"], session.Calls);
  }

  /// <summary>A completable session receives the outcome and its effective text instead of a separate prompt and stop.</summary>
  /// <param name="succeed">Whether the operation reports success or a typed failure.</param>
  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public async Task CompletableSessionReceivesOutcomeAndText(bool succeed) {
    var session = new CompletableSession { Prompt = new(Success: "Done", Failure: "Failed") };

    await RunAsync(session, (tag, _) => Task.FromResult(succeed ? Ok(tag) : Rejected(tag)));

    Assert.Equal([succeed ? "complete:Success:Done" : "complete:Failure:Failed", "dispose"], session.Calls);
    Assert.False(session.CloseToken.CanBeCanceled);
  }

  /// <summary>Missing or blank final texts complete the session without a message.</summary>
  [Fact]
  public async Task BlankFinalTextCompletesWithoutMessage() {
    var session = new CompletableSession { Prompt = new(Success: " ") };

    await RunAsync(session, (tag, _) => Task.FromResult(Ok(tag)));

    Assert.Equal(["complete:Success:", "dispose"], session.Calls);
  }

  /// <summary>A stop that cannot certify release turns a successful operation into its cleanup failure, keeping effects.</summary>
  /// <param name="withCleanupError">Whether the stop reports the failure as a cleanup error or only as its error.</param>
  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public async Task StopFailureBecomesCleanupErrorAndKeepsEffects(bool withCleanupError) {
    var cleanup = new NfcError(NfcErrorCode.ResourceFailure, "test.release.pending");
    var session = new FakeSession {
      StopResult = NfcResult.Failure(NfcOperationContext.Create(), cleanup,
        withCleanupError ? new(CleanupError: cleanup) : null)
    };

    var result = await RunAsync(session, (tag, _) => Task.FromResult(Ok(tag, Written)));

    Assert.False(result.IsSuccess);
    Assert.Same(cleanup, result.Error);
    Assert.Same(cleanup, result.Effects.CleanupError);
    Assert.Equal(Written.Mutation, result.Effects.Mutation);
    Assert.Same(Written.Verification, result.Effects.Verification);
    Assert.Equal(session.Id, result.Context.SessionId);
    Assert.Equal(["stop", "dispose"], session.Calls);
  }

  /// <summary>Disposal that cannot confirm release is reported as a stable cleanup error instead of an exception.</summary>
  [Fact]
  public async Task DisposalReleaseFailureBecomesStableCleanupError() {
    var session = new FakeSession { DisposeException = new IOException("NFC resource release failed.") };

    var result = await RunAsync(session, (tag, _) => Task.FromResult(Ok(tag)));

    Assert.Equal(NfcErrorCode.ResourceFailure, result.Error?.Code);
    Assert.Equal(NfcScanOnceExtensions.ReleaseFailedReasonCode, result.Error!.ReasonCode);
    Assert.Equal(NfcReasonCodes.ResourceFailure, result.Error.PortableReasonCode);
    Assert.Same(result.Error, result.Effects.CleanupError);
  }

  /// <summary>An operation failure keeps its own error and receives the session cleanup error only when it has none.</summary>
  /// <param name="ownCleanup">Whether the operation already reports a cleanup failure.</param>
  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public async Task OperationFailureKeepsItsErrorAndFirstCleanupCause(bool ownCleanup) {
    var sessionCleanup = new NfcError(NfcErrorCode.ResourceFailure, "test.session.cleanup");
    var operationCleanup = new NfcError(NfcErrorCode.ResourceFailure, "test.connection.cleanup");
    var failure = new NfcError(NfcErrorCode.IoFailure, "test.native.io");
    var session = new FakeSession { DisposeException = new IOException() };
    session.StopResult = NfcResult.Failure(NfcOperationContext.Create(session.Id), sessionCleanup, new(CleanupError: sessionCleanup));

    var result = await RunAsync(session, (tag, _) => Task.FromResult(NfcResult<bool>.Failure(Context(tag), failure,
      new(NfcMutationDisposition.OutcomeUnknown, CleanupError: ownCleanup ? operationCleanup : null))));

    Assert.Same(failure, result.Error);
    Assert.Equal(NfcMutationDisposition.OutcomeUnknown, result.Effects.Mutation);
    Assert.Same(ownCleanup ? operationCleanup : sessionCleanup, result.Effects.CleanupError);
  }

  /// <summary>An operation returning a null task or a null result is a programming error raised after closing the session.</summary>
  /// <param name="nullTask">Whether the operation returns a null task rather than a task with a null result.</param>
  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public async Task NullOperationOutcomeThrowsAfterClosing(bool nullTask) {
    var session = new CompletableSession { Prompt = new(Failure: "Failed") };

    await Assert.ThrowsAsync<InvalidOperationException>(() =>
      RunAsync(session, (_, _) => nullTask ? null! : Task.FromResult<NfcResult<bool>>(null!)));

    Assert.Equal(["complete:Failure:Failed", "dispose"], session.Calls);
  }

  /// <summary>A synchronous exception from the operation is rethrown unchanged after closing the session.</summary>
  [Fact]
  public async Task SynchronousOperationExceptionIsRethrownAfterClosing() {
    var session = new FakeSession();
    var failure = new FormatException("Application failure.");

    var thrown = await Assert.ThrowsAsync<FormatException>(() => RunAsync(session, (_, _) => throw failure));

    Assert.Same(failure, thrown);
    Assert.Equal(["stop", "dispose"], session.Calls);
  }

  /// <summary>A session the operation already disposed is tolerated and still reported through disposal.</summary>
  [Fact]
  public async Task SessionDisposedByOperationIsTolerated() {
    var session = new FakeSession { StopException = new ObjectDisposedException(nameof(FakeSession)) };

    var result = await RunAsync(session, (tag, _) => Task.FromResult(Ok(tag)));

    Assert.True(result.IsSuccess, result.Error?.ReasonCode);
    Assert.Equal(["stop", "dispose"], session.Calls);
  }

  /// <summary>The session ending before discovery returns its own failure, or a stable session-ended failure.</summary>
  /// <param name="withError">Whether the invalidation carries a failure.</param>
  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public async Task SessionEndBeforeDiscoveryReturnsItsFailure(bool withError) {
    var session = new FakeSession();
    var ended = new NfcError(NfcErrorCode.NotAvailable, "adapter.disabled");
    var operations = 0;
    var run = new FakeService(session).ScanOnceAsync(Policy, (tag, _) => {
      operations++;
      return Task.FromResult(Ok(tag));
    });

    session.End(withError ? ended : null);
    var result = await run.WaitAsync(NfcConformance.Timeout);

    if (withError) {
      Assert.Same(ended, result.Error);
    }
    else {
      Assert.Equal((NfcErrorCode.SessionEnded, NfcScanOnceExtensions.SessionEndedReasonCode),
        (result.Error!.Code, result.Error.ReasonCode));
      Assert.Equal(NfcReasonCodes.SessionRequired, result.Error.PortableReasonCode);
    }
    Assert.Equal(((Guid?)session.Id, (Guid?)null), (result.Context.SessionId, result.Context.TagId));
    Assert.Equal(0, operations);
    Assert.False(session.HasListeners);
  }

  /// <summary>A session that is already over when the workflow starts listening reports a session-ended failure.</summary>
  [Fact]
  public async Task AlreadyEndedSessionReturnsSessionEnded() {
    var session = new FakeSession { State = NfcSessionState.Stopped };

    var result = await new FakeService(session).ScanOnceAsync(Policy, (tag, _) => Task.FromResult(Ok(tag)))
      .WaitAsync(NfcConformance.Timeout);

    Assert.Equal(NfcScanOnceExtensions.SessionEndedReasonCode, result.Error?.ReasonCode);
    Assert.Equal(["stop", "dispose"], session.Calls);
  }

  /// <summary>Only the workflow deadline turns a cancelled start into a timeout; caller cancellation stays cancelled.</summary>
  /// <param name="deadline">Whether the deadline, rather than the caller, cancels the pending start.</param>
  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public async Task CancelledStartIsClassifiedByItsCause(bool deadline) {
    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var service = new FakeService(async (_, token) => {
      started.TrySetResult();
      await Task.Delay(Timeout.InfiniteTimeSpan, token).ContinueWith(_ => { }, TaskScheduler.Default);
      return NfcResult<INfcScanSession>.Failure(NfcOperationContext.Create(), new(NfcErrorCode.Cancelled, "operation.cancelled"));
    });
    using var cancellation = new CancellationTokenSource();

    var run = service.ScanOnceAsync(Policy, (tag, _) => Task.FromResult(Ok(tag)),
      deadline ? TimeSpan.FromMilliseconds(50) : Timeout.InfiniteTimeSpan, cancellation.Token);
    await started.Task.WaitAsync(NfcConformance.Timeout);
    if (!deadline) await cancellation.CancelAsync();
    var result = await run.WaitAsync(NfcConformance.Timeout);

    Assert.Equal(
      deadline ? (NfcErrorCode.Timeout, NfcScanOnceExtensions.TimeoutReasonCode) : (NfcErrorCode.Cancelled, "operation.cancelled"),
      (result.Error!.Code, result.Error.ReasonCode));
  }

  /// <summary>A cancelled operation result caused by the caller is preserved rather than reported as a timeout.</summary>
  [Fact]
  public async Task CallerCancelledOperationResultIsPreserved() {
    var session = new FakeSession();
    using var cancellation = new CancellationTokenSource();
    var cancelled = new NfcError(NfcErrorCode.Cancelled, "operation.cancelled");
    var run = new FakeService(session).ScanOnceAsync(Policy, async (tag, token) => {
      await cancellation.CancelAsync();
      Assert.True(token.IsCancellationRequested);
      return NfcResult<bool>.Failure(Context(tag), cancelled, new(NfcMutationDisposition.OutcomeUnknown));
    }, TimeSpan.FromMinutes(1), cancellation.Token);

    session.Discover();
    var result = await run.WaitAsync(NfcConformance.Timeout);

    Assert.Same(cancelled, result.Error);
    Assert.Equal(NfcMutationDisposition.OutcomeUnknown, result.Effects.Mutation);
  }

  /// <summary>Only the first discovery runs the operation; later discoveries are ignored.</summary>
  [Fact]
  public async Task OnlyFirstDiscoveryRunsOperation() {
    var session = new FakeSession();
    var operated = new List<INfcTag>();
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var run = new FakeService(session).ScanOnceAsync(Policy, async (tag, _) => {
      operated.Add(tag);
      await release.Task;
      return Ok(tag);
    });

    var first = session.Discover();
    session.Discover();
    release.SetResult();
    var result = await run.WaitAsync(NfcConformance.Timeout);
    session.Discover();

    Assert.True(result.IsSuccess, result.Error?.ReasonCode);
    Assert.Same(first, Assert.Single(operated));
    Assert.Equal(first.Id, result.Context.TagId);
  }

  /// <summary>Null arguments and timeouts that are neither positive nor infinite are rejected before starting.</summary>
  [Fact]
  public void InvalidArgumentsAreRejectedBeforeStarting() {
    var service = new FakeService(new FakeSession());
    Func<INfcTag, CancellationToken, Task<NfcResult<bool>>> operation = (tag, _) => Task.FromResult(Ok(tag));

    Assert.Throws<ArgumentNullException>("service", () => { _ = NfcScanOnceExtensions.ScanOnceAsync(null!, Policy, operation); });
    Assert.Throws<ArgumentNullException>("options", () => { _ = service.ScanOnceAsync(null!, operation); });
    Assert.Throws<ArgumentNullException>("operation", () => { _ = service.ScanOnceAsync<bool>(Policy, null!); });
    foreach (var timeout in new[] { TimeSpan.Zero, TimeSpan.FromMilliseconds(-2), TimeSpan.FromMilliseconds(int.MaxValue + 1d) }) {
      Assert.Throws<ArgumentOutOfRangeException>("timeout", () => { _ = service.ScanOnceAsync(Policy, operation, timeout); });
    }
    Assert.Equal(0, service.Starts);
  }

  /// <summary>Gets the policy requested by every fake workflow.</summary>
  private static NfcScanOptions Policy { get; } = new() { Mode = NfcDiscoveryMode.Tag };

  /// <summary>Gets committed, verified write effects that must survive cleanup failures.</summary>
  private static NfcOperationEffects Written { get; } = new(NfcMutationDisposition.Completed,
    new NfcVerification(NfcVerificationState.Matched, null));

  /// <summary>Runs a workflow on a fake session and delivers one discovery once the workflow listens.</summary>
  /// <param name="session">The fake session started by the workflow.</param>
  /// <param name="operation">The operation under test.</param>
  /// <returns>The workflow outcome.</returns>
  private static async Task<NfcResult<bool>> RunAsync(FakeSession session,
    Func<INfcTag, CancellationToken, Task<NfcResult<bool>>> operation) {
    var run = new FakeService(session).ScanOnceAsync(Policy, operation);
    session.Discover();
    return await run.WaitAsync(NfcConformance.Timeout);
  }

  /// <summary>Creates the operation context of a fake tag.</summary>
  /// <param name="tag">The discovered fake tag.</param>
  /// <returns>The context correlating the tag and its session.</returns>
  private static NfcOperationContext Context(INfcTag tag) => NfcOperationContext.Create(tag.SessionId, tag.Id);

  /// <summary>Creates a successful operation outcome.</summary>
  /// <param name="tag">The discovered fake tag.</param>
  /// <param name="effects">The operation effects.</param>
  /// <returns>A successful result.</returns>
  private static NfcResult<bool> Ok(INfcTag tag, NfcOperationEffects? effects = null) =>
    NfcResult<bool>.Success(Context(tag), true, effects);

  /// <summary>Creates a typed operation failure.</summary>
  /// <param name="tag">The discovered fake tag.</param>
  /// <returns>A failed result.</returns>
  private static NfcResult<bool> Rejected(INfcTag tag) =>
    NfcResult<bool>.Failure(Context(tag), new(NfcErrorCode.InvalidData, "test.rejected"));

  /// <summary>Starts a supplied fake session, or runs a supplied start function.</summary>
  private sealed class FakeService : INfcService {
    /// <summary>The start behavior.</summary>
    private readonly Func<NfcScanOptions, CancellationToken, Task<NfcResult<INfcScanSession>>> _start;

    /// <summary>Initializes a service whose start succeeds with <paramref name="session"/>.</summary>
    /// <param name="session">The fake session to return.</param>
    internal FakeService(FakeSession session) =>
      _start = (_, _) => Task.FromResult(NfcResult<INfcScanSession>.Success(NfcOperationContext.Create(session.Id), session));

    /// <summary>Initializes a service with a custom start behavior.</summary>
    /// <param name="start">The start behavior.</param>
    internal FakeService(Func<NfcScanOptions, CancellationToken, Task<NfcResult<INfcScanSession>>> start) => _start = start;

    /// <summary>Gets the number of start requests.</summary>
    internal int Starts { get; private set; }

    /// <inheritdoc />
    public NfcCapabilitySnapshot Capabilities => throw new NotSupportedException();

    /// <inheritdoc />
    public event EventHandler<NfcCapabilitiesChangedEventArgs>? CapabilitiesChanged { add { } remove { } }

    /// <inheritdoc />
    public Task<NfcResult<INfcScanSession>> StartSessionAsync(NfcScanOptions options, CancellationToken cancellationToken = default) {
      Starts++;
      return _start(options, cancellationToken);
    }
  }

  /// <summary>Records the workflow's calls on a session that implements only the prompt extension.</summary>
  private class FakeSession : INfcScanSession, INfcPromptSession {
    /// <summary>Gets the ordered calls made by the workflow.</summary>
    internal List<string> Calls { get; } = [];
    /// <summary>Gets or sets the effective prompt texts.</summary>
    internal NfcScanPrompt Prompt { get; init; } = new();
    /// <summary>Gets or sets the stop outcome.</summary>
    internal NfcResult? StopResult { get; set; }
    /// <summary>Gets or sets an exception thrown by stop.</summary>
    internal Exception? StopException { get; init; }
    /// <summary>Gets or sets an exception thrown by disposal.</summary>
    internal Exception? DisposeException { get; init; }
    /// <summary>Gets whether the workflow is still subscribed to discovery or invalidation.</summary>
    internal bool HasListeners => TagDiscovered is not null || Invalidated is not null;

    /// <inheritdoc />
    public Guid Id { get; } = Guid.NewGuid();
    /// <inheritdoc />
    public NfcSessionState State { get; set; } = NfcSessionState.Active;
    /// <inheritdoc />
    public NfcEffectiveScanOptions EffectiveOptions => new(Policy, NfcBackend.AndroidReaderMode, NfcFilterApplication.Native,
      false, false, ImmutableArray<string>.Empty) { Prompt = Prompt };

    /// <inheritdoc />
    public event EventHandler<NfcSessionStateChangedEventArgs>? StateChanged { add { } remove { } }
    /// <inheritdoc />
    public event EventHandler<NfcTagDiscoveredEventArgs>? TagDiscovered;
    /// <inheritdoc />
    public event EventHandler<NfcInvalidatedEventArgs>? Invalidated;
    /// <inheritdoc />
    public event EventHandler<NfcPromptUpdatedEventArgs>? PromptUpdated { add { } remove { } }

    /// <summary>Publishes one discovery of a new fake tag.</summary>
    /// <returns>The published tag.</returns>
    internal FakeTag Discover() {
      var tag = new FakeTag(Id);
      TagDiscovered?.Invoke(this, new(tag, NfcDiscoveryMode.Tag, ImmutableArray<NfcProtocol>.Empty));
      return tag;
    }

    /// <summary>Ends the session as the operating system would.</summary>
    /// <param name="error">The invalidation failure, or null.</param>
    internal void End(NfcError? error) {
      State = NfcSessionState.Invalidated;
      Invalidated?.Invoke(this, new(Id, null, NfcInvalidationReason.SystemEnded, error));
    }

    /// <inheritdoc />
    public Task<NfcResult> StopAsync(CancellationToken cancellationToken = default) {
      Calls.Add("stop");
      if (StopException is not null) throw StopException;
      return Task.FromResult(Stop());
    }

    /// <inheritdoc />
    public Task<NfcResult> UpdatePromptAsync(string message, CancellationToken cancellationToken = default) {
      Calls.Add($"prompt:{message}");
      return Task.FromResult(NfcResult.Success(NfcOperationContext.Create(Id)));
    }

    /// <inheritdoc />
    public Task<NfcResult<NfcEffectiveScanOptions>> ReconfigureAsync(NfcScanOptions options,
      CancellationToken cancellationToken = default) =>
      throw new NotSupportedException();

    /// <inheritdoc />
    public ValueTask DisposeAsync() {
      Calls.Add("dispose");
      return DisposeException is null ? ValueTask.CompletedTask : ValueTask.FromException(DisposeException);
    }

    /// <summary>Commits the configured stop outcome.</summary>
    /// <returns>The stop outcome.</returns>
    protected NfcResult Stop() {
      if (State == NfcSessionState.Active) State = NfcSessionState.Stopped;
      return StopResult ?? NfcResult.Success(NfcOperationContext.Create(Id));
    }
  }

  /// <summary>Records the workflow's calls on a session that also presents a final message while stopping.</summary>
  private sealed class CompletableSession : FakeSession, INfcCompletableSession {
    /// <summary>Gets the token passed to the final completion.</summary>
    internal CancellationToken CloseToken { get; private set; }

    /// <inheritdoc />
    public Task<NfcResult> CompleteAsync(NfcSessionOutcome outcome, string? message, CancellationToken cancellationToken = default) {
      Calls.Add($"complete:{outcome}:{message}");
      CloseToken = cancellationToken;
      return Task.FromResult(Stop());
    }
  }

  /// <summary>A contract-only tag handle without protocol views.</summary>
  /// <param name="sessionId">The owning fake session.</param>
  private sealed class FakeTag(Guid sessionId) : INfcTag {
    /// <inheritdoc />
    public Guid Id { get; } = Guid.NewGuid();
    /// <inheritdoc />
    public Guid SessionId { get; } = sessionId;
    /// <inheritdoc />
    public bool IsValid => true;
    /// <inheritdoc />
    public NfcTagSnapshot Snapshot => throw new NotSupportedException();
    /// <inheritdoc />
    public NfcCapabilitySnapshot Capabilities => throw new NotSupportedException();
    /// <inheritdoc />
    public event EventHandler<NfcInvalidatedEventArgs>? Invalidated { add { } remove { } }
    /// <inheritdoc />
    public TProtocol? GetProtocol<TProtocol>() where TProtocol : class, INfcTagProtocol => null;
  }
}
