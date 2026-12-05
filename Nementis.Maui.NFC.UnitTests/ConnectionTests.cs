using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Nementis.Maui.NFC.Configuration;

namespace Nementis.Maui.NFC.Tests;

/// <summary>Exercises the production ownership/worker engine with deterministic native-boundary synchronization.</summary>
public sealed class ConnectionTests {
  /// <summary>Proves sequential commands retain native state, execute on workers and require explicit close before switching.</summary>
  /// <returns>Completion of retained-state, exclusivity and explicit-switch assertions.</returns>
  [Fact]
  public async Task RetainedLeasePreservesStateAndRejectsCompetingTechnology() {
    var owner = NewOwner();
    var native = new TestTransport();
    var lease = (await OpenAsync(owner, native)).Value;
    Assert.Equal(1, native.Connects);
    Assert.True(native.ConnectedOnWorker);
    var first = await lease.ExecuteAsync(Context(lease.TagId), transport => ++transport.AuthenticationState,
      false, null, default);
    var second = await lease.ExecuteAsync(Context(lease.TagId), transport => transport.AuthenticationState,
      false, null, default);
    Assert.Equal(1, first.Value);
    Assert.Equal(first.Value, second.Value);
    Assert.Equal(0, native.Closes);
    var competitor = new TestTransport();
    Assert.Equal(NfcErrorCode.Busy, (await OpenAsync(owner, competitor)).Error!.Code);
    Assert.Equal(0, competitor.Connects);
    lease.Invalidate(NfcInvalidationReason.Stopped, new(NfcErrorCode.InvalidTag, "test.closed"));
    Assert.Null(await lease.WaitForCleanupAsync());
    Assert.Equal(1, native.Closes);
    Assert.True(native.Disposed);
    var switched = (await OpenAsync(owner, competitor)).Value;
    Assert.Equal(0, competitor.AuthenticationState);
    await ReleaseAsync(switched);
  }

  /// <summary>Rejects concurrent submissions without queuing or invoking the competing callback.</summary>
  /// <returns>Completion of competing-command rejection and original-worker release.</returns>
  [Fact]
  public async Task ConcurrentCommandReturnsBusyWithoutNativeCall() {
    var native = new TestTransport();
    var lease = (await OpenAsync(NewOwner(), native)).Value;
    using var unblock = new ManualResetEventSlim();
    var started = Signal();
    var pending = lease.ExecuteAsync(Context(lease.TagId), _ => {
      started.TrySetResult();
      Wait(unblock);
      return 42;
    }, false, null, default);
    await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
    var calls = 0;
    var rejected = await lease.ExecuteAsync(Context(lease.TagId), _ => ++calls, false, null, default);
    Assert.Equal(NfcErrorCode.Busy, rejected.Error!.Code);
    Assert.Equal(0, calls);
    unblock.Set();
    Assert.Equal(42, (await pending).Value);
    await ReleaseAsync(lease);
  }

  /// <summary>Checks independent close, prompt cancellation and quarantine until the late worker really exits.</summary>
  /// <param name="mayMutate">Whether the blocked callback may have changed tag data.</param>
  /// <returns>Completion of cancellation, mutation-effect and late-worker quarantine assertions.</returns>
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task CancellationClosesIndependentlyAndRetainsGateUntilWorkerExit(bool mayMutate) {
    var owner = NewOwner();
    var native = new TestTransport();
    var lease = (await OpenAsync(owner, native)).Value;
    using var token = new CancellationTokenSource();
    using var unblock = new ManualResetEventSlim();
    var started = Signal();
    var pending = lease.ExecuteAsync(Context(lease.TagId), _ => {
      started.TrySetResult();
      Wait(unblock);
      return 7;
    }, mayMutate, null, token.Token);
    await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
    token.Cancel();
    var cancelled = await pending.WaitAsync(TimeSpan.FromSeconds(5));
    Assert.Equal(NfcErrorCode.Cancelled, cancelled.Error!.Code);
    Assert.Equal(mayMutate ? NfcMutationDisposition.OutcomeUnknown : NfcMutationDisposition.NotAttempted,
      cancelled.Effects.Mutation);
    await native.CloseEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
    Assert.True(owner.IsBusy);
    Assert.False(native.Disposed);
    Assert.Equal(NfcErrorCode.Busy, (await OpenAsync(owner, new())).Error!.Code);
    unblock.Set();
    Assert.Null(await lease.WaitForCleanupAsync());
    Assert.Same(cancelled, await pending);
    Assert.False(owner.IsBusy);
    Assert.True(native.Disposed);
  }

