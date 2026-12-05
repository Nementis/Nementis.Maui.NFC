using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Nementis.Maui.NFC.Tests.Coordinator;

public class NfcMutationPipelineTests {
  [Fact]
  public async Task NotificationsRunAfterTheMutationAndCommitInQueuedOrder() {
    var log = new List<string>();
    NfcMutationPipeline pipeline = null!;
    pipeline = new(new NfcEventDispatcher(), NullLogger.Instance, () => {
      log.Add("committed");
      pipeline.Notify(() => log.Add("commit-notification"));
    });

    await pipeline.MutateAsync(() => {
      pipeline.Notify(() => log.Add("first"));
      log.Add("mutated");
      pipeline.Notify(() => log.Add("second"));
    });

    Assert.Equal(["mutated", "committed", "first", "second", "commit-notification"], log);
    Assert.Equal(42, await pipeline.MutateAsync(() => 42));
  }

  [Fact]
  public async Task FailedMutationPropagatesAndDiscardsItsNotifications() {
    var log = new List<string>();
    NfcMutationPipeline pipeline = null!;
    pipeline = new(new NfcEventDispatcher(), NullLogger.Instance, () => log.Add("committed"));

    await Assert.ThrowsAsync<InvalidOperationException>(() => pipeline.MutateAsync(() => {
      pipeline.Notify(() => log.Add("lost"));
      throw new InvalidOperationException();
    }));
    await pipeline.MutateAsync(() => { });

    Assert.Equal(["committed"], log);
  }

  [Fact]
  public async Task WhenIdleAwaitsTrackedWorkAndLogsItsFailure() {
    var logger = new RecordingLogger();
    var pipeline = new NfcMutationPipeline(new NfcEventDispatcher(), logger, () => { });
    var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    pipeline.Track(pending.Task);

    var idle = pipeline.WhenIdleAsync();
    await Task.Delay(20);
    Assert.False(idle.IsCompleted);
    pending.SetResult();
    await idle;

    pipeline.Track(Task.FromException(new InvalidOperationException("callback")));
    await Assert.ThrowsAsync<InvalidOperationException>(pipeline.WhenIdleAsync);
    await logger.Logged.Task.WaitAsync(TimeSpan.FromSeconds(5));
  }

  private sealed class RecordingLogger : ILogger {
    public TaskCompletionSource Logged { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
      Func<TState, Exception?, string> formatter) {
      if (logLevel == LogLevel.Error && exception is not null) Logged.TrySetResult();
    }
  }
}
