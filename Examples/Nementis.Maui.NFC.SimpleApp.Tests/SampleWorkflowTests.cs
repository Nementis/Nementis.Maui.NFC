using Xunit;

namespace Nementis.Maui.NFC.SimpleApp.Tests;

/// <summary>Exercises the actual sample ownership helper used when leaving and switching NFC example pages.</summary>
public sealed class SampleWorkflowTests {
  /// <summary>An untouched menu or page owns no workflow and requires no cancellation or native release.</summary>
  /// <returns>Completion of the idle ownership assertions.</returns>
  [Fact]
  public async Task IdleStopCompletesWithoutStartingWork() {
    var workflow = new SampleWorkflow();
    Assert.False(workflow.IsRunning);
    await workflow.StopAsync();
    Assert.False(workflow.IsRunning);
  }

  /// <summary>Rejects competing work until both the cancellation request and asynchronous cleanup complete.</summary>
  /// <returns>Completion of the ownership, cancellation and release assertions.</returns>
  [Fact]
  public async Task StopWaitsForCleanupAndDoesNotAdmitACompetingWorkflow() {
    var workflow = new SampleWorkflow();
    var started = Signal();
    var cleaning = Signal();
    var release = Signal();
    var completion = workflow.RunAsync(async token => {
      started.SetResult();
      try { await Task.Delay(Timeout.Infinite, token); }
      catch (OperationCanceledException) when (token.IsCancellationRequested) { }
      finally {
        cleaning.SetResult();
        await release.Task;
      }
    });
    try {
      await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
      Assert.True(workflow.IsRunning);
      var stopped = workflow.StopAsync();
      await cleaning.Task.WaitAsync(TimeSpan.FromSeconds(5));
      Assert.False(stopped.IsCompleted);
      Assert.True(workflow.IsRunning);
      Assert.Throws<InvalidOperationException>(() => { _ = workflow.RunAsync(_ => Task.CompletedTask); });
      Assert.Same(completion, stopped);
      Assert.Same(stopped, workflow.StopAsync());
      release.SetResult();
      await stopped.WaitAsync(TimeSpan.FromSeconds(5));
      Assert.False(workflow.IsRunning);
    }
    finally {
      release.TrySetResult();
      await workflow.StopAsync();
    }
  }

  /// <summary>Allows a later explicit scan only after the previous page's operation has released its resources.</summary>
  /// <returns>Completion of both independent workflow lifetimes.</returns>
  [Fact]
  public async Task ACompletedWorkflowCanBeUsedForAnotherExplicitRequest() {
    var workflow = new SampleWorkflow();
    await workflow.RunAsync(_ => Task.CompletedTask);
    Assert.False(workflow.IsRunning);
    var calls = 0;
    await workflow.RunAsync(token => {
      Assert.False(token.IsCancellationRequested);
      calls++;
      return Task.CompletedTask;
    });
    Assert.Equal(1, calls);
    await workflow.StopAsync();
  }

  /// <summary>Preserves execution and cleanup failures for both the submitting handler and navigation's drain.</summary>
  /// <param name="cleanup">Whether the failure represents resource disposal rather than application execution.</param>
  /// <returns>Completion of exact exception identity and released managed ownership assertions.</returns>
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task FailuresRemainObservableToSubmissionAndDeparture(bool cleanup) {
    var workflow = new SampleWorkflow();
    Exception failure = cleanup ? new IOException("Test release failure.") : new InvalidOperationException("Test workflow failure.");
    var completion = workflow.RunAsync(_ => Task.FromException(failure));
    Assert.Same(failure, await Record.ExceptionAsync(() => completion));
    Assert.Same(failure, await Record.ExceptionAsync(() => workflow.StopAsync()));
    Assert.False(workflow.IsRunning);
  }

  /// <summary>Waits for scan and connection cleanup independently before a navigation transition is considered drained.</summary>
  /// <returns>Completion of the same two-workflow drain used by the sample's shared scan page.</returns>
  [Fact]
  public async Task DepartureWaitsForBothScanAndOperationCleanup() {
    var scan = new SampleWorkflow();
    var operation = new SampleWorkflow();
    var scanStarted = Signal();
    var operationStarted = Signal();
    var scanRelease = Signal();
    var operationRelease = Signal();
    var scanning = scan.RunAsync(async _ => { scanStarted.SetResult(); await scanRelease.Task; });
    var exchanging = operation.RunAsync(async _ => { operationStarted.SetResult(); await operationRelease.Task; });
    try {
      await Task.WhenAll(scanStarted.Task, operationStarted.Task).WaitAsync(TimeSpan.FromSeconds(5));
      var departure = Task.WhenAll(scan.StopAsync(), operation.StopAsync());
      scanRelease.SetResult();
      await scanning.WaitAsync(TimeSpan.FromSeconds(5));
      Assert.False(departure.IsCompleted);
      Assert.True(operation.IsRunning);
      operationRelease.SetResult();
      await departure.WaitAsync(TimeSpan.FromSeconds(5));
      Assert.False(scan.IsRunning);
      Assert.False(operation.IsRunning);
    }
    finally {
      scanRelease.TrySetResult();
      operationRelease.TrySetResult();
      await Task.WhenAll(scanning, exchanging);
    }
  }

  /// <summary>Rejects a missing action before taking ownership and leaves the helper available.</summary>
  [Fact]
  public void RejectsNullWorkWithoutTakingOwnership() {
    var workflow = new SampleWorkflow();
    Assert.Throws<ArgumentNullException>(() => { _ = workflow.RunAsync(null!); });
    Assert.False(workflow.IsRunning);
  }

  /// <summary>Allocates deterministic test gates without running their continuations inside completion calls.</summary>
  /// <returns>A signal whose continuations are scheduled asynchronously.</returns>
  private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