  /// <summary>Checks typed software timeout and irreversible effects without conflating it with caller cancellation.</summary>
  /// <returns>Completion of deadline commitment and no-replay assertions.</returns>
  [Fact]
  public async Task DeadlineWinsAgainstLateNativeSuccessWithoutReplay() {
    var native = new TestTransport();
    var lease = (await OpenAsync(NewOwner(), native)).Value;
    using var unblock = new ManualResetEventSlim();
    var started = Signal();
    var calls = 0;
    var pending = lease.ExecuteAsync(Context(lease.TagId), _ => {
      Interlocked.Increment(ref calls);
      started.TrySetResult();
      Wait(unblock);
      return true;
    }, true, TimeSpan.FromMilliseconds(200), default);
    await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
    var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
    Assert.Equal(NfcErrorCode.Timeout, result.Error!.Code);
    Assert.Equal(NfcMutationDisposition.OutcomeUnknown, result.Effects.Mutation);
    unblock.Set();
    Assert.Null(await lease.WaitForCleanupAsync());
    Assert.Equal(1, calls);
    Assert.Same(result, await pending);
  }

  /// <summary>Verifies pre-cancelled acquisition makes no lookup/connect and does not leak its reservation.</summary>
  /// <returns>Completion of pre-cancellation and reservation-release assertions.</returns>
  [Fact]
  public async Task CancelledAcquisitionNeverConnectsAndReleasesReservation() {
    var owner = NewOwner();
    var native = new TestTransport();
    using var token = new CancellationTokenSource();
    token.Cancel();
    var cancelled = await OpenAsync(owner, native, token.Token);
    Assert.Equal(NfcErrorCode.Cancelled, cancelled.Error!.Code);
    Assert.Equal(0, native.Connects);
    Assert.Null(await owner.WaitForCleanupAsync());
    Assert.False(owner.IsBusy);
  }

  /// <summary>Verifies a pre-cancelled command skips native work while still publishing worker exit for cleanup.</summary>
  /// <returns>Completion of cancellation, effect classification, resource release and safe reacquisition assertions.</returns>
  [Fact]
  public async Task CancelledCommandNeverInvokesCallbackAndReleasesReservation() {
    var owner = NewOwner();
    var native = new TestTransport();
    var lease = (await OpenAsync(owner, native)).Value;
    using var token = new CancellationTokenSource();
    await token.CancelAsync();
    var calls = 0;
    var cancelled = await lease.ExecuteAsync(Context(lease.TagId), _ => ++calls, true, null, token.Token)
      .WaitAsync(TimeSpan.FromSeconds(5));
    Assert.Equal(NfcErrorCode.Cancelled, cancelled.Error!.Code);
    Assert.Equal(NfcMutationDisposition.NotAttempted, cancelled.Effects.Mutation);
    Assert.Equal(0, calls);
    Assert.Null(await lease.WaitForCleanupAsync());
    Assert.Equal(1, native.Closes);
    Assert.True(native.Disposed);
    Assert.False(owner.IsBusy);
    await ReleaseAsync((await OpenAsync(owner, new())).Value);
  }

  /// <summary>Checks cancellation can close while connect itself is blocked, not only during commands.</summary>
  /// <returns>Completion of independent connect interruption and post-connect release confirmation.</returns>
  [Fact]
  public async Task CancellationInterruptsBlockedConnectOnIndependentWorker() {
    var owner = NewOwner();
    using var unblock = new ManualResetEventSlim();
    var started = Signal();
    var native = new TestTransport { OnConnect = () => { started.TrySetResult(); Wait(unblock); } };
    using var token = new CancellationTokenSource();
    var pending = OpenAsync(owner, native, token.Token);
    await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
    token.Cancel();
    Assert.Equal(NfcErrorCode.Cancelled, (await pending.WaitAsync(TimeSpan.FromSeconds(5))).Error!.Code);
    await native.CloseEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
    Assert.True(owner.IsBusy);
    unblock.Set();
    Assert.Null(await owner.WaitForCleanupAsync());
    Assert.False(owner.IsBusy);
    Assert.Equal(2, native.Closes);
    Assert.False(native.Connected);
  }

