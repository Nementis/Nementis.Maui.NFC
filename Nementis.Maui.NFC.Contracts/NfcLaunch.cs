using System.Collections.Immutable;

namespace Nementis.Maui.NFC;

/// <summary>Identifies the operating-system mechanism that delivered a launch entry.</summary>
public enum NfcLaunchSource {
  /// <summary>Android delivered an <c>ACTION_NDEF_DISCOVERED</c> intent.</summary>
  AndroidNdefDiscovered,
  /// <summary>Android delivered an <c>ACTION_TECH_DISCOVERED</c> intent.</summary>
  AndroidTechDiscovered,
  /// <summary>Android delivered an <c>ACTION_TAG_DISCOVERED</c> intent.</summary>
  AndroidTagDiscovered,
  /// <summary>Android delivered an <c>ACTION_VIEW</c> intent that carries a native tag.</summary>
  AndroidViewWithTag,
  /// <summary>iOS delivered a background tag reading as an <c>NSUserActivity</c>.</summary>
  IosBackgroundTagReading
}

/// <summary>Identifies whether a launch entry started the process or reached one that was already running.</summary>
public enum NfcLaunchActivation {
  /// <summary>The tag read launched the process.</summary>
  Cold,
  /// <summary>The process was already running, in the foreground or in the background.</summary>
  Warm
}

/// <summary>
///   Declares, once and in shared code, that tag entries delivered by the operating system are captured on both platforms.
///   Setting <c>NfcIntegrationOptions.LaunchEntry</c> to an instance of this type is the portable opt-in; capture starts
///   before dependency injection resolves any service and never starts a session, performs RF I/O or shows UI.
/// </summary>
public sealed record NfcLaunchEntryOptions {
  /// <summary>
  ///   Gets URI filters matched against <see cref="NfcLaunchEntry.PrimaryUri"/>. Scheme and host matching are
  ///   case-insensitive; <see cref="NfcLaunchUriFilter.PathPrefix"/> matches exact segment boundaries.
  /// </summary>
  public ImmutableArray<NfcLaunchUriFilter> UriFilters { get; init; } = [];

  /// <summary>Gets MIME filters matched against any MIME record in the delivered NDEF message.</summary>
  public ImmutableArray<string> MimeTypes { get; init; } = [];

  /// <summary>
  ///   Gets whether entries without NDEF data are accepted when filters are present. Defaults to <c>false</c>.
  /// </summary>
  public bool AcceptUnfiltered { get; init; }
}

/// <summary>
///   Describes one URI filter used by <see cref="NfcLaunchEntryOptions.UriFilters"/>:
///   scheme and host are mandatory, and <paramref name="PathPrefix"/> is optional.
/// </summary>
/// <param name="Scheme">The URI scheme without a trailing colon.</param>
/// <param name="Host">The URI host.</param>
/// <param name="PathPrefix">An optional absolute path prefix starting with <c>/</c>.</param>
public sealed record NfcLaunchUriFilter(string Scheme, string Host, string? PathPrefix);

