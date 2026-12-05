using Android.App;
using Android.Content;
using Android.Content.PM;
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
///   Runs production dispatch/entry lifecycle and public Android binding checks without requiring an NFC controller.
///   Final NfcAdapter calls are recorders; Android IntentFilter, PendingIntent, parcelable extraction and activity
///   callbacks remain real. The portable launch-entry checks use an Android mock tag (identifier and technology list
///   only); these tests do not certify RF.
/// </summary>
[Instrumentation(Name = "org.nementis.nfc.devicetests.DispatchInstrumentation",
  TargetPackage = "org.nementis.nfc.devicetests")]
public sealed class DispatchInstrumentation : Instrumentation {
  /// <summary>Constructs the managed peer requested by Android's instrumentation loader.</summary>
  /// <param name="handle">The Java instrumentation peer handle.</param>
  /// <param name="ownership">The JNI reference ownership policy.</param>
  public DispatchInstrumentation(IntPtr handle, JniHandleOwnership ownership) : base(handle, ownership) { }

  /// <summary>Starts the bounded suite on the instrumentation worker.</summary>
  /// <param name="arguments">Optional adb arguments; no host credentials or tag secrets are required.</param>
  public override void OnCreate(Bundle? arguments) {
    base.OnCreate(arguments);
    Start();
  }

  /// <summary>Reports actual completion/failure to adb; an incomplete native test is never reported as passing.</summary>
  public override void OnStart() {
    using var results = new Bundle();
    try {
      RunSuiteAsync().GetAwaiter().GetResult();
      results.PutString("stream", "PASS: dispatch filters, pending intent, entry buffering, routing, active-session precedence, "
        + "launch entry acceptance, portable entry, ACTION_VIEW with NFC extras, cross-surface consumption, shared launch fixtures, "
        + "pause and ownership.\n");
      Finish(Result.Ok, results);
    }
    catch (Exception error) {
      results.PutString("stream", $"FAIL: {error}\n");
      Finish(Result.Canceled, results);
    }
  }