  /// <summary>Preserves a committed successful mutation when cancellation arrives after completion.</summary>
  /// <returns>Completion of success commitment, retained validity and explicit cleanup assertions.</returns>
  [Fact]
  public async Task CommittedSuccessIsNotUndoneByLaterCancellation() {
    var native = new TestTransport();
    var lease = (await OpenAsync(NewOwner(), native)).Value;
    using var token = new CancellationTokenSource();
    var success = await lease.ExecuteAsync(Context(lease.TagId), _ => 5, true, null, token.Token);
    token.Cancel();
    Assert.True(success.IsSuccess);
    Assert.Equal(NfcMutationDisposition.Completed, success.Effects.Mutation);
    Assert.True(lease.IsValid);
    Assert.Equal(0, native.Closes);
    Assert.True((await lease.ExecuteAsync(Context(lease.TagId), _ => true, false, null, default)).IsSuccess);
    await ReleaseAsync(lease);
  }

  /// <summary>Races cancellation and native completion repeatedly, preserving exactly one stable result and mutation effect.</summary>
  /// <returns>Completion of every race iteration and its deterministic resource release.</returns>
  [Fact]
  public async Task CancellationAndSuccessRaceCommitsExactlyOnce() {
    for (var attempt = 0; attempt < 50; attempt++) {
      var owner = NewOwner();
      var lease = (await OpenAsync(owner, new())).Value;
      using var token = new CancellationTokenSource();
      using var unblock = new ManualResetEventSlim();
      var started = Signal();
      var pending = lease.ExecuteAsync(Context(lease.TagId), _ => {
        started.TrySetResult();
        Wait(unblock);
        return 9;
      }, true, null, token.Token);
      await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
      await Task.WhenAll(Task.Run(token.Cancel), Task.Run(unblock.Set));
      var result = await pending;
      Assert.Same(result, await pending);
      if (result.IsSuccess) {
        Assert.Equal(9, result.Value);
        Assert.Equal(NfcMutationDisposition.Completed, result.Effects.Mutation);
      }
      else {
        Assert.Equal(NfcErrorCode.Cancelled, result.Error!.Code);
        Assert.Equal(NfcMutationDisposition.OutcomeUnknown, result.Effects.Mutation);
      }
      await ReleaseAsync(lease);
      Assert.False(owner.IsBusy);
    }
  }

  /// <summary>Verifies unsupported exact technology lookup cannot retain a phantom reservation or connect a substitute.</summary>
  /// <returns>Completion of unsupported acquisition and subsequent safe reacquisition.</returns>
  [Fact]
  public async Task UnsupportedTechnologyReleasesUnconnectedReservation() {
    var owner = NewOwner();
    var result = await owner.OpenAsync<TestTransport>(() =>
      throw new NfcConnectionException(new(NfcErrorCode.Unsupported, "test.technology.absent")),
      Map, Context(Guid.NewGuid()), new(() => null, (_, _) => { }, _ => { }), null, default);
    Assert.Equal(NfcErrorCode.Unsupported, result.Error!.Code);
    Assert.False(owner.IsBusy);
    await ReleaseAsync((await OpenAsync(owner, new())).Value);
  }

  /// <summary>Ensures configuration and connection acquisition use the same atomic reservation gate.</summary>
  /// <returns>Completion of configuration/open arbitration in both acquisition orders.</returns>
  [Fact]
  public async Task ConfigurationTransactionPreventsRacingConnectionAcquisition() {
    var owner = NewOwner();
    Assert.True(owner.TryBeginConfiguration());
    var native = new TestTransport();
    Assert.Equal(NfcErrorCode.Busy, (await OpenAsync(owner, native)).Error!.Code);
    Assert.False(owner.TryBeginConfiguration());
    Assert.Equal(0, native.Connects);
    owner.EndConfiguration();
    var lease = (await OpenAsync(owner, native)).Value;
    Assert.False(owner.TryBeginConfiguration());
    await ReleaseAsync(lease);
    Assert.True(owner.TryBeginConfiguration());
    owner.EndConfiguration();
  }

