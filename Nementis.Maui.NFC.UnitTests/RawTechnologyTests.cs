using Microsoft.Extensions.Logging.Abstractions;
using Nementis.Maui.NFC.AndroidExtensions;
using Nementis.Maui.NFC.Platforms.Android;

namespace Nementis.Maui.NFC.Tests;

/// <summary>Exercises the production raw facade and lease engine with only native RF calls replaced.</summary>
public sealed class RawTechnologyTests {
  /// <summary>Exercises the production activation-metadata copy boundary, including absent, empty and high-bit bytes.</summary>
  [Fact]
  public void ActivationMetadataDoesNotRetainMutableNativeBuffers() {
    byte[] native = [0x80, 0xFF];
    var metadata = new AndroidNfcAMetadata(64, 123, AndroidNfcRawConnection.CopyMetadata(native), 0x20);
    native[0] = 0;
    Assert.Equal(new byte[] { 0x80, 0xFF }, metadata.Atqa!.Value.ToArray());
    Assert.Null(AndroidNfcRawConnection.CopyMetadata(null));
    Assert.Empty(AndroidNfcRawConnection.CopyMetadata([])!.Value);
  }

  /// <summary>Preserves command/response bytes and protocol failure statuses without replay or application-level fragmentation.</summary>
  /// <param name="technology">The exact transport requested on a multi-technology discovery.</param>
  /// <returns>Completion of retained-state, byte preservation, exact selection and one-result assertions.</returns>
  [Theory]
  [InlineData(AndroidNfcRawTechnology.IsoDep)]
  [InlineData(AndroidNfcRawTechnology.NfcA)]
  [InlineData(AndroidNfcRawTechnology.NfcB)]
  [InlineData(AndroidNfcRawTechnology.NfcF)]
  [InlineData(AndroidNfcRawTechnology.NfcV)]
  [InlineData(AndroidNfcRawTechnology.MifareClassic)]
  [InlineData(AndroidNfcRawTechnology.MifareUltralight)]
  public async Task ExactTransportRetainsCompleteFramesAndNativeProtocolStatuses(AndroidNfcRawTechnology technology) {
    var host = new Host();
    await using var connection = (await host.OpenAsync(technology)).Value;
    host.Native.Response = [0x6C, 0x10, 0x61, 0x00, 0x69, 0x82];
    var result = await connection.TransceiveAsync(new byte[] { 0, 0xA4, 0, 0 }, mayMutate: false);
    Assert.Equal(technology, host.Requested);
    Assert.Equal(technology, connection.Technology);
    Assert.Equal(new byte[] { 0, 0xA4, 0, 0 }, Assert.Single(host.Native.Commands));
    Assert.Equal(host.Native.Response, result.Value.ToArray());
    host.Native.Response[0] = 0;
    Assert.Equal(0x6C, result.Value[0]);
    Assert.Equal(NfcMutationDisposition.NotAttempted, result.Effects.Mutation);
    Assert.Equal(host.Tag.Id, result.Context.TagId);
    Assert.Same(result, host.Observer.Results.Last());
    Assert.True(host.Native.OnWorker);
    Assert.Equal(1, host.Native.Connects);
    Assert.Equal(0, host.Native.Closes);
    var second = await connection.TransceiveAsync(new byte[] { 1 });
    Assert.Equal(2, host.Native.Commands.Count);
    Assert.Equal(NfcMutationDisposition.Completed, second.Effects.Mutation);
    Assert.True(connection.IsValid);
  }

  /// <summary>Copies mutable caller memory before worker admission so delayed execution cannot change the command.</summary>
  /// <returns>Completion of input-copy and deterministic worker release assertions.</returns>
  [Fact]
  public async Task CopiesCommandBeforeNativePreflightCanBlock() {
    var host = new Host();
    await using var connection = (await host.OpenAsync()).Value;
    using var entered = new ManualResetEventSlim();
    using var finish = new ManualResetEventSlim();
    host.Native.OnMaximum = () => { entered.Set(); Wait(finish); };
    byte[] command = [1, 2, 3];
    var pending = connection.TransceiveAsync(command);
    try {
      Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
      command[0] = 9;
    }
    finally { finish.Set(); }
    Assert.True((await pending).IsSuccess);
    Assert.Equal(new byte[] { 1, 2, 3 }, Assert.Single(host.Native.Commands));
  }