  /// <summary>Executes actual Android activity callbacks and production dispatch/intent integration.</summary>
  /// <returns>Completion after every assertion and deterministic owner/container cleanup.</returns>
  private async Task RunSuiteAsync() {
    VerifyNativeFilters();
    var api = new RecordingDispatchApi();
    var dispatcher = new HeldDispatcher();
    ServiceProvider? services = null;
    ReaderTestActivity? activity = null;
    RunOnMainSync(() => {
      var builder = MauiApp.CreateBuilder();
      builder.Services.AddSingleton<IAndroidDispatchApi>(api);
      builder.Services.AddSingleton<INfcEventDispatcher>(dispatcher);
      builder.UseNfc(new NfcIntegrationOptions { LaunchEntry = new() });
      services = builder.Services.BuildServiceProvider();
      ReaderTestActivity.Events = services.GetRequiredService<ILifecycleEventService>();
    });
    try {
      var context = TargetContext ?? throw new InvalidOperationException("Missing instrumentation target context.");
      using var initial = new Intent(context, typeof(ReaderTestActivity));
      initial.SetAction(NfcAdapter.ActionNdefDiscovered);
      initial.AddFlags(ActivityFlags.NewTask);
      activity = (ReaderTestActivity)StartActivitySync(initial)!;
      VerifyHostMetadata(activity);
      // Resolve after OnCreate/OnResume so this is genuine pre-DI capture, not a helper-only test.
      var coordinator = services!.GetRequiredService<NfcCoordinator>();
      var delivery = services!.GetRequiredService<AndroidNfcIntentDelivery>();
      Require(api.Enables == 0, "Resolving services enabled native dispatch.");
      var options = new AndroidNfcScanOptions {
        Backend = NfcBackend.AndroidForegroundDispatch,
        Mode = NfcDiscoveryMode.Tag,
        Dispatch = new() {
          NdefFilters = [new() { MimeType = "text/plain" }, new() { Scheme = "https", Host = "example.org", Path = "/nfc" }],
          TechnologyGroups = [["android.nfc.tech.NfcA", "android.nfc.tech.IsoDep"], ["android.nfc.tech.NfcV"]]
        }
      };
      var start = await coordinator.StartSessionAsync(options).ConfigureAwait(false);
      Require(start.IsSuccess && api.Enables == 1, "Dispatch activation did not use exactly one native registration.");
      var session = start.Value;
      var discoveries = 0;
      session.TagDiscovered += (_, _) => discoveries++;
      var pending = await delivery.DeliverPendingAsync(session).ConfigureAwait(false);
      Require(pending.Error?.ReasonCode == "android.intent.tag.missing" && discoveries == 0,
        "Pre-DI malformed entry was discarded or invented an empty valid tag.");
      Require(!(await delivery.DeliverPendingAsync(session).ConfigureAwait(false)).Value,
        "Initial entry was consumed more than once.");
      Require((await coordinator.StartSessionAsync(new()).ConfigureAwait(false)).Error?.Code == NfcErrorCode.Busy,
        "Reader mode bypassed active dispatch ownership.");

      var recreated = new TaskCompletionSource<ReaderTestActivity>(TaskCreationOptions.RunContinuationsAsynchronously);
      RunOnMainSync(() => {
        ReaderTestActivity.NextResume = recreated;
        activity.Recreate();
      });
      activity = await recreated.Task.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
      await coordinator.WhenIdleAsync().ConfigureAwait(false);
      Require(session.State == NfcSessionState.Active, "Activity recreation did not reacquire dispatch.");
      Require(!(await delivery.DeliverPendingAsync(session).ConfigureAwait(false)).Value,
        "Activity recreation replayed the consumed initial intent.");

      var oldPending = api.Pending!;
      Require(oldPending.CreatorPackage == context.PackageName, "Pending intent is not host-owned.");
      if (OperatingSystem.IsAndroidVersionAtLeast(31)) {
        Require(!oldPending.IsImmutable, "NFC fill-in pending intent was immutable.");
        Require(AndroidForegroundDispatchAdapter.CreatePendingIntentFlags().HasFlag(PendingIntentFlags.Mutable),
          "API 31+ did not request explicit mutability.");
      }
      else {
        Require(AndroidForegroundDispatchAdapter.CreatePendingIntentFlags() == PendingIntentFlags.UpdateCurrent,
          "Legacy Android received an unsupported mutability flag.");
      }
      using (var creatorOptions = AndroidForegroundDispatchAdapter.CreatePendingIntentOptions()) {
        Require(OperatingSystem.IsAndroidVersionAtLeast(34) == (creatorOptions is not null),
          "Pending intent creator did not opt into the NFC service activity start on API 34+.");
      }

      var enablesBeforePause = api.Enables;
      var disablesBeforePause = api.Disables;
      dispatcher.Hold();
      var queued = coordinator.RefreshCapabilitiesAsync();
      RunOnMainSync(() => CallActivityOnPause(activity));
      Require(api.Disables == disablesBeforePause + 1, "Dispatch disable missed the synchronous OnPause deadline.");
      dispatcher.Release();
      await queued.ConfigureAwait(false);
      await coordinator.WhenIdleAsync().ConfigureAwait(false);
      Require(session.State == NfcSessionState.Suspended, "Pause did not suspend dispatch.");
      RunOnMainSync(() => {
        using var newer = new Intent(context, typeof(ReaderTestActivity));
        newer.SetAction(NfcAdapter.ActionTechDiscovered);
        newer.PutExtra(NfcAdapter.ExtraTag, new Bundle()); // Wrong Parcelable type must not become a valid tag.
        CallActivityOnNewIntent(activity, newer);
        using var latest = new Intent(context, typeof(ReaderTestActivity));
        latest.SetAction(NfcAdapter.ActionTagDiscovered);
        CallActivityOnNewIntent(activity, latest);
        CallActivityOnNewIntent(activity, latest); // The same forwarded native delivery is accepted once.
        CallActivityOnResume(activity);
      });
      await coordinator.WhenIdleAsync().ConfigureAwait(false);
      Require(api.Enables == enablesBeforePause + 1 && session.State == NfcSessionState.Active,
        "Resume did not reacquire dispatch.");
      using var cancelledDrain = new CancellationTokenSource();
      cancelledDrain.Cancel();
      Require((await delivery.DeliverPendingAsync(session, cancelledDrain.Token).ConfigureAwait(false)).Error?.Code
        == NfcErrorCode.Cancelled, "Cancelled drain did not produce the standard typed cancellation.");
      Require((await delivery.DeliverPendingAsync(session).ConfigureAwait(false)).Error?.ReasonCode
        == "android.intent.tag.missing", "Latest-entry replacement or typed extraction policy changed.");
      Require(!(await delivery.DeliverPendingAsync(session).ConfigureAwait(false)).Value, "Entry replay was not rejected.");
      await VerifyLaunchEntryServiceAsync(services!, coordinator, delivery, session, activity, context).ConfigureAwait(false);
      var published = await VerifyPortableEntryCrossSurfaceAsync(services!, coordinator, delivery, session, activity,
        context, () => discoveries).ConfigureAwait(false);

      RunOnMainSync(() => {
        using var wrongType = new Intent(context, typeof(ReaderTestActivity));
        wrongType.PutExtra(NfcAdapter.ExtraTag, new Bundle());
        Require(AndroidIntentInbox.GetTag(wrongType) is null, "Wrong parcelable type was accepted as a Tag.");
        using var unrelated = new Intent(context, typeof(ReaderTestActivity));
        unrelated.SetAction(Intent.ActionView);
        CallActivityOnNewIntent(activity, unrelated);
      });
      await coordinator.WhenIdleAsync().ConfigureAwait(false);
      Require(session.State == NfcSessionState.Active, "Unrelated activity action invalidated NFC.");
      RunOnMainSync(() => VerifyOptOutAndRouting(activity, session));
      RunOnMainSync(() => VerifyActiveSessionPrecedence(activity, session));
      RunOnMainSync(() => VerifyLaunchEntryAcceptance(activity));
      RunOnMainSync(() => VerifyLaunchConformanceFixtures(activity));
      var invalidated = new TaskCompletionSource<NfcInvalidatedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
      session.Invalidated += (_, args) => invalidated.TrySetResult(args);
      RunOnMainSync(() => {
        using var malformed = new Intent(context, typeof(ReaderTestActivity));
        malformed.SetAction(NfcAdapter.ActionTechDiscovered);
        api.Pending!.Send(activity, 0, malformed);
      });
      var invalidation = await invalidated.Task.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
      await coordinator.WhenIdleAsync().ConfigureAwait(false);
      Require(session.State == NfcSessionState.Invalidated && discoveries == published
        && invalidation.Error?.ReasonCode == "android.intent.tag.missing",
        "Malformed foreground entry was accepted or not reported through session invalidation.");
      await session.DisposeAsync().ConfigureAwait(false);

      var restarted = await coordinator.StartSessionAsync(options).ConfigureAwait(false);
      Require(restarted.IsSuccess, "Dispatch resources were not released after malformed delivery.");
      api.FailDisable = true;
      var failed = await restarted.Value.StopAsync().ConfigureAwait(false);
      Require(failed.Error?.Code == NfcErrorCode.ResourceFailure && failed.Effects.CleanupError is not null,
        "Unconfirmed dispatch cleanup reported success.");
      Require((await coordinator.StartSessionAsync(new()).ConfigureAwait(false)).Error?.Code
        == NfcErrorCode.ResourceFailure, "Reader mode bypassed dispatch quarantine.");
      api.FailDisable = false;
      Require((await restarted.Value.StopAsync().ConfigureAwait(false)).IsSuccess, "Dispatch cleanup retry failed.");
      await restarted.Value.DisposeAsync().ConfigureAwait(false);
    }
    finally {
      dispatcher.Release();
      api.FailDisable = false;
      if (activity is not null) {
        RunOnMainSync(activity.Finish);
        WaitForIdleSync();
      }
      if (services is not null) await services.DisposeAsync().ConfigureAwait(false);
      ReaderTestActivity.Events = null;
      ReaderTestActivity.NextResume = null;
    }
  }

