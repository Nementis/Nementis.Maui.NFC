using System.Collections.Immutable;
using System.Text;

namespace Nementis.Maui.NFC;

/// <summary>Identifies one activity/window lifetime. The platform adapter owns the native object.</summary>
/// <param name="nativeOwner">The native lifetime object retained until its destruction is forwarded.</param>
public sealed class NfcOwner(object nativeOwner) {
  /// <summary>Gets the unique lifetime identity, independent of the native object's address or tag identifiers.</summary>
  public Guid Id { get; } = Guid.NewGuid();
  /// <summary>Gets the platform-owned activity/window; shared tag snapshots never contain this object.</summary>
  public object NativeOwner { get; } = nativeOwner ?? throw new ArgumentNullException(nameof(nativeOwner));
}

/// <summary>A generation-bound activation. Providers must use its callbacks for native notifications.</summary>
/// <param name="SessionId">The owning session identity.</param>
/// <param name="Generation">The unique activation generation, including resume and reconfiguration.</param>
/// <param name="Owner">The resumed native owner, or null for an owner-independent backend.</param>
/// <param name="Options">The prepared effective discovery policy.</param>
/// <param name="Invalidate">Reports a native terminal condition; stale generations are rejected.</param>
public sealed record NfcSessionActivation(
  Guid SessionId, long Generation, NfcOwner? Owner, NfcEffectiveScanOptions Options,
  Action<NfcInvalidationReason, NfcError?> Invalidate) {
  /// <summary>
  ///   Gets the shared discovery ingress. Invoke once with copied snapshot data per native discovery.
  ///   Publication is dispatched, filtered and generation-checked by the coordinator.
  /// </summary>
  public Action<NfcTagSnapshot>? Discover { get; init; }
  /// <summary>Gets native discovery ingress, keeping operational handles out of portable snapshots.</summary>
  internal Action<NfcDiscoveredTag>? DiscoverNative { get; init; }
  /// <summary>Gets tag operation services that do not capture the activation's native activity.</summary>
  internal NfcTagContext? TagContext { get; init; }
  /// <summary>Gets immediate native pause cancellation without awaiting dispatcher or RF work.</summary>
  internal Action? SuspendConnections { get; init; }
  /// <summary>Commits activation only after a completion-based native reader actually becomes active.</summary>
  public Action? Activated { get; init; }
  /// <summary>Observes asynchronous native discovery work through the coordinator's tracked callback engine.</summary>
  internal Action<Task>? TrackWork { get; init; }
}

/// <summary>Supplies connection services without retaining an old activation, activity or native tag in its callbacks.</summary>
/// <param name="SessionId">The owning session identity.</param>
/// <param name="Connections">The coordinator-wide connection gate.</param>
/// <param name="Operations">The one operation-observation engine.</param>
/// <param name="ThrowIfDisposed">The managed session/coordinator disposal guard.</param>
/// <param name="NotifyConnection">Ordered and tracked notification ingress.</param>
/// <param name="LifetimeError">Checks the current activation, rather than capturing the old activity.</param>
/// <param name="LoseTag">Reports loss only for the matching tag identity and generation.</param>
internal sealed record NfcTagContext(Guid SessionId, NfcConnectionOwner Connections,
  NfcOperationExecutor Operations, Action ThrowIfDisposed, Action<Action> NotifyConnection,
  Func<NfcError?> LifetimeError, Action<NfcDiscoveredTag, NfcError> LoseTag);

