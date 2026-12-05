using System.Collections.Immutable;

namespace Nementis.Maui.NFC;

/// <summary>Specifies discovery intent without restricting the operation views available on a discovered tag.</summary>
public enum NfcDiscoveryMode {
  /// <summary>Discovers tags for NDEF workflows and applies the configured non-NDEF policy.</summary>
  Ndef,
  /// <summary>Discovers tags without requiring an NDEF message.</summary>
  Tag,
  /// <summary>Discovers tags matching the requested protocol criteria.</summary>
  Technology
}

/// <summary>Specifies how an NDEF-oriented scan handles a tag that does not support NDEF.</summary>
public enum NfcNonNdefPolicy {
  /// <summary>Does not publish discovery for tags identified as incompatible with the NDEF scan.</summary>
  Ignore,
  /// <summary>Publishes the incompatible tag so that the application can explain its limitations.</summary>
  NotifyIncompatible
}

/// <summary>Identifies a portable protocol family for discovery matching and tag metadata.</summary>
public enum NfcProtocol {
  /// <summary>NFC Data Exchange Format message access.</summary>
  Ndef,
  /// <summary>ISO 7816 APDU command and response access.</summary>
  Iso7816,
  /// <summary>ISO 15693 vicinity-card operations.</summary>
  Iso15693,
  /// <summary>Supported FeliCa command operations.</summary>
  FeliCa,
  /// <summary>Supported MIFARE-family operations; does not imply universal Classic support.</summary>
  Mifare
}

/// <summary>Identifies the actual native discovery mechanism selected for a scan session.</summary>
public enum NfcBackend {
  /// <summary>Android reader callbacks owned by a resumed activity.</summary>
  AndroidReaderMode,
  /// <summary>Android foreground NFC intent dispatch owned by a resumed activity.</summary>
  AndroidForegroundDispatch,
  /// <summary>An iOS Core NFC NDEF reader session with system-owned presentation.</summary>
  IosNdefSession,
  /// <summary>An iOS Core NFC tag reader session with protocol-aware discovery.</summary>
  IosTagSession
}

/// <summary>Describes the committed lifecycle state of an owned scan session.</summary>
public enum NfcSessionState {
  /// <summary>The session is acquiring or awaiting a suitable native owner.</summary>
  Starting,
  /// <summary>The native backend is active and can publish accepted discoveries.</summary>
  Active,
  /// <summary>Discovery is temporarily suspended by lifecycle or platform conditions.</summary>
  Suspended,
  /// <summary>The session is stopping discovery and releasing owned resources.</summary>
  Stopping,
  /// <summary>The session has stopped and cannot keep its previous tag handles alive.</summary>
  Stopped,
  /// <summary>The native or managed lifetime has ended and cannot resume with the same handles.</summary>
  Invalidated
}

/// <summary>Identifies why a session, tag or connection lifetime ended.</summary>
public enum NfcInvalidationReason {
  /// <summary>The owning session was explicitly stopped.</summary>
  Stopped,
  /// <summary>The owning managed resource was disposed.</summary>
  Disposed,
  /// <summary>The tag or its native connection was lost.</summary>
  TagLost,
  /// <summary>The activity, window or native owner changed.</summary>
  OwnerChanged,
  /// <summary>A committed configuration change invalidated affected handles.</summary>
  Reconfigured,
  /// <summary>The operating system ended the native session.</summary>
  SystemEnded,
  /// <summary>A resource failure prevented the lifetime from remaining usable.</summary>
  ResourceFailure,
  /// <summary>A newly accepted discovery replaced the selected tag, even if its native identifier is equal.</summary>
  Replaced
}

/// <summary>Describes how requested discovery criteria are applied by the selected backend.</summary>
public enum NfcFilterApplication {
  /// <summary>The native backend directly applies the requested criteria.</summary>
  Native,
  /// <summary>The provider matches requested criteria after native discovery.</summary>
  Software,
  /// <summary>The caller explicitly accepted a documented approximation of the requested criteria.</summary>
  ExplicitlyAcceptedApproximation
}

