using Nementis.Maui.NFC.AndroidExtensions;

namespace Nementis.Maui.NFC.Platforms.Android;

/// <summary>Separates guarded native metadata/settings from dispatch and exactly-once operation observation.</summary>
internal interface IAndroidNfcAdapterApi {
  /// <summary>Reports committed native state transitions, never NFC tag data.</summary>
  event EventHandler<AndroidNfcAdapterStateChangedEventArgs>? StateChanged;
  /// <summary>Reads guarded, copied public metadata without RF I/O.</summary>
  /// <param name="context">The public operation correlation.</param>
  /// <returns>Actual information or a classified native-boundary failure.</returns>
  NfcResult<AndroidNfcAdapterInfo> GetInfo(NfcOperationContext context);
  /// <summary>Opens exactly the requested supported settings screen, without enabling NFC.</summary>
  /// <param name="page">The validated requested settings destination.</param>
  /// <returns>A typed navigation/SDK/hardware failure, or null after accepted navigation.</returns>
  NfcError? OpenSettings(AndroidNfcSettingsPage page);
}

/// <summary>Uses the existing dispatcher/executor and never acquires an independent discovery owner.</summary>
internal sealed class AndroidNfcAdapterManagement : IAndroidNfcAdapterManagement, IDisposable {
  /// <summary>Provides only public native metadata and settings, not a raw adapter escape hatch.</summary>
  private readonly IAndroidNfcAdapterApi _api;
  /// <summary>Orders state and operation completion on the configured host dispatcher.</summary>
  private readonly INfcEventDispatcher _dispatcher;
  /// <summary>Publishes the same committed result object to operation observers.</summary>
  private readonly NfcOperationExecutor _operations;
  /// <summary>Protects notification-task publication without invoking application code under the lock.</summary>
  private readonly Lock _gate = new();
  /// <summary>Retains notification failures for explicit observation.</summary>
  private Task _pending = Task.CompletedTask;
  /// <summary>Prevents work after managed host disposal.</summary>
  private volatile bool _disposed;

  /// <summary>Subscribes to the host-owned native state source without activating the reader.</summary>
  /// <param name="api">The guarded native metadata/settings boundary.</param>
  /// <param name="dispatcher">The owning dispatcher shared with discovery.</param>
  /// <param name="operations">The shared completion engine.</param>
  public AndroidNfcAdapterManagement(IAndroidNfcAdapterApi api, INfcEventDispatcher dispatcher, NfcOperationExecutor operations) {
    _api = api;
    _dispatcher = dispatcher;
    _operations = operations;
    api.StateChanged += OnStateChanged;
  }

  /// <inheritdoc />
  public event EventHandler<AndroidNfcAdapterStateChangedEventArgs>? StateChanged;
  /// <inheritdoc />
  public Task<NfcResult<AndroidNfcAdapterInfo>> GetInfoAsync(CancellationToken cancellationToken = default) {
    ObjectDisposedException.ThrowIf(_disposed, this);
    return _operations.ExecuteAsync<AndroidNfcAdapterInfo>(async (context, token) => {
      NfcResult<AndroidNfcAdapterInfo>? result = null;
      await _dispatcher.DispatchAsync(() => {
        ObjectDisposedException.ThrowIf(_disposed, this);
        result = token.IsCancellationRequested
          ? NfcResult<AndroidNfcAdapterInfo>.Failure(context, new(NfcErrorCode.Cancelled, "operation.cancelled"))
          : _api.GetInfo(context);
      }).ConfigureAwait(false);
      return result!;
    }, cancellationToken: cancellationToken);
  }
  /// <inheritdoc />
  public Task<NfcResult> OpenSettingsAsync(AndroidNfcSettingsPage page = AndroidNfcSettingsPage.Nfc,
    CancellationToken cancellationToken = default) {
    if (!Enum.IsDefined(page)) throw new ArgumentOutOfRangeException(nameof(page));
    ObjectDisposedException.ThrowIf(_disposed, this);
    return _operations.ExecuteAsync(async (context, token) => {
      NfcResult? result = null;
      await _dispatcher.DispatchAsync(() => {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var error = token.IsCancellationRequested ? new NfcError(NfcErrorCode.Cancelled, "operation.cancelled")
          : _api.OpenSettings(page);
        result = error is null ? NfcResult.Success(context) : NfcResult.Failure(context, error);
      }).ConfigureAwait(false);
      return result!;
    }, cancellationToken: cancellationToken);
  }
  /// <inheritdoc />
  public Task<NfcResult> SetRadioEnabledAsync(bool enabled, CancellationToken cancellationToken = default) {
    ObjectDisposedException.ThrowIf(_disposed, this);
    return _operations.ExecuteAsync((context, _) => Task.FromResult(NfcResult.Failure(context,
      new(NfcErrorCode.Unsupported, "android.radio.privilegedControl.unavailable"))),
      cancellationToken: cancellationToken);
  }
  /// <inheritdoc />
  public Task WhenIdleAsync() { lock (_gate) return _pending; }

  /// <summary>Tracks dispatched subscriber work rather than dropping fire-and-forget exceptions.</summary>
  /// <param name="sender">The native state source.</param>
  /// <param name="args">The already committed adapter-state transition.</param>
  private void OnStateChanged(object? sender, AndroidNfcAdapterStateChangedEventArgs args) {
    var task = _dispatcher.DispatchAsync(() => {
      if (!_disposed) StateChanged?.Invoke(this, args);
    });
    lock (_gate) _pending = Task.WhenAll(_pending, task);
  }

  /// <summary>Unsubscribes this facade; DI owns the shared native receiver's independent disposal.</summary>
  public void Dispose() {
    _disposed = true;
    _api.StateChanged -= OnStateChanged;
  }
}
