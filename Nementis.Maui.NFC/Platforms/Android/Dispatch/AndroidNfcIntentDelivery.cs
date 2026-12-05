using Android.App;
using Android.Content;
using Android.Nfc;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;

namespace Nementis.Maui.NFC.AndroidExtensions;

/// <summary>Enables Android launch-intent capture before service resolution without starting an NFC scan.</summary>
public sealed class AndroidNfcIntegrationOptions : NfcIntegrationOptions {
  /// <summary>Retains whether the host assigned the flag, so an explicit false can be told apart from the default.</summary>
  private bool? _enableIntentLaunch;

  /// <summary>
  ///   Gets whether initial and out-of-session NFC intents are buffered. Defaults to false.
  ///   The latest intent per activity replaces an older pending one; destruction discards that activity's buffer.
  ///   True without <see cref="NfcIntegrationOptions.LaunchEntry"/> assumes a default launch-entry policy; an explicit
  ///   false together with a <see cref="NfcIntegrationOptions.LaunchEntry"/> is rejected at registration.
  /// </summary>
  public bool EnableIntentLaunch {
    get => _enableIntentLaunch ?? false;
    init => _enableIntentLaunch = value;
  }

  /// <summary>Gets the flag as assigned by the host, or null when it was never set.</summary>
  internal bool? ExplicitEnableIntentLaunch => _enableIntentLaunch;
}

/// <summary>Explicitly transfers buffered Android entry data into an already subscribed dispatch session.</summary>
/// <remarks>
///   Register through AddNfc/UseNfc with NfcIntegrationOptions.LaunchEntry or AndroidNfcIntegrationOptions.EnableIntentLaunch.
///   This service never creates a session or performs background scanning. Foreground OnNewIntent delivery while
///   dispatch is active is automatic; buffered entry is drained only by an explicit call after subscribing.
///   The buffer is shared with <see cref="INfcLaunchEntryService"/>: an entry taken by either surface is consumed for both.
///   Android-only data of an entry (all NDEF messages, <c>EXTRA_ID</c>, technologies, matched data URI and MIME type,
///   action and receiving component) is available through <see cref="AndroidNfcLaunchExtensions.GetAndroidDetails"/>;
///   the native <c>Intent</c> is never exposed. The library marks every NFC intent it captures with the boolean extra
///   <see cref="AndroidNfcLaunchExtensions.ConsumedIntentExtra"/>; a host that forwards or re-reads the same intent
///   should skip it when that extra is true. <c>ACTION_VIEW</c> intents are captured only with <c>EXTRA_TAG</c>.
///   Manifest intent filters (MIME, URI of any scheme including custom, tech list, <c>TAG_DISCOVERED</c>) remain the
///   host's own and fully supported; portable launch filters only decide what is delivered, never what Android routes.
///   Use <see cref="NfcNdefRtd.CreateAndroidApplicationRecord"/> to force Android to deliver a tag to one package.
/// </remarks>
public sealed class AndroidNfcIntentDelivery {
  /// <summary>Retains copied entry data independently of DI initialization.</summary>
  private readonly AndroidIntentInbox _inbox;
  /// <summary>Serializes drain and lifecycle/native intent delivery on the configured dispatcher.</summary>
  private readonly INfcEventDispatcher _dispatcher;
  /// <summary>Publishes the same committed drain outcome to optional operation observers.</summary>
  private readonly NfcOperationExecutor _operations;

  /// <summary>Creates the DI-owned delivery service without acquiring native discovery.</summary>
  /// <param name="inbox">The pre-DI activity-local buffer.</param>
  /// <param name="dispatcher">The coordinator's event dispatcher.</param>
  /// <param name="operations">The common operation completion engine.</param>
  internal AndroidNfcIntentDelivery(
    AndroidIntentInbox inbox, INfcEventDispatcher dispatcher, NfcOperationExecutor operations) {
    _inbox = inbox;
    _dispatcher = dispatcher;
    _operations = operations;
  }

