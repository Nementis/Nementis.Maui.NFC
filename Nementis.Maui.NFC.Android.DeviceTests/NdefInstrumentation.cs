using Android.App;
using Android.Nfc;
using Android.OS;
using Android.Runtime;
using Microsoft.Extensions.Logging.Abstractions;
using Nementis.Maui.NFC.Platforms.Android;

namespace Nementis.Maui.NFC.Android.DeviceTests;

/// <summary>Runs actual Android NDEF serialization and production capacity/write workflows without claiming RF evidence.</summary>
[Instrumentation(Name = "org.nementis.nfc.devicetests.NdefInstrumentation",
  TargetPackage = "org.nementis.nfc.devicetests")]
public sealed class NdefInstrumentation : Instrumentation {
  /// <summary>Constructs the instrumentation peer requested by Android.</summary>
  /// <param name="handle">The native Java peer handle.</param>
  /// <param name="ownership">The JNI ownership policy.</param>
  public NdefInstrumentation(IntPtr handle, JniHandleOwnership ownership) : base(handle, ownership) { }

  /// <summary>Starts a worker so serialization and connection checks do not block Android's main thread.</summary>
  /// <param name="arguments">Optional adb instrumentation arguments.</param>
  public override void OnCreate(Bundle? arguments) {
    base.OnCreate(arguments);
    Start();
  }

  /// <summary>Reports success only after all native-message, capacity and live-data assertions finish.</summary>
  public override void OnStart() {
    using var results = new Bundle();
    try {
      RunSuiteAsync().GetAwaiter().GetResult();
      results.PutString("stream", "PASS: native NDEF serialized lengths, capacity boundaries, full-message writes and live reads.\n");
      Finish(Result.Ok, results);
    }
    catch (Exception error) {
      results.PutString("stream", $"FAIL: {error}\n");
      Finish(Result.Canceled, results);
    }
  }

  /// <summary>Uses real Java NdefMessage objects and the production prepared-message wrapper on connection workers.</summary>
  /// <returns>Completion of all native size, byte-preservation, capacity and provenance assertions.</returns>
  private static async Task RunSuiteAsync() {
    foreach (var payloadLength in new[] { 0, 1, 255, 256 }) {
      var expected = new NfcNdefMessage([
        new(NfcNdefTypeNameFormat.Mime, [0x61, 0x2F, 0x62], [0x00, 0xFF],
          Enumerable.Range(0, payloadLength).Select(index => (byte)index)),
        new(NfcNdefTypeNameFormat.Unknown, [], null, [0xFF, 0x00])
      ]);
      var canonical = NfcNdefSerializer.Serialize(expected);
      using var nativeMessage = new NdefMessage(canonical);
      var nativeBytes = nativeMessage.ToByteArray()
        ?? throw new InvalidOperationException("Native serialization returned no bytes.");
      var nativeLength = nativeMessage.ByteArrayLength;
      Require(nativeLength == nativeBytes.Length, "Native length disagrees with native serialized bytes.");
      Require(NfcNdefSerializer.Serialize(AndroidReaderCallback.CopyMessage(nativeMessage)).SequenceEqual(canonical),
        "Native message mapping lost full record bytes.");
      foreach (var excess in new[] { 0, 1 }) {
        var transport = new NativeMessages { Capacity = nativeLength - excess, LiveBytes = nativeBytes };
        var owner = new NfcConnectionOwner(NullLogger.Instance);
        var tag = NewTag();
        var operations = new NfcOperationExecutor(new NfcEventDispatcher(action => {
          action();
          return Task.CompletedTask;
        }), []);
        var context = new NfcTagContext(tag.SessionId, owner, operations, () => { }, action => action(),
          () => null, (lost, error) => lost.Invalidate(NfcInvalidationReason.TagLost, error));
        var ndef = new NfcNdefTag(tag, context, () => transport, AndroidConnectionErrors.MapTag);
        var result = await ndef.WriteAsync(expected, new(true)).ConfigureAwait(false);
        Require(result.IsSuccess == (excess == 0), "Native exact-capacity boundary was not enforced.");
        Require(transport.Writes == (excess == 0 ? 1 : 0), "Rejected write transmitted, or successful write replayed.");
        Require(result.Effects.Mutation == (excess == 0
          ? NfcMutationDisposition.Completed : NfcMutationDisposition.NotAttempted), "Mutation disposition was lost.");
        Require(!owner.IsBusy && transport.Closes == 1, "Convenience write retained native ownership.");
        if (excess == 0) {
          Require(transport.WrittenBytes!.SequenceEqual(nativeBytes), "Native write lost headers, type, ID or payload bytes.");
          Require(result.Effects.Verification?.State == NfcVerificationState.Matched, "Native read-back did not match.");
          var live = await ndef.ReadAsync().ConfigureAwait(false);
          Require(live.IsSuccess && live.Value.Provenance == NfcDataProvenance.Live, "Live read lost provenance.");
          Require(Text(tag.Snapshot.NdefData.Message!) == "cached A", "Live operation mutated the discovery cache.");
          transport.LiveBytes = null;
          var absent = await ndef.ReadAsync().ConfigureAwait(false);
          Require(absent.IsSuccess && absent.Value.Message is null
            && absent.Value.Provenance == NfcDataProvenance.Live, "Null live data fell back to cache.");
        }
      }
    }
    await VerifyStaleReadBackAsync().ConfigureAwait(false);
  }

