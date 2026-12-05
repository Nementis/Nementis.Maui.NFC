using System.Collections.Immutable;
using Nementis.Maui.NFC.AndroidExtensions;

namespace Nementis.Maui.NFC.Platforms.Android;

/// <summary>Separates verified native raw calls from the shared lease engine for deterministic boundary testing.</summary>
internal interface IAndroidNfcRawTechnology {
  /// <summary>Gets the exact native maximum request size without issuing RF commands.</summary>
  int MaxTransceiveLength { get; }
  /// <summary>Copies technology-specific metadata while connected.</summary>
  /// <returns>The immutable metadata, including only native timeout properties that actually exist.</returns>
  AndroidNfcRawMetadata QueryMetadata();
  /// <summary>Invokes exactly one native raw exchange.</summary>
  /// <param name="command">The owned command bytes, already checked against the native maximum.</param>
  /// <returns>The complete native response, or null for an invalid native result.</returns>
  byte[]? Transceive(byte[] command);
  /// <summary>Sets and reads back the native timeout where supported.</summary>
  /// <param name="milliseconds">The validated positive native timeout.</param>
  /// <returns>The actual native value, or null when the technology has no timeout property.</returns>
  int? SetTimeout(int milliseconds);
}

/// <summary>Groups the exact native technology with its worker-only acquisition seams.</summary>
/// <param name="Technology">The exact native technology to acquire.</param>
/// <param name="Factory">The worker-only native lookup and transport factory, invoked only after reservation.</param>
/// <param name="MapError">The native boundary failure classifier.</param>
internal sealed record AndroidNfcRawAcquisition(AndroidNfcRawTechnology Technology,
  Func<INfcConnectionTransport<IAndroidNfcRawTechnology>> Factory, Func<Exception, NfcError?> MapError);