/// <summary>
///   Carries the data that both platforms can supply for a tag read delivered to the application by the operating
///   system outside an active scan session. Native objects (<c>Intent</c>, <c>Tag</c>, <c>NSUserActivity</c>) are never exposed.
/// </summary>
/// <remarks>
///   <para>
///     An entry is <b>untrusted input</b>. A tag can be cloned or forged, an exported Android activity can receive crafted
///     intents, and an iOS universal link proves ownership of the URL domain, not the authenticity of the tag. The library
///     therefore exposes no "verified" or "trusted" flag: the platform acceptance checks only establish that the operating
///     system delivered a tag read, never that its content is genuine.
///   </para>
///   <para>
///     Validate the content before acting on it. For sensitive actions, validate the request on a server or require signed
///     payloads (for example the NFC Forum Signature RTD) instead of trusting the URI, payload or tag identifier.
///     Do not log the payload, <see cref="PrimaryUri"/> or the snapshot identifier; <c>ToString()</c> redacts them.
///   </para>
/// </remarks>
/// <param name="Id">The identity of this native delivery; each delivery receives a new value.</param>
/// <param name="Source">The mechanism that delivered the entry.</param>
/// <param name="Activation">Whether the entry launched the process or reached a running one.</param>
/// <param name="ReceivedAt">The instant the entry was captured.</param>
/// <param name="Ndef">
///   The delivered NDEF message with <see cref="NfcDataProvenance.Cached"/> provenance,
///   or <see cref="NfcDataProvenance.NoData"/> when the delivery carried none.
/// </param>
/// <param name="PrimaryUri">The decoded primary URI, or null when absent or malformed.</param>
/// <param name="Snapshot">
///   The copied tag snapshot with identifier and technologies. It is non-null only on Android, so shared code can detect
///   Android-only data with <c>Snapshot is not null</c> without checking the platform.
/// </param>
/// <param name="CanContinueWithTag">
///   Whether the native tag handle is still retained so the application can continue with the tag.
///   Always false on iOS.
/// </param>
public sealed record NfcLaunchEntry(
  Guid Id, NfcLaunchSource Source, NfcLaunchActivation Activation, DateTimeOffset ReceivedAt,
  NfcNdefData Ndef, string? PrimaryUri, NfcTagSnapshot? Snapshot, bool CanContinueWithTag) {

  /// <summary>Projects data copied from an Android NFC intent into a launch entry.</summary>
  /// <param name="source">One of the Android sources.</param>
  /// <param name="activation">Whether the intent launched the process.</param>
  /// <param name="receivedAt">The capture instant.</param>
  /// <param name="firstMessage">The first message of <c>EXTRA_NDEF_MESSAGES</c>, or null when the intent carried none.</param>
  /// <param name="snapshot">The copied tag snapshot with identifier and technologies.</param>
  /// <param name="tagHandleRetained">Whether the native tag handle is still retained.</param>
  /// <param name="id">An optional delivery identity; a new value is generated when omitted.</param>
  /// <returns>The entry whose <see cref="PrimaryUri"/> is the first URI record of the message, or null.</returns>
  /// <exception cref="ArgumentNullException">The <paramref name="snapshot"/> is null.</exception>
  /// <exception cref="ArgumentOutOfRangeException">The <paramref name="source"/> or
  ///   <paramref name="activation"/> is not defined, or the source is not an Android source.</exception>
  public static NfcLaunchEntry FromAndroid(
    NfcLaunchSource source, NfcLaunchActivation activation, DateTimeOffset receivedAt, NfcNdefMessage? firstMessage,
    NfcTagSnapshot snapshot, bool tagHandleRetained, Guid? id = null) {
    ArgumentNullException.ThrowIfNull(snapshot);
    if (source is NfcLaunchSource.IosBackgroundTagReading || !Enum.IsDefined(source)) {
      throw new ArgumentOutOfRangeException(nameof(source), source, "Use an Android launch source.");
    }
    ValidateActivation(activation);
    return new(id ?? Guid.NewGuid(), source, activation, receivedAt, CreateNdef(firstMessage),
      DecodeFirstUri(firstMessage), snapshot, tagHandleRetained);
  }

  /// <summary>Projects data copied from an iOS background tag reading <c>NSUserActivity</c> into a launch entry.</summary>
  /// <param name="activation">Whether the activity launched the process.</param>
  /// <param name="receivedAt">The capture instant.</param>
  /// <param name="ndefMessagePayload">The activity's <c>ndefMessagePayload</c>, or null when absent.</param>
  /// <param name="webpageUrl">The activity's <c>webpageURL</c>, or null when absent.</param>
  /// <param name="id">An optional delivery identity; a new value is generated when omitted.</param>
  /// <returns>The entry with a null snapshot whose <see cref="PrimaryUri"/> is <paramref name="webpageUrl"/>.</returns>
  /// <exception cref="ArgumentOutOfRangeException">The <paramref name="activation"/> is not defined.</exception>
  public static NfcLaunchEntry FromIos(
    NfcLaunchActivation activation, DateTimeOffset receivedAt, NfcNdefMessage? ndefMessagePayload,
    string? webpageUrl, Guid? id = null) {
    ValidateActivation(activation);
    return new(id ?? Guid.NewGuid(), NfcLaunchSource.IosBackgroundTagReading, activation, receivedAt,
      CreateNdef(ndefMessagePayload), string.IsNullOrEmpty(webpageUrl) ? null : webpageUrl, null, false);
  }

  private static void ValidateActivation(NfcLaunchActivation activation) {
    if (!Enum.IsDefined(activation)) throw new ArgumentOutOfRangeException(nameof(activation), activation, null);
  }

  private static NfcNdefData CreateNdef(NfcNdefMessage? message) =>
    new(message is null ? NfcDataProvenance.NoData : NfcDataProvenance.Cached, message);

  // Only the first well-known URI record counts; a malformed one yields null instead of falling through to a later record.
  private static string? DecodeFirstUri(NfcNdefMessage? message) {
    var record = message?.Records.FirstOrDefault(IsUriRecord);
    if (record is null) return null;
    var decoded = NfcNdefRtd.DecodeUriRecord(record);
    return decoded.IsSuccess ? decoded.Value : null;
  }

  private static bool IsUriRecord(NfcNdefRecord record) =>
    record.TypeNameFormat == NfcNdefTypeNameFormat.WellKnown && record.Type is [0x55];

  // Diagnostics never print the payload, URI or tag identifier; only their presence is shown.
  private bool PrintMembers(System.Text.StringBuilder builder) {
    builder.Append("Id = ").Append(Id)
      .Append(", Source = ").Append(Source)
      .Append(", Activation = ").Append(Activation)
      .Append(", ReceivedAt = ").Append(ReceivedAt.ToString("O", System.Globalization.CultureInfo.InvariantCulture))
      .Append(", Ndef = ").Append(Ndef?.Provenance)
      .Append(", RecordCount = ").Append(Ndef?.Message?.Records.Length ?? 0)
      .Append(", PrimaryUri = ").Append(PrimaryUri is null ? "null" : "<redacted>")
      .Append(", Snapshot = ").Append(Snapshot is null ? "null" : "<redacted>")
      .Append(", CanContinueWithTag = ").Append(CanContinueWithTag);
    return true;
  }
}