  /// <summary>Checks that the portable service and the session drain consume the same buffered entry exactly once.</summary>
  /// <param name="services">The host container.</param>
  /// <param name="coordinator">The production coordinator, used only to await lifecycle work.</param>
  /// <param name="delivery">The Android session drain.</param>
  /// <param name="session">The active dispatch session.</param>
  /// <param name="activity">The resumed entry activity.</param>
  /// <param name="context">The instrumentation target context.</param>
  /// <returns>Completion of both consumption directions.</returns>
  private async Task VerifyLaunchEntryServiceAsync(ServiceProvider services, NfcCoordinator coordinator,
    AndroidNfcIntentDelivery delivery, INfcScanSession session, Activity activity, Context context) {
    var service = services.GetRequiredService<INfcLaunchEntryService>();
    Require(service.Capability == NfcLaunchEntryCapabilities.Android(true), "Opted-in launch capability is not ready.");
    var available = 0;
    service.EntryAvailable += (_, _) => Interlocked.Increment(ref available);
    async Task BufferWhilePausedAsync() {
      RunOnMainSync(() => {
        CallActivityOnPause(activity);
        using var entry = new Intent(context, typeof(ReaderTestActivity));
        entry.SetAction(NfcAdapter.ActionTagDiscovered);
        CallActivityOnNewIntent(activity, entry);
        CallActivityOnResume(activity);
      });
      await coordinator.WhenIdleAsync().ConfigureAwait(false);
    }

    await BufferWhilePausedAsync().ConfigureAwait(false);
    var taken = await service.TakePendingAsync().ConfigureAwait(false);
    Require(taken.Error?.ReasonCode == "android.intent.tag.missing", "Service did not return the buffered error once.");
    Require(!(await delivery.DeliverPendingAsync(session).ConfigureAwait(false)).Value,
      "Session drain replayed an entry consumed through the service.");

    await BufferWhilePausedAsync().ConfigureAwait(false);
    Require((await delivery.DeliverPendingAsync(session).ConfigureAwait(false)).Error?.ReasonCode
      == "android.intent.tag.missing", "Session drain did not receive the buffered entry.");
    var after = await service.TakePendingAsync().ConfigureAwait(false);
    Require(after.IsSuccess && after.Value is null, "Service replayed an entry consumed through the session drain.");
    await Task.Delay(100).ConfigureAwait(false);
    Require(Volatile.Read(ref available) >= 2, "EntryAvailable was not raised for buffered entries.");
  }

  /// <summary>Buffers one out-of-session delivery while dispatch is suspended, as a tap arriving in the background.</summary>
  /// <param name="coordinator">The production coordinator, used only to await lifecycle work.</param>
  /// <param name="activity">The resumed entry activity.</param>
  /// <param name="create">Creates the delivered intent.</param>
  /// <returns>Completion after the activity resumed and the coordinator is idle.</returns>
  private async Task BufferWhilePausedAsync(NfcCoordinator coordinator, Activity activity, Func<Intent> create) {
    RunOnMainSync(() => {
      CallActivityOnPause(activity);
      using var intent = create();
      CallActivityOnNewIntent(activity, intent);
      CallActivityOnResume(activity);
    });
    await coordinator.WhenIdleAsync().ConfigureAwait(false);
  }