/// <summary>Implements retained raw exchanges through the production worker, effect tracking and exclusive resource gate.</summary>
/// <param name="lease">The exact technology's exclusive native lease.</param>
/// <param name="services">The owning session's disposal, observation and event services.</param>
/// <param name="technology">The explicitly requested raw technology.</param>
internal class AndroidNfcRawConnection(NfcConnectionLease<IAndroidNfcRawTechnology> lease,
  NfcTagContext services, AndroidNfcRawTechnology technology) : IAndroidNfcRawConnection {
  /// <summary>Retains deterministic non-cancellable disposal.</summary>
  private readonly NfcAsyncDisposal _disposal = new();
  /// <summary>Distinguishes managed disposal from expected native lifetime end.</summary>
  private int _disposed;
  /// <inheritdoc />
  public Guid Id => lease.Id;
  /// <inheritdoc />
  public Guid SessionId => lease.SessionId;
  /// <inheritdoc />
  public Guid TagId => lease.TagId;
  /// <inheritdoc />
  public AndroidNfcRawTechnology Technology => technology;
  /// <inheritdoc />
  public bool IsValid => Volatile.Read(ref _disposed) == 0 && lease.IsValid;
  /// <inheritdoc />
  public event EventHandler<NfcInvalidatedEventArgs>? Invalidated;

  /// <inheritdoc />
  public Task<NfcResult<AndroidNfcRawMetadata>> QueryMetadataAsync(
    TimeSpan? timeout = null, CancellationToken cancellationToken = default) {
    Validate(timeout);
    return services.Operations.ExecuteAsync(
      (context, token) => lease.ExecuteAsync(context, native => native.QueryMetadata(), false, timeout, token),
      SessionId, TagId, cancellationToken);
  }

  /// <inheritdoc />
  public Task<NfcResult<ImmutableArray<byte>>> TransceiveAsync(ReadOnlyMemory<byte> command, bool mayMutate = true,
    TimeSpan? timeout = null, CancellationToken cancellationToken = default) {
    Validate(timeout);
    if (command.IsEmpty) throw new ArgumentException("A native command cannot be empty.", nameof(command));
    var copy = command.ToArray();
    return services.Operations.ExecuteAsync(
      (context, token) => lease.ExecuteTrackedAsync(context, (native, progress) => {
        if (copy.Length > native.MaxTransceiveLength) {
          throw new NfcConnectionException(new(NfcErrorCode.CapacityExceeded, "android.raw.command.capacity"));
        }
        progress.ThrowIfInterrupted();
        if (mayMutate) progress.BeginMutation();
        var response = native.Transceive(copy);
        if (mayMutate) progress.CompleteMutation();
        if (response is null) throw new NfcConnectionException(new(NfcErrorCode.IoFailure, "android.raw.response.missing"));
        return response.ToImmutableArray();
      }, token, timeout),
      SessionId, TagId, cancellationToken);
  }

  /// <inheritdoc />
  public Task<NfcResult<int>> SetNativeTimeoutAsync(int milliseconds,
    TimeSpan? timeout = null, CancellationToken cancellationToken = default) {
    Validate(timeout);
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(milliseconds);
    return services.Operations.ExecuteAsync(
      (context, token) => lease.ExecuteAsync(context, native => native.SetTimeout(milliseconds)
        ?? throw new NfcConnectionException(new(NfcErrorCode.Unsupported, "android.raw.timeout.unsupported")),
        false, timeout, token),
      SessionId, TagId, cancellationToken);
  }

  /// <inheritdoc />
  public Task<NfcResult> CloseAsync(CancellationToken cancellationToken = default) {
    Validate(null);
    return services.Operations.ExecuteAsync(async (context, token) => {
      if (token.IsCancellationRequested) return NfcResult.Failure(context,
        new(NfcErrorCode.Cancelled, "connection.close.cancelled"));
      lease.Invalidate(NfcInvalidationReason.Stopped, new(NfcErrorCode.InvalidTag, "connection.closed"));
      var cleanup = await lease.WaitForCleanupAsync().ConfigureAwait(false);
      return cleanup is null ? NfcResult.Success(context)
        : NfcResult.Failure(context, cleanup, new(CleanupError: cleanup));
    }, SessionId, TagId, cancellationToken);
  }

  /// <inheritdoc />
  public ValueTask DisposeAsync() => _disposal.Run(async () => {
    Interlocked.Exchange(ref _disposed, 1);
    lease.Invalidate(NfcInvalidationReason.Disposed, new(NfcErrorCode.InvalidTag, "connection.disposed"));
    var cleanup = await lease.WaitForCleanupAsync().ConfigureAwait(false);
    if (cleanup is not null) throw new IOException($"NFC resource release failed: {cleanup.ReasonCode}");
  });

  /// <summary>Acquires the exact transport under the same reservation used by portable and native workflows.</summary>
  /// <param name="tag">The exact discovery lifetime, never resolved again by UID.</param>
  /// <param name="services">The activity-free owning session services.</param>
  /// <param name="technology">The explicitly requested raw technology.</param>
  /// <param name="factory">The worker-only native lookup, invoked only after reservation.</param>
  /// <param name="mapError">The expected native boundary error classifier.</param>
  /// <param name="timeout">The optional validated software acquisition deadline.</param>
  /// <param name="cancellationToken">Cancels acquisition through independent close.</param>
  /// <returns>The retained raw facade, or a typed acquisition/lifetime/cleanup failure.</returns>
  internal static Task<NfcResult<IAndroidNfcRawConnection>> OpenAsync(NfcDiscoveredTag tag, NfcTagContext services,
    AndroidNfcRawTechnology technology, Func<INfcConnectionTransport<IAndroidNfcRawTechnology>> factory,
    Func<Exception, NfcError?> mapError, TimeSpan? timeout, CancellationToken cancellationToken) {
    services.ThrowIfDisposed();
    if (!Enum.IsDefined(technology)) throw new ArgumentOutOfRangeException(nameof(technology));
    return OpenAsync<IAndroidNfcRawConnection>(tag, services, new(technology, factory, mapError),
      (lease, context) => new AndroidNfcRawConnection(lease, context, technology), timeout, cancellationToken);
  }

  /// <summary>Creates a raw or typed facade on the same exclusive lease without submitting a second observed operation.</summary>
  /// <typeparam name="TConnection">The public raw or typed connection contract returned to the consumer.</typeparam>
  /// <param name="tag">The exact discovery lifetime.</param>
  /// <param name="services">The owning session's operation and resource services.</param>
  /// <param name="acquisition">The exact native technology, its worker-only transport factory and failure classifier.</param>
  /// <param name="createFacade">Creates the matching managed facade without native I/O.</param>
  /// <param name="timeout">The optional positive software acquisition deadline.</param>
  /// <param name="cancellationToken">Cancels acquisition through independent close.</param>
  /// <returns>The same committed acquisition outcome observed by completion subscribers.</returns>
  /// <exception cref="InvalidOperationException">The internal facade factory does not implement its declared contract.</exception>
  internal static Task<NfcResult<TConnection>> OpenAsync<TConnection>(NfcDiscoveredTag tag, NfcTagContext services,
    AndroidNfcRawAcquisition acquisition,
    Func<NfcConnectionLease<IAndroidNfcRawTechnology>, NfcTagContext, AndroidNfcRawConnection> createFacade,
    TimeSpan? timeout, CancellationToken cancellationToken) where TConnection : class, IAndroidNfcRawConnection {
    services.ThrowIfDisposed();
    if (!Enum.IsDefined(acquisition.Technology)) throw new ArgumentOutOfRangeException(nameof(acquisition));
    NfcConnectionLease<IAndroidNfcRawTechnology>.ValidateTimeout(timeout);
    return services.Operations.ExecuteAsync<TConnection>(async (context, token) => {
      AndroidNfcRawConnection? connection = null;
      var opened = await services.Connections.OpenAsync(acquisition.Factory, acquisition.MapError, context,
        new(() => tag.LifetimeError ?? services.LifetimeError(),
        (reason, error) => services.NotifyConnection(() => connection?.RaiseInvalidated(reason, error)),
        error => services.LoseTag(tag, error)), timeout, token).ConfigureAwait(false);
      if (!opened.IsSuccess) return NfcResult<TConnection>.Failure(context, opened.Error!, opened.Effects);
      connection = createFacade(opened.Value, services);
      if (connection is not TConnection view) throw new InvalidOperationException("The native facade contract does not match.");
      return NfcResult<TConnection>.Success(context, view);
    }, tag.SessionId, tag.Id, cancellationToken);
  }

  /// <summary>Executes one typed request through the inherited raw lease and completion observer.</summary>
  /// <typeparam name="T">The immutable value returned by the typed request.</typeparam>
  /// <param name="operation">The worker-only native action and precise effect milestones.</param>
  /// <param name="timeout">The optional positive software deadline.</param>
  /// <param name="token">Cancels through independent close.</param>
  /// <returns>The single committed operation result.</returns>
  protected Task<NfcResult<T>> ExecuteTypedAsync<T>(Func<IAndroidNfcRawTechnology, NfcOperationProgress, T> operation,
    TimeSpan? timeout, CancellationToken token) where T : notnull {
    Validate(timeout);
    return services.Operations.ExecuteAsync(
      (context, cancellation) => lease.ExecuteTrackedAsync(context, operation, cancellation, timeout),
      SessionId, TagId, token);
  }

  /// <summary>Executes a no-value typed command while publishing only its final no-value outcome.</summary>
  /// <param name="operation">The worker action, which marks mutation immediately around the actual mutating call.</param>
  /// <param name="timeout">The optional positive software deadline.</param>
  /// <param name="token">Cancels through independent close.</param>
  /// <returns>The committed no-value result with unchanged mutation and cleanup effects.</returns>
  protected Task<NfcResult> ExecuteCommandAsync(Action<IAndroidNfcRawTechnology, NfcOperationProgress> operation,
    TimeSpan? timeout, CancellationToken token) {
    Validate(timeout);
    return services.Operations.ExecuteAsync(async (context, cancellation) => {
      var result = await lease.ExecuteTrackedAsync(context, (native, progress) => {
        operation(native, progress);
        return true;
      }, cancellation, timeout).ConfigureAwait(false);
      return result.IsSuccess ? NfcResult.Success(context, result.Effects)
        : NfcResult.Failure(context, result.Error!, result.Effects);
    }, SessionId, TagId, token);
  }

  /// <summary>Publishes committed invalidation without holding the connection engine's lock.</summary>
  /// <param name="reason">The lifetime-ending condition.</param>
  /// <param name="error">The committed native or lifetime error.</param>
  internal void RaiseInvalidated(NfcInvalidationReason reason, NfcError? error) =>
    Invalidated?.Invoke(this, new(SessionId, TagId, reason, error));

  /// <summary>Checks managed ownership and software deadline arguments before operation admission.</summary>
  /// <param name="timeout">The optional positive software deadline.</param>
  /// <exception cref="ObjectDisposedException">The facade or owning session was disposed.</exception>
  /// <exception cref="ArgumentOutOfRangeException">The deadline is not valid.</exception>
  protected void Validate(TimeSpan? timeout) {
    ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
    services.ThrowIfDisposed();
    NfcConnectionLease<IAndroidNfcRawTechnology>.ValidateTimeout(timeout);
  }

  /// <summary>Preserves absent native activation data separately from empty data without retaining mutable native buffers.</summary>
  /// <param name="bytes">The native activation metadata, or null for absence.</param>
  /// <returns>A copied immutable sequence, or null when native metadata is absent.</returns>
  internal static ImmutableArray<byte>? CopyMetadata(byte[]? bytes) => bytes?.ToImmutableArray();
}
