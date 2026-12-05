using Nementis.Maui.NFC;
using Nementis.Maui.NFC.ReferenceApp.Services;

namespace Nementis.Maui.NFC.ReferenceApp.Views;

/// <summary>
///   Displays the launch capture log, controls the automatic receiver and exposes the explicit take/continue actions used
///   to verify continuing with the launch tag on devices.
/// </summary>
public partial class LaunchPage : ContentPage {
  private readonly LaunchProbe _probe;
  private readonly INfcLaunchEntryService _launch;
  private readonly LaunchEntryReceiver _receiver;
  private CancellationTokenSource? _continuation;

  /// <summary>Connects the process-wide probe, the launch entry service and the automatic receiver.</summary>
  /// <param name="probe">The singleton that observed launches before this page existed.</param>
  /// <param name="launch">The service that delivers the pending entry and continues with its tag.</param>
  /// <param name="receiver">The receiver started at app startup when automatic receiving is on.</param>
  public LaunchPage(LaunchProbe probe, INfcLaunchEntryService launch, LaunchEntryReceiver receiver) {
    InitializeComponent();
    _probe = probe;
    _launch = launch;
    _receiver = receiver;
    BindingContext = probe;
    probe.Record("First page constructed");
  }

  private void OnClear(object? sender, EventArgs args) => _probe.Clear();

  // Applies at once: stopping leaves new entries pending for the Take button or the Android workbench drain.
  private void OnAutoReceiveToggled(object? sender, ToggledEventArgs args) {
    if (!args.Value) {
      _receiver.Stop();
      _probe.Record("Automatic receiving stopped: entries stay pending");
    }
    else if (!_receiver.IsStarted) {
      _probe.Record("Automatic receiving started");
      RunHandler(() => _receiver.StartAsync(CancellationToken.None));
    }
  }

  // Consumes the buffered entry exactly once; it never prints the URI, payload or tag identifier.
  private void OnTake(object? sender, EventArgs args) => RunHandler(TakeAsync);

  private async Task TakeAsync() {
    var result = await _launch.TakePendingAsync();
    if (!result.IsSuccess) {
      _probe.Record($"TAKE failed: {result.Error!.Code} / {result.Error.ReasonCode}");
      return;
    }
    if (result.Value is not { } entry) {
      _probe.Record("TAKE: nothing pending");
      return;
    }
    _probe.Accept(entry, "TAKEN");
  }

  // Keep the tag in the field for A9/I9 and remove it before tapping for A10/I10; Android then waits for a match.
  private void OnContinue(object? sender, EventArgs args) => RunHandler(ContinueAsync);

  private async Task ContinueAsync() {
    if (_probe.LatestEntry is not { } entry) {
      _probe.Record("CONTINUE: receive or take an entry first");
      return;
    }
    if (_continuation is not null) {
      _probe.Record("CONTINUE: already running");
      return;
    }
    _continuation = new CancellationTokenSource();
    _probe.Record("CONTINUE started (timeout 30s)");
    try {
      var result = await LaunchContinuation.ReadAgainAsync(_launch, entry, _continuation.Token);
      _probe.Record(result.Error is { } error
        ? $"CONTINUE failed: {error.Code} / {error.ReasonCode}"
        : $"CONTINUE matched: live read {result.Value.Message?.Records.Length ?? 0} records; session stopped");
    }
    catch (OperationCanceledException) {
      _probe.Record("CONTINUE cancelled");
    }
    catch (NotSupportedException exception) {
      _probe.Record($"CONTINUE: {exception.Message}");
    }
    finally {
      _continuation.Dispose();
      _continuation = null;
    }
  }

  private void OnCancelContinue(object? sender, EventArgs args) => _continuation?.Cancel();

  // Event handlers run their work here instead of in async void methods: a failure is logged, not a crash.
  private void RunHandler(Func<Task> work) =>
    SampleEvents.Run(work, error => _probe.Record(SampleEvents.Describe(error)));
}