/// <summary>
///   Native lifecycle boundary, invoked on the configured dispatcher, never for RF I/O.
///   Expected failures are returned; programming exceptions propagate. Failed deactivation retains ownership.
/// </summary>
public interface INfcPlatformProvider {
  /// <summary>Gets truthful implementation and current availability without starting native discovery.</summary>
  NfcCapabilitySnapshot Capabilities { get; }
  /// <summary>Gets whether activation requires a resumed lifecycle owner.</summary>
  bool RequiresOwner { get; }
  /// <summary>Gets whether a connection prevents transactional scan reconfiguration.</summary>
  bool IsConnectionBusy { get; }
  /// <summary>Gets whether Begin is only a request and a later native callback must confirm activation.</summary>
  bool RequiresActivationConfirmation => false;
  /// <summary>Observes asynchronous native invalidation after Deactivate requests release.</summary>
  /// <returns>Null only after actual release, or an actionable unresolved-cleanup failure.</returns>
  Task<NfcError?> WaitForDeactivationAsync() => Task.FromResult<NfcError?>(null);
  /// <summary>Validates scan options and reports exact effective behavior without acquiring native resources.</summary>
  /// <param name="options">The portable or platform-specific immutable scan policy.</param>
  /// <param name="context">The start/reconfiguration operation correlation.</param>
  /// <returns>Effective options, or an actionable typed configuration/availability failure.</returns>
  /// <exception cref="ArgumentException">The policy contains invalid or contradictory argument values.</exception>
  NfcResult<NfcEffectiveScanOptions> Prepare(NfcScanOptions options, NfcOperationContext context);
  /// <summary>Activates native discovery on the owning dispatcher; partial acquisition must be undone on ordinary failure.</summary>
  /// <param name="activation">The generation-bound native owner, options and notification ingress.</param>
  /// <returns>A typed failure, including ResourceFailure for unconfirmed cleanup, or null after acquisition.</returns>
  NfcError? Activate(NfcSessionActivation activation);
  /// <summary>Releases native discovery, or requests callback-confirmed release observed by WaitForDeactivationAsync.</summary>
  /// <param name="activation">The activation whose native resources are still owned.</param>
  /// <param name="reason">The condition requesting native shutdown.</param>
  /// <returns>A cleanup failure retaining ownership, or null after release/request; asynchronous release must still be awaited.</returns>
  NfcError? Deactivate(NfcSessionActivation activation, NfcInvalidationReason reason);
  /// <summary>
  ///   On ordinary failure the previous configuration remains intact. ResourceFailure quarantines
  ///   the previous activation until explicit release; the provider must retain sufficient cleanup ownership.
  /// </summary>
  /// <param name="previous">The activation retained on ordinary failure or cleanup quarantine.</param>
  /// <param name="replacement">The configuration and fresh generation to commit on success.</param>
  /// <returns>A typed transactional/cleanup failure, or null after the replacement is active.</returns>
  NfcError? Reconfigure(NfcSessionActivation previous, NfcSessionActivation replacement);
  /// <summary>
  ///   Applies a new user-facing text to a native presentation owned by the activation, on the owning dispatcher.
  ///   Providers without a system-owned presentation keep the default, since the host renders the prompt.
  /// </summary>
  /// <param name="activation">The current activation that owns the native presentation.</param>
  /// <param name="message">The non-blank, already localized text.</param>
  /// <returns>A typed failure when the native presentation cannot be updated, or null after applying or when host-rendered.</returns>
  NfcError? UpdatePrompt(NfcSessionActivation activation, string message) => null;
}

/// <summary>
///   Optionally implemented by providers whose native presentation stops discovering after one selected tag, such as the
///   iOS system sheet. Other providers keep discovering, so resuming only updates the host-rendered prompt.
/// </summary>
internal interface INfcDiscoveryResumption {
  /// <summary>Releases the selected tag and resumes native discovery, on the owning dispatcher.</summary>
  /// <param name="activation">The current activation owning the native presentation.</param>
  /// <param name="message">The non-blank text to show while discovering, or null to restore the activation's scanning text.</param>
  /// <returns>A typed failure when native discovery cannot resume, or null after polling restarted.</returns>
  NfcError? ResumeDiscovery(NfcSessionActivation activation, string? message);
}

