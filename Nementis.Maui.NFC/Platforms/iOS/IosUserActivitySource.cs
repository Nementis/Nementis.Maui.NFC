namespace Nementis.Maui.NFC.Platforms.iOS;

/// <summary>
///   The native seam between the UIKit launch callbacks and <see cref="IosLaunchInbox" />. It copies native activities
///   into plain <see cref="IosLaunchActivity" /> data and exposes the main thread, so the callback rules can be tested
///   without UIKit.
/// </summary>
/// <typeparam name="TActivity">The native user activity (<c>NSUserActivity</c>).</typeparam>
/// <typeparam name="TLaunchOptions">The native launch options (<c>NSDictionary</c>).</typeparam>
internal interface IIosUserActivitySource<in TActivity, in TLaunchOptions>
  where TActivity : class where TLaunchOptions : class {
  /// <summary>Gets whether the caller runs on the main thread.</summary>
  bool IsMainThread { get; }

  /// <summary>Queues an action on the main thread and returns without waiting for it.</summary>
  /// <param name="action">The action to run later on the main thread.</param>
  void PostToMainThread(Action action);

  /// <summary>Copies a native activity, including its <c>ndefMessagePayload</c>, without retaining native data.</summary>
  /// <param name="activity">The native activity, or null.</param>
  /// <returns>The copied activity, or null when none was given.</returns>
  IosLaunchActivity? Copy(TActivity? activity);

  /// <summary>Copies the activity stored under <c>UIApplicationLaunchOptionsUserActivityDictionaryKey</c>.</summary>
  /// <param name="launchOptions">The native launch options, or null.</param>
  /// <returns>The copied activity, or null when the launch carried none.</returns>
  IosLaunchActivity? CopyLaunchActivity(TLaunchOptions? launchOptions);
}

/// <summary>
///   Routes the four iOS launch callbacks to <see cref="IosLaunchInbox" />. Activities are copied immediately on
///   the calling thread; capture runs inline on the main thread, where UIKit invokes these delegates, and is otherwise
///   queued to the main thread without waiting, so a callback never blocks.
/// </summary>
/// <typeparam name="TActivity">The native user activity.</typeparam>
/// <typeparam name="TLaunchOptions">The native launch options.</typeparam>
/// <param name="inbox">The opt-in early inbox.</param>
/// <param name="source">The native seam.</param>
internal sealed class IosLaunchCallbacks<TActivity, TLaunchOptions>(
  IosLaunchInbox inbox, IIosUserActivitySource<TActivity, TLaunchOptions> source)
  where TActivity : class where TLaunchOptions : class {
  private readonly IosLaunchInbox _inbox = inbox ?? throw new ArgumentNullException(nameof(inbox));
  private readonly IIosUserActivitySource<TActivity, TLaunchOptions> _source =
    source ?? throw new ArgumentNullException(nameof(source));

  /// <summary>Handles <c>FinishedLaunching</c>: the launch-options activity is a cold entry.</summary>
  /// <param name="application">The application owner.</param>
  /// <param name="launchOptions">The launch options, or null.</param>
  /// <returns>True only for an accepted NFC entry.</returns>
  internal bool FinishedLaunching(object application, TLaunchOptions? launchOptions) {
    ArgumentNullException.ThrowIfNull(application);
    var activity = _source.CopyLaunchActivity(launchOptions);
    return Run(() => _inbox.Admits(activity), () => _inbox.CaptureLaunch(application, activity));
  }

  /// <summary>Handles <c>ContinueUserActivity</c>: a warm entry, unless the activity was already captured at launch.</summary>
  /// <param name="application">The application owner.</param>
  /// <param name="userActivity">The continued activity.</param>
  /// <returns>True only for an accepted NFC entry; false leaves the activity to the host's deep-link handling.</returns>
  internal bool ContinueUserActivity(object application, TActivity userActivity) {
    ArgumentNullException.ThrowIfNull(application);
    var activity = _source.Copy(userActivity);
    return Run(() => _inbox.Admits(activity), () => _inbox.CaptureContinue(application, activity));
  }

  /// <summary>Handles <c>SceneWillConnect</c>: cold for the first scene of the process, warm afterwards.</summary>
  /// <param name="scene">The connecting scene owner.</param>
  /// <param name="userActivities">The user activities of the scene's connection options.</param>
  /// <returns>True when at least one activity is an accepted NFC entry.</returns>
  internal bool SceneWillConnect(object scene, IEnumerable<TActivity> userActivities) {
    ArgumentNullException.ThrowIfNull(scene);
    ArgumentNullException.ThrowIfNull(userActivities);
    IReadOnlyList<IosLaunchActivity> activities = [.. userActivities.Select(_source.Copy).OfType<IosLaunchActivity>()];
    return Run(() => activities.Any(_inbox.Admits), () => _inbox.CaptureSceneConnect(scene, activities));
  }

  /// <summary>Handles <c>SceneContinueUserActivity</c>: always a warm entry.</summary>
  /// <param name="scene">The scene owner.</param>
  /// <param name="userActivity">The continued activity.</param>
  /// <returns>True only for an accepted NFC entry; false leaves the activity to the host's deep-link handling.</returns>
  internal bool SceneContinueUserActivity(object scene, TActivity userActivity) {
    ArgumentNullException.ThrowIfNull(scene);
    var activity = _source.Copy(userActivity);
    return Run(() => _inbox.Admits(activity), () => _inbox.CaptureSceneContinue(scene, activity));
  }

  /// <summary>Discards a scene's pending entry when the scene disconnects.</summary>
  /// <param name="scene">The disconnected scene.</param>
  internal void SceneDidDisconnect(object scene) {
    ArgumentNullException.ThrowIfNull(scene);
    Run(static () => false, () => {
      _inbox.Destroyed(scene);
      return false;
    });
  }

  private bool Run(Func<bool> predict, Func<bool> capture) {
    if (_source.IsMainThread) return capture();
    // Defensive path: UIKit calls these delegates on the main thread. The delegate still answers without waiting.
    var admitted = predict();
    _source.PostToMainThread(() => capture());
    return admitted;
  }
}
