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
///   Verifies the launch-entry projection on the real <see cref="AndroidIntentInbox"/> with a genuine native
///   <see cref="Tag"/>: the projection onto <see cref="NfcLaunchEntry"/>, the retained native handle and the cold/warm
///   classification. The tag is an
///   Android mock tag (identifier and technology list only), so no RF I/O is performed or certified.
/// </summary>
[Instrumentation(Name = "org.nementis.nfc.devicetests.LaunchProjectionInstrumentation",
  TargetPackage = "org.nementis.nfc.devicetests")]
public sealed class LaunchProjectionInstrumentation : SuiteInstrumentation {
  /// <summary>The URI carried by the NDEF message of every projected delivery.</summary>
  private const string Uri = "https://example.org/nfc/launch-projection";
  /// <summary>The Android technology name copied into the snapshot for the mock tag.</summary>
  private const string NfcATechnology = "android.nfc.tech.NfcA";
  /// <summary>The identifier of the mock tag.</summary>
  private static readonly byte[] TagId = [0x04, 0x14, 0xB6, 0xD1, 0x02, 0x10, 0x80];

  /// <summary>Constructs the managed peer requested by Android's instrumentation loader.</summary>
  /// <param name="handle">The Java instrumentation peer handle.</param>
  /// <param name="ownership">The JNI reference ownership policy.</param>
  public LaunchProjectionInstrumentation(IntPtr handle, JniHandleOwnership ownership) : base(handle, ownership) { }

  /// <inheritdoc />
  protected override string PassMessage =>
    "launch entry projection, retained native tag, session drain and cold/warm classification.";

  /// <summary>Runs the end-to-end entry through the production host, then the focused inbox checks.</summary>
  /// <returns>Completion after every assertion and deterministic activity/container cleanup.</returns>
  protected override async Task RunSuiteAsync() {
    var context = TargetContext ?? throw new InvalidOperationException("Missing instrumentation target context.");
    var tag = CreateMockTag();
    Require(tag.GetId()!.SequenceEqual(TagId), "The mock tag did not retain its identifier.");
    ServiceProvider? services = null;
    ReaderTestActivity? activity = null;
    RunOnMainSync(() => {
      var builder = MauiApp.CreateBuilder();
      builder.UseNfc(new NfcIntegrationOptions { LaunchEntry = new() });
      services = builder.Services.BuildServiceProvider();
      ReaderTestActivity.Events = services.GetRequiredService<ILifecycleEventService>();
    });
    try {
      using var initial = NfcIntent(context, NfcAdapter.ActionTagDiscovered, tag, withMessage: true);
      initial.AddFlags(ActivityFlags.NewTask);
      activity = (ReaderTestActivity)StartActivitySync(initial)!;
      var service = services!.GetRequiredService<INfcLaunchEntryService>();

      var cold = await service.TakePendingAsync().ConfigureAwait(false);
      RequireProjection(cold.Value, NfcLaunchSource.AndroidTagDiscovered, NfcLaunchActivation.Cold,
        "Initial delivery of the first activity");
      Require((await service.TakePendingAsync().ConfigureAwait(false)).Value is null,
        "The projected entry was consumed more than once.");

      RunOnMainSync(() => {
        using var next = NfcIntent(context, NfcAdapter.ActionTechDiscovered, tag, withMessage: true);
        CallActivityOnNewIntent(activity, next);
      });
      var warm = await service.TakePendingAsync().ConfigureAwait(false);
      RequireProjection(warm.Value, NfcLaunchSource.AndroidTechDiscovered, NfcLaunchActivation.Warm, "OnNewIntent delivery");
      Require(warm.Value!.Id != cold.Value!.Id, "Two native deliveries shared an entry identity.");

      RunOnMainSync(() => {
        VerifyProjectionAndRetainedTag(activity, tag);
        VerifyColdWarmClassification(activity, tag);
        VerifyDrainPublishesRetainedTag(activity, tag);
      });
    }
    finally {
      if (activity is not null) {
        RunOnMainSync(activity.Finish);
        WaitForIdleSync();
      }
      if (services is not null) await services.DisposeAsync().ConfigureAwait(false);
      ReaderTestActivity.Events = null;
      ReaderTestActivity.NextResume = null;
    }
  }

