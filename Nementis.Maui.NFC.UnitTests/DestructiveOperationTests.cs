using Microsoft.Extensions.Logging.Abstractions;
using Nementis.Maui.NFC.Platforms.Android;

namespace Nementis.Maui.NFC.Tests;

/// <summary>Exercises production locking/formatting ownership and effects with only native RF calls substituted.</summary>
public sealed class DestructiveOperationTests {
  /// <summary>Executes exactly the separately selected mutation and preserves the complete initial message.</summary>
  /// <param name="operation">The deliberately selected destructive operation.</param>
  /// <returns>Completion of exact dispatch, effect, invalidation, observer and cleanup assertions.</returns>
  [Theory]
  [InlineData("lock")]
  [InlineData("format")]
  [InlineData("formatReadOnly")]
  public async Task ExplicitOperationsDoNotSubstituteOrReplay(string operation) {
    var host = new Host();
    var result = await host.RunAsync(operation);
    Assert.True(result.IsSuccess);
    Assert.Equal(NfcMutationDisposition.Completed, result.Effects.Mutation);
    Assert.False(host.Tag.IsValid);
    Assert.Equal(1, host.Invalidations);
    Assert.Same(result, Assert.Single(host.Results));
    Assert.Equal(host.Tag.Id, result.Context.TagId);
    Assert.Equal(host.Tag.SessionId, result.Context.SessionId);
    Assert.Equal(operation == "lock" ? 1 : 0, host.Native.Locks);
    Assert.Equal(operation == "lock" ? 0 : 1, host.Native.Formats);
    if (operation != "lock") {
      Assert.Equal(operation == "formatReadOnly", host.Native.FormatReadOnly);
      Assert.Equal(NfcNdefSerializer.Serialize(Host.Message), host.Native.InitialBytes);
      Assert.True(host.Native.PreparedDisposed);
    }
    Assert.Equal(1, host.Native.Closes);
    Assert.False(host.Owner.IsBusy);
  }

  /// <summary>Checks actual CanMakeReadOnly and cached writability before any irreversible call.</summary>
  /// <param name="canLock">The native read-only support report, including unknown.</param>
  /// <param name="writable">The native cached writability report.</param>
  /// <param name="error">The expected actionable result code.</param>
  /// <returns>Completion of no-mutation and still-valid-lifetime assertions.</returns>
  [Theory]
  [InlineData(false, true, NfcErrorCode.Unsupported)]
  [InlineData(null, true, NfcErrorCode.Unsupported)]
  [InlineData(true, false, NfcErrorCode.ReadOnly)]
  public async Task UnsupportedLockIsNotAttempted(bool? canLock, bool writable, NfcErrorCode error) {
    var host = new Host();
    host.Native.Status = host.Native.Status with { CanMakeReadOnly = canLock, IsWritable = writable };
    var result = await host.RunAsync("lock");
    Assert.Equal(error, result.Error!.Code);
    Assert.Equal(NfcMutationDisposition.NotAttempted, result.Effects.Mutation);
    Assert.Equal(0, host.Native.Locks);
    Assert.Equal(0, host.Native.Formats);
    Assert.True(host.Tag.IsValid);
  }

  /// <summary>Does not mistake a false native locking return for success or confirmed absence of side effects.</summary>
  /// <returns>Completion of native rejection, unknown effect and no-retry assertions.</returns>
  [Fact]
  public async Task FalseNativeLockIsFailureWithUnconfirmedEffect() {
    var host = new Host();
    host.Native.LockResult = false;
    var result = await host.RunAsync("lock");
    Assert.Equal("ndef.readOnly.nativeRejected", result.Error!.ReasonCode);
    Assert.Equal(NfcMutationDisposition.OutcomeUnknown, result.Effects.Mutation);
    Assert.Equal(1, host.Native.Locks);
    Assert.False(host.Tag.IsValid);
  }

