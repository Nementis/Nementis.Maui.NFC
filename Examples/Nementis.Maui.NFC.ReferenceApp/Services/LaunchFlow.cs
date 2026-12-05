namespace Nementis.Maui.NFC.ReferenceApp.Services;

// The portable launch-from-tag flow of the reference app. It has no MAUI or platform dependency, so the
// same code runs on Android and iOS and in the consumer tests. The C# snippets of Documentation/how-to/Launch-From-Tag.md
// are the "#region snippet:" blocks of this file; LaunchGuideTests fails when the guide and these blocks differ.

/// <summary>Declares which tags launch the reference app.</summary>
public static class LaunchSetup {
  /// <summary>The https host of the launch tags: the Nementis test domain, which serves both verification files.</summary>
  public const string Host = "mauitest.nementis.eu";

  /// <summary>The path prefix of the launch URLs on <see cref="Host"/>.</summary>
  public const string PathPrefix = "/nfc";

  /// <summary>The Android package written in the optional Android Application Record of a launch tag.</summary>
  public const string AndroidPackage = "org.nementis.nfc.referenceapp";

  /// <summary>Creates the portable opt-in with the filters that describe this app's tags.</summary>
  /// <returns>The launch-entry options assigned to <c>NfcIntegrationOptions.LaunchEntry</c>.</returns>
  public static NfcLaunchEntryOptions CreateOptions() =>
  #region snippet: launch-filters
    new() {
      // Tags whose first record is https://mauitest.nementis.eu/nfc/... launch the app on both platforms.
      UriFilters = [new NfcLaunchUriFilter("https", Host, PathPrefix)],
      // Matched against every record. Android can also launch by MIME type; iOS only filters after a URI launch.
      MimeTypes = ["text/plain"],
      // Android TECH_DISCOVERED entries carry no NDEF data; the workbench demo accepts them.
      AcceptUnfiltered = true
    };
  #endregion
}

/// <summary>
///   Takes the pending launch entry when started and again whenever a new one is buffered, and hands each entry to the
///   application exactly once. It starts no session and performs no RF I/O.
/// </summary>
public sealed class LaunchEntryReceiver : IDisposable {
  private readonly INfcLaunchEntryService _launch;
  private readonly Func<NfcLaunchEntry, Task> _received;
  private readonly Action<NfcError> _failed;
  private readonly Action<Exception> _faulted;

  /// <summary>Creates a stopped receiver.</summary>
  /// <param name="launch">The launch-entry service registered by <c>UseNfc</c>.</param>
  /// <param name="received">Handles one entry; an exception it throws from the event reaches <paramref name="faulted"/>.</param>
  /// <param name="failed">Handles a failed take, for example <c>launch.notEnabled</c> or a captured input error.</param>
  /// <param name="faulted">Reports an unexpected exception of a take started by the event, which has no caller to observe it.</param>
  public LaunchEntryReceiver(INfcLaunchEntryService launch, Func<NfcLaunchEntry, Task> received, Action<NfcError> failed,
    Action<Exception> faulted) {
    ArgumentNullException.ThrowIfNull(launch);
    ArgumentNullException.ThrowIfNull(received);
    ArgumentNullException.ThrowIfNull(failed);
    ArgumentNullException.ThrowIfNull(faulted);
    _launch = launch;
    _received = received;
    _failed = failed;
    _faulted = faulted;
  }

  /// <summary>Gets whether the receiver is subscribed to <see cref="INfcLaunchEntryService.EntryAvailable"/>.</summary>
  public bool IsStarted { get; private set; }

  /// <summary>Subscribes to new entries, then takes the entry captured before the subscription (a cold launch).</summary>
  /// <param name="cancellationToken">Cancels the initial take; a cancelled take leaves the entry pending.</param>
  /// <returns>Completion of the initial take.</returns>
  public async Task StartAsync(CancellationToken cancellationToken = default) {
    if (IsStarted) return;
    IsStarted = true;
    #region snippet: receive-entries
    // Subscribe first, then take. A cold entry was buffered before the app could subscribe; a warm entry raises
    // EntryAvailable. TakePendingAsync consumes an entry exactly once, so the two paths never deliver it twice.
    _launch.EntryAvailable += OnEntryAvailable;
    await TakeAsync(cancellationToken);
    #endregion
  }