  /// <summary>
  ///   Checks each accepted action's source, the copied snapshot, the first NDEF message and URI, and that the native
  ///   tag stays with the buffered slot (never in the public entry) until consumed exactly once.
  /// </summary>
  /// <param name="activity">The actual Android entry activity.</param>
  /// <param name="tag">The native tag carried by every delivery.</param>
  private static void VerifyProjectionAndRetainedTag(Activity activity, Tag tag) {
    var received = new DateTimeOffset(2026, 11, 6, 10, 0, 0, TimeSpan.Zero);
    var (_, buffer, inbox) = CreateInbox(activity, () => received);
    foreach (var (action, source) in new[] {
      (NfcAdapter.ActionNdefDiscovered, NfcLaunchSource.AndroidNdefDiscovered),
      (NfcAdapter.ActionTechDiscovered, NfcLaunchSource.AndroidTechDiscovered),
      (NfcAdapter.ActionTagDiscovered, NfcLaunchSource.AndroidTagDiscovered) }) {
      using var intent = NfcIntent(activity, action, tag, withMessage: true);
      inbox.Receive(activity, intent, initial: false);
      var slot = buffer.Take(activity);
      Require(slot is { Error: null, Entry: not null }, $"{action} was not projected onto a launch entry.");
      RequireProjection(slot!.Entry, source, NfcLaunchActivation.Warm, action);
      Require(slot.Entry!.ReceivedAt == received, "The injected capture clock was not used.");
      Require(slot.Native is Tag retained && retained.GetId()!.SequenceEqual(TagId),
        "The native tag was not retained with the buffered slot.");
      Require(buffer.Take(activity) is null, "A buffered launch entry was consumed more than once.");
    }

    using var withoutMessage = NfcIntent(activity, NfcAdapter.ActionTagDiscovered, tag, withMessage: false);
    inbox.Receive(activity, withoutMessage, initial: false);
    var bare = buffer.Take(activity)?.Entry;
    Require(bare is { PrimaryUri: null, CanContinueWithTag: true } && bare.Ndef.Message is null
      && bare.Ndef.Provenance == NfcDataProvenance.NoData && bare.Snapshot!.Identifier.SequenceEqual(TagId),
      "A delivery without NDEF data was not projected as NoData with the tag retained.");
  }

  /// <summary>Checks the cold/warm rule on dedicated inboxes so each one observes its own "first activity".</summary>
  /// <param name="activity">The actual Android entry activity.</param>
  /// <param name="tag">The native tag carried by every delivery.</param>
  private static void VerifyColdWarmClassification(Activity activity, Tag tag) {
    NfcLaunchActivation Take(NfcLaunchEntryBuffer buffer) =>
      (buffer.Take(activity) ?? throw new InvalidOperationException("No entry was buffered.")).Entry!.Activation;

    var (_, coldBuffer, coldInbox) = CreateInbox(activity);
    Deliver(coldInbox, activity, tag, NfcAdapter.ActionNdefDiscovered, initial: true);
    Require(Take(coldBuffer) == NfcLaunchActivation.Cold, "The first initial intent was not Cold.");
    Deliver(coldInbox, activity, tag, NfcAdapter.ActionNdefDiscovered, initial: true);
    Require(Take(coldBuffer) == NfcLaunchActivation.Warm, "The initial intent of a later activity was not Warm.");
    Deliver(coldInbox, activity, tag, NfcAdapter.ActionNdefDiscovered, initial: false);
    Require(Take(coldBuffer) == NfcLaunchActivation.Warm, "OnNewIntent was not Warm.");

    var (_, nonNfcBuffer, nonNfcInbox) = CreateInbox(activity);
    using (var view = new Intent(activity, typeof(ReaderTestActivity))) {
      view.SetAction(Intent.ActionView);
      nonNfcInbox.Receive(activity, view, initial: true);
    }
    Deliver(nonNfcInbox, activity, tag, NfcAdapter.ActionNdefDiscovered, initial: true);
    Require(Take(nonNfcBuffer) == NfcLaunchActivation.Warm,
      "A non-NFC initial intent did not consume the first-activity classification.");

    var (_, warmFirstBuffer, warmFirstInbox) = CreateInbox(activity);
    Deliver(warmFirstInbox, activity, tag, NfcAdapter.ActionNdefDiscovered, initial: false);
    Require(Take(warmFirstBuffer) == NfcLaunchActivation.Warm, "OnNewIntent before any activity creation was not Warm.");

    var (_, errorBuffer, errorInbox) = CreateInbox(activity);
    using (var tagless = new Intent(activity, typeof(ReaderTestActivity))) {
      tagless.SetAction(NfcAdapter.ActionTagDiscovered);
      errorInbox.Receive(activity, tagless, initial: true);
    }
    Require(errorBuffer.Take(activity) is { Error: not null }, "A tagless initial intent was not captured as an error.");
    Deliver(errorInbox, activity, tag, NfcAdapter.ActionNdefDiscovered, initial: true);
    Require(Take(errorBuffer) == NfcLaunchActivation.Warm,
      "An initial error did not consume the first-activity classification.");
  }