/// <summary>
///   Carries the user-facing texts of a scan so that shared code can configure them once, without platform conditionals.
///   A null text means that the application supplies no override; texts remain the application's responsibility to localize.
/// </summary>
/// <param name="Scanning">The instruction displayed before a tag is detected.</param>
/// <param name="MultipleTags">The instruction displayed when more than one tag is detected.</param>
/// <param name="Connected">The status displayed after a tag has been selected and connected.</param>
/// <param name="Success">The final status displayed when the workflow completes successfully.</param>
/// <param name="Failure">The final status displayed when the workflow fails.</param>
/// <remarks>
///   iOS shows these texts on the system sheet and uses the library's English defaults for null texts.
///   Android has no system sheet: the effective texts are exposed through <see cref="NfcEffectiveScanOptions.Prompt"/>
///   and the host renders them, as declared by the <see cref="HostRenderedLimitation"/> limitation.
/// </remarks>
public sealed record NfcScanPrompt(
  string? Scanning = null, string? MultipleTags = null, string? Connected = null,
  string? Success = null, string? Failure = null) {
  /// <summary>The stable limitation code reported when the host application, not the platform, renders the prompt.</summary>
  public const string HostRenderedLimitation = "prompt.hostRendered";
  /// <summary>The library's English default for <see cref="Scanning"/> on platforms with a system sheet.</summary>
  public const string DefaultScanning = "Hold one NFC tag near the top of your iPhone.";
  /// <summary>The library's English default for <see cref="MultipleTags"/> on platforms with a system sheet.</summary>
  public const string DefaultMultipleTags = "More than one tag found. Remove all but one tag.";
  /// <summary>The library's English default for <see cref="Connected"/> on platforms with a system sheet.</summary>
  public const string DefaultConnected = "Tag connected. Keep it near your iPhone.";
}

/// <summary>
///   Defines immutable scan intent and any-of protocol criteria for one session configuration.
///   Filters narrow discovery; they do not authorize commands or hide a tag's supported protocol views.
/// </summary>
/// <remarks>Platform targets may derive immutable policies that their provider validates without adding native types here.</remarks>
public record NfcScanOptions {
  /// <summary>Gets the discovery intent; the default is an NDEF-oriented scan.</summary>
  public NfcDiscoveryMode Mode { get; init; } = NfcDiscoveryMode.Ndef;
  /// <summary>Gets how NDEF scans handle incompatible tags; the default is to ignore them.</summary>
  public NfcNonNdefPolicy NonNdefPolicy { get; init; } = NfcNonNdefPolicy.Ignore;
  /// <summary>
  ///   Gets immutable any-of protocol criteria. An empty set applies no protocol narrowing;
  ///   technology-mode requests require nonempty criteria.
  /// </summary>
  public ImmutableHashSet<NfcProtocol> Protocols { get; init; } = ImmutableHashSet<NfcProtocol>.Empty;
  /// <summary>
  ///   Gets the portable user-facing texts; every non-null text takes precedence over the equivalent
  ///   platform-specific option. The default is null, which keeps the library's English defaults.
  /// </summary>
  public NfcScanPrompt? Prompt { get; init; }
}

/// <summary>Reports the actual backend and effective policy resulting from an accepted scan configuration.</summary>
/// <param name="Requested">The immutable scan policy supplied by the caller.</param>
/// <param name="Backend">The native discovery mechanism actually selected.</param>
/// <param name="FilterApplication">How the requested criteria are applied or explicitly approximated.</param>
/// <param name="NdefInspected">Whether the effective policy inspects NDEF, not whether every tag has a message.</param>
/// <param name="SystemUiRequired">Whether the selected backend requires system-owned scanning presentation.</param>
/// <param name="Limitations">The immutable stable limitation codes disclosed for the effective configuration.</param>
public sealed record NfcEffectiveScanOptions(
  NfcScanOptions Requested, NfcBackend Backend, NfcFilterApplication FilterApplication,
  bool NdefInspected, bool SystemUiRequired, ImmutableArray<string> Limitations) {
  /// <summary>
  ///   Gets the prompt texts in effect. Where the platform renders a system sheet these are the texts it shows;
  ///   where the host renders them (<see cref="NfcScanPrompt.HostRenderedLimitation"/>) they are the texts the
  ///   application supplied, with null for any text it did not supply.
  /// </summary>
  public NfcScanPrompt Prompt { get; init; } = new();
}

