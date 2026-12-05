using Microsoft.Extensions.Logging;
using Nementis.Maui.NFC.AndroidExtensions;
using Nementis.Maui.NFC.Configuration;

namespace Nementis.Maui.NFC.LaunchEvidenceApp;

public static class MauiProgram {
  public static MauiApp CreateMauiApp() {
    var builder = MauiApp.CreateBuilder();
    // LaunchEntry must be set at the first registration so cold launches are captured before DI and the first page.
    builder.UseMauiApp<App>().UseNfc(new AndroidNfcIntegrationOptions { LaunchEntry = new NfcLaunchEntryOptions() });
    builder.Services.AddTransient<EvidencePage>();
    builder.Logging.AddDebug();
    return builder.Build();
  }
}
