namespace Nementis.Maui.NFC.SimpleApp;

/// <summary>Tracks one page-owned asynchronous workflow through cancellation and deterministic cleanup.</summary>
/// <remarks>
///   Call this sample helper on the owning UI context. Cancellation requests interruption; only the returned
///   completion task confirms that the workflow, including its asynchronous disposal, has finished.
/// </remarks>
internal sealed class SampleWorkflow {
  /// <summary>Owns cancellation until the admitted workflow finishes its cleanup.</summary>
  private CancellationTokenSource? _cancellation;
  /// <summary>Tracks the complete workflow rather than only its cancellation request.</summary>
  private Task _completion = Task.CompletedTask;

  /// <summary>Gets whether work or its cleanup is still in progress.</summary>
  internal bool IsRunning => _cancellation is not null;

  /// <summary>Starts one workflow without replacing an existing owner.</summary>
  /// <param name="work">The action that owns and asynchronously releases its resources.</param>
  /// <returns>The complete action outcome, including exceptions from execution or disposal.</returns>
  /// <exception cref="ArgumentNullException">The action is null.</exception>
  /// <exception cref="InvalidOperationException">A previous workflow has not completed cleanup.</exception>
  internal Task RunAsync(Func<CancellationToken, Task> work) {
    ArgumentNullException.ThrowIfNull(work);
    if (IsRunning) throw new InvalidOperationException("The previous workflow is still running.");
    _cancellation = new CancellationTokenSource();
    _completion = RunCoreAsync(work, _cancellation);
    return _completion;
  }

  /// <summary>Requests interruption without claiming that resources have been released.</summary>
  internal void Cancel() => _cancellation?.Cancel();

  /// <summary>Cancels current work and waits for its full resource-release path.</summary>
  /// <returns>The same completion outcome observed by the submitting caller; idle completion is immediate.</returns>
  internal Task StopAsync() {
    Cancel();
    return _completion;
  }

  /// <summary>Publishes ownership before invoking application work, even when it completes synchronously.</summary>
  /// <param name="work">The admitted workflow.</param>
  /// <param name="cancellation">The cancellation source retained until final cleanup.</param>
  /// <returns>The complete workflow outcome without translating application exceptions into NFC failures.</returns>
  private async Task RunCoreAsync(Func<CancellationToken, Task> work, CancellationTokenSource cancellation) {
    await Task.Yield();
    try {
      await work(cancellation.Token);
    }
    finally {
      _cancellation = null;
      cancellation.Dispose();
    }
  }
}
