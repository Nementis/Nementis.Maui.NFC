namespace Nementis.Maui.NFC.Tests;

// The single-tap workflow must produce the same observable outcome on every provider.
public abstract partial class NfcProviderConformanceTests<TFixture> {
  /// <summary>The single-tap workflow reads the first tag live, returns its value and leaves no session behind.</summary>
  /// <returns>Completion of the success assertions.</returns>
  [Fact]
  public async Task ScanOnceRunsOperationOnFirstTagAndClosesSession() {
    await using var fixture = new TFixture();
    INfcTag? operated = null;
    var run = fixture.Service.ScanOnceAsync(TagOptions, (tag, token) => {
      operated = tag;
      return tag.GetProtocol<INfcNdefTag>()!.ReadAsync(token);
    });
    var session = await NfcConformance.WaitForListenerAsync(fixture.Service);
    var tag = await fixture.DiscoverAsync(session);

    var result = await run.WaitAsync(NfcConformance.Timeout);
    await fixture.WhenIdleAsync();

    Assert.True(result.IsSuccess, result.Error?.ReasonCode);
    Assert.Same(tag, operated);
    Assert.Equal(NfcDataProvenance.Live, result.Value.Provenance);
    Assert.Equal(NfcConformance.InitialText, NfcConformance.Text(result.Value.Message));
    Assert.Equal(((Guid?)session.Id, (Guid?)tag.Id), (result.Context.SessionId, result.Context.TagId));
    Assert.Equal(NfcMutationDisposition.NotAttempted, result.Effects.Mutation);
    Assert.Null(result.Effects.CleanupError);
    Assert.Equal(NfcSessionState.Stopped, session.State);
    Assert.False(tag.IsValid);
    await AssertNextSessionStartsAsync(fixture);
  }

  /// <summary>Cancelling while waiting for a tag closes the session with a typed cancellation and no operation.</summary>
  /// <returns>Completion of the cancellation assertions.</returns>
  [Fact]
  public async Task ScanOnceCancelledWhileWaitingClosesSession() {
    await using var fixture = new TFixture();
    using var cancellation = new CancellationTokenSource();
    var operations = 0;
    var run = fixture.Service.ScanOnceAsync(TagOptions, (tag, token) => {
      Interlocked.Increment(ref operations);
      return tag.GetProtocol<INfcNdefTag>()!.ReadAsync(token);
    }, cancellation.Token);
    var session = await NfcConformance.WaitForListenerAsync(fixture.Service);

    await cancellation.CancelAsync();
    var result = await run.WaitAsync(NfcConformance.Timeout);
    await fixture.WhenIdleAsync();

    AssertError(result, NfcErrorCode.Cancelled, NfcScanOnceExtensions.CancelledReasonCode, NfcReasonCodes.Cancelled);
    Assert.Equal(((Guid?)session.Id, (Guid?)null), (result.Context.SessionId, result.Context.TagId));
    Assert.Equal(NfcMutationDisposition.NotAttempted, result.Effects.Mutation);
    Assert.Null(result.Effects.CleanupError);
    Assert.Equal(0, operations);
    Assert.Equal(NfcSessionState.Stopped, session.State);
    await AssertNextSessionStartsAsync(fixture);
  }

  /// <summary>A deadline elapsing while waiting for a tag closes the session with a typed timeout and no operation.</summary>
  /// <returns>Completion of the timeout assertions.</returns>
  [Fact]
  public async Task ScanOnceTimesOutWhileWaitingAndClosesSession() {
    await using var fixture = new TFixture();
    var operations = 0;

    var result = await fixture.Service.ScanOnceAsync(TagOptions, (tag, token) => {
      Interlocked.Increment(ref operations);
      return tag.GetProtocol<INfcNdefTag>()!.ReadAsync(token);
    }, TimeSpan.FromMilliseconds(500)).WaitAsync(NfcConformance.Timeout);
    await fixture.WhenIdleAsync();

    AssertError(result, NfcErrorCode.Timeout, NfcScanOnceExtensions.TimeoutReasonCode, NfcReasonCodes.Timeout);
    Assert.NotNull(result.Context.SessionId);
    Assert.Null(result.Context.TagId);
    Assert.Equal(NfcMutationDisposition.NotAttempted, result.Effects.Mutation);
    Assert.Null(result.Effects.CleanupError);
    Assert.Equal(0, operations);
    await AssertNextSessionStartsAsync(fixture);
  }