/// <summary>Selects how <see cref="INfcLaunchEntryService.ContinueWithTagAsync"/> recognizes the tag that delivered an entry.</summary>
public enum NfcLaunchTagMatch {
  /// <summary>
  ///   The tag's live NDEF message must equal the delivered message record by record (type name format, type,
  ///   identifier and payload). This is the default.
  /// </summary>
  SameMessage,
  /// <summary>The first URI record of the tag's live NDEF message must equal <see cref="NfcLaunchEntry.PrimaryUri"/>.</summary>
  SamePrimaryUri,
  /// <summary>Any tag discovered by the continuation session is accepted without inspecting its content.</summary>
  Any
}

/// <summary>Configures <see cref="INfcLaunchEntryService.ContinueWithTagAsync"/>.</summary>
/// <remarks>
///   Platform targets may derive options with platform-only criteria (for example
///   <c>AndroidNfcLaunchContinuationOptions.SameIdentifier</c>) without adding native types here.
/// </remarks>
public record NfcLaunchContinuationOptions {
  /// <summary>The library's English default for <see cref="MismatchMessage"/>.</summary>
  public const string DefaultMismatchMessage = "This is not the expected tag. Try the same tag again.";

  /// <summary>Gets the default wait for a matching tag: 30 seconds.</summary>
  public static TimeSpan DefaultTimeout { get; } = TimeSpan.FromSeconds(30);

  /// <summary>Gets how the continuation recognizes the tag that delivered the
  ///   entry; the default is <see cref="NfcLaunchTagMatch.SameMessage"/>.</summary>
  public NfcLaunchTagMatch Match { get; init; } = NfcLaunchTagMatch.SameMessage;