  /// <summary>Checks the exact native request-size boundary before the mutating call without splitting an oversized command.</summary>
  /// <param name="length">The request length relative to the native maximum of four bytes.</param>
  /// <returns>Completion of capacity and precise no-mutation assertions.</returns>
  [Theory]
  [InlineData(4)]
  [InlineData(5)]
  public async Task EnforcesActualNativeMaximumWithoutPartialTransmission(int length) {
    var host = new Host();
    await using var connection = (await host.OpenAsync()).Value;
    var result = await connection.TransceiveAsync(new byte[length]);
    if (length == 4) {
      Assert.True(result.IsSuccess);
      Assert.Single(host.Native.Commands);
      Assert.Equal(NfcMutationDisposition.Completed, result.Effects.Mutation);
    }
    else {
      Assert.Equal(NfcErrorCode.CapacityExceeded, result.Error!.Code);
      Assert.Empty(host.Native.Commands);
      Assert.Equal(NfcMutationDisposition.NotAttempted, result.Effects.Mutation);
    }
  }

  /// <summary>Preserves native empty responses but does not turn a null native response into successful empty data.</summary>
  /// <param name="missing">Whether the boundary returns null rather than an empty valid array.</param>
  /// <returns>Completion of response-shape and completed-mutation assertions.</returns>
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task DistinguishesEmptyFromMissingNativeResponse(bool missing) {
    var host = new Host();
    host.Native.Response = missing ? null : [];
    await using var connection = (await host.OpenAsync()).Value;
    var result = await connection.TransceiveAsync(new byte[] { 1 });
    Assert.Equal(!missing, result.IsSuccess);
    if (missing) Assert.Equal(NfcErrorCode.IoFailure, result.Error!.Code);
    else Assert.Empty(result.Value);
    Assert.Equal(NfcMutationDisposition.Completed, result.Effects.Mutation);
    Assert.Single(host.Native.Commands);
  }

  /// <summary>Reports native timeout absence for NFC-B/V and keeps timeout configuration separate from software deadlines.</summary>
  /// <param name="technology">The requested native transport.</param>
  /// <returns>Completion of technology-specific metadata and native timeout assertions.</returns>
  [Theory]
  [InlineData(AndroidNfcRawTechnology.IsoDep)]
  [InlineData(AndroidNfcRawTechnology.NfcB)]
  [InlineData(AndroidNfcRawTechnology.NfcV)]
  public async Task MetadataAndTimeoutFollowTheSelectedNativeApi(AndroidNfcRawTechnology technology) {
    var host = new Host();
    await using var connection = (await host.OpenAsync(technology)).Value;
    var metadata = (await connection.QueryMetadataAsync()).Value;
    Assert.Equal(technology, metadata.Technology);
    Assert.Equal(4, metadata.MaxTransceiveLength);
    if (technology == AndroidNfcRawTechnology.IsoDep) {
      var iso = Assert.IsType<AndroidIsoDepMetadata>(metadata);
      Assert.True(iso.IsExtendedLengthApduSupported);
      Assert.Null(iso.HighLayerResponse);
      Assert.Equal(new byte[] { 0x80, 0 }, iso.HistoricalBytes!.Value.ToArray());
    }
    else Assert.Null(metadata.NativeTimeoutMilliseconds);
    var configured = await connection.SetNativeTimeoutAsync(456, timeout: TimeSpan.FromSeconds(2));
    if (technology == AndroidNfcRawTechnology.IsoDep) {
      Assert.Equal(456, configured.Value);
      Assert.Equal(456, (await connection.QueryMetadataAsync()).Value.NativeTimeoutMilliseconds);
    }
    else {
      Assert.Equal(NfcErrorCode.Unsupported, configured.Error!.Code);
      Assert.Equal(123, host.Native.Timeout);
    }
    Assert.Empty(host.Native.Commands);
  }

  /// <summary>Rejects absent optional MIFARE transports instead of substituting NFC-A from the same snapshot.</summary>
  /// <param name="technology">The absent optional technology.</param>
  /// <returns>Completion of exact acquisition and no-connect assertions.</returns>
  [Theory]
  [InlineData(AndroidNfcRawTechnology.MifareClassic)]
  [InlineData(AndroidNfcRawTechnology.MifareUltralight)]
  public async Task MissingOptionalTechnologyNeverConnectsAnotherTransport(AndroidNfcRawTechnology technology) {
    var host = new Host { Absent = true };
    var result = await host.OpenAsync(technology);
    Assert.Equal(NfcErrorCode.Unsupported, result.Error!.Code);
    Assert.Equal(technology, host.Requested);
    Assert.Equal(0, host.Native.Connects);
    Assert.False(host.Owner.IsBusy);
  }

