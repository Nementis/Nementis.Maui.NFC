using System.Runtime.CompilerServices;

namespace Nementis.Maui.NFC.Platforms.iOS;

/// <summary>Plain data copied from one native background tag reading activity, without retaining native objects.</summary>
/// <param name="Identity">The native activity instance, used only by reference to ignore a repeated callback for it.</param>
/// <param name="ActivityType">The activity's <c>activityType</c>, or null when absent.</param>
/// <param name="Ndef">The copied <c>ndefMessagePayload</c>, or null when the activity carries no NDEF record.</param>
/// <param name="WebpageUrl">The activity's <c>webpageURL</c>, or null when absent.</param>
internal sealed record IosLaunchActivity(object Identity, string? ActivityType, NfcNdefMessage? Ndef, string? WebpageUrl);

/// <summary>What the inbox did with one native activity.</summary>
internal enum IosLaunchOutcome {
  /// <summary>The activity is a background tag reading and became the owner's pending entry.</summary>
  Captured,
  /// <summary>The same native activity instance was already handled; the original decision is kept.</summary>
  Duplicate,
  /// <summary>
  ///   The activity is not a background tag reading (another activity type, or no NDEF record whose TNF is not
  ///   <c>empty</c>, as for a universal link opened from Safari or Messages) and was left to the host.
  /// </summary>
  Ignored,
  /// <summary>
  ///   The activity is a background tag reading but the launch filters rejected it, so nothing was buffered and the
  ///   activity was left to the host.
  /// </summary>
  Rejected
}

/// <summary>
///   Reports one inbox decision for diagnostics. It never carries a payload, URI, tag identifier or native object,
///   so a host may log it as is.
/// </summary>
/// <param name="Outcome">The decision taken.</param>
/// <param name="Activation">The cold/warm classification used for this delivery.</param>
/// <param name="EntryId">The <see cref="NfcLaunchEntry.Id"/> of the captured or rejected entry, or null otherwise.</param>
/// <param name="RecordCount">The number of copied NDEF records, including <c>empty</c> ones; zero when none was copied.</param>
internal sealed record IosLaunchObservation(
  IosLaunchOutcome Outcome, NfcLaunchActivation Activation, Guid? EntryId, int RecordCount);

/// <summary>
///   Captures iOS background tag reading activities before dependency injection resolves any service.
///   It keeps one latest copied entry per owner (application or scene) in the shared <see cref="NfcLaunchEntryBuffer"/>,
///   never starts a session, performs RF I/O, shows UI or resolves services, and holds owners and activities weakly.
/// </summary>
/// <remarks>
///   Only an activity whose type is <see cref="BrowsingWebActivityType"/> and whose payload holds at least one record
///   with a TNF other than <c>empty</c> is a background tag reading. iOS reports a payload with a single
///   <c>empty</c> record for ordinary universal-link activations, so those remain the host's own deep links.
///   An accepted entry is still untrusted input: the universal link proves ownership of the URL domain, not the
///   authenticity of the tag.
/// </remarks>
/// <param name="clock">The capture clock, or null for the system clock.</param>
/// <param name="buffer">The buffer shared with <see cref="NfcLaunchEntryService"/>, or null for a private one.</param>
internal sealed class IosLaunchInbox(Func<DateTimeOffset>? clock = null, NfcLaunchEntryBuffer? buffer = null) {
  /// <summary>The value of the native <c>NSUserActivityTypeBrowsingWeb</c> constant used by background tag reading.</summary>
  internal const string BrowsingWebActivityType = "NSUserActivityTypeBrowsingWeb";