  /// <summary>Consumes the current owner's latest buffered entry exactly once through the shared discovery pipeline.</summary>
  /// <param name="session">The active foreground-dispatch session, with discovery handlers already attached.</param>
  /// <param name="cancellationToken">Cancels before consumption; a cancelled request leaves pending data intact.</param>
  /// <returns>
  ///   True if one entry was submitted to shared mode/filter projection, false if no entry was pending,
  ///   or an explicit configuration, ownership or malformed-intent failure. True need not produce an event if
  ///   shared discovery criteria reject the tag.
  /// </returns>
  /// <exception cref="ArgumentNullException">The session is null.</exception>
  public Task<NfcResult<bool>> DeliverPendingAsync(
    INfcScanSession session, CancellationToken cancellationToken = default) {
    ArgumentNullException.ThrowIfNull(session);
    return _operations.ExecuteAsync<bool>(async (context, token) => {
      NfcResult<bool>? result = null;
      await _dispatcher.DispatchAsync(() => result = token.IsCancellationRequested
        ? NfcResult<bool>.Failure(context, new(NfcErrorCode.Cancelled, "operation.cancelled"))
        : _inbox.Drain(session, context)).ConfigureAwait(false);
      return result!;
    }, session.Id, cancellationToken: cancellationToken);
  }
}