/// <summary>Describes a session state transition after the new state has been committed.</summary>
/// <param name="sessionId">The identity of the session whose state changed.</param>
/// <param name="previous">The committed state before the transition.</param>
/// <param name="current">The committed state after the transition.</param>
public sealed class NfcSessionStateChangedEventArgs(
  Guid sessionId, NfcSessionState previous, NfcSessionState current) : EventArgs {
  /// <summary>Gets the identity of the session whose state changed.</summary>
  public Guid SessionId { get; } = sessionId;
  /// <summary>Gets the session state preceding the transition.</summary>
  public NfcSessionState Previous { get; } = previous;
  /// <summary>Gets the committed session state being reported.</summary>
  public NfcSessionState Current { get; } = current;
}

/// <summary>Reports the end of an owned NFC lifetime and any associated expected failure.</summary>
/// <param name="sessionId">The identity of the session that owns the invalidated resource.</param>
/// <param name="tagId">The affected tag lifetime identity, or null for session-wide invalidation.</param>
/// <param name="reason">The condition that ended the lifetime.</param>
/// <param name="error">The associated expected failure, or null for invalidation without a failure.</param>
public sealed class NfcInvalidatedEventArgs(
  Guid sessionId, Guid? tagId, NfcInvalidationReason reason, NfcError? error = null) : EventArgs {
  /// <summary>Gets the identity of the session that owns the invalidated resource.</summary>
  public Guid SessionId { get; } = sessionId;
  /// <summary>Gets the affected tag lifetime identity, or null for session-wide invalidation.</summary>
  public Guid? TagId { get; } = tagId;
  /// <summary>Gets the condition that ended the resource's lifetime.</summary>
  public NfcInvalidationReason Reason { get; } = reason;
  /// <summary>Gets the associated expected failure, or null when invalidation does not represent a failure.</summary>
  public NfcError? Error { get; } = error;
}

/// <summary>Provides the single shared projection of an accepted native tag discovery.</summary>
/// <param name="tag">The discovered tag handle and its immutable snapshot.</param>
/// <param name="mode">The discovery intent under which the tag was accepted.</param>
/// <param name="matchedProtocols">The immutable protocol criteria matched by this discovery.</param>
public sealed class NfcTagDiscoveredEventArgs(
  INfcTag tag, NfcDiscoveryMode mode, ImmutableArray<NfcProtocol> matchedProtocols) : EventArgs {
  /// <summary>Gets the discovered tag handle, whose validity is bounded by its owning lifetime.</summary>
  public INfcTag Tag { get; } = tag;
  /// <summary>Gets the discovery intent under which the tag was accepted.</summary>
  public NfcDiscoveryMode Mode { get; } = mode;
  /// <summary>Gets the matched criteria, without restricting other supported operations on the tag.</summary>
  public ImmutableArray<NfcProtocol> MatchedProtocols { get; } = matchedProtocols;
}

/// <summary>
///   Provides portable capability reporting and owned NFC scan sessions.
///   Resolving the service or inspecting capabilities requires neither an activity nor tag I/O.
/// </summary>
public interface INfcService {
  /// <summary>Gets the current immutable capability report without starting a scan or prompting the user.</summary>
  NfcCapabilitySnapshot Capabilities { get; }
  /// <summary>Occurs after a semantic capability change is committed, on the configured ordered dispatcher.</summary>
  event EventHandler<NfcCapabilitiesChangedEventArgs>? CapabilitiesChanged;
  /// <summary>
  ///   Starts an explicitly owned session using the requested policy, internally dispatching native lifecycle work.
  ///   A competing owner produces Busy rather than being replaced.
  /// </summary>
  /// <param name="options">The non-null immutable discovery policy to validate and apply.</param>
  /// <param name="cancellationToken">Cancels pending activation or startup using a typed cancelled outcome.</param>
  /// <returns>
  ///   The committed startup result containing an owned session on success, or an actionable typed failure.
  ///   The caller is responsible for asynchronously disposing a returned session.
  /// </returns>
  /// <exception cref="ArgumentNullException">The <paramref name="options"/> is null.</exception>
  /// <exception cref="ArgumentException">The requested policy contains invalid or contradictory argument values.</exception>
  /// <exception cref="ObjectDisposedException">The managed service has already been disposed.</exception>
  Task<NfcResult<INfcScanSession>> StartSessionAsync(
    NfcScanOptions options, CancellationToken cancellationToken = default);
}