  private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow);
  /// <summary>Associates the latest copied entry with its owner without extending the owner's lifetime.</summary>
  private readonly NfcLaunchEntryBuffer _pending = buffer ?? new();
  /// <summary>
  ///   Remembers native activities already handled as background tag readings and whether their entry was accepted,
  ///   so a repeated callback cannot create a second entry and returns the original decision.
  /// </summary>
  private readonly ConditionalWeakTable<object, StrongBox<bool>> _captured = new();
  /// <summary>
  ///   The background tag reading captured from the launch options and its decision, until the application delegate's
  ///   next continuation. iOS passes a different <c>NSUserActivity</c> instance for that same delivery to
  ///   <c>ContinueUserActivity</c> in hosts without scenes, so the identity check alone cannot recognize it.
  /// </summary>
  private (IosLaunchActivity Activity, StrongBox<bool> Decision, DateTimeOffset CapturedAt)? _launch;
  private int _scenes;

  /// <summary>How long after the launch capture a continuation with the same content is the same delivery.</summary>
  internal static readonly TimeSpan LaunchContinuationWindow = TimeSpan.FromSeconds(30);

  /// <summary>Captures the activity found in the launch options as a cold entry.</summary>
  /// <param name="application">The application owner.</param>
  /// <param name="activity">The copied activity, or null when the launch carried none.</param>
  /// <returns>
  ///   True only when the activity is an accepted NFC entry, so the host must not treat it as its own deep link;
  ///   false for other activities and for entries rejected by the launch filters, which stay with the host.
  /// </returns>
  internal bool CaptureLaunch(object application, IosLaunchActivity? activity) {
    var accepted = Capture(application, activity, NfcLaunchActivation.Cold);
    if (activity is not null && _captured.TryGetValue(activity.Identity, out var decision)) {
      _launch = (activity, decision, _clock());
    }
    return accepted;
  }

  /// <summary>
  ///   Captures an application-delegate continuation as a warm entry unless it was already captured at launch: either
  ///   the same native instance, or the first continuation after launch carrying the same content within
  ///   <see cref="LaunchContinuationWindow"/>, which iOS delivers as a new instance for the same tap.
  /// </summary>
  /// <param name="application">The application owner.</param>
  /// <param name="activity">The copied activity.</param>
  /// <returns>True only when the activity is an accepted NFC entry.</returns>
  internal bool CaptureContinue(object application, IosLaunchActivity? activity) {
    var launch = _launch;
    _launch = null;
    if (activity is not null && launch is { } previous && IsBackgroundTagReading(activity)
        && _clock() - previous.CapturedAt <= LaunchContinuationWindow && SameContent(previous.Activity, activity)) {
      _captured.AddOrUpdate(activity.Identity, previous.Decision);
      Observed?.Invoke(new(IosLaunchOutcome.Duplicate, NfcLaunchActivation.Warm, null, activity.Ndef?.Records.Length ?? 0));
      return previous.Decision.Value;
    }
    return Capture(application, activity, NfcLaunchActivation.Warm);
  }

  private static bool SameContent(IosLaunchActivity first, IosLaunchActivity second) =>
    string.Equals(first.ActivityType, second.ActivityType, StringComparison.Ordinal)
    && string.Equals(first.WebpageUrl, second.WebpageUrl, StringComparison.Ordinal)
    && (first.Ndef, second.Ndef) switch {
      (null, null) => true,
      ( { } a, { } b) => NfcNdefSerializer.Serialize(a).AsSpan().SequenceEqual(NfcNdefSerializer.Serialize(b)),
      _ => false
    };

  /// <summary>Captures the activities of a scene's connection options; the first scene of the process is cold.</summary>
  /// <param name="scene">The connecting scene owner.</param>
  /// <param name="activities">The copied activities of the connection options.</param>
  /// <returns>True when at least one activity is an accepted NFC entry.</returns>
  internal bool CaptureSceneConnect(object scene, IEnumerable<IosLaunchActivity> activities) {
    var activation = Interlocked.Increment(ref _scenes) == 1 ? NfcLaunchActivation.Cold : NfcLaunchActivation.Warm;
    var accepted = false;
    foreach (var activity in activities) accepted |= Capture(scene, activity, activation);
    return accepted;
  }

  /// <summary>Captures a scene continuation as a warm entry.</summary>
  /// <param name="scene">The scene owner.</param>
  /// <param name="activity">The copied activity.</param>
  /// <returns>True only when the activity is an accepted NFC entry.</returns>
  internal bool CaptureSceneContinue(object scene, IosLaunchActivity? activity) =>
    Capture(scene, activity, NfcLaunchActivation.Warm);

  /// <summary>Consumes the owner's latest pending entry exactly once.</summary>
  /// <param name="owner">The application or scene owner.</param>
  /// <returns>The entry, or null when none is pending.</returns>
  internal NfcLaunchEntry? TakePending(object owner) => _pending.Take(owner)?.Entry;

  /// <summary>Discards an owner's pending entry when the owner is destroyed.</summary>
  /// <param name="owner">The destroyed owner.</param>
  internal void Destroyed(object owner) => _pending.Discard(owner);

  /// <summary>Raised after every non-null activity decision, so a host can diagnose delivery without the later public service.</summary>
  internal event Action<IosLaunchObservation>? Observed;

  /// <summary>Applies the acceptance rule for iOS background tag reading activities.</summary>
  /// <param name="activity">The copied activity.</param>
  /// <returns>
  ///   True only for a <see cref="BrowsingWebActivityType"/> activity whose payload holds at least one record with a TNF
  ///   other than <see cref="NfcNdefTypeNameFormat.Empty"/>.
  /// </returns>
  internal static bool IsBackgroundTagReading(IosLaunchActivity activity) =>
    string.Equals(activity.ActivityType, BrowsingWebActivityType, StringComparison.Ordinal)
    && activity.Ndef is { } ndef && ndef.Records.Any(record => record.TypeNameFormat != NfcNdefTypeNameFormat.Empty);

  /// <summary>
  ///   Predicts, without capturing, observing or buffering, the value a capture of the activity would return.
  ///   It lets a callback that cannot capture inline answer the native delegate immediately.
  /// </summary>
  /// <param name="activity">The copied activity, or null.</param>
  /// <returns>True when the activity is a background tag reading whose entry is (or was) accepted by the launch filters.</returns>
  internal bool Admits(IosLaunchActivity? activity) {
    if (activity is null || !IsBackgroundTagReading(activity)) return false;
    return _captured.TryGetValue(activity.Identity, out var accepted)
      ? accepted.Value
      : _pending.Accept(NfcLaunchEntry.FromIos(NfcLaunchActivation.Warm, _clock(), activity.Ndef, activity.WebpageUrl));
  }

  private bool Capture(object owner, IosLaunchActivity? activity, NfcLaunchActivation activation) {
    if (activity is null) return false;
    var records = activity.Ndef?.Records.Length ?? 0;
    // Safari, Messages and other ordinary universal-link activations are not NFC entries and stay with the host.
    if (!IsBackgroundTagReading(activity)) {
      Observed?.Invoke(new(IosLaunchOutcome.Ignored, activation, null, records));
      return false;
    }
    if (_captured.TryGetValue(activity.Identity, out var previous)) {
      Observed?.Invoke(new(IosLaunchOutcome.Duplicate, activation, null, records));
      return previous.Value;
    }
    var decision = new StrongBox<bool>();
    _captured.Add(activity.Identity, decision);
    var entry = NfcLaunchEntry.FromIos(activation, _clock(), activity.Ndef, activity.WebpageUrl);
    decision.Value = _pending.Buffer(owner, NfcLaunchSlot.ForEntry(entry));
    Observed?.Invoke(new(decision.Value ? IosLaunchOutcome.Captured : IosLaunchOutcome.Rejected,
      activation, entry.Id, records));
    // A filter-rejected reading is not one of the application's NFC entries, so the host keeps it as a deep link.
    return decision.Value;
  }
}
