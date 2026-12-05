using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Nementis.Maui.NFC.Configuration;

/// <summary>Headless registration of the NFC services. No registration resolves an activity or starts a scanner.</summary>
public static class NfcServiceCollectionExtensions {
  /// <summary>Registers one headless coordinator with exclusive Android
  ///   backends, iOS Core NFC, or a truthful unsupported provider.</summary>
  /// <param name="services">The host service collection; existing explicit service/provider replacements are preserved.</param>
  /// <param name="options">Finite owner-activation settings; the first registration wins.</param>
  /// <returns>The same service collection.</returns>
  /// <exception cref="ArgumentNullException">The service collection is null.</exception>
  public static IServiceCollection AddNfc(this IServiceCollection services, NfcIntegrationOptions? options = null) {
    ArgumentNullException.ThrowIfNull(services);
    if (services.Any(service => service.ServiceType == typeof(NfcRegistration))) {
      return services;
    }
    var registration = new NfcRegistration(options);
    services.AddSingleton(registration);
    services.AddSingleton(registration.Lifecycle);
    services.TryAddSingleton(options ?? new NfcIntegrationOptions());
#if ANDROID
    services.AddSingleton(registration.Intents);
    services.TryAddSingleton<Platforms.Android.IAndroidDispatchApi, Platforms.Android.AndroidDispatchApi>();
    services.TryAddSingleton<Platforms.Android.IAndroidForegroundDispatchAdapter, Platforms.Android.AndroidForegroundDispatchAdapter>();
    services.TryAddSingleton(provider => new AndroidExtensions.AndroidNfcIntentDelivery(
      registration.Intents, provider.GetRequiredService<INfcEventDispatcher>(),
      provider.GetRequiredService<NfcOperationExecutor>()));
    services.TryAddSingleton<Platforms.Android.IAndroidReaderApi, Platforms.Android.AndroidReaderApi>();
    services.TryAddSingleton<Platforms.Android.IAndroidReaderModeAdapter, Platforms.Android.AndroidReaderModeAdapter>();
    services.TryAddSingleton<Platforms.Android.IAndroidNfcAdapterApi, Platforms.Android.AndroidNfcAdapterApi>();
    services.TryAddSingleton<AndroidExtensions.IAndroidNfcAdapterManagement, Platforms.Android.AndroidNfcAdapterManagement>();
    services.TryAddSingleton<Platforms.Android.IAndroidLaunchManifestProbe, Platforms.Android.AndroidLaunchManifestProbe>();
    services.TryAddSingleton<INfcPlatformProvider>(provider => {
      _ = provider.GetRequiredService<Platforms.Android.IAndroidNfcAdapterApi>();
      return new Platforms.Android.AndroidReaderModeProvider(
        provider.GetRequiredService<Platforms.Android.IAndroidReaderModeAdapter>(),
        provider.GetRequiredService<Platforms.Android.IAndroidForegroundDispatchAdapter>(),
        registration.LaunchEntry, provider.GetRequiredService<Platforms.Android.IAndroidLaunchManifestProbe>());
    });
#elif IOS
    services.TryAddSingleton<Platforms.iOS.IIosNfcReaderApi>(_ => new Platforms.iOS.CoreNfcReaderApi(
      options as IosExtensions.IosNfcIntegrationOptions ?? new IosExtensions.IosNfcIntegrationOptions()));
    services.TryAddSingleton<INfcPlatformProvider>(provider => new Platforms.iOS.IosNfcProvider(
      provider.GetRequiredService<Platforms.iOS.IIosNfcReaderApi>(), registration.LaunchEntry is not null,
      registration.LaunchEntry, NfcLaunchHostConfiguration.Read(System.Reflection.Assembly.GetEntryAssembly())));
#else
    services.TryAddSingleton<INfcPlatformProvider, UnavailableNfcPlatformProvider>();
#endif
    services.TryAddSingleton<INfcEventDispatcher>(_ => new NfcEventDispatcher(
#if ANDROID || IOS
      notification => Microsoft.Maui.ApplicationModel.MainThread.InvokeOnMainThreadAsync(notification)
#endif
    ));
    services.AddLogging();
    services.TryAddSingleton<NfcOperationExecutor>();
    services.TryAddSingleton<INfcLaunchEntryService>(provider => new NfcLaunchEntryService(
      registration.LaunchBuffer,
#if ANDROID
      NfcLaunchEntryCapabilities.Android(registration.LaunchEntry is not null),
#elif IOS
      NfcLaunchEntryCapabilities.Ios(registration.LaunchEntry is not null),
#else
      NfcLaunchEntryCapabilities.NotImplemented,
#endif
      () => registration.Lifecycle.Current.Owner?.NativeOwner,
      provider.GetRequiredService<INfcEventDispatcher>(), provider.GetRequiredService<NfcOperationExecutor>(),
      new NfcLaunchContinuationServices(() => provider.GetRequiredService<INfcService>(),
#if ANDROID
        new AndroidExtensions.AndroidLaunchContinuationPlatform(registration.Intents)),
#else
        NfcDefaultLaunchContinuationPlatform.Instance),
#endif
#if ANDROID || IOS
      // The service reports the same live row (adapter state, restriction) as the provider snapshot.
      () => provider.GetRequiredService<INfcPlatformProvider>().Capabilities.Features
        .FirstOrDefault(feature => feature.Feature == NfcFeature.LaunchEntry)));
#else
      null));