/// <summary>
///   Owns discovery and tag lifetimes until stopped, invalidated or asynchronously disposed.
///   Notifications are ordered and are never invoked while holding an I/O or state lock.
/// </summary>
/// <remarks>
///   Asynchronous disposal is idempotent and attempts deterministic, non-cancellable resource release.
///   It throws <see cref="IOException"/> if release cannot be confirmed; unresolved resources remain quarantined.
/// </remarks>
public interface INfcScanSession : IAsyncDisposable {
  /// <summary>Gets the opaque identity used to correlate this session's operations and notifications.</summary>
  Guid Id { get; }
  /// <summary>Gets the session's latest committed lifecycle state.</summary>
  NfcSessionState State { get; }
  /// <summary>Gets the actual backend, inspection policy and disclosed limitations of the committed configuration.</summary>
  NfcEffectiveScanOptions EffectiveOptions { get; }
  /// <summary>Occurs after a session state transition has been committed.</summary>
  event EventHandler<NfcSessionStateChangedEventArgs>? StateChanged;
  /// <summary>Occurs once for each accepted discovery, not for subsequent live reads or write completions.</summary>
  event EventHandler<NfcTagDiscoveredEventArgs>? TagDiscovered;
  /// <summary>Occurs when the session's lifetime ends and previously owned tag handles become invalid.</summary>
  event EventHandler<NfcInvalidatedEventArgs>? Invalidated;
  /// <summary>
  ///   Idempotently stops discovery and releases owned resources without replaying pending commands.
  /// </summary>
  /// <param name="cancellationToken">Cancels the stop request; a cancelled result does not certify resource release.</param>
  /// <returns>The committed stop outcome, including explicit cancellation or cleanup failure when applicable.</returns>
  /// <exception cref="ObjectDisposedException">The managed session has already been disposed.</exception>
  Task<NfcResult> StopAsync(CancellationToken cancellationToken = default);
  /// <summary>
  ///   Transactionally applies a new scan policy and invalidates handles affected by the configuration change.
  ///   A held connection produces Busy; the provider never reconfigures an active connection underneath its caller.
  /// </summary>
  /// <param name="options">The non-null replacement scan policy to validate and apply.</param>
  /// <param name="cancellationToken">Cancels the request using a typed cancelled outcome.</param>
  /// <returns>The new effective options on success, or a typed failure without silently applying a partial policy.</returns>
  /// <exception cref="ArgumentNullException">The <paramref name="options"/> is null.</exception>
  /// <exception cref="ArgumentException">The requested policy contains invalid or contradictory argument values.</exception>
  /// <exception cref="ObjectDisposedException">The managed session has already been disposed.</exception>
  Task<NfcResult<NfcEffectiveScanOptions>> ReconfigureAsync(
    NfcScanOptions options, CancellationToken cancellationToken = default);
}

/// <summary>Reports a prompt text supplied through <see cref="INfcPromptSession.UpdatePromptAsync"/> after it was committed.</summary>
/// <param name="sessionId">The identity of the session whose prompt changed.</param>
/// <param name="message">The new prompt text.</param>
public sealed class NfcPromptUpdatedEventArgs(Guid sessionId, string message) : EventArgs {
  /// <summary>Gets the identity of the session whose prompt changed.</summary>
  public Guid SessionId { get; } = sessionId;
  /// <summary>Gets the new prompt text, which a host-rendered prompt should display.</summary>
  public string Message { get; } = message;
}