  /// <summary>
  ///   Checks launch-entry parity through the production host with a native tag: a valid portable entry is taken through
  ///   <see cref="INfcLaunchEntryService"/>, an <c>ACTION_VIEW</c> carrying NFC extras becomes an entry, and each one is
  ///   consumed exactly once across the portable service and the <see cref="AndroidNfcIntentDelivery"/> session drain.
  /// </summary>
  /// <param name="services">The host container.</param>
  /// <param name="coordinator">The production coordinator, used only to await lifecycle work.</param>
  /// <param name="delivery">The Android session drain.</param>
  /// <param name="session">The active dispatch session.</param>
  /// <param name="activity">The resumed entry activity.</param>
  /// <param name="context">The instrumentation target context.</param>
  /// <param name="discoveries">Reads the number of tags the session has discovered so far.</param>
  /// <returns>The number of tags this check published into the session.</returns>
  private async Task<int> VerifyPortableEntryCrossSurfaceAsync(ServiceProvider services, NfcCoordinator coordinator,
    AndroidNfcIntentDelivery delivery, INfcScanSession session, Activity activity, Context context,
    Func<int> discoveries) {
    const string uri = "https://example.org/nfc/portable-entry";
    var service = services.GetRequiredService<INfcLaunchEntryService>();
    var tag = LaunchProjectionInstrumentation.CreateMockTag();
    var tagId = tag.GetId()!;
    Intent Delivery(string action, bool withData) {
      var intent = new Intent(context, typeof(ReaderTestActivity));
      intent.SetAction(action);
      if (withData) intent.SetData(global::Android.Net.Uri.Parse(uri));
      intent.PutExtra(NfcAdapter.ExtraTag, tag);
      using var message = new NdefMessage([NdefRecord.CreateUri(uri)!]);
      intent.PutExtra(NfcAdapter.ExtraNdefMessages, new IParcelable[] { message });
      return intent;
    }
    void RequireEntry(NfcLaunchEntry? entry, NfcLaunchSource source, string action, string scenario) {
      Require(entry is { Activation: NfcLaunchActivation.Warm, PrimaryUri: uri, CanContinueWithTag: true }
        && entry.Source == source, $"{scenario} was not projected onto the portable entry.");
      Require(entry!.Ndef.Provenance == NfcDataProvenance.Cached && entry.Ndef.Message?.Records.Length == 1
        && entry.Snapshot?.Identifier.SequenceEqual(tagId) == true, $"{scenario} lost its message or tag snapshot.");
      Require(entry.GetAndroidDetails()?.Action == action, $"{scenario} had no matching Android details.");
    }

    await BufferWhilePausedAsync(coordinator, activity, () => Delivery(NfcAdapter.ActionNdefDiscovered, false))
      .ConfigureAwait(false);
    var portable = await service.TakePendingAsync().ConfigureAwait(false);
    RequireEntry(portable.Value, NfcLaunchSource.AndroidNdefDiscovered, NfcAdapter.ActionNdefDiscovered,
      "A valid NDEF_DISCOVERED delivery");
    Require(!(await delivery.DeliverPendingAsync(session).ConfigureAwait(false)).Value,
      "The session drain replayed a valid entry consumed through the service.");

    await BufferWhilePausedAsync(coordinator, activity, () => Delivery(Intent.ActionView, true)).ConfigureAwait(false);
    var before = discoveries();
    var drained = await delivery.DeliverPendingAsync(session).ConfigureAwait(false);
    await coordinator.WhenIdleAsync().ConfigureAwait(false);
    Require(drained is { IsSuccess: true, Value: true } && discoveries() == before + 1,
      "The session drain did not publish the ACTION_VIEW entry's native tag.");
    var afterDrain = await service.TakePendingAsync().ConfigureAwait(false);
    Require(afterDrain is { IsSuccess: true, Value: null }, "The service replayed an entry consumed through the drain.");

    await BufferWhilePausedAsync(coordinator, activity, () => Delivery(Intent.ActionView, true)).ConfigureAwait(false);
    var viewed = await service.TakePendingAsync().ConfigureAwait(false);
    RequireEntry(viewed.Value, NfcLaunchSource.AndroidViewWithTag, Intent.ActionView, "An ACTION_VIEW with NFC extras");
    Require(viewed.Value!.GetAndroidDetails()?.DataUri == uri, "The ACTION_VIEW data URI was not copied.");
    Require(!(await delivery.DeliverPendingAsync(session).ConfigureAwait(false)).Value,
      "The session drain replayed an ACTION_VIEW entry consumed through the service.");
    return 1;
  }

