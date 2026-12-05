using Android.App;
using Android.Content;
using Android.Nfc;
using Android.OS;
using Android.Runtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui.Hosting;
using Microsoft.Maui.LifecycleEvents;
using Nementis.Maui.NFC.AndroidExtensions;
using Nementis.Maui.NFC.Configuration;
using Nementis.Maui.NFC.Platforms.Android;

namespace Nementis.Maui.NFC.Android.DeviceTests;

/// <summary>
///   Runs Android lifecycle and native-binding tests through adb instrumentation.
///   Only NfcAdapter calls are replaced; production DI, MAUI delegates, Java callback, flags and Bundle run on Android.
/// </summary>
[Instrumentation(Name = "org.nementis.nfc.devicetests.ReaderModeInstrumentation",
  TargetPackage = "org.nementis.nfc.devicetests")]
public sealed class ReaderModeInstrumentation : Instrumentation {
  /// <summary>Constructs the managed instrumentation peer requested by Android.</summary>
  /// <param name="handle">The Java peer handle.</param>
  /// <param name="ownership">The JNI handle ownership policy.</param>
  public ReaderModeInstrumentation(IntPtr handle, JniHandleOwnership ownership) : base(handle, ownership) { }

  /// <summary>Starts the instrumentation worker without blocking Android's main thread.</summary>
  /// <param name="arguments">Optional adb instrumentation arguments.</param>
  public override void OnCreate(Bundle? arguments) {
    base.OnCreate(arguments);
    Start();
  }

  /// <summary>Reports every test failure to adb and never reports an incomplete run as passing.</summary>
  public override void OnStart() {
    using var results = new Bundle();
    try {
      RunSuiteAsync().GetAwaiter().GetResult();
      results.PutString("stream", "PASS: Android reader flags, extras, lifecycle wiring, pause deadline, generations and disposal.\n");
      Finish(Result.Ok, results);
    }
    catch (Exception error) {
      results.PutString("stream", $"FAIL: {error}\n");
      Finish(Result.Canceled, results);
    }
  }