/// <summary>
///   Optionally implemented by sessions that can change the user-facing prompt while they are active.
///   It is separate from <see cref="INfcScanSession"/> so that external implementers of that interface are unaffected.
/// </summary>
public interface INfcPromptSession {
  /// <summary>Occurs after a prompt update has been committed, so that a host-rendered prompt can display it.</summary>
  event EventHandler<NfcPromptUpdatedEventArgs>? PromptUpdated;
  /// <summary>
  ///   Replaces the text currently shown to the user. On iOS the system sheet is updated; on Android there is no
  ///   system sheet, so the text is delivered through <see cref="PromptUpdated"/> for the host to render.
  /// </summary>
  /// <param name="message">The non-blank, already localized text.</param>
  /// <param name="cancellationToken">Cancels the request using a typed cancelled outcome.</param>
  /// <returns>Success after the update is committed, or a typed failure such as an ended session.</returns>
  /// <exception cref="ArgumentException">The <paramref name="message"/> is null, empty or whitespace.</exception>
  /// <exception cref="ObjectDisposedException">The managed session has already been disposed.</exception>
  Task<NfcResult> UpdatePromptAsync(string message, CancellationToken cancellationToken = default);
}

/// <summary>Identifies how a workflow ended when it closes its session with a final message.</summary>
public enum NfcSessionOutcome {
  /// <summary>The workflow completed successfully; iOS closes the system sheet with success styling.</summary>
  Success,
  /// <summary>The workflow failed, was cancelled or timed out; iOS closes the system sheet with error styling.</summary>
  Failure
}

/// <summary>
///   Optionally implemented by sessions that can present a final message while they stop, such as the success or error
///   close of the iOS system sheet. It is separate from <see cref="INfcScanSession"/> so that external implementers of
///   that interface are unaffected.
/// </summary>
public interface INfcCompletableSession {
  /// <summary>
  ///   Presents the final message, then stops the session with the same semantics as <see cref="INfcScanSession.StopAsync"/>.
  ///   On iOS the system sheet closes showing the message, with error styling for <see cref="NfcSessionOutcome.Failure"/>;
  ///   on Android there is no system sheet, so the message is delivered through
  ///   <see cref="INfcPromptSession.PromptUpdated"/> for the host to render.
  /// </summary>
  /// <param name="outcome">The defined outcome that selects the native styling of the final message.</param>
  /// <param name="message">The non-blank, already localized final text, or null to stop without a final message.</param>
  /// <param name="cancellationToken">Cancels the request using a typed cancelled outcome, before the session changes.</param>
  /// <returns>
  ///   The committed stop outcome, including cleanup failure when applicable. A message that cannot be presented, for
  ///   example because the session has already ended, never prevents the stop and is not reported as a failure.
  /// </returns>
  /// <exception cref="ArgumentException">
  ///   The <paramref name="outcome"/> is undefined, or the <paramref name="message"/> is empty or whitespace.
  /// </exception>
  /// <exception cref="ObjectDisposedException">The managed session has already been disposed.</exception>
  Task<NfcResult> CompleteAsync(
    NfcSessionOutcome outcome, string? message, CancellationToken cancellationToken = default);
}

/// <summary>
///   Dispatches ordered public notifications to the owning UI thread or an explicitly selected headless executor.
///   Providers must release state and I/O locks before invoking application notifications.
/// </summary>
public interface INfcEventDispatcher {
  /// <summary>Invokes a notification in dispatcher order and observes its completion or subscriber exception.</summary>
  /// <param name="notification">The non-null application notification to invoke after committing state.</param>
  /// <returns>A task that completes after the notification runs, without translating subscriber exceptions into NFC failures.</returns>
  /// <exception cref="ArgumentNullException">The <paramref name="notification"/> is null.</exception>
  Task DispatchAsync(Action notification);
}

/// <summary>
///   Observes the same committed outcome returned by task-based execution, without submitting another operation.
///   An event-driven submission adapter returns a correlation identity before execution and publishes it once.
/// </summary>
public interface INfcOperationObserver {
  /// <summary>Receives one already committed operation result from the shared execution engine.</summary>
  /// <param name="result">The same non-null result object returned to task-based consumers, including its correlation and effects.</param>
  void OnCompleted(NfcResult result);
}
