using Microsoft.Extensions.Logging.Abstractions;

namespace Nementis.Maui.NFC.Tests;

/// <summary>Exercises production NDEF workflows and connection workers while substituting only native RF calls.</summary>
public sealed class NdefOperationTests {
  /// <summary>Proves live B differs from cached A without changing discovery data or publishing another operation.</summary>
  /// <returns>Completion of live provenance, immutable cache and single-observer assertions.</returns>
  [Fact]
  public async Task LiveReadDoesNotReturnOrModifyDiscoveryCache() {
    var host = new Host();
    host.Native.Message = Message("B");
    var result = await host.Ndef.ReadAsync();
    Assert.True(result.IsSuccess);
    Assert.Equal(NfcDataProvenance.Live, result.Value.Provenance);
    Assert.Equal("B", Text(result.Value.Message!));
    Assert.Equal("A", Text(host.Tag.Snapshot.NdefData.Message!));
    Assert.Same(result, Assert.Single(host.Observer.Results));
    Assert.Equal(host.Tag.Id, result.Context.TagId);
    Assert.Equal(host.Tag.SessionId, result.Context.SessionId);
    Assert.Equal(1, host.Native.Reads);
    AssertReleased(host);
  }

  /// <summary>Represents native absence as live null, never cached A or an empty successful message.</summary>
  /// <returns>Completion of live-null and cache-preservation assertions.</returns>
  [Fact]
  public async Task NullLiveMessageHasLiveProvenanceWithoutFallback() {
    var host = new Host();
    host.Native.Message = null;
    var result = await host.Ndef.ReadAsync();
    Assert.True(result.IsSuccess);
    Assert.Null(result.Value.Message);
    Assert.Equal(NfcDataProvenance.Live, result.Value.Provenance);
    Assert.NotNull(host.Tag.Snapshot.NdefData.Message);
    AssertReleased(host);
  }

  /// <summary>Queries metadata without reading payloads or falsely relabeling Android-style cached getters as live.</summary>
  /// <returns>Completion of cached status freshness and no-live-read assertions.</returns>
  [Fact]
  public async Task QueryStatusRetainsNativeFreshnessAndDoesNotReadMessage() {
    var host = new Host();
    host.Native.Status = new(NfcNdefSupport.Supported, false, 73, true, NfcDataProvenance.Cached);
    var result = await host.Ndef.QueryStatusAsync();
    Assert.Equal(host.Native.Status, result.Value);
    Assert.Equal(NfcDataProvenance.Cached, result.Value.Provenance);
    Assert.Equal(0, host.Native.Reads);
    AssertReleased(host);
  }

  /// <summary>Uses the native serialized size, rather than payload or portable length, at capacity boundaries.</summary>
  /// <param name="extraByte">Zero means exactly-at-capacity; one exceeds capacity by one native byte.</param>
  /// <returns>Completion of full-message byte preservation and exact capacity assertions.</returns>
  [Theory]
  [InlineData(0)]
  [InlineData(1)]
  public async Task WriteUsesExactNativeLengthAndPreservesAllRecords(int extraByte) {
    var host = new Host();
    var message = new NfcNdefMessage([
      new(NfcNdefTypeNameFormat.Mime, [0x61, 0x2F, 0x62], [0x00, 0xFF], [0xFF, 0x00, 0x80]),
      new(NfcNdefTypeNameFormat.Unknown, [], null, new byte[256])
    ]);
    var bytes = NfcNdefSerializer.Serialize(message);
    host.Native.NativeLength = bytes.Length + 1;
    host.Native.Status = host.Native.Status with { CapacityBytes = host.Native.NativeLength - extraByte };
    var result = await host.Ndef.WriteAsync(message, new());
    Assert.Equal(bytes, host.Native.PreparedBytes);
    if (extraByte == 0) {
      Assert.True(result.IsSuccess);
      Assert.Equal(bytes, host.Native.WrittenBytes);
      Assert.Equal(NfcMutationDisposition.Completed, result.Effects.Mutation);
      Assert.Equal(1, host.Native.Writes);
    }
    else {
      Assert.Equal(NfcErrorCode.CapacityExceeded, result.Error!.Code);
      Assert.Equal(NfcMutationDisposition.NotAttempted, result.Effects.Mutation);
      Assert.Equal(0, host.Native.Writes);
    }
    Assert.Equal(0, host.Native.Reads);
    Assert.True(host.Native.PreparedDisposed);
    AssertReleased(host);
  }