  /// <summary>Delivers one NFC intent carrying the tag and an NDEF message to the inbox.</summary>
  /// <param name="inbox">The inbox under test.</param>
  /// <param name="activity">The actual Android entry activity.</param>
  /// <param name="tag">The native tag carried by the delivery.</param>
  /// <param name="action">One of the accepted NFC discovery actions.</param>
  /// <param name="initial">Whether this is the initial intent of an activity rather than <c>OnNewIntent</c>.</param>
  private static void Deliver(AndroidIntentInbox inbox, Activity activity, Tag tag, string action, bool initial) {
    using var intent = NfcIntent(activity, action, tag, withMessage: true);
    inbox.Receive(activity, intent, initial);
  }

  /// <summary>
  ///   Checks the retained native <c>Tag</c> reaches the session drain: <see cref="AndroidIntentInbox.Drain"/> (the
  ///   engine of <c>DeliverPendingAsync</c>) publishes the buffered entry once through native discovery, which can only
  ///   construct an <see cref="AndroidNfcTag"/> from a non-null tag.
  /// </summary>
  /// <param name="activity">The actual Android entry activity.</param>
  /// <param name="tag">The native tag carried by the delivery.</param>
  private static void VerifyDrainPublishesRetainedTag(Activity activity, Tag tag) {
    var (lifecycle, buffer, inbox) = CreateInbox(activity);
    using var intent = NfcIntent(activity, NfcAdapter.ActionNdefDiscovered, tag, withMessage: true);
    inbox.Receive(activity, intent, initial: true);
    var session = new DrainSession();
    AndroidNfcTag? published = null;
    var activation = new NfcSessionActivation(session.Id, 1, lifecycle.Current.Owner, null!, (_, _) => { }) {
      DiscoverNative = discovered => published = discovered as AndroidNfcTag,
      TagContext = new(session.Id, null!, null!, () => { }, _ => { }, () => null, (_, _) => { })
    };
    inbox.Attach(activation, "test.drain.token");
    var first = inbox.Drain(session, NfcOperationContext.Create(session.Id));
    Require(first is { IsSuccess: true, Value: true }, "Drain did not deliver the buffered entry.");
    Require(published?.Snapshot.Identifier.SequenceEqual(TagId) == true,
      "Drain did not publish a native tag built from the retained Tag and snapshot.");
    published = null;
    Require(inbox.Drain(session, NfcOperationContext.Create(session.Id)) is { IsSuccess: true, Value: false }
      && published is null && buffer.Take(activity) is null, "Drain delivered the entry more than once.");
  }

  /// <summary>Creates an opted-in inbox with the shared buffer used by the portable service.</summary>
  /// <param name="activity">The activity registered as the resumed owner.</param>
  /// <param name="clock">An optional deterministic capture clock.</param>
  /// <returns>The lifecycle, buffer and inbox under test.</returns>
  internal static (NfcLifecycle Lifecycle, NfcLaunchEntryBuffer Buffer, AndroidIntentInbox Inbox) CreateInbox(
    Activity activity, Func<DateTimeOffset>? clock = null) {
    var lifecycle = new NfcLifecycle();
    var owner = new NfcOwner(activity);
    lifecycle.Created(owner);
    lifecycle.Resumed(owner);
    var buffer = new NfcLaunchEntryBuffer();
    return (lifecycle, buffer, new AndroidIntentInbox(lifecycle, launchEnabled: true, buffer, clock));
  }

  /// <summary>Builds an intent addressed to the entry activity that carries the native tag and optionally one NDEF URI.</summary>
  /// <param name="context">The context that owns the explicit component.</param>
  /// <param name="action">One of the accepted NFC discovery actions.</param>
  /// <param name="tag">The native tag put in <c>EXTRA_TAG</c>.</param>
  /// <param name="withMessage">Whether to add <c>EXTRA_NDEF_MESSAGES</c> carrying <see cref="Uri"/>.</param>
  /// <returns>The crafted intent.</returns>
  private static Intent NfcIntent(Context context, string action, Tag tag, bool withMessage) {
    var intent = new Intent(context, typeof(ReaderTestActivity));
    intent.SetAction(action);
    intent.PutExtra(NfcAdapter.ExtraTag, tag);
    if (withMessage) {
      using var message = new NdefMessage([NdefRecord.CreateUri(Uri)!]);
      intent.PutExtra(NfcAdapter.ExtraNdefMessages, new IParcelable[] { message });
    }
    return intent;
  }

