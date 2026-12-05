namespace Nementis.Maui.NFC;

/// <summary>
///   Orders notifications and lifecycle work. The optional executor selects the UI dispatcher;
///   without one this is an explicitly headless, thread-pool dispatcher.
/// </summary>
public sealed class NfcEventDispatcher(Func<Action, Task>? executor = null) : INfcEventDispatcher {
  private readonly object _gate = new();
  private readonly Queue<(Action Notification, TaskCompletionSource Completion)> _queue = new();
  private readonly Func<Action, Task> _executor = executor ?? (notification => Task.Run(notification));
  private bool _draining;

  /// <inheritdoc />
  public Task DispatchAsync(Action notification) {
    ArgumentNullException.ThrowIfNull(notification);
    var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    bool start;
    lock (_gate) {
      _queue.Enqueue((notification, completion));
      start = !_draining;
      _draining = true;
    }
    if (start) {
      // A UI executor can run inline, notably during native pause/destroy callbacks.
      _ = DrainAsync();
    }
    return completion.Task;
  }

  private async Task DrainAsync() {
    while (true) {
      (Action Notification, TaskCompletionSource Completion) next;
      lock (_gate) {
        if (!_queue.TryDequeue(out next)) {
          _draining = false;
          return;
        }
      }
      try {
        await _executor(next.Notification).ConfigureAwait(false);
        next.Completion.SetResult();
      }
      catch (Exception error) {
        // Preserve the subscriber/dispatcher exception for this caller, without poisoning later dispatches.
        next.Completion.SetException(error);
      }
    }
  }
}