#endif
    if (!services.Any(service => service.ServiceType == typeof(INfcService))) {
      services.TryAddSingleton<NfcCoordinator>();
      services.TryAddSingleton<INfcService>(provider => provider.GetRequiredService<NfcCoordinator>());
      services.TryAddSingleton<INfcSessionCoordinator>(provider => provider.GetRequiredService<NfcCoordinator>());
      services.TryAddSingleton<INfcOperationSubmitter>(provider => provider.GetRequiredService<NfcCoordinator>());
    }
    return services;
  }
}

/// <summary>Retains idempotent registration and pre-resolution lifecycle/intent state.</summary>
internal sealed class NfcRegistration {
  /// <summary>Creates lifecycle storage without resolving native services.</summary>
  /// <param name="options">The first registration's integration policy, or null for defaults.</param>
  /// <exception cref="ArgumentException"><c>LaunchEntry</c> is combined with
  ///   an explicit Android <c>EnableIntentLaunch = false</c>.</exception>
  internal NfcRegistration(NfcIntegrationOptions? options) {
    bool? enableIntentLaunch = null;
#if ANDROID
    enableIntentLaunch = (options as AndroidExtensions.AndroidNfcIntegrationOptions)?.ExplicitEnableIntentLaunch;
#endif
    LaunchEntry = NfcLaunchEntryResolution.Resolve(options?.LaunchEntry, enableIntentLaunch);
#if ANDROID || IOS
    if (LaunchEntry is not null) {
      LaunchBuffer = new() { Accept = NfcLaunchEntryResolution.CreateAcceptanceRule(LaunchEntry) };
    }
#endif
#if ANDROID
    Intents = new(Lifecycle, LaunchEntry is not null, LaunchBuffer);
#elif IOS
    if (LaunchBuffer is not null) {
      IosLaunch = new(buffer: LaunchBuffer);
    }
#endif
  }
  /// <summary>Gets the resolved launch-entry opt-in, or null when the host did not opt in.</summary>
  internal NfcLaunchEntryOptions? LaunchEntry { get; }
  /// <summary>
  ///   Gets the launch buffer shared by the platform inbox, <see cref="INfcLaunchEntryService"/> and the Android drain,
  ///   or null when the host did not opt in or the target has no launch-entry implementation.
  /// </summary>
  internal NfcLaunchEntryBuffer? LaunchBuffer { get; }
  /// <summary>Gets the lifecycle store shared by the builder callbacks and DI coordinator.</summary>
  internal NfcLifecycle Lifecycle { get; } = new();
  /// <summary>Gets or sets whether MAUI lifecycle delegates have already been installed.</summary>
  internal bool MauiConfigured { get; set; }
#if ANDROID
  /// <summary>Gets the opt-in intent buffer installed before any service is resolved.</summary>
  internal AndroidExtensions.AndroidIntentInbox Intents { get; }
#elif IOS
  /// <summary>Gets the early background-reading activity buffer, or null when the host did not opt in.</summary>
  internal Platforms.iOS.IosLaunchInbox? IosLaunch { get; }
#endif
}