  /// <summary>Uses one ownership gate for raw, NDEF and advanced native
  ///   connections and requires explicit release before switching.</summary>
  /// <returns>Completion of cross-surface exclusivity and explicit technology-switch assertions.</returns>
  [Fact]
  public async Task RawAndNativeAcquisitionsCannotOverlap() {
    var host = new Host();
    await using var first = (await host.OpenAsync()).Value;
    Assert.Equal(NfcErrorCode.Busy, (await host.OpenAsync(AndroidNfcRawTechnology.NfcA)).Error!.Code);
    var competing = await host.Owner.OpenAsync(() => host.Native, Host.Map,
      NfcOperationContext.Create(host.Tag.SessionId, host.Tag.Id), new(() => null, (_, _) => { }, _ => { }), null, default);
    Assert.Equal(NfcErrorCode.Busy, competing.Error!.Code);
    Assert.Equal(1, host.Native.Connects);
    Assert.True((await first.CloseAsync()).IsSuccess);
    Assert.False(first.IsValid);
    Assert.Equal(NfcErrorCode.InvalidTag, (await first.QueryMetadataAsync()).Error!.Code);
    await using var second = (await host.OpenAsync(AndroidNfcRawTechnology.NfcA)).Value;
    Assert.Equal(AndroidNfcRawTechnology.NfcA, second.Technology);
    Assert.Equal(2, host.Native.Connects);
    Assert.Equal(1, host.Native.Closes);
  }

  /// <summary>Interrupts blocked RF independently, rejects concurrent commands and preserves unknown effects without replay.</summary>
  /// <param name="deadline">Whether a software deadline rather than caller cancellation ends the operation.</param>
  /// <returns>Completion of interruption, quarantine, single-outcome and confirmed release assertions.</returns>
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task InterruptsBlockedRawCommandWithoutReleasingItsGateEarly(bool deadline) {
    var host = new Host();
    await using var connection = (await host.OpenAsync()).Value;
    using var entered = new ManualResetEventSlim();
    using var finish = new ManualResetEventSlim();
    using var cancellation = new CancellationTokenSource();
    host.Native.OnExchange = () => { entered.Set(); Wait(finish); };
    var pending = connection.TransceiveAsync(new byte[] { 1 }, cancellationToken: cancellation.Token,
      timeout: deadline ? TimeSpan.FromSeconds(1) : null);
    try {
      Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
      Assert.Equal(NfcErrorCode.Busy, (await connection.QueryMetadataAsync()).Error!.Code);
      if (!deadline) await cancellation.CancelAsync();
      var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
      Assert.Equal(deadline ? NfcErrorCode.Timeout : NfcErrorCode.Cancelled, result.Error!.Code);
      Assert.Equal(NfcMutationDisposition.OutcomeUnknown, result.Effects.Mutation);
      await host.Native.Closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
      Assert.True(host.Owner.IsBusy);
      Assert.Equal(NfcErrorCode.Busy, (await host.OpenAsync()).Error!.Code);
      Assert.Single(host.Native.Commands);
      Assert.Same(result, await pending);
    }
    finally { finish.Set(); }
    Assert.True((await connection.CloseAsync()).IsSuccess);
    Assert.False(host.Owner.IsBusy);
  }

  /// <summary>Prevents native transmission when cancellation wins while the native size getter is still blocked.</summary>
  /// <returns>Completion of independent close, preflight effect and no-command assertions.</returns>
  [Fact]
  public async Task CancellationDuringPreflightNeverTransmitsOrClaimsMutation() {
    var host = new Host();
    await using var connection = (await host.OpenAsync()).Value;
    using var entered = new ManualResetEventSlim();
    using var finish = new ManualResetEventSlim();
    using var cancellation = new CancellationTokenSource();
    host.Native.OnMaximum = () => { entered.Set(); Wait(finish); };
    var pending = connection.TransceiveAsync(new byte[] { 1 }, cancellationToken: cancellation.Token);
    try {
      Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
      await cancellation.CancelAsync();
      var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
      Assert.Equal(NfcErrorCode.Cancelled, result.Error!.Code);
      Assert.Equal(NfcMutationDisposition.NotAttempted, result.Effects.Mutation);
      await host.Native.Closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
      Assert.True(host.Owner.IsBusy);
    }
    finally { finish.Set(); }
    Assert.True((await connection.CloseAsync()).IsSuccess);
    Assert.Empty(host.Native.Commands);
  }