  /// <summary>
  ///   Cancelling an in-flight write ends the workflow with an uncertain mutation and a closed session, whichever
  ///   cancellation mechanism the provider declares.
  /// </summary>
  /// <returns>Completion of the in-flight cancellation assertions.</returns>
  [Fact]
  public async Task ScanOnceCancelledDuringOperationReportsUncertainWriteAndClosesSession() {
    await using var fixture = new TFixture();
    using var cancellation = new CancellationTokenSource();
    var (run, blocked) = StartBlockedWrite(fixture, Timeout.InfiniteTimeSpan, cancellation.Token);
    var session = await NfcConformance.WaitForListenerAsync(fixture.Service);
    var discovered = fixture.DiscoverAsync(session);
    await (await blocked.Task.WaitAsync(NfcConformance.Timeout)).WaitAsync(NfcConformance.Timeout);

    await cancellation.CancelAsync();
    var result = await run.WaitAsync(NfcConformance.Timeout);
    var tag = await discovered.WaitAsync(NfcConformance.Timeout);
    await fixture.WhenIdleAsync();

    Assert.Equal(NfcErrorCode.Cancelled, result.Error?.Code);
    Assert.Equal(NfcReasonCodes.Cancelled, result.Error!.PortableReasonCode);
    AssertClosedAfterUncertainWrite(result, session, tag);
    await AssertNextSessionStartsAsync(fixture);
  }

  /// <summary>A deadline elapsing during an in-flight write is reported as a timeout with an uncertain mutation.</summary>
  /// <returns>Completion of the in-flight timeout assertions.</returns>
  [Fact]
  public async Task ScanOnceTimesOutDuringOperationWithUncertainWrite() {
    await using var fixture = new TFixture();
    var (run, blocked) = StartBlockedWrite(fixture, TimeSpan.FromSeconds(3), CancellationToken.None);
    var session = await NfcConformance.WaitForListenerAsync(fixture.Service);
    var discovered = fixture.DiscoverAsync(session);
    await (await blocked.Task.WaitAsync(NfcConformance.Timeout)).WaitAsync(NfcConformance.Timeout);

    var result = await run.WaitAsync(NfcConformance.Timeout);
    var tag = await discovered.WaitAsync(NfcConformance.Timeout);
    await fixture.WhenIdleAsync();

    AssertError(result, NfcErrorCode.Timeout, NfcScanOnceExtensions.TimeoutReasonCode, NfcReasonCodes.Timeout);
    AssertClosedAfterUncertainWrite(result, session, tag);
    await AssertNextSessionStartsAsync(fixture);
  }

  /// <summary>An exception thrown by the operation is rethrown unchanged only after the session has been closed.</summary>
  /// <returns>Completion of the exception assertions.</returns>
  [Fact]
  public async Task ScanOnceRethrowsOperationExceptionAfterClosingSession() {
    await using var fixture = new TFixture();
    var failure = new InvalidOperationException("Application failure after a live read.");
    var run = fixture.Service.ScanOnceAsync<bool>(TagOptions, async (tag, token) => {
      var read = await tag.GetProtocol<INfcNdefTag>()!.ReadAsync(token);
      Assert.True(read.IsSuccess, read.Error?.ReasonCode);
      throw failure;
    });
    var session = await NfcConformance.WaitForListenerAsync(fixture.Service);
    var tag = await fixture.DiscoverAsync(session);

    var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => run.WaitAsync(NfcConformance.Timeout));
    await fixture.WhenIdleAsync();

