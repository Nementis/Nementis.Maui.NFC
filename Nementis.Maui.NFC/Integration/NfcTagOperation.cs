namespace Nementis.Maui.NFC;

/// <summary>Shares single-operation connection ownership between NDEF and explicit Android extensions.</summary>
internal static class NfcTagOperation {
  /// <summary>Uses a native completion-based transport with the existing cross-protocol connection reservation.</summary>
  /// <typeparam name="TNative">The exact awaited native boundary.</typeparam>
  /// <typeparam name="T">The copied successful response.</typeparam>
  /// <param name="tag">The original discovery lifetime.</param>
  /// <param name="services">The coordinator's operation and ownership services.</param>
  /// <param name="factory">Creates the selected native transport.</param>
  /// <param name="context">The single public operation correlation.</param>
  /// <param name="operation">The awaited command and effect milestones.</param>
  /// <param name="token">Cancels by the native transport's reported mechanism.</param>
  /// <param name="timeout">The optional operation deadline.</param>
  /// <returns>The committed result including cleanup failures and known mutation effects.</returns>
  internal static async Task<NfcResult<T>> RunCompletionAsync<TNative, T>(NfcDiscoveredTag tag,
    NfcTagContext services, Func<INfcAsyncConnectionTransport<TNative>> factory, NfcOperationContext context,
    Func<TNative, NfcOperationProgress, Task<T>> operation, CancellationToken token, TimeSpan? timeout = null)
    where T : notnull {
    var opened = await services.Connections.OpenAsync(factory, _ => null, context,
      new(() => tag.LifetimeError ?? services.LifetimeError(), (_, _) => { },
      error => services.LoseTag(tag, error)), timeout, token).ConfigureAwait(false);
    if (!opened.IsSuccess) return NfcResult<T>.Failure(context, opened.Error!, opened.Effects);
    var lease = opened.Value;
    NfcResult<T> result;
    try {
      result = await lease.ExecuteCompletionAsync(context, operation, token, timeout).ConfigureAwait(false);
    }
    finally {
      lease.Invalidate(NfcInvalidationReason.Stopped, new(NfcErrorCode.InvalidTag, "tag.operation.ended"));
      await lease.WaitForCleanupAsync().ConfigureAwait(false);
    }
    return lease.CleanupError is not { } cleanup ? result
      : NfcResult<T>.Failure(context, cleanup, result.Effects with { CleanupError = cleanup });
  }

  /// <summary>Acquires, executes and releases an exclusive transport without losing mutation or cleanup effects.</summary>
  /// <typeparam name="TNative">The exact native operation boundary.</typeparam>
  /// <typeparam name="T">The non-null successful value.</typeparam>
  /// <param name="tag">The exact discovery lifetime, never resolved again by UID.</param>
  /// <param name="services">The owning session and coordinator services.</param>
  /// <param name="factory">Creates only the requested transport on the acquisition worker.</param>
  /// <param name="mapError">Classifies expected native errors, not programming exceptions.</param>
  /// <param name="context">The single public operation correlation.</param>
  /// <param name="operation">The worker callback reporting precise effect milestones.</param>
  /// <param name="token">Cancels acquisition or work through independent transport close.</param>
  /// <returns>The committed result after bounded cleanup observation, preserving known effects on failure.</returns>
  internal static async Task<NfcResult<T>> RunAsync<TNative, T>(NfcDiscoveredTag tag, NfcTagContext services,
    Func<INfcConnectionTransport<TNative>> factory, Func<Exception, NfcError?> mapError,
    NfcOperationContext context, Func<TNative, NfcOperationProgress, T> operation,
    CancellationToken token) where T : notnull {
    var opened = await services.Connections.OpenAsync(factory, mapError, context,
      new(() => tag.LifetimeError ?? services.LifetimeError(), (_, _) => { },
      error => services.LoseTag(tag, error)), null, token).ConfigureAwait(false);
    if (!opened.IsSuccess) return NfcResult<T>.Failure(context, opened.Error!, opened.Effects);
    var lease = opened.Value;
    NfcResult<T> result;
    try {
      result = await lease.ExecuteTrackedAsync(context, operation, token).ConfigureAwait(false);
    }
    finally {
      lease.Invalidate(NfcInvalidationReason.Stopped, new(NfcErrorCode.InvalidTag, "tag.operation.ended"));
      await lease.WaitForCleanupAsync().ConfigureAwait(false);
    }
    var cleanup = lease.CleanupError;
    return cleanup is null ? result
      : NfcResult<T>.Failure(context, cleanup, result.Effects with { CleanupError = cleanup });
  }

  /// <summary>Ends a changed or ignored discovery before dispatching its invalidation notification.</summary>
  /// <param name="tag">The discovery whose native technology or usability may have changed.</param>
  /// <param name="services">The ordered notification ingress.</param>
  /// <param name="reason">The deliberate operation ending the old lifetime.</param>
  internal static void EndTag(NfcDiscoveredTag tag, NfcTagContext services, NfcInvalidationReason reason) {
    if (tag.Invalidate(reason)) services.NotifyConnection(() => tag.RaiseInvalidated(reason));
  }
}