  /// <summary>Executes production lifecycle wiring with a real Android activity and deterministic native-call recording.</summary>
  /// <returns>Completion of all Android-native wiring assertions and resource cleanup.</returns>
  private async Task RunSuiteAsync() {
    VerifyNativeRecordCopy();
    VerifyOutOfDateTechnologyClose();
    var api = new RecordingApi();
    var dispatcher = new GatedDispatcher();
    ServiceProvider? container = null;
    ReaderTestActivity? activity = null;
    RunOnMainSync(() => {
      var builder = MauiApp.CreateBuilder();
      builder.Services.AddSingleton<IAndroidReaderApi>(api);
      builder.Services.AddSingleton<INfcEventDispatcher>(dispatcher);
      builder.UseNfc();
      var count = builder.Services.Count;
      builder.UseNfc();
      Require(builder.Services.Count == count, "UseNfc registered duplicate lifecycle callbacks.");
      container = builder.Services.BuildServiceProvider();
      ReaderTestActivity.Events = container.GetRequiredService<ILifecycleEventService>();
    });
    try {
      using var intent = new Intent(TargetContext
        ?? throw new InvalidOperationException("Android did not provide the instrumentation target context."),
        typeof(ReaderTestActivity));
      intent.AddFlags(ActivityFlags.NewTask);
      activity = (ReaderTestActivity)StartActivitySync(intent)!;
      var services = container!;
      var coordinator = services.GetRequiredService<NfcCoordinator>();
      Require(api.Requests.Count == 0, "DI resolution started scanning.");
      var result = await coordinator.StartSessionAsync(new()).ConfigureAwait(false);
      Require(result.IsSuccess, result.Error?.ReasonCode ?? "Reader activation failed.");
      var session = result.Value;
      Require(api.Requests.Count == 1, "Late resolution did not activate exactly once.");
      var original = api.Requests[0];
      Require(original.Flags == (NfcReaderFlags.NfcA | NfcReaderFlags.NfcB | NfcReaderFlags.NfcF
        | NfcReaderFlags.NfcV | NfcReaderFlags.NfcBarcode), "Default native polling flags are not broad.");
      Require(original.Delay is null, "OS presence-check default was overridden.");

      dispatcher.Hold();
      var queued = coordinator.RefreshCapabilitiesAsync();
      RunOnMainSync(() => CallActivityOnPause(activity));
      Require(api.Disables == 1, "Native disable missed OnPause while dispatcher work was held.");
      original.Callback.OnTagDiscovered(null);
      dispatcher.Release();
      await queued.ConfigureAwait(false);
      await coordinator.WhenIdleAsync().ConfigureAwait(false);
      Require(session.State == NfcSessionState.Suspended, "Pause did not suspend the session.");

      RunOnMainSync(() => CallActivityOnResume(activity));
      await coordinator.WhenIdleAsync().ConfigureAwait(false);
      Require(api.Requests.Count == 2 && session.State == NfcSessionState.Active, "Resume did not acquire a fresh reader.");
      RunOnMainSync(() => original.Callback.OnTagDiscovered(null));
      await coordinator.WhenIdleAsync().ConfigureAwait(false);
      Require(session.State == NfcSessionState.Active, "Stale Java callback invalidated the resumed activation.");

      var configured = await session.ReconfigureAsync(new AndroidNfcScanOptions {
        Mode = NfcDiscoveryMode.Tag,
        Reader = new() {
          PollingTechnologies = AndroidNfcPollingTechnologies.NfcB | AndroidNfcPollingTechnologies.NfcV,
          SkipNdefCheck = true,
          NoPlatformSounds = true,
          PresenceCheckDelayMilliseconds = 250
        }
      }).ConfigureAwait(false);
      Require(configured.IsSuccess, "Native reconfiguration failed.");
      var explicitRequest = api.Requests[^1];
      Require(explicitRequest.Flags == (NfcReaderFlags.NfcB | NfcReaderFlags.NfcV
        | NfcReaderFlags.SkipNdefCheck | NfcReaderFlags.NoPlatformSounds), "Native options were silently changed.");
      Require(explicitRequest.Delay == 250, "Presence-check delay was not encoded in the native Bundle.");

      await session.DisposeAsync().ConfigureAwait(false);
      VerifyImmediateConnectionSuspension(activity);
      var acquisitions = api.Requests.Count;
      RunOnMainSync(() => {
        CallActivityOnPause(activity);
        CallActivityOnResume(activity);
        explicitRequest.Callback.OnTagDiscovered(null);
      });
      await coordinator.WhenIdleAsync().ConfigureAwait(false);
      Require(api.Requests.Count == acquisitions && coordinator.CurrentSession is null,
        "Disposed session was revived by native lifecycle/callback delivery.");

      api.FailNextEnable = true;
      var rejected = await coordinator.StartSessionAsync(new()).ConfigureAwait(false);
      Require(rejected.Error?.Code == NfcErrorCode.Configuration && coordinator.CurrentSession is null,
        "Native permission failure was not mapped and cleaned up.");
      var next = await coordinator.StartSessionAsync(new()).ConfigureAwait(false);
      Require(next.IsSuccess, "Confirmed activation cleanup did not release the reservation.");
      api.FailDisable = true;
      var failedStop = await next.Value.StopAsync().ConfigureAwait(false);
      Require(failedStop.Error?.Code == NfcErrorCode.ResourceFailure
        && failedStop.Effects.CleanupError is not null, "Unconfirmed native cleanup was reported as success.");
      var busy = await coordinator.StartSessionAsync(new()).ConfigureAwait(false);
      Require(busy.Error?.Code == NfcErrorCode.ResourceFailure, "A new reader bypassed cleanup quarantine.");
      api.FailDisable = false;
      Require((await next.Value.StopAsync().ConfigureAwait(false)).IsSuccess, "Explicit cleanup retry failed.");
    }
    finally {
      dispatcher.Release();
      if (activity is not null) {
        RunOnMainSync(activity.Finish);
        WaitForIdleSync();
      }
      if (container is not null) {
        await container.DisposeAsync().ConfigureAwait(false);
      }
      ReaderTestActivity.Events = null;
    }
  }

