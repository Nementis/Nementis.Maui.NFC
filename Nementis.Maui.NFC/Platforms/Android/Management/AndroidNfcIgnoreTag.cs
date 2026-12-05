using Nementis.Maui.NFC.AndroidExtensions;

namespace Nementis.Maui.NFC.Platforms.Android;

/// <summary>Arbitrates the short native ignore request without opening a second technology or inventing presence polling.</summary>
/// <param name="tag">The exact discovery to ignore.</param>
/// <param name="services">The owning connection gate, session lifetime and ordered notification ingress.</param>
/// <param name="ignore">The native submission boundary, which retains its callback according to Android's limits.</param>
/// <param name="mapError">Classifies documented native failures only.</param>
internal sealed class AndroidNfcIgnoreTag(NfcDiscoveredTag tag, NfcTagContext services,
  Func<int, Action, bool> ignore, Func<Exception, NfcError?> mapError) : IAndroidNfcIgnoreTag {
  /// <summary>Prevents duplicate or unsolicited removal publications.</summary>
  private int _accepted;
  /// <summary>Records a callback racing the native submission's return.</summary>
  private int _removed;
  /// <summary>Prevents duplicate dispatcher publications.</summary>
  private int _notified;
  /// <summary>Defers notification until ignore has committed the old tag's invalidation.</summary>
  private int _finished;
  /// <summary>Keeps the weakly native-held callback alive for as long as this view is retained.</summary>
  private Action? _removalCallback;
  /// <inheritdoc />
  public Guid TagId => tag.Id;
  /// <inheritdoc />
  public event EventHandler? NativeRemoved;
  /// <inheritdoc />
  public Task<NfcResult> IgnoreAsync(int debounceMilliseconds, CancellationToken cancellationToken = default) {
    ArgumentOutOfRangeException.ThrowIfNegative(debounceMilliseconds);
    services.ThrowIfDisposed();
    return services.Operations.ExecuteAsync((context, token) =>
      // Always run admission so cancellation produces an observed NFC result, not a cancelled scheduling task.
      Task.Run(() => SubmitIgnore(context, debounceMilliseconds, token), CancellationToken.None),
      tag.SessionId, TagId, cancellationToken);
  }

  /// <summary>Checks cancellation before native submission and preserves the actual outcome once submission starts.</summary>
  /// <param name="context">The shared executor's operation correlation.</param>
  /// <param name="debounceMilliseconds">The validated native debounce interval.</param>
  /// <param name="token">The caller's cancellation request, checked before entering the noninterruptible native call.</param>
  /// <returns>The committed native outcome or typed admission failure, including mutation effects.</returns>
  private NfcResult SubmitIgnore(NfcOperationContext context, int debounceMilliseconds, CancellationToken token) {
    if (!services.Connections.TryBeginConfiguration()) {
      return NfcResult.Failure(context, services.Connections.Error ?? new(NfcErrorCode.Busy, "connection.busy"));
    }
    var effects = new NfcOperationEffects();
    try {
      var lifetime = tag.LifetimeError ?? services.LifetimeError();
      if (lifetime is not null) return NfcResult.Failure(context, lifetime);
      if (token.IsCancellationRequested) return NfcResult.Failure(context, new(NfcErrorCode.Cancelled, "operation.cancelled"));
      Volatile.Write(ref _finished, 0);
      effects = effects with { Mutation = NfcMutationDisposition.OutcomeUnknown };
      if (!ignore(debounceMilliseconds, _removalCallback ??= Removed)) {
        return NfcResult.Failure(context, new(NfcErrorCode.IoFailure, "android.ignore.nativeRejected"), effects);
      }
      effects = effects with { Mutation = NfcMutationDisposition.Completed };
      Volatile.Write(ref _accepted, 1);
      return NfcResult.Success(context, effects);
    }
    catch (Exception exception) when (mapError(exception) is not null || exception is NfcConnectionException) {
      return NfcResult.Failure(context, exception is NfcConnectionException boundary ? boundary.Error : mapError(exception)!, effects);
    }
    finally {
      var invalidated = effects.Mutation != NfcMutationDisposition.NotAttempted
        && tag.Invalidate(NfcInvalidationReason.Stopped);
      services.Connections.EndConfiguration();
      Volatile.Write(ref _finished, 1);
      if (invalidated) services.NotifyConnection(() => tag.RaiseInvalidated(NfcInvalidationReason.Stopped));
      PublishRemoval();
    }
  }

  /// <summary>Records even a synchronous removal callback without treating native false as acceptance.</summary>
  private void Removed() {
    Volatile.Write(ref _removed, 1);
    PublishRemoval();
  }

  /// <summary>Schedules at most one accepted removal and rechecks the owning session at delivery.</summary>
  private void PublishRemoval() {
    if (Volatile.Read(ref _accepted) == 0 || Volatile.Read(ref _removed) == 0 || Volatile.Read(ref _finished) == 0
      || Interlocked.Exchange(ref _notified, 1) != 0) return;
    services.NotifyConnection(() => {
      if (services.LifetimeError() is null) NativeRemoved?.Invoke(this, EventArgs.Empty);
    });
  }
}