  /// <summary>
  ///   Runs the shared launch fixtures through the native <see cref="AndroidIntentInbox"/> with real intents
  ///   and parcelled NDEF messages. The expected portable outcome is the one the unit conformance test proves for the iOS
  ///   inbox wherever the parity matrix says "Same".
  /// </summary>
  /// <param name="activity">The actual Android entry activity.</param>
  private static void VerifyLaunchConformanceFixtures(Activity activity) {
    Require(NfcAdapter.ActionNdefDiscovered == AndroidLaunchProjection.ActionNdefDiscovered
      && NfcAdapter.ActionTechDiscovered == AndroidLaunchProjection.ActionTechDiscovered
      && NfcAdapter.ActionTagDiscovered == AndroidLaunchProjection.ActionTagDiscovered
      && Intent.ActionView == AndroidLaunchProjection.ActionView, "The portable action names differ from Android's.");
    var tag = LaunchProjectionInstrumentation.CreateMockTag();
    foreach (var fixture in LaunchConformance.LaunchEntryFixture.All) {
      foreach (var activation in new[] { NfcLaunchActivation.Cold, NfcLaunchActivation.Warm }) {
        var scenario = $"Fixture {fixture.Name} ({activation})";
        var (_, buffer, inbox) = LaunchProjectionInstrumentation.CreateInbox(activity);
        using (var intent = new Intent(activity, typeof(ReaderTestActivity))) {
          intent.SetAction(fixture.AndroidAction);
          if (fixture.AndroidDataUri is { } data) intent.SetData(global::Android.Net.Uri.Parse(data));
          if (fixture.AndroidHasTag) intent.PutExtra(NfcAdapter.ExtraTag, tag);
          if (fixture.Message is { } message) {
            using var native = new NdefMessage([.. message.Records.Select(record => new NdefRecord(
              (short)record.TypeNameFormat, [.. record.Type], [.. record.Identifier], [.. record.Payload]))]);
            intent.PutExtra(NfcAdapter.ExtraNdefMessages, new IParcelable[] { native });
          }
          inbox.Receive(activity, intent, initial: activation == NfcLaunchActivation.Cold);
        }
        var slot = buffer.Take(activity);
        Require(slot?.Error is null, $"{scenario} was captured as an error.");
        var expected = fixture.CapturedOnAndroid ? fixture.ExpectedOutcome(activation) : null;
        Require(LaunchConformance.LaunchPortableOutcome.Of(slot?.Entry) == expected,
          $"{scenario} produced {LaunchConformance.LaunchPortableOutcome.Of(slot?.Entry)}, expected {expected}.");
        if (slot?.Entry is { } entry) {
          Require(entry.Source == AndroidLaunchProjection.Source(fixture.AndroidAction) && entry.CanContinueWithTag
            && entry.Snapshot is not null && entry.GetAndroidDetails()?.Action == fixture.AndroidAction,
            $"{scenario} lost the Android-only data.");
        }
      }
    }
  }

  /// <summary>Checks launch opt-out, explicit route rejection and foreign-session drain without performing native RF I/O.</summary>
  /// <param name="activity">The actual Android entry activity.</param>
  /// <param name="session">The live production session used only for identity and effective options.</param>
  private static void VerifyOptOutAndRouting(Activity activity, INfcScanSession session) {
    var lifecycle = new NfcLifecycle();
    var owner = new NfcOwner(activity);
    lifecycle.Created(owner);
    lifecycle.Resumed(owner);
    var optedOut = new AndroidIntentInbox(lifecycle, launchEnabled: false);
    using var initial = new Intent(activity, typeof(ReaderTestActivity));
    initial.SetAction(NfcAdapter.ActionNdefDiscovered);
    optedOut.Receive(activity, initial, initial: true);
    Require(optedOut.Drain(session, NfcOperationContext.Create(session.Id)).Error?.ReasonCode
      == "android.intent.launch.notEnabled", "Entry was enabled without the host's explicit opt-in.");
    var inbox = new AndroidIntentInbox(lifecycle, launchEnabled: true);
    NfcError? reported = null;
    var activation = new NfcSessionActivation(session.Id, 1, owner, session.EffectiveOptions,
      (_, error) => reported = error) {
      Discover = _ => throw new InvalidOperationException("Malformed input invented a valid snapshot.")
    };
    inbox.Attach(activation, "test.dispatch.token");
    using var wrongRoute = new Intent(NfcAdapter.ActionTagDiscovered);
    wrongRoute.SetComponent(new ComponentName("foreign.package", "foreign.package.Entry"));
    inbox.Receive(activity, wrongRoute, initial: false);
    Require(reported?.ReasonCode == "android.intent.route.invalid", "Foreign component was accepted as NFC entry.");
    inbox.Attach(activation with { SessionId = Guid.NewGuid() }, "test.foreign.token");
    Require(inbox.Drain(session, NfcOperationContext.Create(session.Id)).Error?.ReasonCode
      == "android.intent.dispatch.required", "A different session consumed another owner's launch data.");

    var foregroundOnly = new AndroidIntentInbox(lifecycle, launchEnabled: false);
    foregroundOnly.Attach(activation, "test.inflight.token");
    foregroundOnly.Detach(activation, suspending: true);
    lifecycle.Paused(owner);
    reported = null;
    using var inflight = new Intent(activity, typeof(ReaderTestActivity));
    inflight.SetAction(NfcAdapter.ActionTagDiscovered);
    inflight.PutExtra(AndroidIntentInbox.DispatchTokenExtra, "test.inflight.token");
    foregroundOnly.Receive(activity, inflight, initial: false);
    Require(reported is null, "A suspended dispatch published before the session resumed.");
    lifecycle.Resumed(owner);
    foregroundOnly.Attach(activation with { Generation = 2 }, "test.resumed.token");
    Require(reported?.ReasonCode == "android.intent.tag.missing",
      "A genuine in-flight dispatch required launch opt-in or was lost at pause.");
    reported = null;
    using var stale = new Intent(activity, typeof(ReaderTestActivity));
    stale.SetAction(NfcAdapter.ActionTagDiscovered);
    stale.PutExtra(AndroidIntentInbox.DispatchTokenExtra, "test.inflight.token");
    foregroundOnly.Receive(activity, stale, initial: false);
    Require(reported is null, "An old dispatch token was accepted by a resumed activation.");
  }