  /// <summary>Preserves phase-specific effects through preparation, mutation, loss and cleanup failures.</summary>
  /// <param name="operation">The explicit native operation.</param>
  /// <param name="phase">The failure injection point.</param>
  /// <returns>Completion of truthful mutation/cleanup and no-replay assertions.</returns>
  [Theory]
  [InlineData("format", "prepare")]
  [InlineData("format", "mutate")]
  [InlineData("formatReadOnly", "mutate")]
  [InlineData("lock", "mutate")]
  [InlineData("format", "lost")]
  [InlineData("lock", "close")]
  [InlineData("formatReadOnly", "close")]
  public async Task FailureDoesNotEraseIrreversibleEffects(string operation, string phase) {
    var host = new Host();
    if (phase == "prepare") host.Native.OnPrepare = () => throw new IOException();
    if (phase == "mutate") host.Native.OnMutate = () => throw new IOException();
    if (phase == "lost") host.Native.OnMutate = () =>
      throw new NfcConnectionException(new(NfcErrorCode.TagLost, "test.tag.lost"));
    if (phase == "close") host.Native.OnClose = () => throw new IOException();
    var result = await host.RunAsync(operation);
    Assert.False(result.IsSuccess);
    Assert.Equal(phase == "prepare" ? NfcMutationDisposition.NotAttempted
      : phase == "close" ? NfcMutationDisposition.Completed : NfcMutationDisposition.OutcomeUnknown, result.Effects.Mutation);
    Assert.Equal(phase == "prepare" ? 0 : 1, host.Native.Locks + host.Native.Formats);
    Assert.Equal(phase == "close", host.Owner.IsBusy);
    if (phase == "close") Assert.Equal(NfcErrorCode.ResourceFailure, result.Effects.CleanupError!.Code);
    Assert.Same(result, Assert.Single(host.Results));
  }