    Assert.Same(failure, thrown);
    Assert.Equal(NfcSessionState.Stopped, session.State);
    Assert.False(tag.IsValid);
    await AssertNextSessionStartsAsync(fixture);
  }

  /// <summary>
  ///   A release failure after a verified write fails the workflow with that cleanup error, keeps the committed write
  ///   effects and leaves the resource quarantined.
  /// </summary>
  /// <returns>Completion of the cleanup assertions.</returns>
  [Fact]
  public async Task ScanOnceReportsCleanupFailureWithoutLosingWriteEffects() {
    await using var fixture = new TFixture();
    var run = fixture.Service.ScanOnceAsync(TagOptions, async (tag, token) => {
      var write = await tag.GetProtocol<INfcNdefTag>()!.WriteAsync(NfcConformance.Message("Committed"), new(true), token);
      fixture.FailCleanup();
      return NfcConformance.Written(write);
    });
    var session = await NfcConformance.WaitForListenerAsync(fixture.Service);
    var tag = await fixture.DiscoverAsync(session);

    var result = await run.WaitAsync(CleanupTimeout);
    await fixture.WhenIdleAsync();

    Assert.False(result.IsSuccess);
    Assert.Equal(NfcErrorCode.ResourceFailure, result.Error?.Code);
    Assert.Same(result.Error, result.Effects.CleanupError);
    Assert.Equal(NfcMutationDisposition.Completed, result.Effects.Mutation);
    Assert.Equal(NfcVerificationState.Matched, result.Effects.Verification?.State);
    Assert.Equal(((Guid?)session.Id, (Guid?)tag.Id), (result.Context.SessionId, result.Context.TagId));
    Assert.False(tag.IsValid);
    var next = await fixture.Service.StartSessionAsync(TagOptions).WaitAsync(CleanupTimeout);
    Assert.Equal(NfcErrorCode.ResourceFailure, next.Error?.Code);
  }

  /// <summary>A failed start is returned as is, without running the operation or touching the session that owns NFC.</summary>
  /// <returns>Completion of the start-failure assertions.</returns>
  [Fact]
  public async Task ScanOnceReturnsStartFailureWithoutRunningOperation() {
    await using var fixture = new TFixture();
    var existing = await fixture.StartAsync();
    var operations = 0;

    var result = await fixture.Service.ScanOnceAsync(TagOptions, (tag, token) => {
      Interlocked.Increment(ref operations);
      return tag.GetProtocol<INfcNdefTag>()!.ReadAsync(token);
    }).WaitAsync(NfcConformance.Timeout);
    await fixture.WhenIdleAsync();

    Assert.Equal(NfcErrorCode.Busy, result.Error?.Code);
    Assert.Equal(NfcMutationDisposition.NotAttempted, result.Effects.Mutation);
    Assert.Null(result.Effects.CleanupError);
    Assert.Equal(0, operations);
    Assert.Equal(NfcSessionState.Active, existing.State);
    var tag = await fixture.DiscoverAsync(existing);
    Assert.True(tag.IsValid);
  }

  /// <summary>An already cancelled workflow returns a typed cancellation without running the operation.</summary>
  /// <returns>Completion of the pre-cancellation assertions.</returns>
  [Fact]
  public async Task ScanOncePreCancelledReturnsCancelledWithoutOperation() {
    await using var fixture = new TFixture();
    using var cancellation = new CancellationTokenSource();
    await cancellation.CancelAsync();
    var operations = 0;

    var result = await fixture.Service.ScanOnceAsync(TagOptions, (tag, token) => {
      Interlocked.Increment(ref operations);
      return tag.GetProtocol<INfcNdefTag>()!.ReadAsync(token);
    }, cancellation.Token).WaitAsync(NfcConformance.Timeout);
    await fixture.WhenIdleAsync();

    Assert.Equal(NfcErrorCode.Cancelled, result.Error?.Code);
    Assert.Equal(NfcReasonCodes.Cancelled, result.Error!.PortableReasonCode);
    Assert.Equal(NfcMutationDisposition.NotAttempted, result.Effects.Mutation);
    Assert.Equal(0, operations);
    await AssertNextSessionStartsAsync(fixture);
  }

  /// <summary>The application's final text for the workflow outcome is committed through the prompt notification.</summary>
  /// <param name="succeed">Whether the operation reports success or a typed failure.</param>
  /// <returns>Completion of the final-prompt assertions.</returns>
  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public async Task ScanOncePresentsFinalPromptForOutcome(bool succeed) {
    await using var fixture = new TFixture();
    var options = TagOptions with { Prompt = new(Success: "Done", Failure: "Failed") };
    var run = fixture.Service.ScanOnceAsync(options, async (tag, token) => {
      var read = await tag.GetProtocol<INfcNdefTag>()!.ReadAsync(token);
      return succeed ? read : NfcResult<NfcNdefData>.Failure(read.Context, new(NfcErrorCode.InvalidData, "test.rejected"), read.Effects);
    });
    var session = await NfcConformance.WaitForListenerAsync(fixture.Service);
    var prompts = new List<string>();
    Assert.IsType<INfcPromptSession>(session, exactMatch: false).PromptUpdated += (_, args) => {
      Assert.Equal(session.Id, args.SessionId);
      lock (prompts) prompts.Add(args.Message);
    };
    await fixture.DiscoverAsync(session);

    var result = await run.WaitAsync(NfcConformance.Timeout);
    await fixture.WhenIdleAsync();

    Assert.Equal(succeed, result.IsSuccess);
    Assert.Equal(succeed ? "Done" : "Failed", Assert.Single(prompts));
    Assert.Equal(NfcSessionState.Stopped, session.State);
  }

  /// <summary>Gets the single-tag policy used by every single-tap scenario.</summary>
  private static NfcScanOptions TagOptions { get; } = new() { Mode = NfcDiscoveryMode.Tag };

  /// <summary>Gets the bound for workflows whose release must first exhaust a provider cleanup timeout.</summary>
  private static TimeSpan CleanupTimeout { get; } = TimeSpan.FromSeconds(30);

  /// <summary>Starts a workflow whose operation blocks its NDEF write until the workflow is cancelled.</summary>
  /// <param name="fixture">The provider fixture.</param>
  /// <param name="timeout">The workflow deadline.</param>
  /// <param name="cancellationToken">The caller cancellation.</param>
  /// <returns>The pending workflow and a source yielding the native admission of the blocked write.</returns>
  private static (Task<NfcResult<bool>> Run, TaskCompletionSource<Task> Blocked) StartBlockedWrite(
    TFixture fixture, TimeSpan timeout, CancellationToken cancellationToken) {
    var blocked = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
    var run = fixture.Service.ScanOnceAsync(TagOptions, async (tag, token) => {
      var admitted = fixture.BlockNextWrite();
      var write = tag.GetProtocol<INfcNdefTag>()!.WriteAsync(NfcConformance.Message("Interrupted"), new(), token);
      blocked.TrySetResult(admitted);
      return NfcConformance.Written(await write);
    }, timeout, cancellationToken);
    return (run, blocked);
  }

  /// <summary>Asserts a typed workflow failure and its portable mapping.</summary>
  /// <param name="result">The workflow outcome.</param>
  /// <param name="code">The expected portable category.</param>
  /// <param name="reasonCode">The expected stable reason code.</param>
  /// <param name="portableReasonCode">The expected portable reason code.</param>
  private static void AssertError<T>(NfcResult<T> result, NfcErrorCode code, string reasonCode, string portableReasonCode)
    where T : notnull {
    Assert.False(result.IsSuccess);
    Assert.Equal((code, reasonCode), (result.Error!.Code, result.Error.ReasonCode));
    Assert.Equal(portableReasonCode, result.Error.PortableReasonCode);
  }

  /// <summary>Asserts that an interrupted write is reported as uncertain and that the workflow ended its session.</summary>
  /// <param name="result">The workflow outcome.</param>
  /// <param name="session">The session owned by the workflow.</param>
  /// <param name="tag">The tag the workflow operated on.</param>
  private static void AssertClosedAfterUncertainWrite(NfcResult<bool> result, INfcScanSession session, INfcTag tag) {
    Assert.Equal(NfcMutationDisposition.OutcomeUnknown, result.Effects.Mutation);
    Assert.Null(result.Effects.CleanupError);
    Assert.Equal(((Guid?)session.Id, (Guid?)tag.Id), (result.Context.SessionId, result.Context.TagId));
    Assert.False(tag.IsValid);
    Assert.Contains(session.State, new[] { NfcSessionState.Stopped, NfcSessionState.Invalidated });
  }

  /// <summary>Asserts that the workflow released NFC, so a later owner can start immediately.</summary>
  /// <param name="fixture">The provider fixture.</param>
  /// <returns>Completion of the restart assertion.</returns>
  private static async Task AssertNextSessionStartsAsync(TFixture fixture) {
    var next = await fixture.Service.StartSessionAsync(TagOptions).WaitAsync(NfcConformance.Timeout);
    Assert.True(next.IsSuccess, next.Error?.ReasonCode);
    await next.Value.DisposeAsync();
  }
}