  /// <summary>Checks classified tag loss invalidates once, reports native domain and never redirects a later command.</summary>
  /// <returns>Completion of tag-loss classification, correlation and lifetime rejection assertions.</returns>
  [Fact]
  public async Task TagLossInvalidatesLeaseAndReportsOnlyItsOwnTag() {
    var owner = NewOwner();
    var native = new TestTransport();
    var lost = new List<NfcError>();
    var invalidations = 0;
    var context = Context(Guid.NewGuid());
    var open = await owner.OpenAsync(() => native, Map, context,
      new(() => null, (_, _) => Interlocked.Increment(ref invalidations), lost.Add), null, default);
    var lease = open.Value;
    var result = await lease.ExecuteAsync<int>(Context(lease.TagId), _ =>
      throw new NfcConnectionException(new(NfcErrorCode.TagLost, "test.lost", "test.native")), true, null, default);
    Assert.Equal(NfcErrorCode.TagLost, result.Error!.Code);
    Assert.Equal("test.native", result.Error.NativeDomain);
    Assert.Equal(NfcMutationDisposition.OutcomeUnknown, result.Effects.Mutation);
    Assert.Single(lost);
    Assert.Equal(1, invalidations);
    Assert.Equal(NfcErrorCode.TagLost,
      (await lease.ExecuteAsync(Context(lease.TagId), _ => 1, false, null, default)).Error!.Code);
    Assert.False(owner.IsBusy);
  }

  /// <summary>Quarantines failed close, preserves native mutation effects and rejects every competing acquisition.</summary>
  /// <returns>Completion of cleanup-failure effect and exclusive-quarantine assertions.</returns>
  [Fact]
  public async Task CloseFailureIsResourceFailureAndCannotReleaseGate() {
    var owner = NewOwner();
    var native = new TestTransport { OnClose = () => throw new IOException("test close failure") };
    var lease = (await OpenAsync(owner, native)).Value;
    var result = await lease.ExecuteAsync<int>(Context(lease.TagId), _ => throw new IOException("test I/O failure"),
      true, null, default);
    Assert.Equal(NfcErrorCode.ResourceFailure, result.Error!.Code);
    Assert.Equal(NfcErrorCode.ResourceFailure, result.Effects.CleanupError!.Code);
    Assert.Equal(NfcMutationDisposition.OutcomeUnknown, result.Effects.Mutation);
    Assert.True(owner.IsBusy);
    Assert.False(native.Disposed);
    Assert.Equal(NfcErrorCode.ResourceFailure, (await OpenAsync(owner, new())).Error!.Code);
    Assert.Equal(1, native.Closes);
  }

  /// <summary>Reports a bounded cleanup timeout while retaining ownership until the actual worker exits.</summary>
  /// <returns>Completion of automatic resource restriction and eventual confirmed gate release.</returns>
  [Fact]
  public async Task StuckWorkerCannotBeReacquiredAfterCleanupDeadline() {
    var restricted = Signal();
    NfcConnectionOwner owner = null!;
    owner = new(NullLogger.Instance, () => {
      if (owner.Error?.Code == NfcErrorCode.ResourceFailure) restricted.TrySetResult();
    });
    var native = new TestTransport();
    var lease = (await OpenAsync(owner, native)).Value;
    using var unblock = new ManualResetEventSlim();
    var started = Signal();
    var pending = lease.ExecuteAsync(Context(lease.TagId), _ => {
      started.TrySetResult();
      Wait(unblock);
      return 1;
    }, false, null, default);
    await started.Task.WaitAsync(TimeSpan.FromSeconds(15));
    lease.Invalidate(NfcInvalidationReason.OwnerChanged, new(NfcErrorCode.InvalidTag, "test.owner"));
    Assert.Equal(NfcErrorCode.InvalidTag, (await pending).Error!.Code);
    // The 5 s deadline timer runs on the thread pool, which can be starved on CI runners. Wait well beyond it, but
    // below the 20 s after which the test worker releases itself and the cleanup would no longer be pending.
    await restricted.Task.WaitAsync(TimeSpan.FromSeconds(15));
    var failure = owner.Error;
    Assert.Equal("connection.cleanup.pending", failure!.ReasonCode);
    Assert.True(owner.IsBusy);
    Assert.Equal(NfcErrorCode.ResourceFailure, (await OpenAsync(owner, new())).Error!.Code);
    unblock.Set();
    Assert.Null(await lease.WaitForCleanupAsync());
    Assert.False(owner.IsBusy);
  }