  /// <summary>Rejects a cached native read-only limit before any transmission.</summary>
  /// <returns>Completion of read-only disposition and no-write assertions.</returns>
  [Fact]
  public async Task ReadOnlyTagIsNotWrittenFormattedOrLocked() {
    var host = new Host();
    host.Native.Status = host.Native.Status with { IsWritable = false };
    var result = await host.Ndef.WriteAsync(Message("B"), new(true));
    Assert.Equal(NfcErrorCode.ReadOnly, result.Error!.Code);
    Assert.Equal(NfcMutationDisposition.NotAttempted, result.Effects.Mutation);
    Assert.Equal(0, host.Native.Writes);
    Assert.Equal(0, host.Native.Reads);
    AssertReleased(host);
  }

  /// <summary>Rejects empty lists and invalid TNFs before technology lookup or native preparation.</summary>
  /// <param name="empty">Whether to submit an empty message rather than a reserved TNF.</param>
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public void InvalidWriteNeverAcquiresNativeTechnology(bool empty) {
    var host = new Host();
    var message = empty ? new NfcNdefMessage([])
      : new NfcNdefMessage([new(NfcNdefTypeNameFormat.Reserved, [], null, [])]);
    Assert.Throws<ArgumentException>(() => { _ = host.Ndef.WriteAsync(message, new()); });
    Assert.Equal(0, host.Lookups);
    Assert.Equal(0, host.Native.Writes);
    Assert.Empty(host.Observer.Results);
  }

  /// <summary>Allows an explicitly constructed Empty record without treating an empty record list as erase.</summary>
  /// <returns>Completion of explicit empty-record wire and mutation assertions.</returns>
  [Fact]
  public async Task ExplicitEmptyRecordCanBeWritten() {
    var host = new Host();
    var result = await host.Ndef.WriteAsync(new([new(NfcNdefTypeNameFormat.Empty, [], null, [])]), new());
    Assert.True(result.IsSuccess);
    Assert.Equal(new byte[] { 0xD0, 0x00, 0x00 }, host.Native.WrittenBytes);
    AssertReleased(host);
  }

  /// <summary>Separates successful mutation from matched, mismatched, missing and failed verification, without replay.</summary>
  /// <param name="verification">The deterministic native read-back scenario.</param>
  /// <returns>Completion of verification-state, write-count and mutation-preservation assertions.</returns>
  [Theory]
  [InlineData("matched")]
  [InlineData("mismatched")]
  [InlineData("null")]
  [InlineData("failure")]
  [InlineData("lost")]
  [InlineData("malformed")]
  public async Task VerificationNeverUndoesOrRetriesCompletedWrite(string verification) {
    var host = new Host();
    var expected = Message("B");
    host.Native.Message = verification == "matched" ? expected : verification == "null" ? null
      : verification == "malformed" ? new([]) : Message("C");
    if (verification == "failure") host.Native.OnRead = () => throw new IOException();
    if (verification == "lost") host.Native.OnRead = () =>
      throw new NfcConnectionException(new(NfcErrorCode.TagLost, "test.tag.lost"));
    var result = await host.Ndef.WriteAsync(expected, new(true));
    Assert.Equal(NfcMutationDisposition.Completed, result.Effects.Mutation);
    Assert.Equal(1, host.Native.Writes);
    Assert.Equal(1, host.Native.Reads);
    var state = verification == "matched" ? NfcVerificationState.Matched
      : verification == "mismatched" ? NfcVerificationState.Mismatched : NfcVerificationState.Unavailable;
    Assert.Equal(state, result.Effects.Verification!.State);
    Assert.Equal(verification == "matched", result.IsSuccess);
    if (!result.IsSuccess) Assert.Equal(result.Error, result.Effects.Verification.Error);
    if (verification == "null") {
      Assert.Equal((NfcErrorCode.IoFailure, "ndef.verify.unavailable", NfcReasonCodes.VerificationUnavailable),
        (result.Error!.Code, result.Error.ReasonCode, result.Error.PortableReasonCode));
    }
    if (verification == "lost") Assert.False(host.Tag.IsValid);
    Assert.Same(result, Assert.Single(host.Observer.Results));
    AssertReleased(host);
  }

