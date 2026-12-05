using Microsoft.Extensions.Logging;

namespace Nementis.Maui.NFC.ReferenceApp;

/// <summary>Creates a separate Shell/workbench owner per window using the shared library coordinator.</summary>
public partial class App : Application {
  /// <summary>Resolves each window's independent presentation graph.</summary>
  private readonly IServiceProvider _services;

  /// <summary>Loads application resources without starting NFC or requiring a native activity.</summary>
  /// <param name="services">The host's dependency-injection registrations.</param>
  public App(IServiceProvider services) {
    InitializeComponent();
    _services = services;
  }

  /// <summary>Starts receiving launch entries, which also takes the entry that launched the app.</summary>
  protected override void OnStart() {
    base.OnStart();
    var probe = _services.GetRequiredService<Services.LaunchProbe>();
    SampleEvents.Run(() => StartReceiverAsync(probe), error => probe.Record($"START failed: {SampleEvents.Describe(error)}"));
  }

  /// <summary>Starts the automatic receiver when the user left automatic receiving on.</summary>
  /// <param name="probe">The process-wide launch capture log that stores the setting.</param>
  /// <returns>Completion of the subscription and the initial take.</returns>
  private async Task StartReceiverAsync(Services.LaunchProbe probe) {
    var receiver = _services.GetRequiredService<Services.LaunchEntryReceiver>();
    #region snippet: start-receiver
    // Once at startup: StartAsync subscribes to EntryAvailable and takes the entry of a cold launch.
    if (probe.AutoReceive) await receiver.StartAsync();
    #endregion
  }

  /// <summary>Creates Shell and drains its ownership when the platform destroys the window.</summary>
  /// <param name="activationState">The optional native activation data.</param>
  /// <returns>A window whose workbench never transfers tag handles to another window.</returns>
  protected override Window CreateWindow(IActivationState? activationState) {
    var scope = _services.CreateScope();
    var shell = scope.ServiceProvider.GetRequiredService<AppShell>();
    var window = new Window(shell);
    // The window is going away, so a cleanup failure can only be logged, never shown.
    window.Destroying += (_, _) => SampleEvents.Run(async () => {
      try { await shell.CloseAsync(); }
      finally { scope.Dispose(); }
    }, error => _services.GetRequiredService<ILogger<App>>().LogError(error, "NFC cleanup failed while the window was destroyed."));
    return window;
  }
}
