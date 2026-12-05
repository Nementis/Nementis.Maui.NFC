namespace Nementis.Maui.NFC.Tests;

/// <summary>
///   Verifies how the production iOS provider closes its system sheet with the final Success or Failure text, both for
///   the single-tap workflow and for an explicit <see cref="INfcCompletableSession.CompleteAsync"/>.
/// </summary>
public sealed class IosSessionCompletionTests {
  /// <summary>A successful workflow shows the Success text on the sheet and invalidates it without error styling.</summary>
  /// <returns>Completion of the success-styling assertions.</returns>
  [Fact]
  public async Task SuccessfulWorkflowClosesSheetWithSuccessText() {
    await using var host = new IosBaselineTests.Host();
    var run = host.Service.ScanOnceAsync(Options(FinalTexts), (tag, token) => tag.GetProtocol<INfcNdefTag>()!.ReadAsync(token));
    var session = await NfcConformance.WaitForListenerAsync(host.Service);
    var reader = host.Api.Last;
    await host.DiscoverAsync(session);

    var result = await run.WaitAsync(NfcConformance.Timeout);
    await host.Service.WhenIdleAsync();

    Assert.True(result.IsSuccess, result.Error?.ReasonCode);
    Assert.Equal("Done", reader.AlertMessages[^1]);
    Assert.Empty(reader.ErrorInvalidations);
    Assert.Equal(1, reader.Invalidations);
  }

  /// <summary>A failed operation closes the sheet through the error-styled invalidation carrying the Failure text.</summary>
  /// <returns>Completion of the failure-styling assertions.</returns>
  [Fact]
  public async Task FailedWorkflowClosesSheetWithErrorStyledText() {
    await using var host = new IosBaselineTests.Host();
    var run = host.Service.ScanOnceAsync(Options(FinalTexts), async (tag, token) => {
      var read = await tag.GetProtocol<INfcNdefTag>()!.ReadAsync(token);
      return NfcResult<NfcNdefData>.Failure(read.Context, new(NfcErrorCode.InvalidData, "test.rejected"), read.Effects);
    });
    var session = await NfcConformance.WaitForListenerAsync(host.Service);
    var reader = host.Api.Last;
    await host.DiscoverAsync(session);

    var result = await run.WaitAsync(NfcConformance.Timeout);
    await host.Service.WhenIdleAsync();

    Assert.Equal("test.rejected", result.Error?.ReasonCode);
    Assert.Equal(["Failed"], reader.ErrorInvalidations);
    Assert.DoesNotContain("Failed", reader.AlertMessages);
    Assert.Equal(1, reader.Invalidations);
  }

  /// <summary>Cancelling while the sheet waits for a tag also closes it with the error-styled Failure text.</summary>
  /// <returns>Completion of the cancelled-wait assertions.</returns>
  [Fact]
  public async Task CancelledWaitClosesSheetWithErrorStyledText() {
    await using var host = new IosBaselineTests.Host();
    using var cancellation = new CancellationTokenSource();
    var run = host.Service.ScanOnceAsync(Options(FinalTexts),
      (tag, token) => tag.GetProtocol<INfcNdefTag>()!.ReadAsync(token), cancellation.Token);
    await NfcConformance.WaitForListenerAsync(host.Service);
    var reader = host.Api.Last;

    await cancellation.CancelAsync();
    var result = await run.WaitAsync(NfcConformance.Timeout);
    await host.Service.WhenIdleAsync();

    Assert.Equal(NfcScanOnceExtensions.CancelledReasonCode, result.Error?.ReasonCode);
    Assert.Equal(["Failed"], reader.ErrorInvalidations);
    Assert.Equal(1, reader.Invalidations);
  }

  /// <summary>Without application texts the sheet closes with the plain invalidation for either outcome.</summary>
  /// <param name="succeed">Whether the operation reports success or a typed failure.</param>
  /// <returns>Completion of the plain-close assertions.</returns>
  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public async Task WorkflowWithoutFinalTextsClosesSheetPlainly(bool succeed) {
    await using var host = new IosBaselineTests.Host();
    var run = host.Service.ScanOnceAsync(Options(), async (tag, token) => {
      var read = await tag.GetProtocol<INfcNdefTag>()!.ReadAsync(token);
      return succeed ? read : NfcResult<NfcNdefData>.Failure(read.Context, new(NfcErrorCode.InvalidData, "test.rejected"), read.Effects);
    });
    var session = await NfcConformance.WaitForListenerAsync(host.Service);
    var reader = host.Api.Last;
    await host.DiscoverAsync(session);
    var connected = reader.AlertMessages.ToArray();

    var result = await run.WaitAsync(NfcConformance.Timeout);
    await host.Service.WhenIdleAsync();

    Assert.Equal(succeed, result.IsSuccess);
    Assert.Empty(reader.ErrorInvalidations);
    Assert.Equal(connected, reader.AlertMessages);
    Assert.Equal(1, reader.Invalidations);
  }