/// <summary>
///   Optionally implemented by providers whose native presentation can close with a styled final message, such as the
///   iOS system sheet. Other providers show the final message like any prompt update, since the host renders it.
/// </summary>
internal interface INfcCompletionPresentation {
  /// <summary>
  ///   Prepares the final message that the native presentation shows when the following deactivation closes it, on the
  ///   owning dispatcher. The coordinator always deactivates the activation immediately afterwards.
  /// </summary>
  /// <param name="activation">The current activation owning the native presentation.</param>
  /// <param name="outcome">The defined workflow outcome selecting success or error styling.</param>
  /// <param name="message">The non-blank, already localized final text.</param>
  /// <returns>A typed failure when the presentation has already ended, or null after the message was prepared.</returns>
  NfcError? PrepareCompletion(NfcSessionActivation activation, NfcSessionOutcome outcome, string message);
}

/// <summary>Settings for integration, not native radio options.</summary>
public class NfcIntegrationOptions {
  /// <summary>Maximum wait for a suitable owner. Must be finite and positive; defaults to 30 seconds.</summary>
  public TimeSpan ActivationTimeout { get; init; } = TimeSpan.FromSeconds(30);
  /// <summary>
  ///   Gets the portable launch-entry opt-in. Null (the default) captures no entry on any platform; a non-null value
  ///   enables capture on Android and iOS before services are resolved. On Android it has the same effect as
  ///   <c>AndroidNfcIntegrationOptions.EnableIntentLaunch = true</c>. The first registration wins.
  /// </summary>
  public NfcLaunchEntryOptions? LaunchEntry { get; init; }
}

/// <summary>Reconciles the portable launch-entry opt-in with the Android-only legacy flag.</summary>
internal static class NfcLaunchEntryResolution {
  private static readonly Func<NfcLaunchEntry, bool> AcceptAll = static _ => true;

  /// <summary>Computes the effective launch-entry policy of the first registration.</summary>
  /// <param name="launchEntry">The portable opt-in, or null when none was declared.</param>
  /// <param name="enableIntentLaunch">The explicit Android flag, or null when it was never assigned.</param>
  /// <returns>The effective policy, or null when no entry may be captured.</returns>
  /// <exception cref="ArgumentException">The Android flag is explicitly false while a launch entry is declared.</exception>
  internal static NfcLaunchEntryOptions? Resolve(NfcLaunchEntryOptions? launchEntry, bool? enableIntentLaunch) {
    if (launchEntry is not null && enableIntentLaunch == false) {
      throw new ArgumentException(
        "EnableIntentLaunch is explicitly false while LaunchEntry is set; remove one of the two settings.",
        nameof(launchEntry));
    }
    var resolved = launchEntry ?? (enableIntentLaunch == true ? new NfcLaunchEntryOptions() : null);
    if (resolved is not null) Validate(resolved);
    return resolved;
  }

  /// <summary>Creates the software acceptance rule for launch entries from the configured portable filters.</summary>
  /// <param name="options">The validated launch-entry policy.</param>
  /// <returns>The acceptance predicate consumed by the shared launch-entry buffer.</returns>
  internal static Func<NfcLaunchEntry, bool> CreateAcceptanceRule(NfcLaunchEntryOptions options) {
    ArgumentNullException.ThrowIfNull(options);
    Validate(options);
    var uriFilters = EnumerateUriFilters(options).ToImmutableArray();
    var mimeTypes = EnumerateMimeTypes(options).Select(NormalizeMime).ToImmutableHashSet(StringComparer.OrdinalIgnoreCase);
    if (uriFilters.IsEmpty && mimeTypes.IsEmpty) return AcceptAll;
    var acceptUnfiltered = options.AcceptUnfiltered;
    return entry => {
      if (entry is null) return false;
      var records = entry.Ndef.Message?.Records;
      if (records is null || records.Value.IsDefaultOrEmpty) return acceptUnfiltered;
      return MatchesUri(entry.PrimaryUri, uriFilters) || MatchesMime(records.Value, mimeTypes);
    };
  }

  /// <summary>Gets whether any configured URI filter is not launchable on iOS background reading.</summary>
  /// <param name="options">The validated launch-entry policy, or null when launch entry is disabled.</param>
  internal static bool HasNonHttpsScheme(NfcLaunchEntryOptions? options) =>
    options is not null && EnumerateUriFilters(options)
      .Any(filter => !string.Equals(filter.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal));

