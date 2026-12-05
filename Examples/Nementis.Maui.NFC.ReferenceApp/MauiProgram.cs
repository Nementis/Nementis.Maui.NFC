using Microsoft.Extensions.Logging;
using Nementis.Maui.NFC.Configuration;
using Nementis.Maui.NFC.ReferenceApp.Models;
using Nementis.Maui.NFC.ReferenceApp.Services;
using Nementis.Maui.NFC.ReferenceApp.ViewModels;

namespace Nementis.Maui.NFC.ReferenceApp;

/// <summary>Registers one NFC owner, testable view models and Shell presentation without starting discovery.</summary>
public static class MauiProgram {
  /// <summary>Creates the Android/iOS reference host using the public library registration.</summary>
  /// <returns>The dependency-injected MAUI application.</returns>
  public static MauiApp CreateMauiApp() {
    var builder = MauiApp.CreateBuilder();
    // Created before registration so the opt-in and every early capture are recorded in this process.
    var launch = new LaunchProbe();
    builder.Services.AddSingleton(launch);
    builder.Services.AddSingleton<CompletionObserver>();
    builder.Services.AddSingleton<INfcOperationObserver>(services => services.GetRequiredService<CompletionObserver>());
    NFC.NfcLaunchEntryOptions? launchEntry = launch.EffectiveOptIn ? LaunchSetup.CreateOptions() : null;
    builder.UseMauiApp<App>().UseNfc(
#if ANDROID
      new NFC.AndroidExtensions.AndroidNfcIntegrationOptions { LaunchEntry = launchEntry }
#elif IOS
      new NFC.IosExtensions.IosNfcIntegrationOptions { ReaderSessionFormats = ["TAG"], LaunchEntry = launchEntry }
#endif
    );
#if IOS
    builder.Services.Select(service => service.ImplementationInstance).OfType<NFC.Configuration.NfcRegistration>()
      .Single().IosLaunch?.Observed += launch.Observe;
#endif
    launch.Record($"Registered; LaunchEntry {(launchEntry is null ? "null (opted out)" : "set (opted in, filtered)")}");
    builder.Services.AddSingleton(services => new LaunchEntryReceiver(services.GetRequiredService<INfcLaunchEntryService>(),
      launch.ReceiveAsync, error => launch.Record($"RECEIVE failed: {error.Code} / {error.ReasonCode}"),
      exception => launch.Record($"RECEIVE failed: {SampleEvents.Describe(exception)}")));
    builder.Services.AddScoped<ShellInteraction>();
    builder.Services.AddScoped<IUserInteraction>(services => services.GetRequiredService<ShellInteraction>());
    builder.Services.AddScoped<ScanConfiguration>(_ => PlatformConfiguration.Create());
    builder.Services.AddScoped(services => new WorkbenchViewModel(
      services.GetRequiredService<INfcService>(), services.GetRequiredService<IUserInteraction>(),
      services.GetRequiredService<CompletionObserver>(), services.GetRequiredService<ScanConfiguration>(),
      services.GetRequiredService<ILogger<WorkbenchViewModel>>(),
#if IOS
      systemSheet: true
#else
      systemSheet: false
#endif
#if ANDROID
      , nativeOperations: (notify, subscriptions) => Platforms.AndroidOperations.Create(
        services.GetRequiredService<NFC.AndroidExtensions.IAndroidNfcAdapterManagement>(), notify, subscriptions)
      , deliverPending: services.GetRequiredService<NFC.AndroidExtensions.AndroidNfcIntentDelivery>().DeliverPendingAsync
      , subscribeNative: notify => {
        var management = services.GetRequiredService<NFC.AndroidExtensions.IAndroidNfcAdapterManagement>();
        EventHandler<NFC.AndroidExtensions.AndroidNfcAdapterStateChangedEventArgs> changed =
          (_, args) => notify($"Native adapter state: {args.Previous} -> {args.Current}");
        management.StateChanged += changed;
        return () => management.StateChanged -= changed;
      }
#endif
    ));
    builder.Services.AddScoped<AppShell>();
    builder.Logging.AddDebug();
    return builder.Build();
  }
}