  /// <summary>Cancels blocked preflight or mutation through native close, without replaying a destructive call.</summary>
  /// <param name="operation">The explicit native operation.</param>
  /// <param name="beforeMutation">Whether to interrupt before the irreversible boundary.</param>
  /// <returns>Completion of cancellation, unknown-effect, exclusive-gate and cleanup assertions.</returns>
  [Theory]
  [InlineData("lock", true)]
  [InlineData("lock", false)]
  [InlineData("format", true)]
  [InlineData("format", false)]
  [InlineData("formatReadOnly", false)]
  public async Task CancellationDoesNotClaimInFlightMutationWasUndone(string operation, bool beforeMutation) {
    var host = new Host();
    using var entered = new ManualResetEventSlim();
    using var release = new ManualResetEventSlim();
    using var closed = new ManualResetEventSlim();
    using var cancellation = new CancellationTokenSource();
    Action block = () => {
      entered.Set();
      if (!release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Mutation worker was not released.");
    };
    if (beforeMutation) {
      if (operation == "lock") host.Native.OnStatus = block;
      else host.Native.OnPrepare = block;
    }
    else host.Native.OnMutate = block;
    host.Native.OnClose = closed.Set;
    var pending = host.RunAsync(operation, cancellation.Token);
    try {
      Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
      await cancellation.CancelAsync();
      Assert.True(closed.Wait(TimeSpan.FromSeconds(5)));
      Assert.True(host.Owner.IsBusy);
    }
    finally { release.Set(); }
    var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
    Assert.Equal(NfcErrorCode.Cancelled, result.Error!.Code);
    Assert.Equal(beforeMutation ? NfcMutationDisposition.NotAttempted : NfcMutationDisposition.OutcomeUnknown, result.Effects.Mutation);
    Assert.Equal(beforeMutation ? 0 : 1, host.Native.Locks + host.Native.Formats);
    Assert.Null(await host.Owner.WaitForCleanupAsync());
    Assert.Same(result, Assert.Single(host.Results));
  }

  /// <summary>Rejects absent technologies, expired tags, competing leases and pre-cancellation without mutation.</summary>
  /// <param name="condition">The failed admission requirement.</param>
  /// <returns>Completion of exact failure, no native call and single-observer assertions.</returns>
  [Theory]
  [InlineData("unsupported")]
  [InlineData("invalid")]
  [InlineData("busy")]
  [InlineData("cancelled")]
  public async Task FormattingAdmissionDoesNotGuessFallback(string condition) {
    var host = new Host();
    host.Unsupported = condition == "unsupported";
    if (condition == "invalid") host.Tag.Invalidate(NfcInvalidationReason.Stopped);
    if (condition == "busy") Assert.True(host.Owner.TryBeginConfiguration());
    using var cancellation = new CancellationTokenSource();
    if (condition == "cancelled") await cancellation.CancelAsync();
    try {
      var result = await host.RunAsync("format", cancellation.Token);
      Assert.Equal(condition == "unsupported" ? NfcErrorCode.Unsupported
        : condition == "invalid" ? NfcErrorCode.SessionEnded
        : condition == "busy" ? NfcErrorCode.Busy : NfcErrorCode.Cancelled, result.Error!.Code);
      Assert.Equal(NfcMutationDisposition.NotAttempted, result.Effects.Mutation);
      Assert.Equal(0, host.Native.Formats + host.Native.Locks);
      Assert.Same(result, Assert.Single(host.Results));
    }
    finally { if (condition == "busy") host.Owner.EndConfiguration(); }
  }

  /// <summary>Validates both explicit format variants before technology lookup; disposal remains a .NET exception.</summary>
  /// <param name="readOnly">Whether the separately named format-and-lock method is selected.</param>
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public void InvalidFormatInputAndDisposedOwnerNeverAcquire(bool readOnly) {
    var host = new Host();
    Func<NfcNdefMessage, Task<NfcResult>> format = message => readOnly
      ? host.Format.FormatReadOnlyAsync(message) : host.Format.FormatAsync(message);
    Assert.Throws<ArgumentNullException>(() => { _ = format(null!); });
    Assert.Throws<ArgumentException>(() => { _ = format(new([])); });
    Assert.Throws<ArgumentException>(() => { _ = format(new([new(NfcNdefTypeNameFormat.Reserved, [], null, [])])); });
    host.Disposed = true;
    Assert.Throws<ObjectDisposedException>(() => { _ = format(Host.Message); });
    Assert.Throws<ObjectDisposedException>(() => { _ = host.Ndef.MakeReadOnlyAsync(); });
    Assert.Equal(0, host.Lookups);
    Assert.Empty(host.Results);
  }

  /// <summary>Provides actual production connection, completion and lifetime engines with replaceable RF boundaries.</summary>
  private sealed class Host : INfcOperationObserver {
    /// <summary>Gets a binary multi-record initial message that exercises complete serialization.</summary>
    internal static NfcNdefMessage Message { get; } = new([
      NfcNdefRtd.CreateTextRecord("Initial message", "en"),
      new(NfcNdefTypeNameFormat.Mime, [0x61, 0x2F, 0x62], [0xFF, 0x01], [0x00, 0xFF, 0x80])
    ]);
    /// <summary>Gets the shared exclusive gate.</summary>
    internal NfcConnectionOwner Owner { get; } = new(NullLogger.Instance);
    /// <summary>Gets the simulated native technology only, not a scanner stub.</summary>
    internal Technology Native { get; } = new();
    /// <summary>Gets this discovery's immutable lifetime and cached metadata.</summary>
    internal NfcDiscoveredTag Tag { get; } = new(Guid.NewGuid(), new(null, [], [],
      new(NfcNdefSupport.Supported, true, 4096, true, NfcDataProvenance.Cached), new(NfcDataProvenance.NoData, null)));
    /// <summary>Gets the actual committed observer outcomes.</summary>
    internal List<NfcResult> Results { get; } = [];
    /// <summary>Gets the production locking workflow.</summary>
    internal NfcNdefTag Ndef { get; }
    /// <summary>Gets the production Android formatting workflow.</summary>
    internal AndroidNdefFormatableTag Format { get; }
    /// <summary>Gets or sets simulated absent native support.</summary>
    internal bool Unsupported { get; set; }
    /// <summary>Gets or sets managed-owner disposal.</summary>
    internal bool Disposed { get; set; }
    /// <summary>Counts transport creation, not public submissions.</summary>
    internal int Lookups;
    /// <summary>Counts application invalidation notifications.</summary>
    internal int Invalidations;
    /// <summary>Wires the same engines used by the native Android facade.</summary>
    internal Host() {
      var operations = new NfcOperationExecutor(new NfcEventDispatcher(action => {
        action();
        return Task.CompletedTask;
      }), [this]);
      var services = new NfcTagContext(Tag.SessionId, Owner, operations,
        () => ObjectDisposedException.ThrowIf(Disposed, this), action => action(), () => null,
        (tag, error) => tag.Invalidate(NfcInvalidationReason.TagLost, error));
      Tag.Invalidated += (_, _) => Invalidations++;
      Ndef = new(Tag, services, () => { Lookup(); return Native; }, Map);
      Format = new(Tag, services, () => { Lookup(); return Native; }, Map);
    }
    /// <summary>Runs exactly the selected public operation.</summary>
    /// <param name="operation">The explicit lock/format/format-and-lock selection.</param>
    /// <param name="token">The caller cancellation token.</param>
    /// <returns>The production workflow's committed outcome.</returns>
    internal Task<NfcResult> RunAsync(string operation, CancellationToken token = default) => operation switch {
      "lock" => Ndef.MakeReadOnlyAsync(token),
      "format" => Format.FormatAsync(Message, token),
      _ => Format.FormatReadOnlyAsync(Message, token)
    };
    /// <summary>Records and optionally rejects exact native technology lookup.</summary>
    private void Lookup() {
      Interlocked.Increment(ref Lookups);
      if (Unsupported) throw new NfcConnectionException(new(NfcErrorCode.Unsupported, "android.ndef.format.unavailable"));
    }
    /// <summary>Maps only expected simulated native I/O failures.</summary>
    /// <param name="exception">The boundary exception.</param>
    /// <returns>A typed native failure or null for programming faults.</returns>
    private static NfcError? Map(Exception exception) => exception is IOException
      ? new(NfcErrorCode.IoFailure, "test.native.io") : null;
    /// <inheritdoc />
    public void OnCompleted(NfcResult result) => Results.Add(result);
  }

  /// <summary>Substitutes only synchronous RF calls while retaining production effect and cancellation semantics.</summary>
  private sealed class Technology : INfcNdefTechnology, IAndroidNdefFormatableTechnology,
    INfcConnectionTransport<INfcNdefTechnology>, INfcConnectionTransport<IAndroidNdefFormatableTechnology> {
    /// <summary>Counts native lock calls.</summary>
    internal int Locks;
    /// <summary>Counts native format calls.</summary>
    internal int Formats;
    /// <summary>Counts independent native closes.</summary>
    internal int Closes;
    /// <summary>Gets or sets the native locking result.</summary>
    internal bool LockResult { get; set; } = true;
    /// <summary>Gets or sets the actual cached native status.</summary>
    internal NfcNdefStatus Status { get; set; } = new(NfcNdefSupport.Supported, true, 4096, true, NfcDataProvenance.Cached);
    /// <summary>Gets the complete initial formatting bytes.</summary>
    internal byte[]? InitialBytes { get; private set; }
    /// <summary>Gets whether the explicit format-and-lock boundary was selected.</summary>
    internal bool FormatReadOnly { get; private set; }
    /// <summary>Gets whether the prepared native message was disposed.</summary>
    internal bool PreparedDisposed { get; private set; }
    /// <summary>Gets or sets a preflight failure/block.</summary>
    internal Action? OnStatus { get; set; }
    /// <summary>Gets or sets a preparation failure/block.</summary>
    internal Action? OnPrepare { get; set; }
    /// <summary>Gets or sets an in-flight mutation failure/block.</summary>
    internal Action? OnMutate { get; set; }
    /// <summary>Gets or sets a close failure/notification.</summary>
    internal Action? OnClose { get; set; }
    /// <inheritdoc />
    INfcNdefTechnology INfcConnectionTransport<INfcNdefTechnology>.Native => this;
    /// <inheritdoc />
    IAndroidNdefFormatableTechnology INfcConnectionTransport<IAndroidNdefFormatableTechnology>.Native => this;
    /// <inheritdoc />
    public void Connect() { }
    /// <inheritdoc />
    public void Close() { Interlocked.Increment(ref Closes); OnClose?.Invoke(); }
    /// <inheritdoc />
    public void Dispose() { }
    /// <inheritdoc />
    public NfcNdefStatus QueryStatus() { OnStatus?.Invoke(); return Status; }
    /// <inheritdoc />
    public bool MakeReadOnly() { Interlocked.Increment(ref Locks); OnMutate?.Invoke(); return LockResult; }
    /// <inheritdoc />
    public NfcNdefMessage? Read() => throw new InvalidOperationException("Destructive operations must not read as a fallback.");
    /// <inheritdoc />
    public INfcNdefWriteMessage PrepareWrite(byte[] canonicalMessage) =>
      throw new InvalidOperationException("Formatting must not substitute NDEF writing.");
    /// <inheritdoc />
    public INfcNdefWriteMessage PrepareFormat(byte[] canonicalMessage, bool readOnly) {
      OnPrepare?.Invoke();
      InitialBytes = canonicalMessage.ToArray();
      FormatReadOnly = readOnly;
      return new Prepared(this, canonicalMessage.Length);
    }
    /// <summary>Retains one prepared native message until exactly one deliberate formatting call completes.</summary>
    /// <param name="owner">The native call recorder.</param>
    /// <param name="length">The complete message size.</param>
    private sealed class Prepared(Technology owner, int length) : INfcNdefWriteMessage {
      /// <inheritdoc />
      public int Length => length;
      /// <inheritdoc />
      public void Write() { Interlocked.Increment(ref owner.Formats); owner.OnMutate?.Invoke(); }
      /// <inheritdoc />
      public void Dispose() => owner.PreparedDisposed = true;
    }
  }
}