/// <summary>Owns pre-DI, activity-scoped copied NFC entry and generation-bound live dispatch delivery.</summary>
/// <param name="lifecycle">The same owner store used by the coordinator.</param>
/// <param name="launchEnabled">Whether the host explicitly requested launch buffering.</param>
/// <param name="buffer">The launch buffer shared with <c>INfcLaunchEntryService</c>, or null for a private one.</param>
/// <param name="clock">The capture clock, or null for the system clock.</param>
internal sealed class AndroidIntentInbox(NfcLifecycle lifecycle, bool launchEnabled,
  NfcLaunchEntryBuffer? buffer = null, Func<DateTimeOffset>? clock = null) {
  /// <summary>Marks a handled native intent so activity recreation or repeated forwarding does not redeliver it.</summary>
  private const string ConsumedExtra = AndroidNfcLaunchExtensions.ConsumedIntentExtra;
  /// <summary>Correlates a native fill-in intent with one dispatch activation, not with a UID or authentication claim.</summary>
  internal const string DispatchTokenExtra = "org.nementis.maui.nfc.DISPATCH_TOKEN";
  /// <summary>Associates one latest copied entry with an activity, shared with the portable launch-entry service.</summary>
  private readonly NfcLaunchEntryBuffer _pending = buffer ?? new();
  private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow);
  /// <summary>Becomes 1 at the first activity creation; only that activity's initial intent is a cold entry.</summary>
  private int _activityCreated;
  /// <summary>Retains only the current dispatch generation; reader mode never attaches to this ingress.</summary>
  private DispatchBinding? _binding;
  /// <summary>Retains only the suspended activation eligible to receive an already routed foreground intent.</summary>
  private DispatchBinding? _suspended;
  /// <summary>Holds an in-flight foreground delivery across Android's pause/new-intent/resume sequence.</summary>
  private (DispatchBinding Binding, PendingEntry Entry)? _foreground;

  /// <summary>Gets whether initial/out-of-session delivery was explicitly enabled by the host.</summary>
  internal bool LaunchEnabled => launchEnabled;

  /// <summary>Attaches live delivery after native dispatch acquisition succeeds; does not automatically drain entry.</summary>
  /// <param name="activation">The active dispatch owner and common discovery ingress.</param>
  /// <param name="token">The unique token embedded in this activation's explicit pending intent.</param>
  internal void Attach(NfcSessionActivation activation, string token) {
    var foreground = _foreground;
    _binding = new(activation, token);
    _suspended = null;
    _foreground = null;
    if (foreground is { } pending && pending.Binding.Activation.SessionId == activation.SessionId
      && pending.Binding.Activation.Owner == activation.Owner
      && ReferenceEquals(pending.Binding.Activation.Options, activation.Options)) {
      Publish(activation, pending.Entry);
    }
  }

  /// <summary>Immediately disarms an old owner at its native pause boundary.</summary>
  /// <param name="activation">The exact generation being stopped.</param>
  /// <param name="suspending">Whether an already routed token may wait for the same owner's unchanged session to resume.</param>
  internal void Detach(NfcSessionActivation activation, bool suspending) {
    if (_binding?.Activation.Generation == activation.Generation) {
      if (suspending) _suspended = _binding;
      _binding = null;
    }
    if (!suspending && _suspended?.Activation.Generation == activation.Generation) _suspended = null;
    if (!suspending && _foreground?.Binding.Activation.Generation == activation.Generation) _foreground = null;
  }

  /// <summary>Discards an activity's pending data on destruction rather than transferring stale handles to a new owner.</summary>
  /// <param name="activity">The destroyed activity.</param>
  internal void Destroyed(Activity activity) {
    _pending.Discard(activity);
    if (_binding?.Activation.Owner?.NativeOwner == activity) _binding = null;
    if (_suspended?.Activation.Owner?.NativeOwner == activity) _suspended = null;
    if (_foreground?.Binding.Activation.Owner?.NativeOwner == activity) _foreground = null;
  }

  /// <summary>Captures accepted NFC actions once and either publishes live or replaces the activity-local pending slot.</summary>
  /// <param name="activity">The activity receiving initial Intent or OnNewIntent.</param>
  /// <param name="intent">The native intent; non-NFC/null intents are not NFC errors.</param>
  /// <param name="initial">True for Activity.Intent at creation; always requires launch opt-in.</param>
  /// <remarks>
  ///   Only the initial intent of the first activity created in the process is a cold entry; every other buffered
  ///   intent reached a running process and is warm. Entries rejected by launch filters are not buffered.
  ///   Precedence of active sessions: an intent arriving while a session is active goes only to that session, and one
  ///   carrying a dispatch token is never buffered, even while the session is suspended; only a tokenless
  ///   out-of-session intent can become an entry.
  /// </remarks>
  internal void Receive(Activity activity, Intent? intent, bool initial) {
    var cold = initial && Interlocked.Exchange(ref _activityCreated, 1) == 0;
    if (intent is null || !IsNfcEntryIntent(intent)) return;
    var active = FindActive(activity);
    var suspended = _suspended?.Activation.Owner?.NativeOwner == activity ? _suspended : null;
    if ((initial || (active is null && suspended is null)) && !launchEnabled) return;
    if (Read(activity, intent, initial, active, suspended) is not { } received) return;
    if (received.InFlight is { } inFlight) {
      _foreground = (inFlight, received.Entry);
    }
    else if (!initial && active is not null) {
      Publish(active, received.Entry);
    }
    else {
      BufferEntry(activity, received.Entry, received.Details, cold);
    }
  }

  /// <summary>Finds the live dispatch activation owned by a resumed activity.</summary>
  /// <param name="activity">The activity receiving the intent.</param>
  /// <returns>The current activation when the activity is its resumed owner; otherwise null.</returns>
  private NfcSessionActivation? FindActive(Activity activity) =>
    _binding is { Activation: var activation } && activation.Owner?.NativeOwner == activity
      && lifecycle.Current.Owner == activation.Owner ? activation : null;

  /// <summary>Claims an accepted NFC intent once and copies its entry, mapping malformed native input to an explicit failure.</summary>
  /// <param name="activity">The activity receiving the intent.</param>
  /// <param name="intent">The native NFC intent.</param>
  /// <param name="initial">True for Activity.Intent at creation.</param>
  /// <param name="active">The live dispatch activation of this activity, or null.</param>
  /// <param name="suspended">The suspended dispatch binding of this activity, or null.</param>
  /// <returns>The captured entry and its route, or null when the intent is dropped or was already consumed.</returns>
  private ReceivedIntent? Read(Activity activity, Intent intent, bool initial, NfcSessionActivation? active,
    DispatchBinding? suspended) {
    DispatchBinding? inFlight = null;
    try {
      if (!IsRoutable(intent.GetStringExtra(DispatchTokenExtra), initial, active, suspended, out inFlight)) return null;
      if (intent.GetBooleanExtra(ConsumedExtra, false)) return null;
      intent.PutExtra(ConsumedExtra, true);
      var entry = intent.Component?.Equals(activity.ComponentName) != true
        ? new PendingEntry(null, new(NfcErrorCode.Configuration, "android.intent.route.invalid"))
        : Capture(intent);
      // Only a buffered launch entry needs the delivered messages; live dispatch keeps its existing projection.
      return new(entry, inFlight, entry.Error is null && inFlight is null && (initial || active is null)
        ? CreateDetails(intent, entry.Snapshot!) : null);
    }
    catch (Exception error) when (error is global::Android.OS.BadParcelableException
      or Java.Lang.ClassCastException or Java.Lang.IllegalArgumentException) {
      return new(new(null, new(NfcErrorCode.InvalidData, "android.intent.parcel.invalid", error.GetType().FullName)),
        inFlight, null);
    }
    catch (Exception error) when (error is InvalidDataException or global::Android.Nfc.FormatException) {
      return new(new(null, new(NfcErrorCode.InvalidData, "android.intent.ndef.invalid", error.GetType().FullName)),
        inFlight, null);
    }
  }

  /// <summary>Routes a dispatch token to its own session and decides whether anyone may receive the intent.</summary>
  /// <param name="token">The dispatch token extra, or null for a tokenless intent.</param>
  /// <param name="initial">True for Activity.Intent at creation, which never carries live dispatch routing.</param>
  /// <param name="active">The live dispatch activation of the receiving activity, or null.</param>
  /// <param name="suspended">The suspended dispatch binding of the receiving activity, or null.</param>
  /// <param name="inFlight">The suspended binding the token routes to, or null.</param>
  /// <returns>False when the intent must be dropped.</returns>
  private bool IsRoutable(string? token, bool initial, NfcSessionActivation? active, DispatchBinding? suspended,
    out DispatchBinding? inFlight) {
    inFlight = null;
    if (!initial && token is not null) {
      if (suspended?.Token == token) inFlight = suspended;
      // A token marks the intent as dispatch routing: it reaches only its own live or suspended session and
      // is never a launch entry. A stale token, or the current token on an owner that is not the resumed one, is dropped.
      else if (_binding?.Token != token || active is null) return false;
    }
    return initial || active is not null || inFlight is not null || launchEnabled;
  }

  /// <summary>Copies the Android-only details of a buffered launch entry.</summary>
  /// <param name="intent">The route-validated NFC intent.</param>
  /// <param name="snapshot">The captured discovery snapshot.</param>
  /// <returns>The copied action, messages, identifier, technologies, data, type and component.</returns>
  /// <exception cref="InvalidDataException">A native message is missing required record fields.</exception>
  private static AndroidNfcLaunchDetails CreateDetails(Intent intent, NfcTagSnapshot snapshot) =>
    new(intent.Action!, GetMessages(intent), intent.GetByteArrayExtra(NfcAdapter.ExtraId), snapshot.Technologies,
      intent.DataString, intent.Type, intent.Component?.FlattenToString());

  /// <summary>Replaces the activity-local pending slot with a projected entry or its capture failure.</summary>
  /// <param name="activity">The activity owning the slot.</param>
  /// <param name="entry">The captured entry or explicit failure.</param>
  /// <param name="details">The copied launch details; non-null when the entry has no error.</param>
  /// <param name="cold">Whether this is the cold-start entry of the process.</param>
  private void BufferEntry(Activity activity, PendingEntry entry, AndroidNfcLaunchDetails? details, bool cold) {
    if (entry.Error is { } error) {
      _pending.Buffer(activity, NfcLaunchSlot.ForError(error));
      return;
    }
    var activationKind = cold ? NfcLaunchActivation.Cold : NfcLaunchActivation.Warm;
    _pending.Buffer(activity, NfcLaunchSlot.ForEntry(AndroidLaunchProjection.Project(details!, activationKind, _clock(),
      entry.Snapshot!, entry.Tag is not null), entry.Tag));
  }

  /// <summary>Validates dispatch ownership before consuming one buffered entry on the dispatcher.</summary>
  /// <param name="session">The subscribed session requesting entry.</param>
  /// <param name="context">The operation correlation used for the drain result.</param>
  /// <returns>A typed single-consumption result; no pending entry is a successful false value.</returns>
  /// <remarks>The pending slot is shared with <c>INfcLaunchEntryService</c>; whichever surface takes it first consumes it.</remarks>
  internal NfcResult<bool> Drain(INfcScanSession session, NfcOperationContext context) {
    if (!launchEnabled) return NfcResult<bool>.Failure(context,
      new(NfcErrorCode.Configuration, "android.intent.launch.notEnabled"));
    if (_binding is not { Activation: var activation } || activation.SessionId != session.Id
      || session.State != NfcSessionState.Active || activation.Owner != lifecycle.Current.Owner
      || activation.Owner?.NativeOwner is not Activity activity) {
      return NfcResult<bool>.Failure(context, new(NfcErrorCode.SessionEnded, "android.intent.dispatch.required"));
    }
    if (_pending.Take(activity) is not { } slot) return NfcResult<bool>.Success(context, false);
    if (slot.Error is { } error) return NfcResult<bool>.Failure(context, error);
    Publish(activation, new(slot.Entry!.Snapshot, null, slot.Native as Tag));
    return NfcResult<bool>.Success(context, true);
  }

  /// <summary>
  ///   Publishes the native tag retained with an entry already consumed through <c>INfcLaunchEntryService</c> into the
  ///   current dispatch session, without another tap. A retained handle is taken and published at most once.
  /// </summary>
  /// <param name="session">The active continuation session owning the dispatch activation.</param>
  /// <param name="entry">The consumed entry whose handle was retained.</param>
  /// <returns>True when the retained tag was published into the session's discovery path.</returns>
  /// <remarks>Must run on the dispatcher, like <see cref="Drain"/>; the coordinator still filters and generation-checks the tag.</remarks>
  internal bool PublishRetained(INfcScanSession session, NfcLaunchEntry entry) {
    if (_binding is not { Activation: var activation } || activation.SessionId != session.Id
      || session.State != NfcSessionState.Active || activation.Owner != lifecycle.Current.Owner
      || activation.Owner?.NativeOwner is not Activity || entry.Snapshot is null) return false;
    if (_pending.TryTakeRetained(entry.Id) is not Tag tag) return false;
    Publish(activation, new(entry.Snapshot, null, tag));
    return true;
  }

  /// <summary>Decides whether an intent is an NFC entry rather than an ordinary activity intent.</summary>
  /// <param name="intent">The received intent.</param>
  /// <returns>The <see cref="AndroidLaunchProjection.IsNfcEntry"/> decision; an unreadable extra bundle is not an entry.</returns>
  private static bool IsNfcEntryIntent(Intent intent) => AndroidLaunchProjection.IsNfcEntry(intent.Action, () => {
    try {
      return intent.HasExtra(NfcAdapter.ExtraTag);
    }
    catch (global::Android.OS.BadParcelableException) {
      return false;
    }
  });

  /// <summary>Copies every message of <c>EXTRA_NDEF_MESSAGES</c>, using the typed extraction path on API 33+.</summary>
  /// <param name="intent">The route-validated NFC intent.</param>
  /// <returns>The copied messages in delivery order, empty when the intent carried none.</returns>
  /// <exception cref="InvalidDataException">A native message is missing required record fields.</exception>
  private static ImmutableArray<NfcNdefMessage> GetMessages(Intent intent) {
    IEnumerable<object?>? parcelables;
    if (OperatingSystem.IsAndroidVersionAtLeast(33)) {
      using var type = Java.Lang.Class.FromType(typeof(NdefMessage));
      parcelables = intent.GetParcelableArrayExtra(NfcAdapter.ExtraNdefMessages, type);
    }
    else {
#pragma warning disable CS0618 // The untyped binding is required only on API 26-32.
      parcelables = intent.GetParcelableArrayExtra(NfcAdapter.ExtraNdefMessages);
#pragma warning restore CS0618
    }
    return parcelables is null ? []
      : [.. parcelables.OfType<NdefMessage>().Select(Platforms.Android.AndroidReaderCallback.CopyMessage)];
  }

  /// <summary>Projects one copied entry or explicitly invalidates live dispatch on malformed native input.</summary>
  /// <param name="activation">The generation checked again by the common coordinator.</param>
  /// <param name="entry">The captured snapshot or explicit input failure.</param>
  private static void Publish(NfcSessionActivation activation, PendingEntry entry) {
    if (entry.Error is { } error) activation.Invalidate(NfcInvalidationReason.SystemEnded, error);
    else Platforms.Android.AndroidNfcTag.Publish(activation, entry.Tag!, entry.Snapshot!);
  }

  /// <summary>Extracts the actual native tag with an API 33 typed path and copies its discovery metadata.</summary>
  /// <param name="intent">The route-validated NFC intent, regardless of which NFC action delivered it.</param>
  /// <returns>A copied snapshot or explicit missing/malformed native-data failure, never an empty invented tag.</returns>
  private static PendingEntry Capture(Intent intent) {
    try {
      var tag = GetTag(intent);
      return tag is null
        ? new(null, new(NfcErrorCode.InvalidData, "android.intent.tag.missing"))
        : new(Platforms.Android.AndroidReaderCallback.Capture(tag, true), null, tag);
    }
    catch (Exception error) when (error is InvalidDataException or Java.IO.IOException
      or Java.Lang.SecurityException or Java.Lang.IllegalStateException or global::Android.Nfc.FormatException) {
      return new(null, new(ClassifySnapshotFailure(error), "android.intent.snapshot.failed", error.GetType().FullName));
    }
  }

  /// <summary>Maps a documented snapshot failure to its portable category.</summary>
  /// <param name="error">The native or data-format failure raised while copying the tag.</param>
  /// <returns>Configuration for a denied NFC service call, InvalidData for malformed data, and IoFailure otherwise.</returns>
  private static NfcErrorCode ClassifySnapshotFailure(Exception error) => error switch {
    Java.Lang.SecurityException => NfcErrorCode.Configuration,
    InvalidDataException or global::Android.Nfc.FormatException => NfcErrorCode.InvalidData,
    _ => NfcErrorCode.IoFailure
  };

  /// <summary>Uses typed parcelable extraction only on supported Android versions.</summary>
  /// <param name="intent">The received NFC intent.</param>
  /// <returns>The tag extra, or null for a missing/wrongly typed tag.</returns>
  internal static Tag? GetTag(Intent intent) {
    if (OperatingSystem.IsAndroidVersionAtLeast(33)) {
      using var type = Java.Lang.Class.FromType(typeof(Tag));
      return intent.GetParcelableExtra(NfcAdapter.ExtraTag, type) as Tag;
    }
#pragma warning disable CS0618 // The untyped binding is required only on API 26-32.
    return intent.GetParcelableExtra(NfcAdapter.ExtraTag) as Tag;
#pragma warning restore CS0618
  }

  /// <summary>Retains copied data and the exact unconnected native discovery, never an Intent or a durable RF connection.</summary>
  /// <param name="Snapshot">The normalized immutable discovery snapshot, or null on failure.</param>
  /// <param name="Error">An explicit input failure, or null after valid capture.</param>
  /// <param name="Tag">The unconnected native handle, bounded by the activity-local inbox and explicit delivery.</param>
  private sealed record PendingEntry(NfcTagSnapshot? Snapshot, NfcError? Error, Tag? Tag = null);

  /// <summary>Carries one claimed intent's entry together with its delivery route.</summary>
  /// <param name="Entry">The captured snapshot or explicit input failure.</param>
  /// <param name="InFlight">The suspended binding the dispatch token routes to, or null.</param>
  /// <param name="Details">The copied launch details for a buffered valid entry, or null.</param>
  private sealed record ReceivedIntent(PendingEntry Entry, DispatchBinding? InFlight, AndroidNfcLaunchDetails? Details);

  /// <summary>Correlates native dispatch routing across a temporary Android pause, without reviving a tag handle.</summary>
  /// <param name="Activation">The exact session, owner and effective configuration that issued the token.</param>
  /// <param name="Token">The per-activation pending-intent marker; it is not an authentication credential.</param>
  private sealed record DispatchBinding(NfcSessionActivation Activation, string Token);
}