  /// <summary>
  ///   Reads once more around the native NDEF cache when the same-connection read-back returns no message (Android 16
  ///   stale NDEF length), classifying the fresh content and never writing twice.
  /// </summary>
  /// <param name="fresh">The message observed by the fresh read: equal, different, absent or malformed.</param>
  /// <returns>Completion of single-write, fresh-read and classification assertions.</returns>
  [Theory]
  [InlineData("matched")]
  [InlineData("mismatched")]
  [InlineData("null")]
  [InlineData("malformed")]
  public async Task NullReadBackReadsFreshOnceBeforeClassifying(string fresh) {
    var host = new Host();
    var expected = Message("B");
    host.Native.Message = null;
    host.Native.FreshRead = () => fresh == "matched" ? expected : fresh == "mismatched" ? Message("C")
      : fresh == "malformed" ? new([]) : null;
    var result = await host.Ndef.WriteAsync(expected, new(true));
    Assert.Equal(NfcMutationDisposition.Completed, result.Effects.Mutation);
    Assert.Equal(1, host.Native.Writes);
    Assert.Equal(1, host.Native.FreshReads);
    Assert.Equal(1, host.Native.Reads);
    var state = fresh == "matched" ? NfcVerificationState.Matched
      : fresh == "mismatched" ? NfcVerificationState.Mismatched : NfcVerificationState.Unavailable;
    Assert.Equal(state, result.Effects.Verification!.State);
    Assert.Equal(fresh == "matched", result.IsSuccess);
    var reason = fresh switch {
      "mismatched" => "ndef.verify.mismatch",
      "null" => "ndef.verify.unavailable",
      "malformed" => "ndef.read.invalid",
      _ => null
    };
    Assert.Equal(reason, result.Error?.ReasonCode);
    AssertReleased(host);
  }

  /// <summary>Reports a failed fresh read-back as unavailable verification, keeping the completed write.</summary>
  /// <returns>Completion of unavailable-verification and no-replay assertions.</returns>
  [Fact]
  public async Task FailedFreshReadReportsUnavailableVerification() {
    var host = new Host();
    host.Native.Message = null;
    host.Native.FreshRead = () => throw new IOException();
    var result = await host.Ndef.WriteAsync(Message("B"), new(true));
    Assert.Equal(NfcMutationDisposition.Completed, result.Effects.Mutation);
    Assert.Equal(NfcVerificationState.Unavailable, result.Effects.Verification!.State);
    Assert.Equal("test.native.io", result.Error!.ReasonCode);
    Assert.Equal(1, host.Native.Writes);
  }

  /// <summary>Parses the Type 2 data area TLVs used by the Android fresh read-back (NFC Forum Type 2, page 4 onward).</summary>
  /// <param name="area">The data area in hex, padded with zeros to whole READ blocks.</param>
  /// <param name="message">The expected NDEF TLV value in hex, or null for no message.</param>
  /// <param name="reads">The expected number of sixteen-byte READ commands.</param>
  [Theory]
  [InlineData("0300FE", null, 1)]
  [InlineData("FE", null, 1)]
  [InlineData("0000030AD1010654026E656E6F6BFE", "D1010654026E656E6F6B", 1)]
  [InlineData("0103A00C34030AD1010654026E656E6F6BFE", "D1010654026E656E6F6B", 2)]
  [InlineData("03FF0002ABCDFE", "ABCD", 1)]
  public void Type2TlvParserReadsOnlyTheNeededBlocks(string area, string? message, int reads) {
    var bytes = Convert.FromHexString(area.PadRight(64, '0'));
    var pages = new List<int>();
    var result = NfcType2NdefTlv.ReadMessage(page => {
      pages.Add(page);
      return bytes.AsSpan((page - 4) * 4, 16).ToArray();
    }, 64);
    Assert.Equal(message, result is null ? null : Convert.ToHexString(result));
    Assert.Equal(Enumerable.Range(0, reads).Select(index => 4 + index * 4), pages);
  }