  /// <summary>Checks that while a session is active or suspended, dispatch-token intents never become launch entries.</summary>
  /// <param name="activity">The actual Android entry activity.</param>
  /// <param name="session">The live production session used only for identity and effective options.</param>
  private static void VerifyActiveSessionPrecedence(Activity activity, INfcScanSession session) {
    var lifecycle = new NfcLifecycle();
    var owner = new NfcOwner(activity);
    lifecycle.Created(owner);
    lifecycle.Resumed(owner);
    var buffer = new NfcLaunchEntryBuffer();
    var inbox = new AndroidIntentInbox(lifecycle, launchEnabled: true, buffer);
    var reported = 0;
    var activation = new NfcSessionActivation(session.Id, 1, owner, session.EffectiveOptions,
      (_, _) => reported++) {
      Discover = _ => throw new InvalidOperationException("Malformed input invented a valid snapshot.")
    };
    inbox.Attach(activation, "test.precedence.token");
    Intent Tag(string? token) {
      var intent = new Intent(activity, typeof(ReaderTestActivity));
      intent.SetAction(NfcAdapter.ActionTagDiscovered);
      if (token is not null) intent.PutExtra(AndroidIntentInbox.DispatchTokenExtra, token);
      return intent;
    }

    using (var tokenless = Tag(null)) inbox.Receive(activity, tokenless, initial: false);
    Require(reported == 1 && buffer.Take(activity) is null, "An intent during an active session was buffered as an entry.");
    using (var routed = Tag("test.precedence.token")) inbox.Receive(activity, routed, initial: false);
    Require(reported == 2 && buffer.Take(activity) is null, "A dispatch-token intent during an active session was buffered.");

    inbox.Detach(activation, suspending: true);
    lifecycle.Paused(owner);
    using (var inflight = Tag("test.precedence.token")) inbox.Receive(activity, inflight, initial: false);
    Require(reported == 2 && buffer.Take(activity) is null, "An in-flight dispatch during suspension was buffered as an entry.");
    using (var stale = Tag("test.stale.token")) inbox.Receive(activity, stale, initial: false);
    Require(reported == 2 && buffer.Take(activity) is null, "A stale dispatch token during suspension was buffered as an entry.");

    // The attached token with a non-current owner must follow the dispatch rules, not become an entry.
    var mismatched = new AndroidIntentInbox(lifecycle, launchEnabled: true, buffer);
    mismatched.Attach(activation, "test.mismatched.token");
    using (var wrongOwner = Tag("test.mismatched.token")) mismatched.Receive(activity, wrongOwner, initial: false);
    Require(reported == 2 && buffer.Take(activity) is null, "A dispatch token without the resumed owner was buffered as an entry.");
  }

