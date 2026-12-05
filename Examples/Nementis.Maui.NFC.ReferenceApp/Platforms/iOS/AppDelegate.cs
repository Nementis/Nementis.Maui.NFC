using Foundation;

namespace Nementis.Maui.NFC.ReferenceApp;

/// <summary>Bootstraps the Core NFC consumer with host-owned usage and entitlement configuration.</summary>
[Register("AppDelegate")]
public sealed class AppDelegate : MauiUIApplicationDelegate {
  /// <summary>Builds the DI host without presenting the Core NFC sheet.</summary>
  /// <returns>The configured reference application.</returns>
  protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}
