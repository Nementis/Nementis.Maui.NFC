using Android.App;
using Android.Nfc;
using Android.Nfc.Tech;
using Android.OS;
using Android.Runtime;
using Microsoft.Extensions.Logging.Abstractions;
using Nementis.Maui.NFC.Platforms.Android;

namespace Nementis.Maui.NFC.Android.DeviceTests;

/// <summary>Exercises the production Android lease facade and actual Java exception bindings without claiming RF evidence.</summary>
[Instrumentation(Name = "org.nementis.nfc.devicetests.ConnectionInstrumentation",
  TargetPackage = "org.nementis.nfc.devicetests")]
public sealed class ConnectionInstrumentation : Instrumentation {
  /// <summary>Constructs the managed instrumentation peer requested by Android.</summary>
  /// <param name="handle">The Java peer handle.</param>
  /// <param name="ownership">The JNI handle ownership policy.</param>
  public ConnectionInstrumentation(IntPtr handle, JniHandleOwnership ownership) : base(handle, ownership) { }

  /// <summary>Starts the instrumentation worker rather than blocking the Android main thread.</summary>
  /// <param name="arguments">Optional adb instrumentation arguments.</param>
  public override void OnCreate(Bundle? arguments) {
    base.OnCreate(arguments);
    Start();
  }

  /// <summary>Reports the complete suite outcome to adb, retaining any assertion or subscriber failure.</summary>
  public override void OnStart() {
    using var results = new Bundle();
    try {
      RunSuiteAsync().GetAwaiter().GetResult();
      results.PutString("stream", "PASS: Android lease facade, native exception mapping, cancellation, close and disposal.\n");
      Finish(Result.Ok, results);
    }
    catch (Exception error) {
      results.PutString("stream", $"FAIL: {error}\n");
      Finish(Result.Canceled, results);
    }
  }

