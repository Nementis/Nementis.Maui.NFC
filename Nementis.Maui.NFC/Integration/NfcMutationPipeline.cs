using Microsoft.Extensions.Logging;

namespace Nementis.Maui.NFC;

/// <summary>
///   Publishes coordinator events: runs each state mutation on the ordered dispatcher and raises the public notifications
///   it queued only after the mutation and the post-commit refresh have completed. Also tracks fire-and-forget
///   lifecycle work so that idle and disposal can await it.
/// </summary>
/// <param name="dispatcher">The ordered lifecycle and public-notification dispatcher.</param>
/// <param name="logger">The payload-free sink for failed tracked work.</param>
/// <param name="committed">Runs on the dispatcher after every successful mutation, before its notifications are raised.</param>
internal sealed class NfcMutationPipeline(INfcEventDispatcher dispatcher, ILogger logger, Action committed) {
  private readonly object _workGate = new();
  private Task _work = Task.CompletedTask;
  private List<Action> _notifications = [];

  /// <summary>Runs one mutation, then the commit refresh, then the notifications queued by both, in order.</summary>
  /// <param name="mutation">The state change applied on the dispatcher.</param>
  /// <returns>Completion after the queued notifications were raised; a mutation exception discards them.</returns>
  public Task MutateAsync(Action mutation) => dispatcher.DispatchAsync(() => {
    _notifications = [];
    mutation();
    committed();
    var notifications = _notifications;
    _notifications = [];
    foreach (var notification in notifications) notification();
  });

  /// <summary>Runs one mutation returning a value, with the same ordering guarantees as <see cref="MutateAsync(Action)"/>.</summary>
  /// <typeparam name="T">The committed result type.</typeparam>
  /// <param name="mutation">The state change applied on the dispatcher.</param>
  /// <returns>The mutation result, available after its notifications were raised.</returns>
  public async Task<T> MutateAsync<T>(Func<T> mutation) {
    var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
    await MutateAsync(() => completion.SetResult(mutation())).ConfigureAwait(false);
    return await completion.Task.ConfigureAwait(false);
  }

  /// <summary>Queues a public notification raised after the current mutation commits; only valid during a mutation.</summary>
  /// <param name="notification">The event invocation to defer.</param>
  public void Notify(Action notification) => _notifications.Add(notification);

  /// <summary>Dispatches a notification outside any mutation, preserving dispatcher ordering.</summary>
  /// <param name="notification">The notification to run on the dispatcher.</param>
  /// <returns>Completion of the dispatched notification.</returns>
  public Task DispatchAsync(Action notification) => dispatcher.DispatchAsync(notification);

  /// <summary>Retains lifecycle or callback work until it completes, logging failures without rethrowing them here.</summary>
  /// <param name="work">The work to observe.</param>
  public void Track(Task work) {
    lock (_workGate) {
      _work = _work.IsCompletedSuccessfully ? work : Task.WhenAll(_work, work);
      _work.ContinueWith(failed => logger.LogError(failed.Exception, "NFC lifecycle notification or provider callback failed."),
        CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
    }
  }

  /// <summary>Awaits all tracked work, then one dispatcher turn so that previously queued notifications have run.</summary>
  /// <returns>Completion once tracked work and earlier dispatcher work have finished.</returns>
  public async Task WhenIdleAsync() {
    Task pending;
    lock (_workGate) {
      pending = _work;
    }
    await pending.ConfigureAwait(false);
    await dispatcher.DispatchAsync(() => { }).ConfigureAwait(false);
  }
}
