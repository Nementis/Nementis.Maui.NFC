using Android.App;
using Android.Runtime;

namespace Nementis.Maui.NFC.LaunchEvidenceApp;

[Application]
public sealed class MainApplication(IntPtr handle, JniHandleOwnership ownership) : MauiApplication(handle, ownership) {
  protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}