  /// <summary>
  ///   Models the Android 16 NXP stack: the same-connection read-back after a write returns no message
  ///   until it is read around the native NDEF cache. Verification must read fresh once and match, never report a mismatch.
  /// </summary>
  /// <returns>Completion of matched-verification, single-write and single-fresh-read assertions.</returns>
  private static async Task VerifyStaleReadBackAsync() {
    var expected = new NfcNdefMessage([NfcNdefRtd.CreateTextRecord("written", "en")]);
    foreach (var freshReveals in new[] { true, false }) {
      var transport = new NativeMessages { Capacity = 4096, StaleAfterWrite = true, RevealOnFreshRead = freshReveals };
      var tag = NewTag();
      var operations = new NfcOperationExecutor(new NfcEventDispatcher(action => {
        action();
        return Task.CompletedTask;
      }), []);
      var context = new NfcTagContext(tag.SessionId, new NfcConnectionOwner(NullLogger.Instance), operations, () => { },
        action => action(), () => null, (lost, error) => lost.Invalidate(NfcInvalidationReason.TagLost, error));
      var ndef = new NfcNdefTag(tag, context, () => transport, AndroidConnectionErrors.MapTag);
      var result = await ndef.WriteAsync(expected, new(true)).ConfigureAwait(false);
      Require(transport.Writes == 1 && transport.FreshReads == 1, "Read-back did not read fresh exactly once without replay.");
      Require(result.Effects.Mutation == NfcMutationDisposition.Completed, "Completed write was not preserved.");
      Require(result.Effects.Verification?.State == (freshReveals
        ? NfcVerificationState.Matched : NfcVerificationState.Unavailable), "Stale read-back was misclassified.");
      Require(freshReveals ? result.IsSuccess : result.Error?.ReasonCode == "ndef.verify.unavailable",
        "Unverifiable write did not report ndef.verify.unavailable.");
    }
  }

  /// <summary>Creates a portable lifetime with cached A, independently of the instrumented live message.</summary>
  /// <returns>The immutable discovery and operational lifetime used by the real workflow engine.</returns>
  private static NfcDiscoveredTag NewTag() => new(Guid.NewGuid(), new(null, ["android.nfc.tech.Ndef"],
    [NfcProtocol.Ndef], new(NfcNdefSupport.Supported, true, null, false, NfcDataProvenance.Cached),
    new(NfcDataProvenance.Cached, new([NfcNdefRtd.CreateTextRecord("cached A", "en")]))));