  /// <summary>An explicit Failure completion uses the error-styled close, reports the text and makes completion idempotent.</summary>
  /// <returns>Completion of the explicit completion assertions.</returns>
  [Fact]
  public async Task CompleteAsyncPresentsFailureThenStopsOnce() {
    await using var host = new IosBaselineTests.Host();
    var session = await host.StartAsync(Options());
    var reader = host.Api.Last;
    var prompts = new List<string>();
    Assert.IsType<INfcPromptSession>(session, exactMatch: false).PromptUpdated += (_, args) => prompts.Add(args.Message);
    var completable = Assert.IsType<INfcCompletableSession>(session, exactMatch: false);

    var result = await completable.CompleteAsync(NfcSessionOutcome.Failure, "Could not read the tag.");
    await host.Service.WhenIdleAsync();
    var repeated = await completable.CompleteAsync(NfcSessionOutcome.Success, "Done");
    await host.Service.WhenIdleAsync();

    Assert.True(result.IsSuccess, result.Error?.ReasonCode);
    Assert.True(repeated.IsSuccess, repeated.Error?.ReasonCode);
    Assert.Equal(NfcSessionState.Stopped, session.State);
    Assert.Equal(["Could not read the tag."], reader.ErrorInvalidations);
    Assert.Equal(["Could not read the tag."], prompts);
    Assert.DoesNotContain("Done", reader.AlertMessages);
    Assert.Equal(1, reader.Invalidations);
    await session.DisposeAsync();
  }

  /// <summary>Completing a session the system already ended succeeds without presenting or invalidating again.</summary>
  /// <returns>Completion of the ended-session assertions.</returns>
  [Fact]
  public async Task CompleteAsyncAfterNativeEndStopsWithoutPresenting() {
    await using var host = new IosBaselineTests.Host();
    var session = await host.StartAsync(Options());
    var reader = host.Api.Last;
    reader.End(201);
    await host.Service.WhenIdleAsync();

    var result = await Assert.IsType<INfcCompletableSession>(session, exactMatch: false)
      .CompleteAsync(NfcSessionOutcome.Failure, "Failed");
    await host.Service.WhenIdleAsync();

    Assert.True(result.IsSuccess, result.Error?.ReasonCode);
    Assert.Equal(NfcSessionState.Invalidated, session.State);
    Assert.Empty(reader.ErrorInvalidations);
    Assert.Equal(0, reader.Invalidations);
    await session.DisposeAsync();
  }

  /// <summary>A cancelled completion request reports a typed cancellation and leaves the sheet open.</summary>
  /// <returns>Completion of the cancelled-request assertions.</returns>
  [Fact]
  public async Task CompleteAsyncPreCancelledLeavesSessionActive() {
    await using var host = new IosBaselineTests.Host();
    var session = await host.StartAsync(Options());
    var reader = host.Api.Last;
    using var cancellation = new CancellationTokenSource();
    await cancellation.CancelAsync();

    var result = await Assert.IsType<INfcCompletableSession>(session, exactMatch: false)
      .CompleteAsync(NfcSessionOutcome.Failure, "Failed", cancellation.Token);
    await host.Service.WhenIdleAsync();

    Assert.Equal(NfcErrorCode.Cancelled, result.Error?.Code);
    Assert.Equal(NfcSessionState.Active, session.State);
    Assert.Empty(reader.ErrorInvalidations);
    Assert.Equal(0, reader.Invalidations);
    await session.DisposeAsync();
  }

  /// <summary>Invalid arguments are rejected without stopping, and a disposed session rejects completion.</summary>
  /// <returns>Completion of the validation assertions.</returns>
  [Fact]
  public async Task CompleteAsyncRejectsInvalidArgumentsAndDisposedSession() {
    await using var host = new IosBaselineTests.Host();
    var session = await host.StartAsync(Options());
    var completable = Assert.IsType<INfcCompletableSession>(session, exactMatch: false);

    await Assert.ThrowsAsync<ArgumentException>(() => completable.CompleteAsync(NfcSessionOutcome.Success, " "));
    await Assert.ThrowsAsync<ArgumentException>(() => completable.CompleteAsync(NfcSessionOutcome.Success, ""));
    await Assert.ThrowsAsync<ArgumentException>(() => completable.CompleteAsync((NfcSessionOutcome)42, null));
    Assert.Equal(NfcSessionState.Active, session.State);
    Assert.Equal(0, host.Api.Last.Invalidations);

    await session.DisposeAsync();
    await Assert.ThrowsAsync<ObjectDisposedException>(() => completable.CompleteAsync(NfcSessionOutcome.Success, null));
  }

  /// <summary>Gets application texts for both final outcomes.</summary>
  private static NfcScanPrompt FinalTexts { get; } = new(Success: "Done", Failure: "Failed");

  /// <summary>Creates a single-tag policy with optional application prompt texts.</summary>
  /// <param name="prompt">The application prompt texts, or null for the provider defaults.</param>
  /// <returns>The requested scan policy.</returns>
  private static NfcScanOptions Options(NfcScanPrompt? prompt = null) => new() { Mode = NfcDiscoveryMode.Tag, Prompt = prompt };
}
