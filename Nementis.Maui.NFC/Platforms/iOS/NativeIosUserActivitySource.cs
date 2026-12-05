using CoreNFC;
using Foundation;
using UIKit;

namespace Nementis.Maui.NFC.Platforms.iOS;

/// <summary>
///   The UIKit implementation of <see cref="IIosUserActivitySource{TActivity, TLaunchOptions}" />.
///   It reads only the activity data already delivered by iOS: no session is started, no RF I/O is performed,
///   no UI is shown and no service is resolved.
/// </summary>
internal sealed class NativeIosUserActivitySource
  : IIosUserActivitySource<NSUserActivity, NSDictionary> {
  private const string LaunchActivityKey = "UIApplicationLaunchOptionsUserActivityKey";

  /// <inheritdoc />
  public bool IsMainThread => NSThread.IsMain;

  /// <inheritdoc />
  public void PostToMainThread(Action action) => NSRunLoop.Main.BeginInvokeOnMainThread(action);

  /// <inheritdoc />
  /// <remarks>
  ///   The payload is read only for the activity type of background tag reading; <see cref="IosLaunchInbox" /> applies
  ///   the full acceptance rule. The native activity is kept only as an identity for duplicate suppression.
  /// </remarks>
  public IosLaunchActivity? Copy(NSUserActivity? activity) {
    if (activity is null) return null;
    var type = activity.ActivityType;
    var message = type == IosLaunchInbox.BrowsingWebActivityType
      ? CoreNfcNdefConversion.ToPortable(activity.GetNdefMessagePayload())
      : null;
    return new(activity, type, message, activity.WebPageUrl?.AbsoluteString);
  }

  /// <inheritdoc />
  public IosLaunchActivity? CopyLaunchActivity(NSDictionary? launchOptions) {
    var dictionary = launchOptions?[UIApplication.LaunchOptionsUserActivityDictionaryKey] as NSDictionary;
    return Copy(dictionary?[new NSString(LaunchActivityKey)] as NSUserActivity);
  }

  /// <summary>Gets the user activities of a scene's connection options without copying their content.</summary>
  /// <param name="connectionOptions">The native connection options.</param>
  /// <returns>The native activities, possibly empty.</returns>
  internal static NSUserActivity[] ConnectionActivities(UISceneConnectionOptions connectionOptions) {
    ArgumentNullException.ThrowIfNull(connectionOptions);
    return connectionOptions.UserActivities.ToArray();
  }
}