  /// <summary>Ensures arbitrary callback faults propagate as exceptions and still initiate independent release.</summary>
  /// <returns>Completion of programming-exception identity and cleanup assertions.</returns>
  [Fact]
  public async Task CallbackProgrammingExceptionIsNotAnNfcFailure() {
    var owner = NewOwner();
    var lease = (await OpenAsync(owner, new())).Value;
    var failure = new InvalidOperationException("test callback bug");
    Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() =>
      lease.ExecuteAsync<int>(Context(lease.TagId), _ => throw failure, false, null, default)));
    Assert.Null(await lease.WaitForCleanupAsync());
    Assert.False(owner.IsBusy);
  }

  /// <summary>Rejects invalid deadline arguments before acquiring or connecting any native resource.</summary>
  /// <returns>Completion of acquisition/command argument validation and safe cleanup.</returns>
  [Fact]
  public async Task InvalidDeadlinesHaveNoNativeSideEffects() {
    var owner = NewOwner();
    var native = new TestTransport();
    foreach (var timeout in new[] { TimeSpan.Zero, TimeSpan.FromMilliseconds(-1), TimeSpan.MaxValue }) {
      await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => owner.OpenAsync(() => native, Map,
        Context(Guid.NewGuid()), new(() => null, (_, _) => { }, _ => { }), timeout, default));
    }
    Assert.False(owner.IsBusy);
    Assert.Equal(0, native.Connects);
    var lease = (await OpenAsync(owner, native)).Value;
    await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
      lease.ExecuteAsync(Context(lease.TagId), _ => 1, false, TimeSpan.Zero, default));
    Assert.True(lease.IsValid);
    await ReleaseAsync(lease);
  }

  /// <summary>Checks exact operation-observer result identity without a duplicate native command.</summary>
  /// <returns>Completion of observer identity, correlation and single-execution assertions.</returns>
  [Fact]
  public async Task OperationObserverReceivesTheSameCommittedConnectionOutcome() {
    var observer = new Observer();
    var executor = new NfcOperationExecutor(new NfcEventDispatcher(), [observer]);
    var lease = (await OpenAsync(NewOwner(), new())).Value;
    var calls = 0;
    var submission = executor.Submit((context, token) =>
      lease.ExecuteAsync(context, _ => ++calls, false, null, token), sessionId: lease.SessionId, tagId: lease.TagId);
    var result = await submission.Completion;
    Assert.Same(result, Assert.Single(observer.Results));
    Assert.Equal(submission.Context, result.Context);
    Assert.Equal(1, calls);
    await ReleaseAsync(lease);
  }

  /// <summary>Verifies same-UID replacement, reconfiguration arbitration and stale tag cleanup against the real coordinator.</summary>
  /// <returns>Completion of replacement, obsolete-handle rejection and safe new-owner cleanup assertions.</returns>
  [Fact]
  public async Task RediscoveryCreatesNewLifetimeAndOldInvalidationCannotCloseNewLease() {
    await using var host = new Host();
    var session = (await host.Service.StartSessionAsync(new() { Mode = NfcDiscoveryMode.Tag })).Value;
    var first = await host.DiscoverAsync(session);
    var firstLease = (await first.OpenAsync(new())).Value;
    Assert.Equal(NfcErrorCode.Busy, (await session.ReconfigureAsync(new())).Error!.Code);
    var second = await host.DiscoverAsync(session);
    Assert.Equal(first.Snapshot.Identifier.ToArray(), second.Snapshot.Identifier.ToArray());
    Assert.NotEqual(first.Id, second.Id);
    Assert.False(first.IsValid);
    Assert.True(second.IsValid);
    Assert.Null(await firstLease.WaitForCleanupAsync());
    var secondNative = new TestTransport();
    var secondLease = (await second.OpenAsync(secondNative)).Value;
    first.Invalidate(NfcInvalidationReason.OwnerChanged);
    Assert.Equal(0, secondNative.Closes);
    Assert.True(secondLease.IsValid);
    Assert.Equal(NfcErrorCode.InvalidTag, (await first.OpenAsync(new())).Error!.Code);
    await ReleaseAsync(secondLease);
    Assert.True((await session.ReconfigureAsync(new())).IsSuccess);
    Assert.False(second.IsValid);
  }

  /// <summary>Checks pause never waits for RF and a new owner cannot connect while the old worker is unresolved.</summary>
  /// <returns>Completion of confirmed worker/native cleanup followed by dispatcher reconciliation on the replacement owner.</returns>
  [Fact]
  public async Task OwnerChangeInterruptsWithoutBlockingLifecycleAndWaitsBeforeResume() {
    await using var host = new Host();
    var session = (await host.Service.StartSessionAsync(new() { Mode = NfcDiscoveryMode.Tag })).Value;
    var tag = await host.DiscoverAsync(session);
    var native = new TestTransport();
    var lease = (await tag.OpenAsync(native)).Value;
    using var unblock = new ManualResetEventSlim();
    var started = Signal();
    var command = lease.ExecuteAsync(Context(tag.Id), _ => {
      started.TrySetResult();
      Wait(unblock);
      return 1;
    }, false, null, default);
    await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
    host.Lifecycle.Paused(host.Owner);
    await native.CloseEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
    Assert.Equal(NfcErrorCode.InvalidTag, (await command).Error!.Code);
    var other = new NfcOwner(new object());
    host.Lifecycle.Created(other);
    host.Lifecycle.Resumed(other);
    Assert.Single(host.Provider.Activations);
    unblock.Set();
    Assert.Null(await lease.WaitForCleanupAsync());
    await host.Service.WhenIdleAsync();
    Assert.False(tag.IsValid);
    Assert.Equal(NfcSessionState.Active, session.State);
    Assert.Equal(other, host.Provider.Activations.Last().Owner);
  }

  /// <summary>Checks reentrant invalidation subscribers can dispose without holding connection locks or affecting another owner.</summary>
  /// <returns>Completion of reentrant session disposal and lease invalidation without a deadlock.</returns>
  [Fact]
  public async Task InvalidationSubscriberCanDisposeSessionWithoutDeadlock() {
    await using var host = new Host();
    var session = (await host.Service.StartSessionAsync(new() { Mode = NfcDiscoveryMode.Tag })).Value;
    var tag = await host.DiscoverAsync(session);
    var lease = (await tag.OpenAsync(new())).Value;
    Task? disposal = null;
    tag.Invalidated += (_, _) => disposal = session.DisposeAsync().AsTask();
    host.Lifecycle.Paused(host.Owner);
    await host.Service.WhenIdleAsync();
    Assert.NotNull(disposal);
    await disposal.WaitAsync(TimeSpan.FromSeconds(5));
    Assert.False(lease.IsValid);
    Assert.Null(host.Service.CurrentSession);
  }

  /// <summary>Creates an unshared production connection gate without logging sensitive data.</summary>
  /// <returns>A fresh exclusive owner.</returns>
  private static NfcConnectionOwner NewOwner() => new(NullLogger.Instance);

  /// <summary>Allocates operation correlation with the supplied opaque tag identity.</summary>
  /// <param name="tagId">The discovery lifetime identity.</param>
  /// <returns>A complete session/tag operation context.</returns>
  private static NfcOperationContext Context(Guid tagId) => NfcOperationContext.Create(Guid.NewGuid(), tagId);

  /// <summary>Creates a continuation-safe synchronization signal.</summary>
  /// <returns>A completion source that never runs test continuations under engine locks.</returns>
  private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

  /// <summary>Bounds synchronous fake native work so failed assertions cannot leave a permanently blocked worker.</summary>
  /// <param name="signal">The test-owned native completion gate.</param>
  /// <exception cref="TimeoutException">The test failed to release its worker in time.</exception>
  private static void Wait(ManualResetEventSlim signal) {
    if (!signal.Wait(TimeSpan.FromSeconds(20))) throw new TimeoutException("Test worker was not released.");
  }

  /// <summary>Maps only the fake native I/O boundary, preserving programming exceptions.</summary>
  /// <param name="exception">The native-boundary exception.</param>
  /// <returns>A classified I/O failure or null for an unclassified programming exception.</returns>
  private static NfcError? Map(Exception exception) => exception is IOException
    ? new(NfcErrorCode.IoFailure, "test.native.io", exception.GetType().FullName) : null;

  /// <summary>Acquires a lease through the production worker and owner gate.</summary>
  /// <param name="owner">The exclusive coordinator-wide owner.</param>
  /// <param name="native">The instrumented native boundary.</param>
  /// <param name="token">Optional caller cancellation.</param>
  /// <returns>The real engine acquisition result.</returns>
  private static Task<NfcResult<NfcConnectionLease<TestTransport>>> OpenAsync(
    NfcConnectionOwner owner, TestTransport native, CancellationToken token = default) =>
    owner.OpenAsync(() => native, Map, Context(Guid.NewGuid()), new(() => null, (_, _) => { }, _ => { }), null, token);

  /// <summary>Releases a test lease and requires confirmed native cleanup.</summary>
  /// <param name="lease">The lease that must no longer own native resources.</param>
  /// <returns>Completion of confirmed release.</returns>
  private static async Task ReleaseAsync(NfcConnectionLease<TestTransport> lease) {
    lease.Invalidate(NfcInvalidationReason.Disposed, new(NfcErrorCode.InvalidTag, "test.disposed"));
    Assert.Null(await lease.WaitForCleanupAsync());
  }

  /// <summary>Records a native boundary while leaving all worker, ownership and result logic in production code.</summary>
  private sealed class TestTransport : INfcConnectionTransport<TestTransport> {
    /// <summary>Gets this test-native object for synchronous command borrowing.</summary>
    public TestTransport Native => this;
    /// <summary>Gets the number of native connect invocations.</summary>
    internal int Connects;
    /// <summary>Gets the number of independent native close invocations.</summary>
    internal int Closes;
    /// <summary>Stores authentication state that must survive sequential commands.</summary>
    internal int AuthenticationState;
    /// <summary>Gets whether connect ran on a thread-pool worker.</summary>
    internal bool ConnectedOnWorker;
    /// <summary>Gets whether wrapper disposal followed confirmed worker exit.</summary>
    internal bool Disposed;
    /// <summary>Simulates connect establishing RF state even if its preceding interrupting close already returned.</summary>
    internal bool Connected;
    /// <summary>Gets a signal proving independent close entered even if I/O remains blocked.</summary>
    internal TaskCompletionSource CloseEntered { get; } = Signal();
    /// <summary>Gets or sets optional blocking/failing connect behavior at the native boundary.</summary>
    internal Action? OnConnect { get; init; }
    /// <summary>Gets or sets optional blocking/failing close behavior at the native boundary.</summary>
    internal Action? OnClose { get; init; }
    /// <summary>Records connect and executes only explicitly arranged native behavior.</summary>
    public void Connect() {
      Interlocked.Increment(ref Connects);
      ConnectedOnWorker = Thread.CurrentThread.IsThreadPoolThread;
      OnConnect?.Invoke();
      Connected = true;
    }
    /// <summary>Records independent close without automatically releasing the worker, allowing unresolved-resource tests.</summary>
    public void Close() {
      Interlocked.Increment(ref Closes);
      CloseEntered.TrySetResult();
      OnClose?.Invoke();
      Connected = false;
    }
    /// <summary>Records Java-wrapper-equivalent disposal after close and worker completion.</summary>
    public void Dispose() => Disposed = true;
  }

  /// <summary>Records the operation engine's committed result object.</summary>
  private sealed class Observer : INfcOperationObserver {
    /// <summary>Gets ordered operation completions.</summary>
    internal List<NfcResult> Results { get; } = [];
    /// <summary>Retains exactly the object published by the common engine.</summary>
    /// <param name="result">The already committed operation outcome.</param>
    public void OnCompleted(NfcResult result) => Results.Add(result);
  }

  /// <summary>Runs the actual coordinator and its production connection gate without native Android dependencies.</summary>
  private sealed class Host : IAsyncDisposable {
    /// <summary>Owns the DI container and its one coordinator.</summary>
    private readonly ServiceProvider _services;
    /// <summary>Gets the deterministic platform lifecycle boundary.</summary>
    internal Provider Provider { get; } = new();
    /// <summary>Gets the actual coordinator used by these lifetime tests.</summary>
    internal NfcCoordinator Service { get; }
    /// <summary>Gets the shared lifecycle store.</summary>
    internal NfcLifecycle Lifecycle { get; }
    /// <summary>Gets the first resumed owner identity.</summary>
    internal NfcOwner Owner { get; } = new(new object());
    /// <summary>Creates one configured headless host with a resumed lifecycle owner.</summary>
    internal Host() {
      var services = new ServiceCollection();
      services.AddSingleton<INfcPlatformProvider>(Provider);
      services.AddNfc();
      _services = services.BuildServiceProvider();
      Service = _services.GetRequiredService<NfcCoordinator>();
      Lifecycle = _services.GetRequiredService<NfcLifecycle>();
      Lifecycle.Created(Owner);
      Lifecycle.Resumed(Owner);
    }
    /// <summary>Publishes an operational discovery with the same UID, but a new opaque lifetime on every call.</summary>
    /// <param name="session">The current session subscribed for the new discovery.</param>
    /// <returns>The actual tag accepted by the coordinator.</returns>
    internal async Task<TestTag> DiscoverAsync(INfcScanSession session) {
      var completion = new TaskCompletionSource<TestTag>(TaskCreationOptions.RunContinuationsAsynchronously);
      EventHandler<NfcTagDiscoveredEventArgs> handler = (_, args) => completion.TrySetResult((TestTag)args.Tag);
      session.TagDiscovered += handler;
      var tag = new TestTag(Provider.Activations.Last());
      Provider.Activations.Last().DiscoverNative!(tag);
      try { return await completion.Task.WaitAsync(TimeSpan.FromSeconds(5)); }
      finally { session.TagDiscovered -= handler; }
    }
    /// <summary>Disposes the real coordinator and all owned session resources.</summary>
    /// <returns>Completion of deterministic host cleanup.</returns>
    public ValueTask DisposeAsync() => _services.DisposeAsync();
  }

  /// <summary>Provides deterministic discovery activation while delegating all ownership and I/O to production code.</summary>
  private sealed class Provider : INfcPlatformProvider {
    /// <summary>Gets the generation-bound activations allocated by the coordinator.</summary>
    internal List<NfcSessionActivation> Activations { get; } = [];
    /// <inheritdoc />
    public bool RequiresOwner => true;
    /// <inheritdoc />
    public bool IsConnectionBusy => false;
    /// <inheritdoc />
    public NfcCapabilitySnapshot Capabilities { get; } = new([
      new(NfcFeature.Discovery, NfcImplementationSupport.Native, NfcAvailability.Ready, "test.ready")]);
    /// <inheritdoc />
    public NfcResult<NfcEffectiveScanOptions> Prepare(NfcScanOptions options, NfcOperationContext context) =>
      NfcResult<NfcEffectiveScanOptions>.Success(context,
        new(options, NfcBackend.AndroidReaderMode, NfcFilterApplication.Native, true, false, []));
    /// <inheritdoc />
    public NfcError? Activate(NfcSessionActivation activation) { Activations.Add(activation); return null; }
    /// <inheritdoc />
    public NfcError? Deactivate(NfcSessionActivation activation, NfcInvalidationReason reason) => null;
    /// <inheritdoc />
    public NfcError? Reconfigure(NfcSessionActivation previous, NfcSessionActivation replacement) {
      Activations.Add(replacement);
      return null;
    }
  }

  /// <summary>Exercises the native-lifetime ingress while reusing the real connection engine and tag base.</summary>
  /// <param name="activation">The actual generation-bound connection services.</param>
  private sealed class TestTag(NfcSessionActivation activation) : NfcDiscoveredTag(activation.SessionId,
    new([1, 2, 3], ["test.native"], [], new(NfcNdefSupport.Unsupported, null, null, null,
      NfcDataProvenance.Cached), new(NfcDataProvenance.NoData, null))) {
    /// <summary>Acquires a real connection lease tied to this tag's validity.</summary>
    /// <param name="native">The deterministic native boundary to connect.</param>
    /// <returns>The production engine acquisition outcome.</returns>
    internal Task<NfcResult<NfcConnectionLease<TestTransport>>> OpenAsync(TestTransport native) =>
      activation.TagContext!.Connections.OpenAsync(() => native, Map, NfcOperationContext.Create(SessionId, Id),
        new(() => LifetimeError ?? activation.TagContext.LifetimeError(), (_, _) => { },
        error => activation.TagContext.LoseTag(this, error)), null, default);
    /// <summary>Commits tag invalidation before interrupting its exact connection identity.</summary>
    /// <param name="reason">The lifecycle or replacement condition.</param>
    /// <param name="error">The native error, when available.</param>
    /// <returns>True only when this discovery lifetime first ends.</returns>
    internal override bool Invalidate(NfcInvalidationReason reason, NfcError? error = null) {
      if (!base.Invalidate(reason, error)) return false;
      activation.TagContext!.Connections.Invalidate(Id, reason, LifetimeError!);
      return true;
    }
  }
}
