using Android.App;
using Android.Runtime;

namespace Nementis.Maui.NFC.ReferenceApp;

/// <summary>Bootstraps the reference host without manually forwarding or duplicating NFC lifecycle callbacks.</summary>
/// <param name="handle">The native application handle.</param>
/// <param name="ownership">The JNI handle ownership policy.</param>
[Application]
public sealed class MainApplication(IntPtr handle, JniHandleOwnership ownership) : MauiApplication(handle, ownership) {
  /// <summary>Builds the dependency-injected application and one NFC coordinator.</summary>
  /// <returns>The configured MAUI host.</returns>
  protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}