  /// <summary>Asserts every projected field of an entry produced from <see cref="NfcIntent"/> with a message.</summary>
  /// <param name="entry">The entry taken from the service or slot.</param>
  /// <param name="source">The expected source for the delivering action.</param>
  /// <param name="activation">The expected cold/warm classification.</param>
  /// <param name="scenario">The delivery being checked, used in failure messages.</param>
  private static void RequireProjection(NfcLaunchEntry? entry, NfcLaunchSource source, NfcLaunchActivation activation,
    string scenario) {
    Require(entry is not null, $"{scenario} did not produce a launch entry.");
    Require(entry!.Source == source, $"{scenario} had source {entry.Source}.");
    Require(entry.Activation == activation, $"{scenario} was classified {entry.Activation}.");
    Require(entry.CanContinueWithTag, $"{scenario} did not report the retained native tag.");
    Require(entry.PrimaryUri == Uri, $"{scenario} did not decode the first NDEF URI.");
    Require(entry.Ndef.Provenance == NfcDataProvenance.Cached && entry.Ndef.Message?.Records.Length == 1,
      $"{scenario} did not copy the first NDEF message.");
    Require(entry.Snapshot is { } snapshot && snapshot.Identifier.SequenceEqual(TagId)
      && snapshot.Technologies.Contains(NfcATechnology), $"{scenario} did not copy the tag snapshot.");
  }

  /// <summary>
  ///   Creates a genuine mock <see cref="Tag"/> through the public <c>Tag.CREATOR</c> parcel contract, because the
  ///   framework's <c>createMockTag</c> factory is a denied hidden API. The mock flag leaves the tag service null.
  /// </summary>
  /// <returns>A native tag carrying <see cref="TagId"/> and the NfcA technology.</returns>
  /// <exception cref="InvalidOperationException">No known parcel layout produced a tag with the expected identity.</exception>
  internal static Tag CreateMockTag() {
    // The layout gained a 64-bit service cookie before the mock flag on newer platform releases.
    foreach (var withCookie in new[] { false, true }) {
      try {
        using var parcel = Parcel.Obtain()!;
        using var extras = new Bundle();
        extras.PutShort("sak", 0);
        extras.PutByteArray("atqa", [0x44, 0x00]);
        parcel.WriteInt(TagId.Length);
        parcel.WriteByteArray(TagId);
        parcel.WriteInt(1);
        parcel.WriteIntArray([1]);
        parcel.WriteTypedArray(new[] { extras }, ParcelableWriteFlags.None);
        parcel.WriteInt(0);
        if (withCookie) parcel.WriteLong(0);
        parcel.WriteInt(1);
        parcel.SetDataPosition(0);
        if (Tag.Creator?.CreateFromParcel(parcel) is Tag tag && tag.GetId()?.SequenceEqual(TagId) == true
          && tag.GetTechList()?.SequenceEqual([NfcATechnology]) == true) {
          return tag;
        }
      }
      catch (Exception error) when (error is Java.Lang.RuntimeException or Java.Lang.Error) {
        // A mismatched layout is rejected by Parcel or yields different data; the next layout is tried.
      }
    }
    throw new InvalidOperationException("The platform's Tag parcel layout is not supported by this test.");
  }

  /// <summary>Supplies only the identity and state that <see cref="AndroidIntentInbox.Drain"/> validates.</summary>
  private sealed class DrainSession : INfcScanSession {
    /// <inheritdoc />
    public Guid Id { get; } = Guid.NewGuid();
    /// <inheritdoc />
    public NfcSessionState State => NfcSessionState.Active;
    /// <inheritdoc />
    public NfcEffectiveScanOptions EffectiveOptions => throw new NotSupportedException();
#pragma warning disable CS0067 // The drain never subscribes to these members.
    /// <inheritdoc />
    public event EventHandler<NfcSessionStateChangedEventArgs>? StateChanged;
    /// <inheritdoc />
    public event EventHandler<NfcTagDiscoveredEventArgs>? TagDiscovered;
    /// <inheritdoc />
    public event EventHandler<NfcInvalidatedEventArgs>? Invalidated;
#pragma warning restore CS0067
    /// <inheritdoc />
    public Task<NfcResult> StopAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    /// <inheritdoc />
    public Task<NfcResult<NfcEffectiveScanOptions>> ReconfigureAsync(
      NfcScanOptions options, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    /// <inheritdoc />
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
  }
}