  /// <summary>Classifies raw native failures once, retains uncertain effects and invalidates only a lost discovery.</summary>
  /// <param name="lost">Whether native RF reports tag loss instead of an ordinary I/O error.</param>
  /// <returns>Completion of native failure, no-replay, invalidation notification and cleanup assertions.</returns>
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task NativeFailurePreservesUnknownEffectsAndNeverReplays(bool lost) {
    var host = new Host();
    await using var connection = (await host.OpenAsync()).Value;
    var notified = new TaskCompletionSource<NfcInvalidatedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
    var notifications = 0;
    connection.Invalidated += (_, args) => {
      Assert.False(connection.IsValid);
      Interlocked.Increment(ref notifications);
      notified.TrySetResult(args);
    };
    host.Native.OnExchange = () => {
      if (lost) throw new NfcConnectionException(new(NfcErrorCode.TagLost, "test.raw.lost", "test.native"));
      throw new IOException("Intentional native RF failure.");
    };
    var result = await connection.TransceiveAsync(new byte[] { 1 });
    Assert.Equal(lost ? NfcErrorCode.TagLost : NfcErrorCode.IoFailure, result.Error!.Code);
    Assert.Equal(NfcMutationDisposition.OutcomeUnknown, result.Effects.Mutation);
    Assert.Equal(!lost, host.Tag.IsValid);
    var invalidated = await notified.Task.WaitAsync(TimeSpan.FromSeconds(5));
    Assert.Equal(lost ? NfcInvalidationReason.TagLost : NfcInvalidationReason.SystemEnded, invalidated.Reason);
    Assert.Equal(1, notifications);
    Assert.Single(host.Native.Commands);
    Assert.Equal(1, host.Native.Closes);
    Assert.False(host.Owner.IsBusy);
    Assert.Same(result, host.Observer.Results.Last());
  }

  /// <summary>Preserves completed raw effects while surfacing close failure and rejecting a conflicting lease.</summary>
  /// <returns>Completion of cleanup quarantine and deterministic disposal-failure assertions.</returns>
  [Fact]
  public async Task FailedCleanupIsNotNativeSuccess() {
    var host = new Host();
    var connection = (await host.OpenAsync()).Value;
    var exchange = await connection.TransceiveAsync(new byte[] { 1 });
    Assert.Equal(NfcMutationDisposition.Completed, exchange.Effects.Mutation);
    host.Native.FailClose = true;
    var closed = await connection.CloseAsync();
    Assert.Equal(NfcErrorCode.ResourceFailure, closed.Error!.Code);
    Assert.NotNull(closed.Effects.CleanupError);
    Assert.Equal(NfcErrorCode.ResourceFailure, (await host.OpenAsync()).Error!.Code);
    await Assert.ThrowsAsync<IOException>(async () => await connection.DisposeAsync());
  }

  /// <summary>Rejects invalid arguments, disposed leases and expired tag lifetimes without issuing native commands.</summary>
  /// <returns>Completion of managed argument/disposal and stale-lifetime assertions.</returns>
  [Fact]
  public async Task ValidatesEveryManagedEntryAndNeverRevivesExpiredTags() {
    var host = new Host();
    Assert.Throws<ArgumentOutOfRangeException>(() => { _ = host.OpenAsync((AndroidNfcRawTechnology)999); });
    Assert.Throws<ArgumentOutOfRangeException>(() => { _ = host.OpenAsync(timeout: TimeSpan.Zero); });
    var connection = (await host.OpenAsync()).Value;
    Assert.Throws<ArgumentException>(() => { _ = connection.TransceiveAsync(ReadOnlyMemory<byte>.Empty); });
    Assert.Throws<ArgumentOutOfRangeException>(() => { _ = connection.SetNativeTimeoutAsync(0); });
    Assert.Throws<ArgumentOutOfRangeException>(() => { _ = connection.QueryMetadataAsync(timeout: TimeSpan.Zero); });
    await connection.DisposeAsync();
    await connection.DisposeAsync();
    Assert.Throws<ObjectDisposedException>(() => { _ = connection.QueryMetadataAsync(); });
    Assert.Throws<ObjectDisposedException>(() => { _ = connection.TransceiveAsync(new byte[] { 1 }); });
    Assert.Throws<ObjectDisposedException>(() => { _ = connection.SetNativeTimeoutAsync(1); });
    Assert.Throws<ObjectDisposedException>(() => { _ = connection.CloseAsync(); });
    host.Tag.Invalidate(NfcInvalidationReason.Replaced);
    Assert.Equal(NfcErrorCode.InvalidTag, (await host.OpenAsync()).Error!.Code);
    Assert.Empty(host.Native.Commands);
    Assert.Equal(1, host.Native.Connects);
    host.Disposed = true;
    Assert.Throws<ObjectDisposedException>(() => { _ = host.OpenAsync(); });
  }

