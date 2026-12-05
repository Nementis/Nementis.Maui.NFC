using Android.Nfc.Tech;
using Nementis.Maui.NFC.AndroidExtensions;

namespace Nementis.Maui.NFC.Platforms.Android;

/// <summary>Exposes a retained native lease through the Android-only contract and the common operation observer.</summary>
/// <typeparam name="TTechnology">The exact connected native technology.</typeparam>
/// <param name="lease">The exclusive worker-owned connection.</param>
/// <param name="services">The owning session's activity-free completion, disposal and notification services.</param>
internal sealed class AndroidNfcConnection<TTechnology>(
  NfcConnectionLease<TTechnology> lease, NfcTagContext services) : IAndroidNfcConnection<TTechnology>
  where TTechnology : Java.Lang.Object, ITagTechnology {
  /// <summary>Retains the first deterministic, non-cancellable disposal completion.</summary>
  private readonly NfcAsyncDisposal _disposal = new();
  /// <summary>Distinguishes managed disposal from native lifetime invalidation.</summary>
  private int _disposed;
  /// <inheritdoc />
  public Guid Id => lease.Id;
  /// <inheritdoc />
  public Guid SessionId => lease.SessionId;
  /// <inheritdoc />
  public Guid TagId => lease.TagId;
  /// <inheritdoc />
  public bool IsValid => Volatile.Read(ref _disposed) == 0 && lease.IsValid;
  /// <inheritdoc />
  public event EventHandler<NfcInvalidatedEventArgs>? Invalidated;

  /// <inheritdoc />
  public Task<NfcResult<T>> ExecuteNativeAsync<T>(Func<TTechnology, T> operation, bool mayMutate = false,
    TimeSpan? timeout = null, CancellationToken cancellationToken = default) where T : notnull {
    ArgumentNullException.ThrowIfNull(operation);
    ThrowIfDisposed();
    NfcConnectionLease<TTechnology>.ValidateTimeout(timeout);
    return services.Operations.ExecuteAsync(
      (context, token) => lease.ExecuteAsync(context, operation, mayMutate, timeout, token),
      SessionId, TagId, cancellationToken);
  }

  /// <inheritdoc />
  public Task<NfcResult> CloseAsync(CancellationToken cancellationToken = default) {
    ThrowIfDisposed();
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

  /// <summary>Publishes an already committed invalidation on the owning dispatcher without connection locks.</summary>
  /// <param name="reason">The condition ending this lease.</param>
  /// <param name="error">The committed native/lifetime failure.</param>
  internal void RaiseInvalidated(NfcInvalidationReason reason, NfcError? error) =>
    Invalidated?.Invoke(this, new(SessionId, TagId, reason, error));

  /// <summary>Rejects use after managed disposal without confusing it with expected tag loss.</summary>
  /// <exception cref="ObjectDisposedException">This lease, its session or its coordinator has been disposed.</exception>
  private void ThrowIfDisposed() {
    ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
    services.ThrowIfDisposed();
  }
}
