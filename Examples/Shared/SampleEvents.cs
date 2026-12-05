namespace Nementis.Maui.NFC.Examples;

/// <summary>
///   Runs the asynchronous work of a UI event handler without an <c>async void</c> method, so an exception is reported
///   to the user instead of crashing the app.
/// </summary>
/// <remarks>
///   Event handlers must return <see langword="void"/>, and nothing observes an <c>async void</c> method: an exception
///   escaping it terminates the process. Keep the handler synchronous and pass its work here instead.
/// </remarks>
public static class SampleEvents {
  /// <summary>Starts the work on the caller's context and reports any exception through a synchronous callback.</summary>
  /// <param name="work">The handler's asynchronous work; it starts synchronously, before this method returns.</param>
  /// <param name="report">Shows the failure to the user; it runs on the handler's context.</param>
  public static void Run(Func<Task> work, Action<Exception> report) {
    ArgumentNullException.ThrowIfNull(work);
    ArgumentNullException.ThrowIfNull(report);
    _ = RunAsync(work, exception => {
      report(exception);
      return Task.CompletedTask;
    });
  }

  /// <summary>Starts the work on the caller's context and reports any exception through an asynchronous callback.</summary>
  /// <param name="work">The handler's asynchronous work; it starts synchronously, before this method returns.</param>
  /// <param name="report">Shows the failure to the user, for example with an alert; it runs on the handler's context.</param>
  public static void Run(Func<Task> work, Func<Exception, Task> report) {
    ArgumentNullException.ThrowIfNull(work);
    ArgumentNullException.ThrowIfNull(report);
    _ = RunAsync(work, report);
  }

  /// <summary>Awaits the work and hands any exception to the report callback instead of rethrowing it.</summary>
  /// <param name="work">The handler's asynchronous work.</param>
  /// <param name="report">Shows the failure to the user.</param>
  /// <returns>A task that completes after the work, or after the report of its failure.</returns>
  public static async Task RunAsync(Func<Task> work, Func<Exception, Task> report) {
    ArgumentNullException.ThrowIfNull(work);
    ArgumentNullException.ThrowIfNull(report);
    try { await work(); }
    catch (Exception exception) { await report(exception); }
  }

  /// <summary>Formats an unexpected failure for display without stack traces or tag data.</summary>
  /// <param name="exception">The failure caught by <see cref="Run(Func{Task}, Action{Exception})"/>.</param>
  /// <returns>The exception type and message.</returns>
  public static string Describe(Exception exception) {
    ArgumentNullException.ThrowIfNull(exception);
    return $"Unexpected error: {exception.GetType().Name}: {exception.Message}";
  }
}