  /// <summary>Checks production reader pause interrupts connections immediately, while ordinary transactional disable does not.</summary>
  /// <param name="activity">The real resumed activity used by the native adapter boundary.</param>
  private void VerifyImmediateConnectionSuspension(Activity activity) {
    RunOnMainSync(() => {
      var lifecycle = new NfcLifecycle();
      var owner = new NfcOwner(activity);
      lifecycle.Created(owner);
      lifecycle.Resumed(owner);
      var api = new RecordingApi();
      using var adapter = new AndroidReaderModeAdapter(api, lifecycle,
        Microsoft.Extensions.Logging.Abstractions.NullLogger<AndroidReaderModeAdapter>.Instance);
      var suspended = 0;
      var activation = new NfcSessionActivation(Guid.NewGuid(), 1, owner,
        new(new(), NfcBackend.AndroidReaderMode, NfcFilterApplication.Native, true, false, []),
        (_, _) => throw new InvalidOperationException("Native pause unexpectedly failed.")) {
        Discover = _ => { },
        SuspendConnections = () => suspended++
      };
      Require(adapter.Enable(activation, new()) is null, "Reader test activation failed.");
      Require(adapter.Disable() is null && suspended == 0,
        "Transactional disable incorrectly committed native lifecycle suspension.");
      Require(adapter.Enable(activation, new()) is null, "Reader test reactivation failed.");
      lifecycle.Paused(owner);
      Require(suspended == 1, "Native reader pause did not immediately interrupt connections.");
    });
  }

  /// <summary>Checks real Android NDEF bindings are copied as raw ordered records with no text/URI transformation.</summary>
  private static void VerifyNativeRecordCopy() {
    byte[] type = [0x78, 0x3A, 0x79];
    byte[] identifier = [0, 255];
    byte[] payload = [0, 128, 255];
    using var first = new NdefRecord((short)NfcNdefTypeNameFormat.External, type, identifier, payload);
    using var second = new NdefRecord(NdefRecord.TnfEmpty, [], [], []);
    using var message = new NdefMessage([first, second]);
    var copied = AndroidReaderCallback.CopyMessage(message);
    type[0] = 0;
    identifier[0] = 42;
    payload[0] = 99;
    Require(copied.Records.Length == 2 && copied.Records[0].TypeNameFormat == NfcNdefTypeNameFormat.External,
      "Native record order/TNF was changed.");
    Require(copied.Records[0].Type.SequenceEqual(new byte[] { 0x78, 0x3A, 0x79 })
      && copied.Records[0].Identifier.SequenceEqual(new byte[] { 0, 255 })
      && copied.Records[0].Payload.SequenceEqual(new byte[] { 0, 128, 255 }),
      "Native type, identifier or payload bytes were changed or retained mutable buffers.");
  }

  /// <summary>Checks an out-of-date tag handle counts as released while genuine close failures still surface.</summary>
  private static void VerifyOutOfDateTechnologyClose() {
    using var stale = new ThrowingTechnology(new Java.Lang.SecurityException("Tag is out of date"));
    AndroidTagTechnologyRelease.Close(stale);
    Require(stale.CloseCalls == 1, "Out-of-date technology close was not attempted exactly once.");
    using var failing = new ThrowingTechnology(new Java.IO.IOException("transceive failed"));
    try {
      AndroidTagTechnologyRelease.Close(failing);
      throw new InvalidOperationException("A genuine native close failure was hidden.");
    }
    catch (Java.IO.IOException) {
    }
  }

  /// <summary>Fails instrumentation with an actionable assertion instead of hiding an incomplete test.</summary>
  /// <param name="condition">The required observable behavior.</param>
  /// <param name="message">The failure description.</param>
  /// <exception cref="InvalidOperationException">The required behavior was not observed.</exception>
  private static void Require(bool condition, string message) {
    if (!condition) throw new InvalidOperationException(message);
  }

