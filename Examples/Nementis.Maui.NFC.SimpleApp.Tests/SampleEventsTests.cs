using Nementis.Maui.NFC.Examples;
using Xunit;

namespace Nementis.Maui.NFC.SimpleApp.Tests;

/// <summary>Verifies that sample event handlers report exceptions instead of letting them escape like async void.</summary>
public sealed class SampleEventsTests {
  /// <summary>Reports a synchronous throw and a fault after an await, without rethrowing to the handler.</summary>
  /// <param name="afterAwait">Whether the work fails after its first await rather than before it.</param>
  /// <returns>Completion of the work and its report.</returns>
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task RunReportsExceptionInsteadOfThrowing(bool afterAwait) {
    var gate = new TaskCompletionSource();
    var reported = new TaskCompletionSource<Exception>();

    SampleEvents.Run(async () => {
      if (afterAwait) await gate.Task;
      throw new InvalidOperationException("boom");
    }, reported.SetResult);
    gate.SetResult();

    var error = Assert.IsType<InvalidOperationException>(await reported.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    Assert.Equal("boom", error.Message);
    Assert.Equal("Unexpected error: InvalidOperationException: boom", SampleEvents.Describe(error));
  }

  /// <summary>Starts the work synchronously so handler code before the first await keeps its UI ordering.</summary>
  [Fact]
  public void RunStartsWorkSynchronouslyAndDoesNotReportSuccess() {
    var started = false;
    Exception? reported = null;

    SampleEvents.Run(() => {
      started = true;
      return Task.CompletedTask;
    }, error => reported = error);

    Assert.True(started);
    Assert.Null(reported);
  }

  /// <summary>Awaits an asynchronous report, such as an alert, before the returned task completes.</summary>
  /// <returns>Completion of the work and its report.</returns>
  [Fact]
  public async Task RunAsyncAwaitsAsynchronousReport() {
    var alerted = false;

    await SampleEvents.RunAsync(() => throw new InvalidOperationException(), async _ => {
      await Task.Yield();
      alerted = true;
    });

    Assert.True(alerted);
  }
}