  /// <summary>Rejects a data area whose TLVs never reach an NDEF TLV within the allowed span.</summary>
  [Fact]
  public void Type2TlvParserRejectsOverrunningTlvs() {
    var error = Assert.Throws<NfcConnectionException>(() => NfcType2NdefTlv.ReadMessage(_ => new byte[16], 32));
    Assert.Equal((NfcErrorCode.InvalidData, "ndef.type2.tlv.invalid"), (error.Error.Code, error.Error.ReasonCode));
    var truncated = Assert.Throws<NfcConnectionException>(() => NfcType2NdefTlv.ReadMessage(_ => new byte[4], 64));
    Assert.Equal("ndef.type2.tlv.invalid", truncated.Error.ReasonCode);
  }

  /// <summary>Checks verification includes type, identifier and record order rather than comparing payload text alone.</summary>
  /// <param name="difference">The non-payload field changed by the native read-back.</param>
  /// <returns>Completion of full-record verification and no-replay assertions.</returns>
  [Theory]
  [InlineData("type")]
  [InlineData("identifier")]
  [InlineData("order")]
  public async Task VerificationComparesCompleteOrderedRecords(string difference) {
    var host = new Host();
    var first = new NfcNdefRecord(NfcNdefTypeNameFormat.External, [0x61], [0x01], [0x00, 0xFF]);
    var second = new NfcNdefRecord(NfcNdefTypeNameFormat.Unknown, [], null, [0xFF, 0x00]);
    var expected = new NfcNdefMessage([first, second]);
    host.Native.Message = difference == "order" ? new([second, first]) : new([
      new NfcNdefRecord(first.TypeNameFormat, difference == "type" ? [0x62] : first.Type,
        difference == "identifier" ? [0x02] : first.Identifier, first.Payload),
      second
    ]);
    var result = await host.Ndef.WriteAsync(expected, new(true));
    Assert.Equal(NfcErrorCode.InvalidData, result.Error!.Code);
    Assert.Equal(NfcMutationDisposition.Completed, result.Effects.Mutation);
    Assert.Equal(NfcVerificationState.Mismatched, result.Effects.Verification!.State);
    Assert.Equal(1, host.Native.Writes);
    AssertReleased(host);
  }

  /// <summary>Preserves the strongest known effect for connect, prepare, status, read, write and close failures.</summary>
  /// <param name="phase">The native phase raising a classified failure.</param>
  /// <returns>Completion of precise effects, cleanup reporting and no-retry assertions.</returns>
  [Theory]
  [InlineData("connect")]
  [InlineData("prepare")]
  [InlineData("status")]
  [InlineData("read")]
  [InlineData("write")]
  [InlineData("close")]
  public async Task NativeFailuresPreserveKnownEffects(string phase) {
    var host = new Host();
    Action fail = () => throw new IOException();
    switch (phase) {
      case "connect": host.Native.OnConnect = fail; break;
      case "prepare": host.Native.OnPrepare = fail; break;
      case "status": host.Native.OnStatus = fail; break;
      case "read": host.Native.OnRead = fail; break;
      case "write": host.Native.OnWrite = fail; break;
      case "close": host.Native.OnClose = fail; break;
    }
    var result = phase == "read" ? await host.Ndef.ReadAsync()
      : await host.Ndef.WriteAsync(Message("B"), new());
    Assert.Equal(phase == "close" ? NfcErrorCode.ResourceFailure : NfcErrorCode.IoFailure, result.Error!.Code);
    Assert.Equal(phase == "write" ? NfcMutationDisposition.OutcomeUnknown
      : phase == "close" ? NfcMutationDisposition.Completed : NfcMutationDisposition.NotAttempted,
      result.Effects.Mutation);
    Assert.Equal(phase is "write" or "close" ? 1 : 0, host.Native.Writes);
    Assert.Equal(1, host.Native.Closes);
    Assert.Equal(phase == "close", host.Owner.IsBusy);
    if (phase == "close") Assert.Equal(NfcErrorCode.ResourceFailure, result.Effects.CleanupError!.Code);
    Assert.Same(result, Assert.Single(host.Observer.Results));
  }

