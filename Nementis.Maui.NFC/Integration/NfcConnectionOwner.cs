using Microsoft.Extensions.Logging;

namespace Nementis.Maui.NFC;

/// <summary>Defines the synchronous native boundary executed exclusively on connection workers.</summary>
/// <typeparam name="TNative">The native object borrowed by a command.</typeparam>
internal interface INfcConnectionTransport<out TNative> : INfcAsyncConnectionTransport<TNative> {
  /// <summary>Gets the native object, which must not escape its synchronous command callback.</summary>
  new TNative Native { get; }
  /// <inheritdoc />
  TNative INfcAsyncConnectionTransport<TNative>.Native => Native;
  /// <summary>Connects once, retaining native authentication and selection until close.</summary>
  void Connect();
  /// <summary>Closes independently of a blocked connect or command.</summary>
  void Close();
  /// <inheritdoc />
  Task INfcAsyncConnectionTransport<TNative>.ConnectAsync() {
    Connect();
    return Task.CompletedTask;
  }
  /// <inheritdoc />
  Task INfcAsyncConnectionTransport<TNative>.CloseAsync() {
    Close();
    return Task.CompletedTask;
  }
}

/// <summary>Supports native completion-based transports without blocking a callback queue or a worker.</summary>
/// <typeparam name="TNative">The exact native boundary borrowed for an awaited command.</typeparam>
internal interface INfcAsyncConnectionTransport<out TNative> : IDisposable {
  /// <summary>Gets the boundary retained exclusively until command and cleanup completion.</summary>
  TNative Native { get; }
  /// <summary>Connects once using native completion, retaining selection until release.</summary>
  /// <returns>Completion of native connection establishment.</returns>
  Task ConnectAsync();
  /// <summary>Confirms release; asynchronous providers must await actual native cleanup.</summary>
  /// <returns>Completion of the transport's cleanup obligation.</returns>
  Task CloseAsync();
  /// <summary>Requests native interruption; normal logical lease release does not call this hook.</summary>
  /// <param name="error">The condition ending outstanding native work.</param>
  void Interrupt(NfcError error) { }
}

/// <summary>Transports a classified native failure without exposing native dependencies to the worker engine.</summary>
/// <param name="error">The expected boundary failure.</param>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S3871:Exception types should be \"public\"",
  Justification = "Internal transport between the native boundary and the worker engine; it never escapes the library.")]
internal sealed class NfcConnectionException(NfcError error) : Exception(error.ReasonCode) {
  /// <summary>Gets the failure to preserve in the committed result.</summary>
  internal NfcError Error { get; } = error;
}

/// <summary>Connects one lease to the lifetime of the discovery that acquired it.</summary>
/// <param name="LifetimeError">Reads committed tag/session validity before native access.</param>
/// <param name="Invalidated">Publishes committed lease invalidation outside all connection locks.</param>
/// <param name="TagLost">Invalidates only this tag after detected native loss.</param>
internal sealed record NfcConnectionCallbacks(
  Func<NfcError?> LifetimeError, Action<NfcInvalidationReason, NfcError?> Invalidated, Action<NfcError> TagLost);

/// <summary>Arbitrates all tag connections belonging to one coordinator, including unresolved old owners.</summary>
/// <param name="logger">The sanitized resource and late-worker diagnostic sink.</param>
/// <param name="changed">Schedules capability/lifecycle reconciliation after resource state changes.</param>
internal sealed class NfcConnectionOwner(ILogger logger, Action? changed = null) {
  /// <summary>Bounds observation of cleanup, not native resource ownership or the worker's lifetime.</summary>
  internal static readonly TimeSpan CleanupTimeout = TimeSpan.FromSeconds(5);
  /// <summary>Protects reservation identity without invoking application or native code.</summary>
  private readonly Lock _gate = new();
  /// <summary>Retains the exact lease until both close and its worker have finished successfully.</summary>
  private INfcConnectionLifetime? _connection;
  /// <summary>Prevents an open from racing a synchronous native configuration transaction.</summary>
  private bool _configuring;

  /// <summary>Gets whether a retained connection or unresolved cleanup prevents reconfiguration/acquisition.</summary>
  internal bool IsBusy { get { lock (_gate) return _connection is not null || _configuring; } }

  /// <summary>Gets an actionable quarantine or competing-access failure without performing native work.</summary>
  internal NfcError? Error {
    get {
      lock (_gate) {
        var connection = _connection;
        if (connection is null && !_configuring) return null;
        return connection?.CleanupError ?? new(NfcErrorCode.Busy, "connection.busy");
      }
    }
  }

