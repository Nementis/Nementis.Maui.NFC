using System.Threading.Channels;

namespace Nementis.Maui.NFC;

/// <summary>The platform-specific scan request of a launch continuation.</summary>
/// <param name="Scan">The scan options started for the continuation session.</param>
/// <param name="SameIdentifier">Whether the discovered tag must also have the identifier of the entry snapshot.</param>
internal sealed record NfcLaunchContinuationPlan(NfcScanOptions Scan, bool SameIdentifier);

/// <summary>Adapts <see cref="INfcLaunchEntryService.ContinueWithTagAsync"/> to one platform.</summary>
internal interface INfcLaunchContinuationPlatform {
  /// <summary>Maps the portable options, and any platform-specific derivation, to the continuation session request.</summary>
  /// <param name="options">The validated continuation options.</param>
  /// <returns>The scan options and the platform-only identifier criterion.</returns>
  NfcLaunchContinuationPlan Plan(NfcLaunchContinuationOptions options);

  /// <summary>Publishes the native tag retained with the entry into the started session, on the dispatcher.</summary>
  /// <param name="session">The active continuation session.</param>
  /// <param name="entry">The consumed entry whose tag handle may have been retained.</param>
  /// <returns>True when the retained tag was handed to the session's discovery path; false when the user must tap.</returns>
  bool TryPublishRetained(INfcScanSession session, NfcLaunchEntry entry);
}

/// <summary>Continues through an NDEF session that always needs another tap, as on iOS.</summary>
internal sealed class NfcDefaultLaunchContinuationPlatform : INfcLaunchContinuationPlatform {
  /// <summary>Gets the shared stateless instance.</summary>
  internal static NfcDefaultLaunchContinuationPlatform Instance { get; } = new();

  /// <inheritdoc />
  public NfcLaunchContinuationPlan Plan(NfcLaunchContinuationOptions options) =>
    new(new NfcScanOptions { Mode = NfcDiscoveryMode.Ndef, Prompt = options.Prompt }, false);

  /// <inheritdoc />
  public bool TryPublishRetained(INfcScanSession session, NfcLaunchEntry entry) => false;
}

/// <summary>Owns the continuation session and the matched tag until disposed.</summary>
/// <param name="session">The started continuation session.</param>
/// <param name="tag">The discovered tag matching the entry.</param>
internal sealed class NfcLaunchContinuation(INfcScanSession session, INfcTag tag) : INfcLaunchContinuation {
  /// <inheritdoc />
  public INfcScanSession Session { get; } = session;
  /// <inheritdoc />
  public INfcTag Tag { get; } = tag;
  /// <inheritdoc />
  public ValueTask DisposeAsync() => Session.DisposeAsync();
}

/// <summary>Runs one launch continuation: starts the session, then matches discovered tags against the entry.</summary>
internal static class NfcLaunchContinuationRunner {
  /// <summary>The reason reported when no matching tag was discovered within the timeout.</summary>
  internal const string TimeoutReason = "launch.continuation.timeout";
  /// <summary>The reason reported when <see cref="NfcLaunchTagMatch.SameMessage"/> has no delivered message to compare.</summary>
  internal const string MessageMissingReason = "launch.continuation.message.missing";
  /// <summary>The reason reported when <see cref="NfcLaunchTagMatch.SamePrimaryUri"/> has no primary URI to compare.</summary>
  internal const string PrimaryUriMissingReason = "launch.continuation.primaryUri.missing";
  /// <summary>The reason reported when an identifier match has no entry identifier to compare.</summary>
  internal const string IdentifierMissingReason = "launch.continuation.identifier.missing";
  /// <summary>The reason reported when stopping a failed continuation session could not confirm resource release.</summary>
  internal const string CleanupFailedReason = "launch.continuation.cleanup.failed";

  /// <summary>Starts the continuation session and waits for a tag matching the entry.</summary>
  /// <param name="context">The operation correlation retained by every result.</param>
  /// <param name="sessions">The session service used to start the continuation session.</param>
  /// <param name="dispatcher">The dispatcher that raises session notifications.</param>
  /// <param name="platform">The platform adapter.</param>
  /// <param name="entry">The consumed launch entry.</param>
  /// <param name="options">The validated continuation options.</param>
  /// <param name="token">The caller's cancellation.</param>
  /// <returns>The owned continuation, or a typed failure after the started session was disposed.</returns>
  internal static async Task<NfcResult<INfcLaunchContinuation>> RunAsync(NfcOperationContext context,
    INfcService sessions, INfcEventDispatcher dispatcher, INfcLaunchContinuationPlatform platform,
    NfcLaunchEntry entry, NfcLaunchContinuationOptions options, CancellationToken token) {
    var plan = platform.Plan(options);
    if (Precheck(entry, options.Match, plan.SameIdentifier) is { } invalid)
      return NfcResult<INfcLaunchContinuation>.Failure(context, invalid);

    using var timeout = new CancellationTokenSource();
    if (options.Timeout != Timeout.InfiniteTimeSpan) timeout.CancelAfter(options.Timeout);
    using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, timeout.Token);
    NfcError Interpret(NfcError error) => InterpretCancellation(error, token, timeout.Token);