  /// <summary>Runs real Android facade calls while replacing only the native connection transport.</summary>
  /// <returns>Completion of facade, cancellation, observer and resource-release assertions.</returns>
  private static async Task RunSuiteAsync() {
    VerifyNativeErrors();
    var dispatcher = new NfcEventDispatcher(notification =>
      Microsoft.Maui.ApplicationModel.MainThread.InvokeOnMainThreadAsync(notification));
    var observer = new RecordingObserver();
    var executor = new NfcOperationExecutor(dispatcher, [observer]);
    var owner = new NfcConnectionOwner(NullLogger.Instance);
    var sessionId = Guid.NewGuid();
    var tagId = Guid.NewGuid();
    Task notifications = Task.CompletedTask;
    AndroidNfcConnection<TestTechnology>? connection = null;
    var services = new NfcTagContext(sessionId, owner, executor, () => { },
      action => notifications = dispatcher.DispatchAsync(action), () => null, (_, _) => { });
    using var native = new TestTechnology();
    var opened = await owner.OpenAsync(() => new TestTransport(native), AndroidConnectionErrors.Map,
      NfcOperationContext.Create(sessionId, tagId), new(() => null,
      (reason, error) => services.NotifyConnection(() => connection?.RaiseInvalidated(reason, error)),
      _ => { }), null, default).ConfigureAwait(false);
    Require(opened.IsSuccess, "Instrumented native connection did not open.");
    connection = new(opened.Value, services);
    var invalidations = 0;
    connection.Invalidated += (_, _) => {
      Require(!connection.IsValid, "Lease invalidation was published before state commitment.");
      Interlocked.Increment(ref invalidations);
    };
    var first = await connection.ExecuteNativeAsync(technology => ++technology.Selection).ConfigureAwait(false);
    var second = await connection.ExecuteNativeAsync(technology => technology.Selection).ConfigureAwait(false);
    Require(first.Value == 1 && second.Value == 1 && native.Connects == 1 && native.Closes == 0,
      "Sequential facade commands did not retain the native connection.");
    Require(ReferenceEquals(observer.Results.Last(), second), "Facade did not publish the same committed result.");

    using var entered = new ManualResetEventSlim();
    using var finish = new ManualResetEventSlim();
    using var cancellation = new CancellationTokenSource();
    var blocked = connection.ExecuteNativeAsync(_ => {
      entered.Set();
      if (!finish.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Instrumentation worker was not released.");
      return true;
    }, mayMutate: true, cancellationToken: cancellation.Token);
    Require(entered.Wait(TimeSpan.FromSeconds(5)), "Native callback did not start on a worker.");
    var busy = await connection.ExecuteNativeAsync(_ => false).ConfigureAwait(false);
    Require(busy.Error?.Code == NfcErrorCode.Busy, "Competing facade command was not rejected.");
    await cancellation.CancelAsync().ConfigureAwait(false);
    var cancelled = await blocked.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
    Require(cancelled.Error?.Code == NfcErrorCode.Cancelled
      && cancelled.Effects.Mutation == NfcMutationDisposition.OutcomeUnknown, "Cancellation lost mutation effects.");
    Require(native.Closed.Wait(TimeSpan.FromSeconds(5)), "Independent native close did not interrupt the lease.");
    Require(owner.IsBusy, "Cancelled facade released the gate before native worker exit.");
    finish.Set();
    Require((await connection.CloseAsync().ConfigureAwait(false)).IsSuccess, "Confirmed facade close failed.");
    await notifications.ConfigureAwait(false);
    Require(invalidations == 1 && native.Closes == 1, "Close/invalidation was not idempotent.");
    await connection.DisposeAsync().ConfigureAwait(false);
    await connection.DisposeAsync().ConfigureAwait(false);
    try {
      await connection.ExecuteNativeAsync(_ => true).ConfigureAwait(false);
      throw new InvalidOperationException("Disposed facade accepted a command.");
    }
    catch (ObjectDisposedException) { }
  }

  /// <summary>Verifies actual Java boundary types map to precise portable categories, not arbitrary callback failures.</summary>
  private static void VerifyNativeErrors() {
    using var lost = new TagLostException("instrumented loss");
    using var timeout = new Java.IO.InterruptedIOException("instrumented timeout");
    using var io = new Java.IO.IOException("instrumented I/O failure");
    using var permission = new Java.Lang.SecurityException("instrumented permission failure");
    Require(AndroidConnectionErrors.Map(lost)?.Code == NfcErrorCode.TagLost, "Native tag loss was not classified.");
    Require(AndroidConnectionErrors.Map(timeout)?.Code == NfcErrorCode.Timeout, "Native timeout was not classified.");
    Require(AndroidConnectionErrors.Map(io)?.Code == NfcErrorCode.IoFailure, "Native I/O failure was not classified.");
    Require(AndroidConnectionErrors.Map(permission)?.Code == NfcErrorCode.Configuration, "Permission failure was not classified.");
    using var outOfDate = new Java.Lang.SecurityException("Tag is out of date");
    Require(AndroidConnectionErrors.MapTag(outOfDate) is { Code: NfcErrorCode.TagLost, ReasonCode: "android.tag.outOfDate" },
      "An out-of-date tag handle on tag I/O was not classified as tag loss.");
    Require(AndroidConnectionErrors.MapTag(io)?.Code == NfcErrorCode.IoFailure, "Tag mapping changed I/O failures.");
    Require(AndroidConnectionErrors.MapTag(new InvalidOperationException()) is null, "Tag mapping hid a programming error.");
    Require(AndroidConnectionErrors.Map(new InvalidOperationException()) is null, "Programming error became an NFC result.");
  }

  /// <summary>Fails instrumentation explicitly instead of returning a success-shaped partial run.</summary>
  /// <param name="condition">The invariant that must hold.</param>
  /// <param name="message">The actionable assertion failure.</param>
  /// <exception cref="InvalidOperationException">The assertion failed.</exception>
  private static void Require(bool condition, string message) {
    if (!condition) throw new InvalidOperationException(message);
  }

  /// <summary>Supplies a Java-backed test technology without inventing an NFC tag or RF response.</summary>
  private sealed class TestTechnology : Java.Lang.Object, ITagTechnology {
    /// <summary>Stores selection state retained across synchronous facade commands.</summary>
    internal int Selection;
    /// <summary>Counts native connect invocations.</summary>
    internal int Connects;
    /// <summary>Counts independent native close invocations.</summary>
    internal int Closes;
    /// <summary>Signals independent close without forcing the intentionally blocked command to finish.</summary>
    internal ManualResetEventSlim Closed { get; } = new();
    /// <summary>Rejects native tag access because this boundary test does not fabricate an Android discovery.</summary>
    /// <exception cref="NotSupportedException">No RF tag exists in this instrumentation scenario.</exception>
    public Tag Tag => throw new NotSupportedException("Instrumentation does not fabricate native tags.");
    /// <summary>Gets whether the instrumented transport is connected and has not been closed.</summary>
    public bool IsConnected => Connects > 0 && Closes == 0;
    /// <summary>Records native connect from the production worker.</summary>
    public void Connect() => Interlocked.Increment(ref Connects);
    /// <summary>Records independent native close from the production cleanup worker.</summary>
    public void Close() {
      Interlocked.Increment(ref Closes);
      Closed.Set();
    }
    /// <summary>Releases the test-owned close signal alongside its Java peer.</summary>
    /// <param name="disposing">Whether managed synchronization resources can be released.</param>
    protected override void Dispose(bool disposing) {
      if (disposing) Closed.Dispose();
      base.Dispose(disposing);
    }
  }

  /// <summary>Replaces only native connection calls, not Android facade, worker or completion logic.</summary>
  /// <param name="native">The Java-backed boundary object.</param>
  private sealed class TestTransport(TestTechnology native) : INfcConnectionTransport<TestTechnology> {
    /// <inheritdoc />
    public TestTechnology Native => native;
    /// <inheritdoc />
    public void Connect() => native.Connect();
    /// <inheritdoc />
    public void Close() => native.Close();
    /// <summary>Leaves the test-owned Java peer alive until instrumentation assertions complete.</summary>
    public void Dispose() { }
  }

  /// <summary>Captures the facade's actual common-engine operation completions.</summary>
  private sealed class RecordingObserver : INfcOperationObserver {
    /// <summary>Gets completions delivered on the configured Android UI dispatcher.</summary>
    internal List<NfcResult> Results { get; } = [];
    /// <summary>Retains the committed result by identity without resubmitting work.</summary>
    /// <param name="result">The single outcome published by execution.</param>
    public void OnCompleted(NfcResult result) => Results.Add(result);
  }
}
