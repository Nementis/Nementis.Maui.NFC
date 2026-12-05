using Android.App;
using Android.Runtime;

namespace Nementis.Maui.NFC.SimpleApp;

[Application]
public class MainApplication : MauiApplication {
  public MainApplication(IntPtr handle, JniHandleOwnership ownership)
      : base(handle, ownership) {
  }

  protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}