  /// <summary>Unsubscribes; entries buffered afterwards stay pending for another consumer.</summary>
  public void Stop() {
    if (!IsStarted) return;
    IsStarted = false;
    _launch.EntryAvailable -= OnEntryAvailable;
  }

  /// <inheritdoc />
  public void Dispose() => Stop();

  #region snippet: take-entry
  // Not async void: nothing observes an event handler, so an escaping exception would terminate the app.
  private void OnEntryAvailable(object? sender, EventArgs e) => _ = TakeFromEventAsync();

  private async Task TakeFromEventAsync() {
    try { await TakeAsync(CancellationToken.None); }
    catch (Exception exception) { _faulted(exception); }
  }

  private async Task TakeAsync(CancellationToken cancellationToken) {
    var result = await _launch.TakePendingAsync(cancellationToken);
    if (result.Error is { } error) {
      // launch.notEnabled without the opt-in, or a captured input error, which is returned only once.
      _failed(error);
      return;
    }
    // A successful null means that nothing is pending, for example because another subscriber took the entry.
    if (result.Value is { } entry) await _received(entry);
  }
  #endregion
}

/// <summary>Maps an untrusted launch entry to a route of the app.</summary>
public static class LaunchEntryRouting {
  /// <summary>Gets the in-app route of an entry, or null when the entry is not one of this app's launch tags.</summary>
  /// <param name="entry">An entry returned by <see cref="INfcLaunchEntryService.TakePendingAsync"/>.</param>
  /// <returns>The path below <see cref="LaunchSetup.PathPrefix"/>, such as <c>/test</c>, or null.</returns>
  public static string? GetRoute(NfcLaunchEntry entry) {
    ArgumentNullException.ThrowIfNull(entry);
    #region snippet: validate-entry
    // The entry is untrusted input: anyone can write this URL to a tag. Check it again instead of relying on the
    // filters, use it only to choose a screen, and validate every sensitive action on the server.
    if (!Uri.TryCreate(entry.PrimaryUri, UriKind.Absolute, out var uri)
        || uri.Scheme != Uri.UriSchemeHttps
        || !string.Equals(uri.Host, LaunchSetup.Host, StringComparison.OrdinalIgnoreCase)
        || !uri.AbsolutePath.StartsWith(LaunchSetup.PathPrefix + "/", StringComparison.Ordinal)) {
      return null;
    }
    return uri.AbsolutePath[LaunchSetup.PathPrefix.Length..];
    #endregion
  }
}

/// <summary>Writes the cross-platform launch tag layout from Android or iOS.</summary>
public static class LaunchTagWriter {
  /// <summary>The reason code returned when the launch message does not fit the tag.</summary>
  public const string CapacityReason = "sample.launchTag.capacity";

  /// <summary>The reason code returned when the tag cannot be made read-only through the portable view.</summary>
  public const string ReadOnlyUnsupportedReason = "sample.launchTag.readOnly.unsupported";

  /// <summary>Builds the launch message before any consent or NFC presentation.</summary>
  /// <param name="universalLink">The absolute https link written as the first record.</param>
  /// <param name="androidPackage">The Android package for the Android Application Record, or null to omit it.</param>
  /// <returns>The message and its serialized size.</returns>
  /// <exception cref="ArgumentException">The link is not an absolute https URI, or the package name is invalid.</exception>
  public static NfcLaunchTagMessage Create(string universalLink, string? androidPackage) =>
  #region snippet: create-launch-tag
    // Record order: the https URI first (iOS and Android route on it), then optional payload records,
    // then the optional Android Application Record (AAR) last. A non-https link throws ArgumentException.
    NfcLaunchTag.CreateMessage(universalLink, payload: null, androidPackage);
  #endregion