  /// <summary>Skips RF and lookup when the caller has already cancelled an acquisition or command.</summary>
  /// <returns>Completion of typed cancellation, no-mutation and no-transmission assertions.</returns>
  [Fact]
  public async Task PreCancelledAcquisitionAndCommandNeverTransmit() {
    var host = new Host();
    using var cancellation = new CancellationTokenSource();
    await cancellation.CancelAsync();
    Assert.Equal(NfcErrorCode.Cancelled, (await host.OpenAsync(token: cancellation.Token)).Error!.Code);
    Assert.Equal(0, host.Native.Connects);
    Assert.Null(await host.Owner.WaitForCleanupAsync());
    await using var connection = (await host.OpenAsync()).Value;
    var result = await connection.TransceiveAsync(new byte[] { 1 }, cancellationToken: cancellation.Token);
    Assert.Equal(NfcErrorCode.Cancelled, result.Error!.Code);
    Assert.Equal(NfcMutationDisposition.NotAttempted, result.Effects.Mutation);
    Assert.Empty(host.Native.Commands);
  }

  /// <summary>Bounds intentionally blocked native test calls so an assertion failure cannot leave an unbounded worker.</summary>
  /// <param name="signal">The release signal controlled by the test's finally block.</param>
  /// <exception cref="TimeoutException">The test failed to release its native worker within fifteen seconds.</exception>
  private static void Wait(ManualResetEventSlim signal) {
    if (!signal.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Raw test worker was not released.");
  }

  /// <summary>Supplies the real raw facade, observer and shared exclusive engine around a replaceable native boundary.</summary>
  private sealed class Host {
    /// <summary>Gets the shared raw/native/NDEF resource gate.</summary>
    internal NfcConnectionOwner Owner { get; } = new(NullLogger.Instance);
    /// <summary>Gets the recorded native RF boundary.</summary>
    internal Technology Native { get; } = new();
    /// <summary>Gets committed public outcomes.</summary>
    internal Observer Observer { get; } = new();
    /// <summary>Gets a discovery containing multiple native technologies and an unknown metadata-only technology.</summary>
    internal NfcDiscoveredTag Tag { get; } = new(Guid.NewGuid(), new(null,
      ["android.nfc.tech.NfcA", "android.nfc.tech.IsoDep", "android.nfc.tech.NfcBarcode", "vendor.Unknown"],
      [NfcProtocol.Iso7816], new(NfcNdefSupport.Unsupported, null, null, null, NfcDataProvenance.Cached),
      new(NfcDataProvenance.NoData, null)));
    /// <summary>Retains activity-free session services used by the production raw facade.</summary>
    private readonly NfcTagContext _services;
    /// <summary>Gets or sets whether lookup reports the requested technology absent.</summary>
    internal bool Absent { get; set; }
    /// <summary>Gets or sets managed owner disposal.</summary>
    internal bool Disposed { get; set; }
    /// <summary>Gets the exact technology requested at the worker lookup boundary.</summary>
    internal AndroidNfcRawTechnology Requested { get; private set; }

    /// <summary>Creates production dispatch, completion and lifetime services without a fake platform scanner.</summary>
    internal Host() {
      var executor = new NfcOperationExecutor(new NfcEventDispatcher(action => {
        action();
        return Task.CompletedTask;
      }), [Observer]);
      _services = new(Tag.SessionId, Owner, executor, () => ObjectDisposedException.ThrowIf(Disposed, this),
        action => action(), () => null, (tag, error) => tag.Invalidate(NfcInvalidationReason.TagLost, error));
    }

    /// <summary>Invokes production acquisition while replacing only exact native lookup and RF calls.</summary>
    /// <param name="technology">The explicitly selected native technology.</param>
    /// <param name="timeout">The optional software acquisition deadline.</param>
    /// <param name="token">The caller's acquisition cancellation.</param>
    /// <returns>The production retained raw facade or its committed failure.</returns>
    internal Task<NfcResult<IAndroidNfcRawConnection>> OpenAsync(
      AndroidNfcRawTechnology technology = AndroidNfcRawTechnology.IsoDep,
      TimeSpan? timeout = null, CancellationToken token = default) =>
      AndroidNfcRawConnection.OpenAsync(Tag, _services, technology, () => {
        Requested = technology;
        if (Absent) throw new NfcConnectionException(new(NfcErrorCode.Unsupported, "android.technology.unavailable"));
        Native.Kind = technology;
        return Native;
      }, Map, timeout, token);

    /// <summary>Classifies intentional I/O boundary failures, not arbitrary programming exceptions.</summary>
    /// <param name="error">The native-boundary failure.</param>
    /// <returns>A typed I/O failure, or null for a programming exception.</returns>
    internal static NfcError? Map(Exception error) => error is IOException
      ? new(NfcErrorCode.IoFailure, "test.raw.io") : null;
  }

  /// <summary>Records the same committed outcomes returned to callers without submitting another operation.</summary>
  private sealed class Observer : INfcOperationObserver {
    /// <summary>Gets public operation results in delivery order.</summary>
    internal List<NfcResult> Results { get; } = [];
    /// <inheritdoc />
    public void OnCompleted(NfcResult result) => Results.Add(result);
  }

  /// <summary>Replaces only native connection, metadata, timeout and RF calls, retaining production orchestration.</summary>
  internal sealed class Technology : IAndroidNfcRawTechnology, INfcConnectionTransport<IAndroidNfcRawTechnology> {
    /// <summary>Gets or sets the exact transport selected by worker lookup.</summary>
    internal AndroidNfcRawTechnology Kind { get; set; }
    /// <summary>Gets or sets the raw response, including empty and invalid null responses.</summary>
    internal byte[]? Response { get; set; } = [0x90, 0];
    /// <summary>Gets full commands in native call order.</summary>
    internal List<byte[]> Commands { get; } = [];
    /// <summary>Gets or sets native preflight synchronization.</summary>
    internal Action? OnMaximum { get; set; }
    /// <summary>Gets or sets raw exchange synchronization.</summary>
    internal Action? OnExchange { get; set; }
    /// <summary>Gets or sets whether native release fails.</summary>
    internal bool FailClose { get; set; }
    /// <summary>Gets whether all native calls observed worker execution.</summary>
    internal bool OnWorker { get; private set; } = true;
    /// <summary>Gets native connection count.</summary>
    internal int Connects { get; private set; }
    /// <summary>Gets native close count.</summary>
    internal int Closes { get; private set; }
    /// <summary>Gets the configured native timeout, when supported.</summary>
    internal int Timeout { get; private set; } = 123;
    /// <summary>Signals independent native close without releasing an intentionally blocked RF worker.</summary>
    internal TaskCompletionSource Closed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    /// <inheritdoc />
    public IAndroidNfcRawTechnology Native => this;
    /// <inheritdoc />
    public int MaxTransceiveLength {
      get { OnMaximum?.Invoke(); return 4; }
    }
    /// <inheritdoc />
    public void Connect() { OnWorker &= Thread.CurrentThread.IsThreadPoolThread; Connects++; }
    /// <inheritdoc />
    public void Close() {
      Closes++;
      Closed.TrySetResult();
      if (FailClose) throw new IOException("Intentional native close failure.");
    }
    /// <summary>Leaves this test-owned RF boundary available for counter assertions and explicit switching.</summary>
    public void Dispose() { }
    /// <inheritdoc />
    public byte[]? Transceive(byte[] command) {
      OnWorker &= Thread.CurrentThread.IsThreadPoolThread;
      Commands.Add(command.ToArray());
      OnExchange?.Invoke();
      return Response;
    }
    /// <inheritdoc />
    public AndroidNfcRawMetadata QueryMetadata() => Kind switch {
      AndroidNfcRawTechnology.NfcB => new AndroidNfcBMetadata(4, [], []),
      AndroidNfcRawTechnology.NfcV => new AndroidNfcVMetadata(4, 0, 1),
      _ => new AndroidIsoDepMetadata(4, Timeout, true, [0x80, 0], null)
    };
    /// <inheritdoc />
    public int? SetTimeout(int milliseconds) {
      if (Kind is AndroidNfcRawTechnology.NfcB or AndroidNfcRawTechnology.NfcV) return null;
      Timeout = milliseconds;
      return Timeout;
    }
  }
}