    var started = await sessions.StartSessionAsync(plan.Scan, linked.Token).ConfigureAwait(false);
    if (!started.IsSuccess) return NfcResult<INfcLaunchContinuation>.Failure(context, Interpret(started.Error!));

    var session = started.Value;
    var watch = new Watch(session);
    try {
      var published = false;
      await dispatcher.DispatchAsync(() => {
        watch.Attach();
        published = platform.TryPublishRetained(session, entry);
      }).ConfigureAwait(false);

      var attempt = new Attempt(context, session, entry, options, plan.SameIdentifier, Interpret, linked.Token);
      return await MatchAsync(attempt, watch, published).ConfigureAwait(false);
    }
    catch {
      // An exception means no tag was handed over, so the started session is disposed before rethrowing.
      await DisposeQuietlyAsync(session).ConfigureAwait(false);
      throw;
    }
    finally {
      watch.Detach();
    }
  }

  /// <summary>Reports a cancellation caused only by the continuation timeout as a timeout.</summary>
  /// <param name="error">The failure to interpret.</param>
  /// <param name="caller">The caller's cancellation.</param>
  /// <param name="timeout">The continuation timeout.</param>
  /// <returns>A timeout failure, or the unchanged failure.</returns>
  private static NfcError InterpretCancellation(NfcError error, CancellationToken caller, CancellationToken timeout) =>
    error.Code == NfcErrorCode.Cancelled && !caller.IsCancellationRequested && timeout.IsCancellationRequested
      ? new(NfcErrorCode.Timeout, TimeoutReason) : error;

  /// <summary>Waits for a tag matching the entry, resuming discovery after each rejected or unread tag.</summary>
  /// <param name="attempt">The started continuation.</param>
  /// <param name="watch">The attached session watch.</param>
  /// <param name="published">Whether the tag retained with the entry was published into the session.</param>
  /// <returns>The owned continuation, or a typed failure after the session was disposed.</returns>
  private static async Task<NfcResult<INfcLaunchContinuation>> MatchAsync(Attempt attempt, Watch watch, bool published) {
    while (true) {
      var signal = await NextSignalAsync(attempt, watch).ConfigureAwait(false);
      if (signal.Ended is { } ended) return await FailAsync(attempt.Context, attempt.Session, ended).ConfigureAwait(false);

      var tag = signal.Tag!;
      if (!tag.IsValid) continue;
      // The coordinator keeps the snapshot passed with the retained handle, so reference equality identifies it.
      var reused = published && ReferenceEquals(tag.Snapshot, attempt.Entry.Snapshot);
      var (verdict, readError) = await EvaluateAsync(tag, attempt.Entry, attempt.Options.Match, attempt.SameIdentifier,
        reused, attempt.Token).ConfigureAwait(false);
      if (verdict == Verdict.Match) {
        return NfcResult<INfcLaunchContinuation>.Success(attempt.Context, new NfcLaunchContinuation(attempt.Session, tag));
      }
      if (await ResumeAfterRejectionAsync(attempt, verdict, readError).ConfigureAwait(false) is { } error) {
        return await FailAsync(attempt.Context, attempt.Session, error).ConfigureAwait(false);
      }
    }
  }

  /// <summary>Reads the next discovered tag or session end, reporting cancellation as the end of the continuation.</summary>
  /// <param name="attempt">The started continuation.</param>
  /// <param name="watch">The attached session watch.</param>
  /// <returns>The next signal.</returns>
  private static async Task<Signal> NextSignalAsync(Attempt attempt, Watch watch) {
    try {
      return await watch.Signals.ReadAsync(attempt.Token).ConfigureAwait(false);
    }
    catch (OperationCanceledException) {
      return new(null, attempt.Interpret(new(NfcErrorCode.Cancelled, "operation.cancelled")));
    }
  }

  /// <summary>Resumes discovery after a rejected or unread tag.</summary>
  /// <param name="attempt">The started continuation.</param>
  /// <param name="verdict">The rejected tag's verdict.</param>
  /// <param name="readError">The failure that prevented reading the tag, if any.</param>
  /// <returns>The failure ending the continuation, or null when discovery resumed.</returns>
  private static async Task<NfcError?> ResumeAfterRejectionAsync(Attempt attempt, Verdict verdict, NfcError? readError) {
    if (attempt.Token.IsCancellationRequested) return attempt.Interpret(new(NfcErrorCode.Cancelled, "operation.cancelled"));

    // A read failure, such as a retained tag that left the field, falls back to waiting with the scanning text.
    var message = verdict == Verdict.Mismatch
      ? attempt.Options.MismatchMessage ?? NfcLaunchContinuationOptions.DefaultMismatchMessage
      : attempt.Session.EffectiveOptions.Prompt.Scanning;
    var resumed = await ResumeAsync(attempt.Session, message, attempt.Token).ConfigureAwait(false);
    if (resumed.IsSuccess) return null;
    // A platform may end the whole session on tag loss (Core NFC does); the read error is the actual cause.
    return readError is not null && resumed.Error!.Code == NfcErrorCode.SessionEnded
      ? readError : attempt.Interpret(resumed.Error!);
  }

  private static NfcError? Precheck(NfcLaunchEntry entry, NfcLaunchTagMatch match, bool sameIdentifier) {
    if (match == NfcLaunchTagMatch.SameMessage && entry.Ndef?.Message is null)
      return new(NfcErrorCode.InvalidData, MessageMissingReason);
    if (match == NfcLaunchTagMatch.SamePrimaryUri && entry.PrimaryUri is null)
      return new(NfcErrorCode.InvalidData, PrimaryUriMissingReason);
    if (sameIdentifier && entry.Snapshot is not { Identifier.IsEmpty: false })
      return new(NfcErrorCode.InvalidData, IdentifierMissingReason);
    return null;
  }

  private static async Task<(Verdict Verdict, NfcError? ReadError)> EvaluateAsync(INfcTag tag, NfcLaunchEntry entry,
    NfcLaunchTagMatch match, bool sameIdentifier, bool reused, CancellationToken token) {
    if (sameIdentifier && !tag.Snapshot.Identifier.SequenceEqual(entry.Snapshot!.Identifier))
      return (Verdict.Mismatch, null);
    // A newly tapped tag is accepted by Any without I/O; the retained handle is read once to prove it is still present.
    if (match == NfcLaunchTagMatch.Any && !reused) return (Verdict.Match, null);
    if (tag.GetProtocol<INfcNdefTag>() is not { } ndef)
      return (match == NfcLaunchTagMatch.Any ? Verdict.Match : Verdict.Mismatch, null);

    var read = await ndef.ReadAsync(token).ConfigureAwait(false);
    if (!read.IsSuccess) return (Verdict.Unread, read.Error);
    var message = read.Value.Message;
    return (match switch {
      NfcLaunchTagMatch.Any => Verdict.Match,
      NfcLaunchTagMatch.SameMessage => SameMessage(message, entry.Ndef.Message) ? Verdict.Match : Verdict.Mismatch,
      _ => FirstUri(message) is { } uri && string.Equals(uri, entry.PrimaryUri, StringComparison.Ordinal)
        ? Verdict.Match : Verdict.Mismatch
    }, null);
  }

  private static bool SameMessage(NfcNdefMessage? live, NfcNdefMessage? delivered) =>
    live is not null && delivered is not null && live.Records.Length == delivered.Records.Length
    && live.Records.Zip(delivered.Records).All(pair => pair.First.TypeNameFormat == pair.Second.TypeNameFormat
      && pair.First.Type.SequenceEqual(pair.Second.Type) && pair.First.Identifier.SequenceEqual(pair.Second.Identifier)
      && pair.First.Payload.SequenceEqual(pair.Second.Payload));

  // Same rule as NfcLaunchEntry.PrimaryUri: only the first well-known URI record counts, and a malformed one is null.
  private static string? FirstUri(NfcNdefMessage? message) {
    var record = message?.Records.FirstOrDefault(record =>
      record.TypeNameFormat == NfcNdefTypeNameFormat.WellKnown && record.Type is [0x55]);
    if (record is null) return null;
    var decoded = NfcNdefRtd.DecodeUriRecord(record);
    return decoded.IsSuccess ? decoded.Value : null;
  }

  private static Task<NfcResult> ResumeAsync(INfcScanSession session, string? message, CancellationToken token) =>
    session switch {
      INfcDiscoveryResumeSession resumable => resumable.ResumeDiscoveryAsync(message, token),
      INfcPromptSession prompt when message is not null => prompt.UpdatePromptAsync(message, token),
      _ => Task.FromResult(NfcResult.Success(NfcOperationContext.Create(session.Id)))
    };

  private static async Task<NfcResult<INfcLaunchContinuation>> FailAsync(
    NfcOperationContext context, INfcScanSession session, NfcError error) {
    var cleanup = await DisposeQuietlyAsync(session).ConfigureAwait(false);
    return NfcResult<INfcLaunchContinuation>.Failure(context, error, cleanup is null ? null : new(CleanupError: cleanup));
  }

  private static async Task<NfcError?> DisposeQuietlyAsync(INfcScanSession session) {
    try {
      await session.DisposeAsync().ConfigureAwait(false);
      return null;
    }
    catch (IOException error) {
      return new(NfcErrorCode.ResourceFailure, CleanupFailedReason, error.GetType().FullName);
    }
  }

  private enum Verdict { Match, Mismatch, Unread }

  private sealed record Signal(INfcTag? Tag, NfcError? Ended);

  /// <summary>Holds the state shared by the matching loop of one started continuation.</summary>
  /// <param name="Context">The operation correlation retained by every result.</param>
  /// <param name="Session">The started continuation session, disposed on failure.</param>
  /// <param name="Entry">The consumed launch entry.</param>
  /// <param name="Options">The validated continuation options.</param>
  /// <param name="SameIdentifier">Whether the discovered tag must also have the identifier of the entry snapshot.</param>
  /// <param name="Interpret">Reports a cancellation caused only by the continuation timeout as a timeout.</param>
  /// <param name="Token">Cancels on caller cancellation or timeout.</param>
  private sealed record Attempt(NfcOperationContext Context, INfcScanSession Session, NfcLaunchEntry Entry,
    NfcLaunchContinuationOptions Options, bool SameIdentifier, Func<NfcError, NfcError> Interpret, CancellationToken Token);

  /// <summary>Feeds discovered tags and the session end, in dispatcher order, to the matching loop.</summary>
  private sealed class Watch(INfcScanSession session) {
    private readonly Channel<Signal> _signals = Channel.CreateUnbounded<Signal>(new() { SingleReader = true });
    // Touched only on the dispatcher, which raises every session notification.
    private readonly HashSet<Guid> _seen = [];

    internal ChannelReader<Signal> Signals => _signals.Reader;

    /// <summary>Subscribes and replays tags discovered before subscription; must run on the dispatcher.</summary>
    internal void Attach() {
      session.TagDiscovered += OnTagDiscovered;
      session.Invalidated += OnInvalidated;
      if (session is NfcScanSession managed) {
        foreach (var tag in managed.Tags) Offer(tag);
      }
      if (session.State is NfcSessionState.Stopping or NfcSessionState.Stopped or NfcSessionState.Invalidated)
        _signals.Writer.TryWrite(new(null, new(NfcErrorCode.SessionEnded, "session.ended")));
    }

    internal void Detach() {
      session.TagDiscovered -= OnTagDiscovered;
      session.Invalidated -= OnInvalidated;
      _signals.Writer.TryComplete();
    }

    private void OnTagDiscovered(object? sender, NfcTagDiscoveredEventArgs args) => Offer(args.Tag);

    private void OnInvalidated(object? sender, NfcInvalidatedEventArgs args) =>
      _signals.Writer.TryWrite(new(null, args.Error ?? new(NfcErrorCode.SessionEnded, "session.ended")));

    private void Offer(INfcTag tag) {
      if (_seen.Add(tag.Id)) _signals.Writer.TryWrite(new(tag, null));
    }
  }
}

/// <summary>Resumes discovery on a library session after a discovered tag was rejected.</summary>
internal interface INfcDiscoveryResumeSession {
  /// <summary>Invalidates the session's discovered tags and resumes native discovery on the same activation.</summary>
  /// <param name="message">The non-blank prompt text to show while discovering, or null to keep the scanning text.</param>
  /// <param name="cancellationToken">Cancels the request using a typed cancelled outcome.</param>
  /// <returns>Success after discovery resumed, or a typed failure.</returns>
  Task<NfcResult> ResumeDiscoveryAsync(string? message, CancellationToken cancellationToken = default);
}