  /// <summary>Checks capacity, writes the launch message and optionally locks the tag.</summary>
  /// <param name="tag">The discovered tag.</param>
  /// <param name="launch">The message built by <see cref="Create"/>.</param>
  /// <param name="verify">Whether to read the message back after writing.</param>
  /// <param name="makeReadOnly">Whether to lock the tag permanently after a successful write.</param>
  /// <param name="cancellationToken">Cancels the operations.</param>
  /// <returns>The status, write or lock result that ended the workflow.</returns>
  /// <exception cref="NotSupportedException">The tag does not expose the portable NDEF view.</exception>
  public static async Task<NfcResult> WriteAsync(INfcTag tag, NfcLaunchTagMessage launch, bool verify, bool makeReadOnly,
    CancellationToken cancellationToken = default) {
    ArgumentNullException.ThrowIfNull(tag);
    ArgumentNullException.ThrowIfNull(launch);
    #region snippet: write-launch-tag
    var ndef = tag.GetProtocol<INfcNdefTag>() ?? throw new NotSupportedException("The tag does not expose NDEF.");
    var status = await ndef.QueryStatusAsync(cancellationToken);
    if (!status.IsSuccess) return status;
    // Check the capacity first: the URI, the payload and the AAR must fit in one NDEF message.
    if (status.Value.CapacityBytes is { } capacity && launch.SerializedLength > capacity) {
      return NfcResult.Failure(NfcOperationContext.Create(status.Context.SessionId, status.Context.TagId),
        new NfcError(NfcErrorCode.CapacityExceeded, CapacityReason));
    }
    var written = await ndef.WriteAsync(launch.Message, new NfcNdefWriteOptions(VerifyAfterWrite: verify), cancellationToken);
    if (!written.IsSuccess || !makeReadOnly) return written;
    // Optional and irreversible: lock the tag so nobody can rewrite it. The view is null when the tag or
    // the platform cannot make it read-only.
    if (tag.GetProtocol<INfcNdefReadOnlyTag>() is not { } readOnly) {
      return NfcResult.Failure(NfcOperationContext.Create(written.Context.SessionId, written.Context.TagId),
        new NfcError(NfcErrorCode.Unsupported, ReadOnlyUnsupportedReason), written.Effects);
    }
    return await readOnly.MakeReadOnlyAsync(cancellationToken);
    #endregion
  }
}

/// <summary>Continues with the tag that delivered a launch entry.</summary>
public static class LaunchContinuation {
  /// <summary>
  ///   Gets the tag of the entry in a new session and reads its live NDEF message. On Android the retained tag is reused
  ///   while it stays in the field; on iOS the user taps the same tag again.
  /// </summary>
  /// <param name="launch">The launch-entry service.</param>
  /// <param name="entry">The entry previously taken from the service.</param>
  /// <param name="cancellationToken">Cancels the wait for the tag, which also stops the session.</param>
  /// <returns>The live read, or the failure that ended the continuation.</returns>
  public static async Task<NfcResult<NfcNdefData>> ReadAgainAsync(INfcLaunchEntryService launch, NfcLaunchEntry entry,
    CancellationToken cancellationToken = default) {
    ArgumentNullException.ThrowIfNull(launch);
    ArgumentNullException.ThrowIfNull(entry);
    #region snippet: continue-with-tag
    var options = new NfcLaunchContinuationOptions {
      // SameMessage (the default) compares every record; SamePrimaryUri compares only the launch URL.
      Match = NfcLaunchTagMatch.SamePrimaryUri,
      // Shown on the iOS sheet; on Android the host renders it (no system sheet).
      Prompt = new NfcScanPrompt(Scanning: "Hold the same tag near the phone again."),
      MismatchMessage = "This is a different tag. Use the tag that opened the app.",
      Timeout = TimeSpan.FromSeconds(30)
    };
    var continued = await launch.ContinueWithTagAsync(entry, options, cancellationToken);
    if (continued.Error is { } error) {
      // For example Timeout (launch.continuation.timeout), Cancelled, or Busy while another session is active.
      return NfcResult<NfcNdefData>.Failure(continued.Context, error, continued.Effects);
    }
    // Disposing the continuation stops its session and invalidates the tag.
    await using var continuation = continued.Value;
    var ndef = continuation.Tag.GetProtocol<INfcNdefTag>()
      ?? throw new NotSupportedException("The tag does not expose NDEF.");
    return await ndef.ReadAsync(cancellationToken);
    #endregion
  }
}