  /// <summary>
  ///   Gets the user-facing texts of the continuation session. iOS shows them on the system sheet; Android has no system
  ///   sheet and exposes them through the session's effective options for the host to render. Null keeps the defaults.
  /// </summary>
  public NfcScanPrompt? Prompt { get; init; }

  /// <summary>
  ///   Gets how long the continuation waits for a matching tag, including session startup. It must be positive or
  ///   <see cref="System.Threading.Timeout.InfiniteTimeSpan"/>; the default is <see cref="DefaultTimeout"/>.
  /// </summary>
  public TimeSpan Timeout { get; init; } = DefaultTimeout;

  /// <summary>
  ///   Gets the text shown, while discovery continues, after a tag that does not match the entry was rejected. Null uses
  ///   <see cref="DefaultMismatchMessage"/>; the text remains the application's responsibility to localize.
  /// </summary>
  public string? MismatchMessage { get; init; }
}

/// <summary>
///   Owns the scan session started by <see cref="INfcLaunchEntryService.ContinueWithTagAsync"/> and the matched tag.
///   Disposing it stops the session and invalidates the tag.
/// </summary>
public interface INfcLaunchContinuation : IAsyncDisposable {
  /// <summary>Gets the active continuation session; it implements <see cref="INfcPromptSession"/> for library sessions.</summary>
  INfcScanSession Session { get; }

  /// <summary>Gets the live tag lifetime matched against the entry; its validity is bounded by <see cref="Session"/>.</summary>
  INfcTag Tag { get; }
}

/// <summary>
///   Delivers the tag entry that the operating system handed to the application outside an active scan session
///   (an Android launch or new NFC intent, an iOS background tag reading activity) to shared code. It is registered on
///   every target, never requires or starts a scan session, and performs no RF I/O.
/// </summary>
/// <remarks>
///   The service keeps one latest pending entry per owner (Android activity, iOS application or scene); a newer entry
///   replaces an older unconsumed one, and destroying the owner discards it. On Android the same buffer is drained by
///   <c>AndroidNfcIntentDelivery</c>, so an entry is consumed exactly once by whichever surface takes it first.
///   Entries are untrusted input (see <see cref="NfcLaunchEntry"/>): hosts must validate them before acting, should
///   validate sensitive actions on a server or require signed payloads, and must not log their payload, URI or identifier.
///   On Android only intents addressed to the owning activity that carry a valid <c>EXTRA_TAG</c> become entries; on iOS
///   only background tag reading activities do, so ordinary universal links opened from Safari or Messages stay with the host.
///   Host configuration (Associated Domains, intent filters, verification files), the tag layout, the diagnostics
///   reference and troubleshooting are described in the
///   <see href="https://github.com/Nementis/Nementis.Maui.NFC/blob/main/Documentation/how-to/Launch-From-Tag.md">
///   launch-from-tag guide</see>.
/// </remarks>
public interface INfcLaunchEntryService {
  /// <summary>
  ///   Gets the <see cref="NfcFeature.LaunchEntry"/> capability: <see cref="NfcImplementationSupport.Native"/> on Android
  ///   and iOS (with <see cref="NfcAvailability.ConfigurationMissing"/> when the host did not opt in through
  ///   <c>NfcIntegrationOptions.LaunchEntry</c>), and <see cref="NfcImplementationSupport.NotImplemented"/> elsewhere.
  /// </summary>
  NfcFeatureCapability Capability { get; }

  /// <summary>
  ///   Occurs on the configured event dispatcher whenever a new entry or captured input error is buffered, including
  ///   warm entries delivered to a running process. It carries no data: call <see cref="TakePendingAsync"/> to consume it,
  ///   so subscription order can never cause double delivery. Entries buffered before subscription raise no event.
  /// </summary>
  event EventHandler? EntryAvailable;