  /// <summary>Decodes only the known cached text used to assert snapshot preservation.</summary>
  /// <param name="message">The one-record cached message.</param>
  /// <returns>The decoded cached text.</returns>
  private static string Text(NfcNdefMessage message) => NfcNdefRtd.DecodeTextRecord(message.Records[0]).Value.Text;

  /// <summary>Fails instrumentation explicitly rather than returning a partial successful run.</summary>
  /// <param name="condition">The invariant that must hold.</param>
  /// <param name="message">The actionable failure description.</param>
  /// <exception cref="InvalidOperationException">The invariant failed.</exception>
  private static void Require(bool condition, string message) {
    if (!condition) throw new InvalidOperationException(message);
  }

  /// <summary>Replaces RF calls only; native message preparation, copying, sizing and serialization remain production code.</summary>
  private sealed class NativeMessages : INfcNdefTechnology, INfcConnectionTransport<INfcNdefTechnology> {
    /// <summary>Gets or sets the exact tested native capacity boundary.</summary>
    internal int Capacity { get; init; }
    /// <summary>Gets or sets whether a write stays invisible to ordinary reads, as on the Android 16 NXP stack.</summary>
    internal bool StaleAfterWrite { get; init; }
    /// <summary>Gets or sets whether the fresh read exposes the written message (false models a still-unreadable tag).</summary>
    internal bool RevealOnFreshRead { get; init; }
    /// <summary>Counts fresh read-backs.</summary>
    internal int FreshReads;
    /// <summary>Gets or sets the next native live message bytes, or null for absent live data.</summary>
    internal byte[]? LiveBytes { get; set; }
    /// <summary>Gets the full byte array passed to the native write boundary.</summary>
    internal byte[]? WrittenBytes { get; private set; }
    /// <summary>Counts native write boundary invocations.</summary>
    internal int Writes;
    /// <summary>Counts independent resource releases.</summary>
    internal int Closes;
    /// <inheritdoc />
    public INfcNdefTechnology Native => this;
    /// <summary>Does not fabricate an RF connection; only the production ownership gate is exercised.</summary>
    public void Connect() { }
    /// <inheritdoc />
    public void Close() => Interlocked.Increment(ref Closes);
    /// <summary>Owns no RF object; each Java message is independently disposed.</summary>
    public void Dispose() { }
    /// <inheritdoc />
    public NfcNdefStatus QueryStatus() => new(NfcNdefSupport.Supported, true, Capacity, false, NfcDataProvenance.Cached);
    /// <inheritdoc />
    public bool MakeReadOnly() => throw new InvalidOperationException("NDEF read/write instrumentation must not lock tags.");
    /// <inheritdoc />
    public NfcNdefMessage? Read() {
      using var message = LiveBytes is null ? null : new NdefMessage(LiveBytes);
      return message is null ? null : AndroidReaderCallback.CopyMessage(message);
    }
    /// <inheritdoc />
    public bool TryReadAfterWrite(Action throwIfInterrupted, out NfcNdefMessage? message) {
      Interlocked.Increment(ref FreshReads);
      throwIfInterrupted();
      using var fresh = RevealOnFreshRead && WrittenBytes is { } bytes ? new NdefMessage(bytes) : null;
      message = fresh is null ? null : AndroidReaderCallback.CopyMessage(fresh);
      return true;
    }
    /// <inheritdoc />
    public INfcNdefWriteMessage PrepareWrite(byte[] canonicalMessage) =>
      new AndroidNdefTechnology.WriteMessage(message => {
        Interlocked.Increment(ref Writes);
        WrittenBytes = message.ToByteArray();
        if (!StaleAfterWrite) LiveBytes = WrittenBytes;
      }, new NdefMessage(canonicalMessage));
  }
}
