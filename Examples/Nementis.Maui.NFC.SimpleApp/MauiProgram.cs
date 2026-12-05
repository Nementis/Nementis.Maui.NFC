using Microsoft.Extensions.Logging;
using Nementis.Maui.NFC.Configuration;

namespace Nementis.Maui.NFC.SimpleApp;

/// <summary>Registers the headless NFC coordinator and the independently owned sample pages.</summary>
public static class MauiProgram {
  /// <summary>Builds the host without scanning or requiring a current native activity.</summary>
  /// <returns>The configured MAUI application with menu, portable and Android-only examples.</returns>
  public static MauiApp CreateMauiApp() {
    var builder = MauiApp.CreateBuilder();
    builder.Services.AddSingleton<Nementis.Maui.NFC.Examples.CompletionObserver>();
    builder.Services.AddSingleton<INfcOperationObserver>(services =>
      services.GetRequiredService<Nementis.Maui.NFC.Examples.CompletionObserver>());
    builder.UseMauiApp<App>().UseNfc(
#if IOS
      new IosExtensions.IosNfcIntegrationOptions { ReaderSessionFormats = ["TAG"] }
#endif
    );
    builder.Services.AddTransient<MainPage>();
    builder.Services.AddTransient<NdefPage>();
    builder.Services.AddTransient<ProtocolPage>();
    builder.Services.AddTransient<IosSessionPage>();
    builder.Services.AddTransient<AndroidRawPage>();
    builder.Services.AddTransient<AndroidMifarePage>();
    builder.Services.AddTransient<AndroidManagementPage>();
    builder.Logging.AddDebug();
    return builder.Build();
  }
}
