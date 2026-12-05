using Nementis.Maui.NFC.ReferenceApp.ViewModels;
using Nementis.Maui.NFC.ReferenceApp.Views;

namespace Nementis.Maui.NFC.ReferenceApp;

/// <summary>Hosts diagnostics and the command workbench with awaited cleanup at every Shell navigation boundary.</summary>
public sealed class AppShell : Shell {
  /// <summary>Retains only this window's presentation/session ownership.</summary>
  private readonly WorkbenchViewModel _viewModel;
  /// <summary>Prevents late native navigation notifications from resubscribing a destroyed window.</summary>
  private bool _closed;

  /// <summary>Creates named Shell routes without starting NFC during navigation construction.</summary>
  /// <param name="viewModel">The window-local workbench using the app-wide NFC service.</param>
  /// <param name="interaction">The same scoped consent boundary injected into this window's view model.</param>
  /// <param name="probe">The process-wide launch capture log.</param>
  /// <param name="launch">The portable launch entry service used by the Launch tab.</param>
  /// <param name="receiver">The automatic launch-entry receiver controlled by the Launch tab.</param>
  public AppShell(WorkbenchViewModel viewModel, Services.ShellInteraction interaction, Services.LaunchProbe probe,
    NFC.INfcLaunchEntryService launch, Services.LaunchEntryReceiver receiver) {
    _viewModel = viewModel;
    interaction.Attach(this);
    FlyoutBehavior = FlyoutBehavior.Disabled;
    var tabs = new TabBar();
    tabs.Items.Add(new ShellContent { Title = "Diagnostics", Route = "diagnostics", Content = new DiagnosticsPage(viewModel) });
    tabs.Items.Add(new ShellContent { Title = "Workbench", Route = "workbench", Content = new WorkbenchPage(viewModel) });
    tabs.Items.Add(new ShellContent { Title = "Launch", Route = "launch", Content = new LaunchPage(probe, launch, receiver) });
    Items.Add(tabs);
    Navigating += OnNavigating;
    Navigated += OnNavigated;
  }

  /// <summary>Activates side-effect-free report subscriptions on first presentation.</summary>
  protected override void OnAppearing() {
    base.OnAppearing();
    if (!_closed) RunHandler(_viewModel.ActivateAsync);
  }

  /// <summary>Ends subscriptions and drains all owned operations when the native window is destroyed.</summary>
  /// <returns>The complete asynchronous release path.</returns>
  public Task CloseAsync() {
    _closed = true;
    Navigating -= OnNavigating;
    Navigated -= OnNavigated;
    return _viewModel.DeactivateAsync();
  }

  /// <summary>Defers navigation until the previous scan and operation have actually released their resources.</summary>
  /// <param name="sender">This Shell.</param>
  /// <param name="args">The cancellable navigation boundary.</param>
  private void OnNavigating(object? sender, ShellNavigatingEventArgs args) {
    var deferral = args.GetDeferral();
    RunHandler(async () => {
      try { await _viewModel.DeactivateAsync(); }
      finally { deferral.Complete(); }
    });
  }

  /// <summary>Resubscribes once after navigation; it never automatically reopens a native NFC sheet.</summary>
  /// <param name="sender">This Shell.</param>
  /// <param name="args">The committed route transition.</param>
  private void OnNavigated(object? sender, ShellNavigatedEventArgs args) {
    if (!_closed) RunHandler(_viewModel.ActivateAsync);
  }

  /// <summary>Runs a lifecycle or navigation handler without <c>async void</c> and shows any exception in an alert.</summary>
  /// <param name="work">The handler's asynchronous work, started synchronously on the UI thread.</param>
  private void RunHandler(Func<Task> work) =>
    SampleEvents.Run(work, error => DisplayAlertAsync("Unexpected error", SampleEvents.Describe(error), "OK"));
}
