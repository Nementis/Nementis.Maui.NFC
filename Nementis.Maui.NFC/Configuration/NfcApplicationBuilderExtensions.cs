using Microsoft.Maui.Hosting;
using Microsoft.Maui.LifecycleEvents;

namespace Nementis.Maui.NFC.Configuration;

/// <summary>Installs headless NFC services and platform lifecycle/intent delivery once per MAUI host.</summary>
/// <remarks>
///   Setting <see cref="NfcIntegrationOptions.LaunchEntry"/> also installs the early capture of tag launches on Android
///   and iOS. The host configuration it needs is described in the
///   <see href="https://github.com/Nementis/Nementis.Maui.NFC/blob/main/Documentation/how-to/Launch-From-Tag.md">
///   launch-from-tag guide</see>.
/// </remarks>
public static class NfcApplicationBuilderExtensions {
  /// <summary>Registers the coordinator once and captures lifecycle before the service is first resolved.</summary>
  /// <param name="builder">The non-null MAUI application builder.</param>
  /// <param name="options">Optional integration settings; the first registration wins, including Android launch opt-in.</param>
  /// <returns>The same builder, without resolving a service or activating the NFC controller.</returns>
  /// <exception cref="ArgumentNullException">The builder is null.</exception>
  public static MauiAppBuilder UseNfc(this MauiAppBuilder builder, NfcIntegrationOptions? options = null) {
    ArgumentNullException.ThrowIfNull(builder);
    builder.Services.AddNfc(options);
    var registration = builder.Services.Select(service => service.ImplementationInstance)
      .OfType<NfcRegistration>().Single();
    if (registration.MauiConfigured) {
      return builder;
    }
    registration.MauiConfigured = true;
#if ANDROID
    var adapter = new Platforms.Android.NfcAndroidLifecycle(registration.Lifecycle, registration.Intents);
    builder.ConfigureLifecycleEvents(events => events.AddAndroid(android => android
      .OnCreate((activity, _) => adapter.Created(activity))
      .OnNewIntent(adapter.NewIntent)
      .OnResume(adapter.Resumed)
      .OnPause(adapter.Paused)
      .OnDestroy(adapter.Destroyed)));
#elif IOS
    NfcOwner? owner = null;
    builder.ConfigureLifecycleEvents(events => events.AddiOS(ios => ios
      .OnActivated(application => {
        if (owner is null) {
          owner = new(application);
          registration.Lifecycle.Created(owner);
        }
        registration.Lifecycle.Resumed(owner);
      })
      .OnResignActivation(_ => {
        if (owner is not null) {
          registration.Lifecycle.Paused(owner);
        }
      })
      .WillTerminate(_ => {
        if (owner is not null) {
          registration.Lifecycle.Destroyed(owner);
          owner = null;
        }
      })));
    if (registration.IosLaunch is { } inbox) {
      var launch = new Platforms.iOS.IosLaunchCallbacks<Foundation.NSUserActivity, Foundation.NSDictionary>(inbox,
        new Platforms.iOS.NativeIosUserActivitySource());
      builder.ConfigureLifecycleEvents(events => events.AddiOS(ios => ios
        .FinishedLaunching((application, options) => {
          launch.FinishedLaunching(application, options);
          // The launch itself always succeeds; returning false would stop iOS from continuing the host's activities.
          return true;
        })
        .ContinueUserActivity((application, activity, _) => launch.ContinueUserActivity(application, activity))
        .SceneWillConnect((scene, _, options) => launch.SceneWillConnect(scene,
          Platforms.iOS.NativeIosUserActivitySource.ConnectionActivities(options)))
        .SceneContinueUserActivity((scene, activity) => launch.SceneContinueUserActivity(scene, activity))
        .SceneDidDisconnect(scene => launch.SceneDidDisconnect(scene))));
    }
#endif
    return builder;
  }
}