  /// <summary>Gets whether any URI or MIME filter is configured, so that non-matching entries are rejected.</summary>
  /// <param name="options">The validated launch-entry policy, or null when launch entry is disabled.</param>
  internal static bool HasFilters(NfcLaunchEntryOptions? options) =>
    options is not null && (EnumerateUriFilters(options).Any() || EnumerateMimeTypes(options).Any());

  /// <summary>Gets whether any configured URI filter uses the insecure <c>http</c> scheme.</summary>
  /// <param name="options">The validated launch-entry policy, or null when launch entry is disabled.</param>
  internal static bool HasHttpScheme(NfcLaunchEntryOptions? options) =>
    options is not null && EnumerateUriFilters(options)
      .Any(filter => string.Equals(filter.Scheme, Uri.UriSchemeHttp, StringComparison.Ordinal));

  private static bool MatchesUri(string? primaryUri, ImmutableArray<NfcLaunchUriFilter> filters) {
    if (filters.IsDefaultOrEmpty || string.IsNullOrWhiteSpace(primaryUri)
      || !Uri.TryCreate(primaryUri, UriKind.Absolute, out var uri)) {
      return false;
    }
    return filters.Any(filter => string.Equals(uri.Scheme, filter.Scheme, StringComparison.OrdinalIgnoreCase)
      && string.Equals(uri.Host, filter.Host, StringComparison.OrdinalIgnoreCase)
      && (filter.PathPrefix is null || MatchesPathPrefix(uri.AbsolutePath, filter.PathPrefix)));
  }

  private static bool MatchesPathPrefix(string path, string prefix) =>
    path.StartsWith(prefix, StringComparison.Ordinal)
      && (path.Length == prefix.Length || prefix[^1] == '/' || path[prefix.Length] == '/');

  private static bool MatchesMime(ImmutableArray<NfcNdefRecord> records, ImmutableHashSet<string> mimeTypes) {
    if (mimeTypes.IsEmpty) return false;
    foreach (var record in records) {
      if (record.TypeNameFormat != NfcNdefTypeNameFormat.Mime || record.Type.IsDefaultOrEmpty) continue;
      if (!TryDecodeAscii(record.Type, out var candidate)) continue;
      if (mimeTypes.Contains(candidate)) return true;
    }
    return false;
  }

  private static bool TryDecodeAscii(ImmutableArray<byte> bytes, out string value) {
    if (bytes.Any(character => character > 0x7F)) {
      value = string.Empty;
      return false;
    }
    value = Encoding.ASCII.GetString(bytes.AsSpan());
    return true;
  }

  /// <summary>Enumerates the configured URI filters.</summary>
  /// <param name="options">The launch-entry policy.</param>
  internal static IEnumerable<NfcLaunchUriFilter> EnumerateUriFilters(NfcLaunchEntryOptions options) =>
    options.UriFilters.IsDefault ? Enumerable.Empty<NfcLaunchUriFilter>() : options.UriFilters.OfType<NfcLaunchUriFilter>();

  /// <summary>Enumerates the configured MIME types.</summary>
  /// <param name="options">The launch-entry policy.</param>
  internal static IEnumerable<string> EnumerateMimeTypes(NfcLaunchEntryOptions options) =>
    options.MimeTypes.IsDefault ? Enumerable.Empty<string>() : options.MimeTypes.OfType<string>();

  /// <summary>Builds one representative URI per URI filter, as written on a tag that the filter accepts.</summary>
  /// <param name="options">The launch-entry policy.</param>
  /// <returns>URIs such as <c>https://example.org/nfc</c>; a filter without path prefix yields the root path.</returns>
  internal static IEnumerable<string> EnumerateLaunchUris(NfcLaunchEntryOptions options) =>
    EnumerateUriFilters(options).Select(filter => $"{filter.Scheme}://{filter.Host}{filter.PathPrefix ?? "/"}");