  /// <summary>Reserves one lease before scheduling technology lookup and connect on a worker.</summary>
  /// <typeparam name="TNative">The exact native technology represented by the factory.</typeparam>
  /// <param name="factory">Creates the transport on the worker; must not acquire a competing technology.</param>
  /// <param name="mapError">Classifies expected native exceptions, returning null for programming exceptions.</param>
  /// <param name="context">The acquisition's session/tag correlation.</param>
  /// <param name="callbacks">Reads committed tag/session validity, publishes invalidation and reports detected tag loss.</param>
  /// <param name="timeout">An optional software deadline; null does not impose a universal RF timeout.</param>
  /// <param name="token">Cancels acquisition through independent close.</param>
  /// <returns>The retained lease or the single committed acquisition failure.</returns>
  internal Task<NfcResult<NfcConnectionLease<TNative>>> OpenAsync<TNative>(
    Func<INfcAsyncConnectionTransport<TNative>> factory, Func<Exception, NfcError?> mapError,
    NfcOperationContext context, NfcConnectionCallbacks callbacks, TimeSpan? timeout, CancellationToken token) {
    NfcConnectionLease<TNative>.ValidateTimeout(timeout);
    NfcConnectionLease<TNative> lease;
    lock (_gate) {
      var error = callbacks.LifetimeError() ?? Error;
      if (error is not null) return Task.FromResult(NfcResult<NfcConnectionLease<TNative>>.Failure(context, error));
      lease = new(this, factory, mapError, context, callbacks, logger);
      _connection = lease;
    }
    changed?.Invoke();
    return lease.OpenAsync(context, timeout, token);
  }

  /// <summary>Interrupts only a matching discovery lifetime; an old tag cannot close a replacement lease.</summary>
  /// <param name="tagId">The opaque discovery identity, never the native UID.</param>
  /// <param name="reason">The condition ending the tag.</param>
  /// <param name="error">The failure to return from outstanding work.</param>
  internal void Invalidate(Guid tagId, NfcInvalidationReason reason, NfcError error) {
    INfcConnectionLifetime? connection;
    lock (_gate) connection = _connection;
    if (connection?.TagId == tagId) connection.Invalidate(reason, error);
  }

  /// <summary>Interrupts the currently reserved lease after its activation has been identity-checked by the caller.</summary>
  /// <param name="reason">The lifecycle condition ending native access.</param>
  internal void Suspend(NfcInvalidationReason reason) {
    INfcConnectionLifetime? connection;
    lock (_gate) connection = _connection;
    connection?.Invalidate(reason, new(NfcErrorCode.InvalidTag, "connection.owner.ended"));
  }

  /// <summary>Waits outside the dispatcher for release requested by lifecycle/session invalidation.</summary>
  /// <returns>The cleanup failure, or null after confirmed release or when no release is pending.</returns>
  internal Task<NfcError?> WaitForCleanupAsync() {
    INfcConnectionLifetime? connection;
    lock (_gate) connection = _connection;
    return connection?.WaitForCleanupAsync() ?? Task.FromResult<NfcError?>(null);
  }

  /// <summary>Releases a reservation by object identity after confirmed native close and worker exit.</summary>
  /// <param name="connection">The lease completing its own cleanup, never a newer owner's lease.</param>
  internal void Released(INfcConnectionLifetime connection) {
    lock (_gate) {
      if (ReferenceEquals(_connection, connection)) _connection = null;
    }
    changed?.Invoke();
  }

  /// <summary>Reports a changed cleanup obligation after its state has committed, without holding ownership locks.</summary>
  internal void CleanupChanged() => changed?.Invoke();

  /// <summary>Reserves native configuration only when no technology or unresolved cleanup is owned.</summary>
  /// <returns>True when acquisition is barred until the caller ends this transaction.</returns>
  internal bool TryBeginConfiguration() {
    lock (_gate) {
      if (_connection is not null || _configuring) return false;
      _configuring = true;
      return true;
    }
  }

  /// <summary>Ends a synchronous configuration transaction without releasing or interrupting another resource.</summary>
  internal void EndConfiguration() {
    lock (_gate) _configuring = false;
  }
}

/// <summary>Exposes only the ownership operations needed by the cross-tag gate.</summary>
internal interface INfcConnectionLifetime {
  /// <summary>Gets the opaque tag identity protected by this reservation.</summary>
  Guid TagId { get; }
  /// <summary>Gets failed or timed-out cleanup, independently of the originally committed operation.</summary>
  NfcError? CleanupError { get; }
  /// <summary>Commits invalidation and schedules independent native cleanup without blocking lifecycle callbacks.</summary>
  /// <param name="reason">The condition ending the lease.</param>
  /// <param name="error">The failure committed for any pending command.</param>
  void Invalidate(NfcInvalidationReason reason, NfcError error);
  /// <summary>Observes bounded cleanup without holding UI or ownership locks.</summary>
  /// <returns>The resource failure, or null when release is confirmed or not requested.</returns>
  Task<NfcError?> WaitForCleanupAsync();
}