  /// <summary>Retains both matched verification and completed mutation when required cleanup fails.</summary>
  /// <returns>Completion of cleanup-failure and independent effect assertions.</returns>
  [Fact]
  public async Task CleanupFailurePreservesCompletedAndVerifiedWrite() {
    var host = new Host();
    host.Native.Message = Message("B");
    host.Native.OnClose = () => throw new IOException();
    var result = await host.Ndef.WriteAsync(Message("B"), new(true));
    Assert.Equal(NfcErrorCode.ResourceFailure, result.Error!.Code);
    Assert.Equal(NfcMutationDisposition.Completed, result.Effects.Mutation);
    Assert.Equal(NfcVerificationState.Matched, result.Effects.Verification!.State);
    Assert.NotNull(result.Effects.CleanupError);
    Assert.True(host.Owner.IsBusy);
    Assert.Equal(NfcErrorCode.ResourceFailure, (await host.Ndef.ReadAsync()).Error!.Code);
    Assert.Equal(1, host.Lookups);
  }

  /// <summary>Closes independently during connect, preflight, write or verification and prevents later transmission.</summary>
  /// <param name="phase">The blocked native phase when cancellation commits.</param>
  /// <returns>Completion of cancellation, resource quarantine and stable known-effect assertions.</returns>
  [Theory]
  [InlineData("connect")]
  [InlineData("status")]
  [InlineData("write")]
  [InlineData("verification")]
  public async Task CancellationPreservesPhaseSpecificEffects(string phase) {
    var host = new Host();
    using var entered = new ManualResetEventSlim();
    using var finish = new ManualResetEventSlim();
    using var closed = new ManualResetEventSlim();
    using var cancellation = new CancellationTokenSource();
    Action block = () => {
      entered.Set();
      if (!finish.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Test worker was not released.");
    };
    if (phase == "connect") host.Native.OnConnect = block;
    if (phase == "status") host.Native.OnStatus = block;
    if (phase == "write") host.Native.OnWrite = block;
    if (phase == "verification") host.Native.OnRead = block;
    host.Native.OnClose = closed.Set;
    var pending = host.Ndef.WriteAsync(Message("B"), new(true), cancellation.Token);
    try {
      Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
      await cancellation.CancelAsync();
      Assert.True(closed.Wait(TimeSpan.FromSeconds(5)));
      Assert.True(host.Owner.IsBusy);
      Assert.Equal(NfcErrorCode.Busy, (await host.Ndef.ReadAsync()).Error!.Code);
    }
    finally {
      finish.Set();
    }
    var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
    Assert.Equal(NfcErrorCode.Cancelled, result.Error!.Code);
    Assert.Equal(phase == "write" ? NfcMutationDisposition.OutcomeUnknown
      : phase == "verification" ? NfcMutationDisposition.Completed : NfcMutationDisposition.NotAttempted,
      result.Effects.Mutation);
    Assert.Equal(phase is "write" or "verification" ? 1 : 0, host.Native.Writes);
    if (phase == "verification") {
      Assert.Equal(NfcVerificationState.Unavailable, result.Effects.Verification!.State);
      Assert.Equal(NfcErrorCode.Cancelled, result.Effects.Verification.Error!.Code);
    }
    Assert.Same(result, await pending);
    Assert.Null(await host.Owner.WaitForCleanupAsync());
    Assert.False(host.Owner.IsBusy);
  }

  /// <summary>Pre-cancelled operations perform no lookup, connect or native mutation.</summary>
  /// <returns>Completion of no-native-work and single-outcome assertions.</returns>
  [Fact]
  public async Task PreCancelledWriteDoesNotAcquireOrWrite() {
    var host = new Host();
    using var cancellation = new CancellationTokenSource();
    await cancellation.CancelAsync();
    var result = await host.Ndef.WriteAsync(Message("B"), new(true), cancellation.Token);
    Assert.Equal(NfcErrorCode.Cancelled, result.Error!.Code);
    Assert.Equal(NfcMutationDisposition.NotAttempted, result.Effects.Mutation);
    Assert.Equal(0, host.Lookups);
    Assert.Same(result, Assert.Single(host.Observer.Results));
  }

  /// <summary>Does not acquire another technology for absent NDEF, expired lifetimes or competing retained leases.</summary>
  /// <param name="condition">The admission condition preventing native NDEF acquisition.</param>
  /// <returns>Completion of typed availability, no-substitution and ownership assertions.</returns>
  [Theory]
  [InlineData("unsupported")]
  [InlineData("invalid")]
  [InlineData("busy")]
  public async Task UnsupportedInvalidOrBusyTagNeverWrites(string condition) {
    var host = new Host();
    if (condition == "unsupported") host.Unsupported = true;
    if (condition == "invalid") host.Tag.Invalidate(NfcInvalidationReason.Stopped);
    NfcConnectionLease<INfcNdefTechnology>? retained = null;
    if (condition == "busy") retained = (await host.Owner.OpenAsync<INfcNdefTechnology>(() => host.Native,
      Host.Map, NfcOperationContext.Create(host.Tag.SessionId, host.Tag.Id),
      new(() => null, (_, _) => { }, _ => { }), null, default)).Value;
    var result = await host.Ndef.WriteAsync(Message("B"), new());
    Assert.Equal(condition == "unsupported" ? NfcErrorCode.Unsupported
      : condition == "invalid" ? NfcErrorCode.SessionEnded : NfcErrorCode.Busy, result.Error!.Code);
    Assert.Equal(NfcMutationDisposition.NotAttempted, result.Effects.Mutation);
    Assert.Equal(0, host.Native.Writes);
    if (retained is not null) {
      retained.Invalidate(NfcInvalidationReason.Stopped, new(NfcErrorCode.InvalidTag, "test.closed"));
      Assert.Null(await retained.WaitForCleanupAsync());
    }
    Assert.False(host.Owner.IsBusy);
  }

  /// <summary>Checks managed disposal remains an exception instead of an availability-shaped success.</summary>
  [Fact]
  public void DisposedOwnerRejectsEveryNdefEntry() {
    var host = new Host { Disposed = true };
    Assert.Throws<ObjectDisposedException>(() => { _ = host.Ndef.ReadAsync(); });
    Assert.Throws<ObjectDisposedException>(() => { _ = host.Ndef.QueryStatusAsync(); });
    Assert.Throws<ObjectDisposedException>(() => { _ = host.Ndef.WriteAsync(Message("B"), new()); });
    Assert.Equal(0, host.Lookups);
  }

  /// <summary>Builds a deterministic portable message through the production Text RTD codec.</summary>
  /// <param name="text">The text to preserve.</param>
  /// <returns>A one-record immutable message.</returns>
  private static NfcNdefMessage Message(string text) => new([NfcNdefRtd.CreateTextRecord(text, "en")]);
  /// <summary>Decodes a known test message without comparing object identities.</summary>
  /// <param name="message">The one-record text message.</param>
  /// <returns>The production codec's decoded text.</returns>
  private static string Text(NfcNdefMessage message) => NfcNdefRtd.DecodeTextRecord(message.Records[0]).Value.Text;
  /// <summary>Checks successful convenience operations release the exact native resource.</summary>
  /// <param name="host">The operation host whose resource counters are asserted.</param>
  private static void AssertReleased(Host host) {
    Assert.Equal(1, host.Native.Connects);
    Assert.Equal(1, host.Native.Closes);
    Assert.True(host.Native.Disposed);
    Assert.False(host.Owner.IsBusy);
  }

  /// <summary>Supplies production ownership, operation observation and tag lifetime with a replaceable native boundary.</summary>
  private sealed class Host {
    /// <summary>Gets the coordinator-wide gate shared with advanced native callers.</summary>
    internal NfcConnectionOwner Owner { get; } = new(NullLogger.Instance);
    /// <summary>Gets the deterministic RF boundary, never a fake scanner or desktop provider.</summary>
    internal Technology Native { get; } = new();
    /// <summary>Gets the actual observed public outcomes.</summary>
    internal Observer Observer { get; } = new();
    /// <summary>Gets the discovered lifetime with cached A.</summary>
    internal NfcDiscoveredTag Tag { get; } = new(Guid.NewGuid(), new(null, ["android.nfc.tech.Ndef"],
      [NfcProtocol.Ndef], new(NfcNdefSupport.Supported, true, 4096, false, NfcDataProvenance.Cached),
      new(NfcDataProvenance.Cached, Message("A"))));
    /// <summary>Gets the production portable NDEF workflow.</summary>
    internal NfcNdefTag Ndef { get; }
    /// <summary>Gets or sets whether native lookup reports absent NDEF.</summary>
    internal bool Unsupported { get; set; }
    /// <summary>Gets or sets whether the managed session has been disposed.</summary>
    internal bool Disposed { get; set; }
    /// <summary>Counts actual transport lookups after ownership admission.</summary>
    internal int Lookups;
    /// <summary>Wires the same worker and completion engines used by the Android tag facade.</summary>
    internal Host() {
      var executor = new NfcOperationExecutor(new NfcEventDispatcher(action => {
        action();
        return Task.CompletedTask;
      }), [Observer]);
      var services = new NfcTagContext(Tag.SessionId, Owner, executor,
        () => ObjectDisposedException.ThrowIf(Disposed, this), action => action(), () => null,
        (tag, error) => tag.Invalidate(NfcInvalidationReason.TagLost, error));
      Ndef = new(Tag, services, () => {
        Interlocked.Increment(ref Lookups);
        if (Unsupported) throw new NfcConnectionException(new(NfcErrorCode.Unsupported, "test.ndef.absent"));
        return Native;
      }, Map);
    }
    /// <summary>Classifies only intentional native I/O failures; programming faults remain exceptions.</summary>
    /// <param name="exception">The native boundary failure.</param>
    /// <returns>A typed I/O error, or null for an unclassified programming error.</returns>
    internal static NfcError? Map(Exception exception) => exception is IOException
      ? new(NfcErrorCode.IoFailure, "test.native.io") : null;
  }

  /// <summary>Records observer deliveries by identity after the whole convenience operation, including cleanup.</summary>
  private sealed class Observer : INfcOperationObserver {
    /// <summary>Gets committed outcomes, including unsuccessful convenience operations.</summary>
    internal List<NfcResult> Results { get; } = [];
    /// <inheritdoc />
    public void OnCompleted(NfcResult result) => Results.Add(result);
  }

  /// <summary>Replaces only NDEF technology calls, retaining the real connection and mutation engines.</summary>
  internal sealed class Technology : INfcNdefTechnology, INfcConnectionTransport<INfcNdefTechnology> {
    /// <summary>Counts native connect admission.</summary>
    internal int Connects;
    /// <summary>Counts native close admission.</summary>
    internal int Closes;
    /// <summary>Counts explicit live reads, including verification.</summary>
    internal int Reads;
    /// <summary>Counts writes before a simulated native failure can occur.</summary>
    internal int Writes;
    /// <summary>Gets or sets the native metadata and its actual freshness.</summary>
    internal NfcNdefStatus Status { get; set; } = new(NfcNdefSupport.Supported, true, 4096, false, NfcDataProvenance.Cached);
    /// <summary>Gets or sets the next native live message, independently of discovery cache.</summary>
    internal NfcNdefMessage? Message { get; set; }
    /// <summary>Gets or sets a native serialization length different from the portable canonical length.</summary>
    internal int? NativeLength { get; set; }
    /// <summary>Gets the complete portable wire message supplied for native preparation.</summary>
    internal byte[]? PreparedBytes { get; private set; }
    /// <summary>Gets the complete native write input without payload-only reconstruction.</summary>
    internal byte[]? WrittenBytes { get; private set; }
    /// <summary>Gets whether the prepared native message has been disposed.</summary>
    internal bool PreparedDisposed { get; private set; }
    /// <summary>Gets whether the native technology wrapper has been released.</summary>
    internal bool Disposed { get; private set; }
    /// <summary>Gets or sets optional connect blocking or failure.</summary>
    internal Action? OnConnect { get; set; }
    /// <summary>Gets or sets optional independent close observation or failure.</summary>
    internal Action? OnClose { get; set; }
    /// <summary>Gets or sets optional status blocking or failure.</summary>
    internal Action? OnStatus { get; set; }
    /// <summary>Gets or sets optional preparation failure before write admission.</summary>
    internal Action? OnPrepare { get; set; }
    /// <summary>Gets or sets optional live read blocking or failure.</summary>
    internal Action? OnRead { get; set; }
    /// <summary>Gets or sets optional write blocking or failure after transmission admission.</summary>
    internal Action? OnWrite { get; set; }
    /// <inheritdoc />
    public INfcNdefTechnology Native => this;
    /// <inheritdoc />
    public void Connect() { Interlocked.Increment(ref Connects); OnConnect?.Invoke(); }
    /// <inheritdoc />
    public void Close() { Interlocked.Increment(ref Closes); OnClose?.Invoke(); }
    /// <inheritdoc />
    public void Dispose() => Disposed = true;
    /// <inheritdoc />
    public NfcNdefStatus QueryStatus() { OnStatus?.Invoke(); return Status; }
    /// <inheritdoc />
    public bool MakeReadOnly() {
      Interlocked.Increment(ref Locks);
      return LockResult ?? throw new InvalidOperationException("Ordinary NDEF operations must never lock.");
    }
    /// <summary>Counts native permanent-lock requests.</summary>
    internal int Locks;
    /// <summary>Gets or sets the native lock outcome; null keeps locking a programming error for ordinary operations.</summary>
    internal bool? LockResult { get; set; }
    /// <inheritdoc />
    public NfcNdefMessage? Read() { Interlocked.Increment(ref Reads); OnRead?.Invoke(); return Message; }
    /// <summary>Counts fresh read-backs; null <see cref="FreshRead"/> models a technology without one.</summary>
    internal int FreshReads;
    /// <summary>Gets or sets the simulated cache-bypassing read used only by write verification.</summary>
    internal Func<NfcNdefMessage?>? FreshRead { get; set; }
    /// <inheritdoc />
    public bool TryReadAfterWrite(Action throwIfInterrupted, out NfcNdefMessage? message) {
      message = null;
      if (FreshRead is null) return false;
      Interlocked.Increment(ref FreshReads);
      throwIfInterrupted();
      message = FreshRead();
      return true;
    }
    /// <inheritdoc />
    public INfcNdefWriteMessage PrepareWrite(byte[] canonicalMessage) {
      OnPrepare?.Invoke();
      PreparedBytes = canonicalMessage.ToArray();
      return new PreparedMessage(this, canonicalMessage);
    }
    /// <summary>Separates nonmutating preparation from the exact point of native write admission.</summary>
    /// <param name="technology">The technology recording write and disposal calls.</param>
    /// <param name="bytes">The complete prepared message.</param>
    private sealed class PreparedMessage(Technology technology, byte[] bytes) : INfcNdefWriteMessage {
      /// <inheritdoc />
      public int Length => technology.NativeLength ?? bytes.Length;
      /// <inheritdoc />
      public void Write() {
        Interlocked.Increment(ref technology.Writes);
        technology.WrittenBytes = bytes.ToArray();
        technology.OnWrite?.Invoke();
      }
      /// <inheritdoc />
      public void Dispose() => technology.PreparedDisposed = true;
    }
  }
}