  /// <summary>
  ///   Checks the launch-entry acceptance rules out of any session with launch entry enabled: only an intent addressed
  ///   to the owning activity that carries a valid <c>EXTRA_TAG</c> may become an entry. Foreign or implicit components,
  ///   missing or wrongly typed tags (even with NDEF messages), replays and unsolicited dispatch tokens never do, and
  ///   captured errors hold no intent data.
  /// </summary>
  /// <param name="activity">The actual Android entry activity.</param>
  private static void VerifyLaunchEntryAcceptance(Activity activity) {
    const string marker = "https://marker.example/launch-secret";
    var lifecycle = new NfcLifecycle();
    var owner = new NfcOwner(activity);
    lifecycle.Created(owner);
    lifecycle.Resumed(owner);
    var buffer = new NfcLaunchEntryBuffer();
    var inbox = new AndroidIntentInbox(lifecycle, launchEnabled: true, buffer);
    Intent Crafted(string action, bool addressed) {
      var intent = addressed ? new Intent(activity, typeof(ReaderTestActivity)) : new Intent();
      intent.SetAction(action);
      intent.SetData(global::Android.Net.Uri.Parse(marker));
      return intent;
    }
    void RequireRejected(string reason, string message) {
      var slot = buffer.Take(activity);
      Require(slot is { Entry: null, Error: not null } && slot.Error.ReasonCode == reason, message);
      Require(!slot!.Error!.ToString().Contains("marker.example", StringComparison.OrdinalIgnoreCase),
        "A captured launch error exposed intent data.");
    }

    using (var foreign = Crafted(NfcAdapter.ActionNdefDiscovered, addressed: false)) {
      foreign.SetComponent(new ComponentName("foreign.package", "foreign.package.Entry"));
      inbox.Receive(activity, foreign, initial: true);
      RequireRejected("android.intent.route.invalid", "A foreign component was accepted as a launch entry.");
      inbox.Receive(activity, foreign, initial: false);
      Require(buffer.Take(activity) is null, "A consumed intent was captured again.");
    }
    using (var foreignWithExtra = Crafted(NfcAdapter.ActionTagDiscovered, addressed: false)) {
      foreignWithExtra.SetComponent(new ComponentName("foreign.package", "foreign.package.Entry"));
      foreignWithExtra.PutExtra(NfcAdapter.ExtraTag, new Bundle());
      inbox.Receive(activity, foreignWithExtra, initial: false);
      RequireRejected("android.intent.route.invalid", "A foreign component with a tag extra was accepted as a launch entry.");
    }
    using (var implicitIntent = Crafted(NfcAdapter.ActionTechDiscovered, addressed: false)) {
      inbox.Receive(activity, implicitIntent, initial: false);
      RequireRejected("android.intent.route.invalid", "An intent without an explicit component was accepted as a launch entry.");
    }
    foreach (var action in new[] { NfcAdapter.ActionNdefDiscovered, NfcAdapter.ActionTechDiscovered, NfcAdapter.ActionTagDiscovered }) {
      using var tagless = Crafted(action, addressed: true);
      using var message = new NdefMessage([NdefRecord.CreateUri(marker)!]);
      tagless.PutExtra(NfcAdapter.ExtraNdefMessages, new IParcelable[] { message });
      inbox.Receive(activity, tagless, initial: false);
      RequireRejected("android.intent.tag.missing", $"{action} without EXTRA_TAG was accepted as a launch entry.");
    }
    using (var wrongType = Crafted(NfcAdapter.ActionNdefDiscovered, addressed: true)) {
      wrongType.PutExtra(NfcAdapter.ExtraTag, new Bundle());
      inbox.Receive(activity, wrongType, initial: false);
      RequireRejected("android.intent.tag.missing", "A wrongly typed EXTRA_TAG was accepted as a launch entry.");
    }
    using (var unsolicited = Crafted(NfcAdapter.ActionTagDiscovered, addressed: true)) {
      unsolicited.PutExtra(AndroidIntentInbox.DispatchTokenExtra, "test.unsolicited.token");
      inbox.Receive(activity, unsolicited, initial: false);
      Require(buffer.Take(activity) is null, "An unsolicited dispatch token was buffered without a session.");
    }
    using (var view = Crafted(Intent.ActionView, addressed: true)) {
      inbox.Receive(activity, view, initial: false);
      Require(buffer.Take(activity) is null, "An ordinary deep link was treated as an NFC launch entry.");
    }
  }

  /// <summary>Asserts exact Android MIME/URI semantics with real IntentFilter matching, not string-only approximations.</summary>
  private static void VerifyNativeFilters() {
    var options = new AndroidNfcDispatchOptions {
      NdefFilters = [new() { MimeType = "*/*" }, new() { Scheme = "https", Host = "example.org", Port = 443, Path = "/nfc" }]
    };
    var filters = AndroidForegroundDispatchAdapter.CreateFilters(options)!;
    try {
      Require(filters.Length == 2 && filters[0].HasDataType("*/*"), "MIME wildcard was changed.");
      Require(filters[1].GetDataScheme(0) == "https" && filters[1].GetDataAuthority(0)?.Host == "example.org"
        && filters[1].GetDataAuthority(0)?.Port == 443 && filters[1].GetDataPath(0)?.Path == "/nfc",
        "URI authority/path was dropped or broadened.");
      using var uri = global::Android.Net.Uri.Parse("https://example.org:443/nfc");
      Require((int)filters[0].MatchData(null, "https", uri) < 0,
        "MIME wildcard incorrectly matched an untyped HTTPS URI.");
      Require((int)filters[1].MatchData(null, "https", uri) >= 0, "Exact URI filter did not match.");
      using var wrong = global::Android.Net.Uri.Parse("https://example.org:443/nfc-extra");
      Require((int)filters[1].MatchData(null, "https", wrong) < 0, "Literal path became a prefix filter.");
      Require(AndroidForegroundDispatchAdapter.CreateFilters(new()) is null,
        "All-tag dispatch invented restrictive NDEF filters.");
    }
    finally {
      foreach (var filter in filters) filter.Dispose();
    }
  }