  private static void Validate(NfcLaunchEntryOptions options) {
    foreach (var filter in options.UriFilters.IsDefault ? ImmutableArray<NfcLaunchUriFilter>.Empty : options.UriFilters) {
      if (filter is null
          || string.IsNullOrWhiteSpace(filter.Scheme)
          || filter.Scheme.Contains(':')
          || !Uri.CheckSchemeName(filter.Scheme)
          || filter.Scheme.Any(char.IsAsciiLetterUpper)
          || string.IsNullOrWhiteSpace(filter.Host)
          || (filter.PathPrefix is not null && !filter.PathPrefix.StartsWith('/'))) {
        throw new ArgumentException(
          "LaunchEntry.UriFilters requires lowercase schemes without ':', non-empty hosts and path prefixes starting with '/'.",
          nameof(options));
      }
    }
    var mimeTypes = options.MimeTypes.IsDefault ? ImmutableArray<string>.Empty : options.MimeTypes;
    if (mimeTypes.Any(mime => string.IsNullOrWhiteSpace(mime) || !IsValidMimeType(mime))) {
      throw new ArgumentException("LaunchEntry.MimeTypes requires valid MIME type/subtype values.", nameof(options));
    }
  }

  private static string NormalizeMime(string mime) => mime.Trim();

  private static bool IsValidMimeType(string mime) {
    var slash = mime.IndexOf('/');
    if (slash <= 0 || slash == mime.Length - 1 || slash != mime.LastIndexOf('/')) return false;
    return IsToken(mime.AsSpan(0, slash)) && IsToken(mime.AsSpan(slash + 1));
  }

  private static bool IsToken(ReadOnlySpan<char> value) {
    if (value.IsEmpty) return false;
    foreach (var character in value) {
      if (!char.IsAsciiLetterOrDigit(character) && !"!#$%&'^_`|~.+-".Contains(character)) return false;
    }
    return true;
  }
}

/// <summary>Observable coordinator status, including a pending start and lifecycle callback completion.</summary>
public interface INfcSessionCoordinator {
  /// <summary>Gets the owned starting, active or suspended session, or null when ownership is released.</summary>
  INfcScanSession? CurrentSession { get; }
  /// <summary>Occurs on the configured dispatcher after the current-session ownership change is committed.</summary>
  event EventHandler<NfcCurrentSessionChangedEventArgs>? CurrentSessionChanged;
  /// <summary>Reconciles native capabilities without starting a scan or issuing RF commands.</summary>
  /// <returns>Completion after ordered reconciliation and resulting notifications.</returns>
  Task RefreshCapabilitiesAsync();
  /// <summary>Observes lifecycle work, including dispatcher/subscriber failures, rather than discarding tasks.</summary>
  /// <returns>Completion of currently tracked lifecycle work and an ordered dispatcher barrier.</returns>
  Task WhenIdleAsync();
}

/// <summary>Publishes ownership changes, including a Starting session before native owner activation.</summary>
/// <param name="previous">The previously owned session, or null before acquisition.</param>
/// <param name="current">The committed current session, or null after release.</param>
public sealed class NfcCurrentSessionChangedEventArgs(
  INfcScanSession? previous, INfcScanSession? current) : EventArgs {
  /// <summary>Gets the previously owned session without extending its operational lifetime.</summary>
  public INfcScanSession? Previous { get; } = previous;
  /// <summary>Gets the committed current session, which can still be awaiting native activation.</summary>
  public INfcScanSession? Current { get; } = current;
}

/// <summary>Submits the same start operation as INfcService, exposing correlation before completion.</summary>
public interface INfcOperationSubmitter {
  /// <summary>Submits one start request with correlation available before the original result completes.</summary>
  /// <param name="options">The immutable discovery and filtering policy.</param>
  /// <param name="cancellationToken">Cancels pending activation with a typed cancelled result.</param>
  /// <returns>The correlation and completion task for the same operation observed by completion subscribers.</returns>
  /// <exception cref="ArgumentException">The options contain invalid or contradictory values.</exception>
  /// <exception cref="ObjectDisposedException">The coordinator has been disposed.</exception>
  NfcOperationSubmission<INfcScanSession> SubmitStartSession(
    NfcScanOptions options, CancellationToken cancellationToken = default);
}