  /// <summary>Simulates a native technology whose close fails with a chosen Android exception.</summary>
  /// <param name="failure">The exception thrown by every close attempt.</param>
  private sealed class ThrowingTechnology(Java.Lang.Throwable failure) : Java.Lang.Object, global::Android.Nfc.Tech.ITagTechnology {
    /// <summary>Gets how many times close was attempted.</summary>
    public int CloseCalls { get; private set; }
    /// <inheritdoc />
    public bool IsConnected => false;
    /// <inheritdoc />
    public Tag? Tag => null;
    /// <inheritdoc />
    public void Close() {
      CloseCalls++;
      throw failure;
    }
    /// <inheritdoc />
    public void Connect() { }
  }

  /// <summary>Records exact Android native arguments without pretending the emulator has NFC hardware.</summary>
  private sealed class RecordingApi : IAndroidReaderApi {
    /// <inheritdoc />
    public NfcFeatureCapability DiscoveryCapability => new(NfcFeature.Discovery,
      NfcImplementationSupport.Native, NfcAvailability.Ready, "test.nativeBoundary");
    /// <summary>Gets captured native reader registrations.</summary>
    internal List<(NfcAdapter.IReaderCallback Callback, NfcReaderFlags Flags, int? Delay)> Requests { get; } = [];
    /// <summary>Gets native disable calls made before Activity pause returned.</summary>
    internal int Disables { get; private set; }
    /// <summary>Gets or sets whether the next native enable throws the real Android permission exception type.</summary>
    internal bool FailNextEnable { get; set; }
    /// <summary>Gets or sets whether native disable fails, leaving the cleanup gate owned.</summary>
    internal bool FailDisable { get; set; }

    /// <inheritdoc />
    public void Enable(Activity activity, NfcAdapter.IReaderCallback callback, NfcReaderFlags flags, Bundle? extras) {
      Require(Looper.MyLooper() == Looper.MainLooper, "Native registration was not internally main-thread dispatched.");
      Require(!activity.IsDestroyed, "Reader enabled for a destroyed activity.");
      Requests.Add((callback, flags, extras?.GetInt(NfcAdapter.ExtraReaderPresenceCheckDelay)));
      if (FailNextEnable) {
        FailNextEnable = false;
        throw new Java.Lang.SecurityException("test permission denial");
      }
    }

    /// <inheritdoc />
    public void Disable(Activity activity) {
      Require(Looper.MyLooper() == Looper.MainLooper, "Native disable was not on Android's main thread.");
      Disables++;
      if (FailDisable) throw new Java.Lang.IllegalStateException("test cleanup failure");
    }
  }

  /// <summary>Holds ordered coordinator work while leaving Android's real native pause callback runnable.</summary>
  private sealed class GatedDispatcher : INfcEventDispatcher {
    /// <summary>Stores the current optional dispatch gate, read across main/instrumentation threads.</summary>
    private volatile TaskCompletionSource? _held;
    /// <summary>Uses the same ordered executor as production and marshals work onto Android's UI thread.</summary>
    private readonly NfcEventDispatcher _inner;

    /// <summary>Creates an ordered dispatcher with a controllable pre-main-thread gate.</summary>
    internal GatedDispatcher() => _inner = new(async notification => {
      if (_held is { } held) await held.Task.ConfigureAwait(false);
      await Microsoft.Maui.ApplicationModel.MainThread.InvokeOnMainThreadAsync(notification).ConfigureAwait(false);
    });

    /// <summary>Delays subsequent coordinator work without blocking Android's main thread.</summary>
    internal void Hold() => _held = new(TaskCreationOptions.RunContinuationsAsynchronously);
    /// <summary>Releases any held coordinator work.</summary>
    internal void Release() => Interlocked.Exchange(ref _held, null)?.TrySetResult();
    /// <inheritdoc />
    public Task DispatchAsync(Action notification) => _inner.DispatchAsync(notification);
  }
}
