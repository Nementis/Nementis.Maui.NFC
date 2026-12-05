namespace Nementis.Maui.NFC;

/// <summary>A single submitted operation, not a second event-only execution path.</summary>
/// <typeparam name="T">The successful operation value type.</typeparam>
/// <param name="Context">The allocated operation/session/tag correlation.</param>
/// <param name="Completion">The task carrying the original committed result.</param>
public sealed record NfcOperationSubmission<T>(
  NfcOperationContext Context, Task<NfcResult<T>> Completion);

/// <summary>A submitted operation without a success value.</summary>
/// <param name="Context">The allocated operation/session/tag correlation.</param>
/// <param name="Completion">The task carrying the original committed result.</param>
public sealed record NfcOperationSubmission(NfcOperationContext Context, Task<NfcResult> Completion);

/// <summary>
///   Publishes precisely the committed result returned by execution. Native providers must return
///   typed expected failures and preserve effects themselves; programming/subscriber exceptions are not mapped.
/// </summary>
/// <param name="dispatcher">The ordered dispatcher used for completion notifications.</param>
/// <param name="observers">The opt-in completion observers, snapshotted at construction.</param>
public sealed class NfcOperationExecutor(
  INfcEventDispatcher dispatcher, IEnumerable<INfcOperationObserver> observers) {
  private readonly INfcOperationObserver[] _observers = observers.ToArray();

  /// <summary>Submits a value-returning operation once and publishes its same committed result.</summary>
  /// <typeparam name="T">The successful operation value type.</typeparam>
  /// <param name="operation">The operation retaining the supplied correlation context in its result.</param>
  /// <param name="cancellationToken">Cancels before execution or is forwarded to the native operation.</param>
  /// <param name="sessionId">The optional owning session identity.</param>
  /// <param name="tagId">The optional discovered-tag lifetime identity.</param>
  /// <returns>The allocated correlation and original completion task.</returns>
  /// <exception cref="ArgumentNullException">The operation is null.</exception>
  public NfcOperationSubmission<T> Submit<T>(
    Func<NfcOperationContext, CancellationToken, Task<NfcResult<T>>> operation,
    Guid? sessionId = null, Guid? tagId = null, CancellationToken cancellationToken = default) {
    ArgumentNullException.ThrowIfNull(operation);
    var context = NfcOperationContext.Create(sessionId, tagId);
    return new(context, RunAsync(context, operation, cancellationToken));
  }

  /// <summary>Submits a no-value operation once and publishes its same committed result.</summary>
  /// <param name="operation">The operation retaining the supplied correlation context in its result.</param>
  /// <param name="cancellationToken">Cancels before execution or is forwarded to the native operation.</param>
  /// <param name="sessionId">The optional owning session identity.</param>
  /// <param name="tagId">The optional discovered-tag lifetime identity.</param>
  /// <returns>The allocated correlation and original completion task.</returns>
  /// <exception cref="ArgumentNullException">The operation is null.</exception>
  public NfcOperationSubmission Submit(
    Func<NfcOperationContext, CancellationToken, Task<NfcResult>> operation,
    Guid? sessionId = null, Guid? tagId = null, CancellationToken cancellationToken = default) {
    ArgumentNullException.ThrowIfNull(operation);
    var context = NfcOperationContext.Create(sessionId, tagId);
    return new(context, RunAsync(context, operation, cancellationToken));
  }

  /// <summary>Awaits the same value-returning submission engine without a separate execution path.</summary>
  /// <typeparam name="T">The successful operation value type.</typeparam>
  /// <param name="operation">The operation retaining the allocated correlation in its result.</param>
  /// <param name="cancellationToken">The cancellation passed to the single submission.</param>
  /// <param name="sessionId">The optional owning session identity.</param>
  /// <param name="tagId">The optional tag lifetime identity.</param>
  /// <returns>The original result after its completion notification, not a resubmitted operation.</returns>
  public Task<NfcResult<T>> ExecuteAsync<T>(
    Func<NfcOperationContext, CancellationToken, Task<NfcResult<T>>> operation,
    Guid? sessionId = null, Guid? tagId = null, CancellationToken cancellationToken = default) =>
    Submit(operation, sessionId, tagId, cancellationToken).Completion;

  /// <summary>Awaits the same no-value submission engine without a separate execution path.</summary>
  /// <param name="operation">The operation retaining the allocated correlation in its result.</param>
  /// <param name="cancellationToken">The cancellation passed to the single submission.</param>
  /// <param name="sessionId">The optional owning session identity.</param>
  /// <param name="tagId">The optional tag lifetime identity.</param>
  /// <returns>The original result after its completion notification, not a resubmitted operation.</returns>
  public Task<NfcResult> ExecuteAsync(
    Func<NfcOperationContext, CancellationToken, Task<NfcResult>> operation,
    Guid? sessionId = null, Guid? tagId = null, CancellationToken cancellationToken = default) =>
    Submit(operation, sessionId, tagId, cancellationToken).Completion;

  private async Task<NfcResult> RunAsync(NfcOperationContext context,
    Func<NfcOperationContext, CancellationToken, Task<NfcResult>> operation, CancellationToken cancellationToken) {
    var result = cancellationToken.IsCancellationRequested
      ? NfcResult.Failure(context, new(NfcErrorCode.Cancelled, "operation.cancelled"))
      : await operation(context, cancellationToken).ConfigureAwait(false);
    await PublishAsync(context, result).ConfigureAwait(false);
    return result;
  }

  private async Task<NfcResult<T>> RunAsync<T>(NfcOperationContext context,
    Func<NfcOperationContext, CancellationToken, Task<NfcResult<T>>> operation,
    CancellationToken cancellationToken) {
    var result = cancellationToken.IsCancellationRequested
      ? NfcResult<T>.Failure(context, new(NfcErrorCode.Cancelled, "operation.cancelled"))
      : await operation(context, cancellationToken).ConfigureAwait(false);
    await PublishAsync(context, result).ConfigureAwait(false);
    return result;
  }

  private Task PublishAsync(NfcOperationContext context, NfcResult result) {
    if (result.Context != context) {
      throw new InvalidOperationException("The operation must retain its allocated correlation context.");
    }
    return dispatcher.DispatchAsync(() => {
      foreach (var observer in _observers) {
        observer.OnCompleted(result);
      }
    });
  }
}