  /// <summary>Checks the generated dedicated host exposes deliberate activity entry and technology XML metadata.</summary>
  /// <param name="activity">The real package-managed NFC entry activity.</param>
  private static void VerifyHostMetadata(Activity activity) {
#pragma warning disable CS0618 // The baseline PackageInfo binding is intentionally exercised on API 26+.
    var info = activity.PackageManager!.GetActivityInfo(activity.ComponentName!, PackageInfoFlags.MetaData)!;
#pragma warning restore CS0618
    using (info) {
      Require(info.Exported && info.LaunchMode == LaunchMode.SingleTop,
        "Dedicated test host lacks explicit exported/singleTop entry metadata.");
      var resource = info.MetaData?.GetInt(NfcAdapter.ActionTechDiscovered) ?? 0;
      Require(resource != 0, "Dedicated host technology XML was not packaged.");
      using var xml = activity.Resources!.GetXml(resource);
      Require(xml is not null, "Dedicated host technology XML could not be loaded.");
    }
    using var mime = new Intent(NfcAdapter.ActionNdefDiscovered);
    mime.AddCategory(Intent.CategoryDefault);
    mime.SetType("text/plain");
    mime.SetPackage(activity.PackageName);
#pragma warning disable CS0618 // Query the baseline resolver path on every supported Android version.
    var matches = activity.PackageManager!.QueryIntentActivities(mime, PackageInfoFlags.MatchDefaultOnly);
#pragma warning restore CS0618
    Require(matches.Any(match => match.ActivityInfo?.Name == activity.ComponentName!.ClassName),
      "The generated exported activity's MIME filter does not resolve.");
  }

  /// <summary>Fails the instrumentation run with the violated observable requirement.</summary>
  /// <param name="condition">The required behavior.</param>
  /// <param name="message">The precise assertion failure.</param>
  /// <exception cref="InvalidOperationException">The required behavior did not occur.</exception>
  private static void Require(bool condition, string message) {
    if (!condition) throw new InvalidOperationException(message);
  }

  /// <summary>Records the final NFC registration boundary while preserving all native filter/token construction.</summary>
  private sealed class RecordingDispatchApi : IAndroidDispatchApi {
    /// <inheritdoc />
    public NfcFeatureCapability DiscoveryCapability => new(NfcFeature.AndroidForegroundDispatch,
      NfcImplementationSupport.Native, NfcAvailability.Ready, "test.dispatch.nativeBoundary");
    /// <summary>Gets the number of exact native enable requests.</summary>
    internal int Enables { get; private set; }
    /// <summary>Gets the native disable count, checked synchronously inside activity pause.</summary>
    internal int Disables { get; private set; }
    /// <summary>Gets the most recently created real pending-intent token.</summary>
    internal PendingIntent? Pending { get; private set; }
    /// <summary>Gets or sets whether native release reports an actual Java lifecycle exception.</summary>
    internal bool FailDisable { get; set; }
    /// <inheritdoc />
    public void Enable(Activity activity, PendingIntent pendingIntent, IntentFilter[]? filters, string[][]? technologies) {
      Require(Looper.MyLooper() == Looper.MainLooper, "Native dispatch was not main-thread marshalled.");
      Require(filters?.Length == 2 && filters[0].GetDataType(0) == "text/plain"
        && filters[1].GetDataScheme(0) == "https", "Native MIME/URI filters were not passed independently.");
      Require(technologies?.Length == 2
        && technologies[0].SequenceEqual(new[] { "android.nfc.tech.NfcA", "android.nfc.tech.IsoDep" })
        && technologies[1].SequenceEqual(new[] { "android.nfc.tech.NfcV" }),
        "OR-of-AND technology groups were flattened or reordered.");
      Enables++;
      Pending = pendingIntent;
    }
    /// <inheritdoc />
    public void Disable(Activity activity) {
      Require(Looper.MyLooper() == Looper.MainLooper, "Native dispatch release was not main-thread marshalled.");
      Disables++;
      if (FailDisable) throw new Java.Lang.IllegalStateException("test dispatch release failure");
    }
  }

  /// <summary>Holds ordered coordinator work without blocking the actual Android pause callback.</summary>
  private sealed class HeldDispatcher : INfcEventDispatcher {
    /// <summary>Stores the optional asynchronous gate observed from main and instrumentation threads.</summary>
    private volatile TaskCompletionSource? _held;
    /// <summary>Uses the same ordered dispatcher implementation as production.</summary>
    private readonly NfcEventDispatcher _inner;
    /// <summary>Creates the test gate and internally marshals each action to Android's main thread.</summary>
    internal HeldDispatcher() => _inner = new(async action => {
      if (_held is { } held) await held.Task.ConfigureAwait(false);
      await Microsoft.Maui.ApplicationModel.MainThread.InvokeOnMainThreadAsync(action).ConfigureAwait(false);
    });
    /// <summary>Delays subsequent queued work while preserving the real native lifecycle deadline.</summary>
    internal void Hold() => _held = new(TaskCreationOptions.RunContinuationsAsynchronously);
    /// <summary>Releases all work delayed by the current gate.</summary>
    internal void Release() => Interlocked.Exchange(ref _held, null)?.TrySetResult();
    /// <inheritdoc />
    public Task DispatchAsync(Action notification) => _inner.DispatchAsync(notification);
  }
}
