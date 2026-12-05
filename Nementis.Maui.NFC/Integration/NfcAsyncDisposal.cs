namespace Nementis.Maui.NFC;

internal sealed class NfcAsyncDisposal {
  private readonly Lock _gate = new();
  private Task? _completion;

  internal ValueTask Run(Func<Task> dispose) {
    TaskCompletionSource? owner = null;
    Task completion;
    lock (_gate) {
      if (_completion is null) {
        owner = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _completion = owner.Task;
      }
      completion = _completion;
    }
    // Publish the disposal task before any inline dispatcher callback can reenter disposal.
    if (owner is not null) {
      _ = CompleteAsync(dispose, owner);
    }
    return new(completion);
  }

  private static async Task CompleteAsync(Func<Task> dispose, TaskCompletionSource completion) {
    try {
      await dispose().ConfigureAwait(false);
      completion.SetResult();
    }
    catch (Exception error) {
      completion.SetException(error);
    }
  }
}