  /// <summary>
  ///   Consumes the pending entry exactly once, preferring the currently resumed owner and otherwise the most recently
  ///   buffered owner.
  /// </summary>
  /// <param name="cancellationToken">Cancels before consumption; a cancelled request leaves the pending entry intact.</param>
  /// <returns>
  ///   A successful result with the entry, or a successful null value when nothing is pending. A captured input error is
  ///   returned once as a failure and then cleared. Without opt-in the result fails with
  ///   <see cref="NfcErrorCode.Configuration"/> (<c>launch.notEnabled</c>); on targets without an implementation it fails
  ///   with <see cref="NfcErrorCode.Unsupported"/> (<c>launch.notImplemented</c>).
  /// </returns>
  Task<NfcResult<NfcLaunchEntry?>> TakePendingAsync(CancellationToken cancellationToken = default);

  /// <summary>
  ///   Starts an owned scan session to continue working with the tag that delivered <paramref name="entry"/>, and
  ///   completes when a tag matching the entry under <see cref="NfcLaunchContinuationOptions.Match"/> is discovered.
  /// </summary>
  /// <remarks>
  ///   <para>
  ///     On Android, when <see cref="NfcLaunchEntry.CanContinueWithTag"/> is true and the entry was taken through
  ///     <see cref="TakePendingAsync"/>, the retained native tag is published into the new session without another tap;
  ///     its live NDEF message is still checked against the entry. When the handle was already used, was not retained or
  ///     the tag has left the field, the session falls back to waiting for a matching tag. The Android session uses
  ///     foreground dispatch, so the prompt is host-rendered: show <see cref="NfcEffectiveScanOptions.Prompt"/> and
  ///     <see cref="INfcPromptSession.PromptUpdated"/>.
  ///   </para>
  ///   <para>
  ///     iOS never retains a tag from background tag reading: the user taps again on the system sheet, as reported by
  ///     the <c>ios.launch.continuation.requiresRetap</c> capability diagnostic. A non-matching tag is rejected, the
  ///     prompt changes to <see cref="NfcLaunchContinuationOptions.MismatchMessage"/> and discovery continues. A tag
  ///     that could not be read is also rejected, with the scanning text; when it left the field during the read, Core
  ///     NFC ends the session and the result reports that tag loss.
  ///   </para>
  ///   <para>
  ///     A match recognizes the same content, not an authentic tag: entries are untrusted input and a tag identifier is
  ///     never an authentication factor. Only one session can be active; another active session produces
  ///     <see cref="NfcErrorCode.Busy"/>.
  ///   </para>
  /// </remarks>
  /// <param name="entry">The entry previously returned by <see cref="TakePendingAsync"/>.</param>
  /// <param name="options">The match criteria, prompt texts and timeout.</param>
  /// <param name="cancellationToken">Cancels startup or the wait; the session is then stopped.</param>
  /// <returns>
  ///   The owned continuation, which the caller must dispose, or a typed failure: <see cref="NfcErrorCode.InvalidData"/>
  ///   when the entry lacks the data required by the match, <see cref="NfcErrorCode.Timeout"/>
  ///   (<c>launch.continuation.timeout</c>), <see cref="NfcErrorCode.Cancelled"/>, <see cref="NfcErrorCode.Busy"/>,
  ///   a session-ending failure, or the same configuration failures as <see cref="TakePendingAsync"/>.
  /// </returns>
  /// <exception cref="ArgumentNullException">The <paramref name="entry"/> or <paramref name="options"/> is null.</exception>
  /// <exception cref="ArgumentOutOfRangeException">
  ///   The match is not defined, or the timeout is neither <see cref="Timeout.InfiniteTimeSpan"/> nor positive and at most
  ///   <see cref="uint.MaxValue"/> − 1 milliseconds.
  /// </exception>
  /// <exception cref="ArgumentException">The mismatch message is empty or whitespace.</exception>
  Task<NfcResult<INfcLaunchContinuation>> ContinueWithTagAsync(
    NfcLaunchEntry entry, NfcLaunchContinuationOptions options, CancellationToken cancellationToken = default);
}
