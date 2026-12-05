using Microsoft.Extensions.Logging;
using Nementis.Maui.NFC.Examples;

namespace Nementis.Maui.NFC.SimpleApp;

/// <summary>Hosts the navigation menu and releases its active example when the window is destroyed.</summary>
public partial class App : Application {
  /// <summary>Resolves a separate navigation root for each application window.</summary>
  private readonly IServiceProvider _services;

  /// <summary>Initializes application resources without starting discovery.</summary>
  /// <param name="services">The host's page registrations.</param>
  public App(IServiceProvider services) {
    InitializeComponent();
    _services = services;
  }

  /// <summary>Creates a navigation stack whose examples use the same library-owned coordinator.</summary>
  /// <param name="activationState">The optional platform activation state.</param>
  /// <returns>A window with independent page ownership and explicit destruction cleanup.</returns>
  protected override Window CreateWindow(IActivationState? activationState) {
    var page = _services.GetRequiredService<MainPage>();
    var window = new Window(new NavigationPage(page));
    // The window is going away, so a cleanup failure can only be logged, never shown.
    window.Destroying += (_, _) => SampleEvents.Run(page.StopScanningAsync, error =>
      _services.GetRequiredService<ILogger<App>>().LogError(error, "NFC cleanup failed while the window was destroyed."));
    return window;
  }
}
