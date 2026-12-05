using Nementis.Maui.NFC.Platforms.iOS;

namespace Nementis.Maui.NFC.Tests;

/// <summary>Tests of the routing of the four iOS launch callbacks to <see cref="IosLaunchInbox" />.</summary>
public class IosLaunchCallbackTests {
  private static readonly DateTimeOffset Now = new(2026, 11, 2, 10, 0, 0, TimeSpan.Zero);

  /// <summary>The launch-options activity is captured as a cold entry.</summary>
  [Fact]
  public void FinishedLaunchingCapturesAColdEntry() {
    var (inbox, callbacks, _) = Create();
    var application = new object();

    Assert.True(callbacks.FinishedLaunching(application, new(TagReading())));

    var entry = inbox.TakePending(application);
    Assert.Equal(NfcLaunchActivation.Cold, entry?.Activation);
    Assert.Equal("https://example.com/tag", entry?.PrimaryUri);
  }

  /// <summary>Launches without an activity, or without launch options, are not NFC entries.</summary>
  [Fact]
  public void FinishedLaunchingWithoutActivityIsNotAnEntry() {
    var (inbox, callbacks, _) = Create();
    var application = new object();

    Assert.False(callbacks.FinishedLaunching(application, null));
    Assert.False(callbacks.FinishedLaunching(application, new(null)));
    Assert.Null(inbox.TakePending(application));
  }

  /// <summary>An application-delegate continuation is a warm entry.</summary>
  [Fact]
  public void ContinueUserActivityCapturesAWarmEntry() {
    var (inbox, callbacks, _) = Create();
    var application = new object();

    Assert.True(callbacks.ContinueUserActivity(application, TagReading()));

    Assert.Equal(NfcLaunchActivation.Warm, inbox.TakePending(application)?.Activation);
  }

  /// <summary>The first connecting scene is cold, later scenes are warm with their own entries.</summary>
  [Fact]
  public void SceneWillConnectIsColdForTheFirstSceneAndWarmAfterwards() {
    var (inbox, callbacks, _) = Create();
    var first = new object();
    var second = new object();

    Assert.True(callbacks.SceneWillConnect(first, [TagReading("https://example.com/a")]));
    Assert.True(callbacks.SceneWillConnect(second, [SafariLink(), TagReading("https://example.com/b")]));

    Assert.Equal(NfcLaunchActivation.Cold, inbox.TakePending(first)?.Activation);
    var warm = inbox.TakePending(second);
    Assert.Equal(NfcLaunchActivation.Warm, warm?.Activation);
    Assert.Equal("https://example.com/b", warm?.PrimaryUri);
  }

  /// <summary>A scene connecting without NFC activities is left to the host.</summary>
  [Fact]
  public void SceneWillConnectWithoutNfcActivitiesIsNotAnEntry() {
    var (inbox, callbacks, _) = Create();
    var scene = new object();

    Assert.False(callbacks.SceneWillConnect(scene, []));
    Assert.False(callbacks.SceneWillConnect(scene, [SafariLink()]));
    Assert.Null(inbox.TakePending(scene));
  }

  /// <summary>A scene continuation is a warm entry.</summary>
  [Fact]
  public void SceneContinueUserActivityCapturesAWarmEntry() {
    var (inbox, callbacks, _) = Create();
    var scene = new object();

    Assert.True(callbacks.SceneContinueUserActivity(scene, TagReading()));

    Assert.Equal(NfcLaunchActivation.Warm, inbox.TakePending(scene)?.Activation);
  }

  /// <summary>The same native activity delivered by more than one callback creates exactly one entry.</summary>
  [Fact]
  public void SameActivityAcrossCallbacksCreatesOneEntry() {
    var (inbox, callbacks, _) = Create();
    var application = new object();
    var scene = new object();
    var activity = TagReading();
    var observed = new List<IosLaunchOutcome>();
    inbox.Observed += observation => observed.Add(observation.Outcome);

    Assert.True(callbacks.FinishedLaunching(application, new(activity)));
    var first = inbox.TakePending(application);
    Assert.True(callbacks.ContinueUserActivity(application, activity));
    Assert.True(callbacks.SceneWillConnect(scene, [activity]));
    Assert.True(callbacks.SceneContinueUserActivity(scene, activity));

    Assert.Equal(NfcLaunchActivation.Cold, first?.Activation);
    Assert.Null(inbox.TakePending(application));
    Assert.Null(inbox.TakePending(scene));
    Assert.Equal([IosLaunchOutcome.Captured, IosLaunchOutcome.Duplicate, IosLaunchOutcome.Duplicate,
      IosLaunchOutcome.Duplicate], observed);
  }

  /// <summary>Safari-style links, other activity types and activities without NDEF return false to the host.</summary>
  [Fact]
  public void NonNfcActivitiesPassThroughToTheHost() {
    var (inbox, callbacks, _) = Create();
    var application = new object();
    var scene = new object();

    Assert.False(callbacks.ContinueUserActivity(application, SafariLink()));
    Assert.False(callbacks.ContinueUserActivity(application,
      new("com.example.app.handoff", "https://example.com/tag", true)));
    Assert.False(callbacks.SceneContinueUserActivity(scene, SafariLink()));
    Assert.False(callbacks.FinishedLaunching(application, new(SafariLink())));

    Assert.Null(inbox.TakePending(application));
    Assert.Null(inbox.TakePending(scene));
  }

  /// <summary>Readings rejected by the launch filters are not buffered and stay with the host, also when repeated.</summary>
  [Fact]
  public void FilterRejectedReadingsPassThroughToTheHost() {
    var buffer = new NfcLaunchEntryBuffer { Accept = _ => false };
    var (inbox, callbacks, _) = Create(buffer);
    var application = new object();
    var scene = new object();
    var activity = TagReading();

    Assert.False(callbacks.FinishedLaunching(application, new(activity)));
    Assert.False(callbacks.ContinueUserActivity(application, activity));
    Assert.False(callbacks.SceneWillConnect(scene, [TagReading()]));
    Assert.False(callbacks.SceneContinueUserActivity(scene, TagReading()));

    Assert.Null(inbox.TakePending(application));
    Assert.Null(inbox.TakePending(scene));
  }

  /// <summary>A disconnected scene discards its pending entry.</summary>
  [Fact]
  public void SceneDidDisconnectDiscardsThePendingEntry() {
    var (inbox, callbacks, _) = Create();
    var scene = new object();

    Assert.True(callbacks.SceneContinueUserActivity(scene, TagReading()));
    callbacks.SceneDidDisconnect(scene);

    Assert.Null(inbox.TakePending(scene));
  }

  /// <summary>
  ///   Off the main thread the callbacks copy the activity at once, answer with the predicted decision without waiting,
  ///   and capture only when the main thread runs the posted work.
  /// </summary>
  [Fact]
  public void OffMainThreadCallbacksCopyImmediatelyAndNeverWait() {
    var (inbox, callbacks, source) = Create();
    source.IsMainThread = false;
    var application = new object();
    var scene = new object();
    var activity = TagReading("https://example.com/original");

    Assert.True(callbacks.ContinueUserActivity(application, activity));
    Assert.True(callbacks.SceneWillConnect(scene, [TagReading()]));
    Assert.False(callbacks.SceneContinueUserActivity(scene, SafariLink()));
    activity.Url = "https://example.com/mutated-after-callback";

    Assert.Equal(3, source.Posted.Count);
    Assert.Equal(3, source.Copies);
    Assert.Null(inbox.TakePending(application));
    source.RunPosted();

    Assert.Equal("https://example.com/original", inbox.TakePending(application)?.PrimaryUri);
    Assert.Equal(NfcLaunchActivation.Cold, inbox.TakePending(scene)?.Activation);
  }

  /// <summary>
  ///   Without scenes, iOS passes the launch activity again to <c>ContinueUserActivity</c> as a new instance with the same
  ///   content: one tap must give one cold entry. A later identical tap is a new warm entry.
  /// </summary>
  [Fact]
  public void LaunchContinuationWithANewInstanceIsTheSameDelivery() {
    var now = Now;
    var observed = new List<IosLaunchOutcome>();
    var inbox = new IosLaunchInbox(() => now);
    inbox.Observed += observation => observed.Add(observation.Outcome);
    var callbacks = new IosLaunchCallbacks<FakeActivity, FakeLaunchOptions>(inbox, new FakeSource());
    var application = new object();

    Assert.True(callbacks.FinishedLaunching(application, new(TagReading())));
    Assert.True(callbacks.ContinueUserActivity(application, TagReading()));

    Assert.Equal(NfcLaunchActivation.Cold, inbox.TakePending(application)?.Activation);
    Assert.Null(inbox.TakePending(application));
    Assert.Equal([IosLaunchOutcome.Captured, IosLaunchOutcome.Duplicate], observed);

    Assert.True(callbacks.ContinueUserActivity(application, TagReading()));
    Assert.Equal(NfcLaunchActivation.Warm, inbox.TakePending(application)?.Activation);
  }

  /// <summary>The launch match needs the same content within the window; otherwise the continuation is a warm entry.</summary>
  /// <param name="otherUri">Whether the continuation carries another URI.</param>
  /// <param name="late">Whether the continuation arrives after the window.</param>
  [Theory]
  [InlineData(true, false)]
  [InlineData(false, true)]
  public void LaunchContinuationWithOtherContentOrLateIsANewEntry(bool otherUri, bool late) {
    var now = Now;
    var inbox = new IosLaunchInbox(() => now);
    var callbacks = new IosLaunchCallbacks<FakeActivity, FakeLaunchOptions>(inbox, new FakeSource());
    var application = new object();
    Assert.True(callbacks.FinishedLaunching(application, new(TagReading())));
    Assert.NotNull(inbox.TakePending(application));
    if (late) now += IosLaunchInbox.LaunchContinuationWindow + TimeSpan.FromSeconds(1);

    Assert.True(callbacks.ContinueUserActivity(application,
      TagReading(otherUri ? "https://example.com/other" : "https://example.com/tag")));

    Assert.Equal(NfcLaunchActivation.Warm, inbox.TakePending(application)?.Activation);
  }

  /// <summary>Off the main thread, a repeated or filter-rejected activity is predicted with the original decision.</summary>
  [Fact]
  public void OffMainThreadPredictionMatchesTheCaptureDecision() {
    var buffer = new NfcLaunchEntryBuffer();
    var (inbox, callbacks, source) = Create(buffer);
    var application = new object();
    var activity = TagReading();
    Assert.True(callbacks.FinishedLaunching(application, new(activity)));
    Assert.NotNull(inbox.TakePending(application));
    source.IsMainThread = false;

    Assert.True(callbacks.ContinueUserActivity(application, activity));
    buffer.Accept = _ => false;
    Assert.False(callbacks.ContinueUserActivity(application, TagReading()));
    Assert.True(callbacks.ContinueUserActivity(application, activity));
    source.RunPosted();

    Assert.Null(inbox.TakePending(application));
  }

  /// <summary>Scene disconnection off the main thread is posted rather than run inline.</summary>
  [Fact]
  public void OffMainThreadDisconnectIsPosted() {
    var (inbox, callbacks, source) = Create();
    var scene = new object();
    Assert.True(callbacks.SceneContinueUserActivity(scene, TagReading()));
    source.IsMainThread = false;

    callbacks.SceneDidDisconnect(scene);
    Assert.Single(source.Posted);
    source.RunPosted();

    Assert.Null(inbox.TakePending(scene));
  }

  /// <summary>Null arguments fail fast.</summary>
  [Fact]
  public void NullArgumentsAreRejected() {
    var (inbox, callbacks, source) = Create();

    Assert.Throws<ArgumentNullException>(() =>
      new IosLaunchCallbacks<FakeActivity, FakeLaunchOptions>(null!, source));
    Assert.Throws<ArgumentNullException>(() =>
      new IosLaunchCallbacks<FakeActivity, FakeLaunchOptions>(inbox, null!));
    Assert.Throws<ArgumentNullException>(() => callbacks.FinishedLaunching(null!, null));
    Assert.Throws<ArgumentNullException>(() => callbacks.SceneWillConnect(new object(), null!));
    Assert.Throws<ArgumentNullException>(() => callbacks.SceneDidDisconnect(null!));
  }

  private static (IosLaunchInbox Inbox, IosLaunchCallbacks<FakeActivity, FakeLaunchOptions>
    Callbacks, FakeSource Source) Create(NfcLaunchEntryBuffer? buffer = null) {
    var inbox = new IosLaunchInbox(() => Now, buffer);
    var source = new FakeSource();
    return (inbox, new(inbox, source), source);
  }

  private static FakeActivity TagReading(string uri = "https://example.com/tag") =>
    new(IosLaunchInbox.BrowsingWebActivityType, uri, true);

  private static FakeActivity SafariLink() =>
    new(IosLaunchInbox.BrowsingWebActivityType, "https://example.com/deep-link", false);

  /// <summary>A mutable stand-in for <c>NSUserActivity</c>.</summary>
  /// <param name="type">The activity type.</param>
  /// <param name="url">The tag URI, also used as the web page URL.</param>
  /// <param name="hasNdef">Whether the activity carries an <c>ndefMessagePayload</c>.</param>
  public sealed class FakeActivity(string type, string url, bool hasNdef) {
    /// <summary>Gets the activity type.</summary>
    public string Type { get; } = type;

    /// <summary>Gets or sets the tag URI.</summary>
    public string Url { get; set; } = url;

    /// <summary>Gets whether the activity carries NDEF.</summary>
    public bool HasNdef { get; } = hasNdef;
  }

  /// <summary>A stand-in for the launch options dictionary.</summary>
  /// <param name="activity">The activity under the user activity key, or null.</param>
  public sealed class FakeLaunchOptions(FakeActivity? activity) {
    /// <summary>Gets the stored activity.</summary>
    public FakeActivity? Activity { get; } = activity;
  }

  private sealed class FakeSource : IIosUserActivitySource<FakeActivity, FakeLaunchOptions> {
    public Queue<Action> Posted { get; } = new();
    public int Copies { get; private set; }
    public bool IsMainThread { get; set; } = true;

    public void PostToMainThread(Action action) => Posted.Enqueue(action);

    public void RunPosted() {
      while (Posted.TryDequeue(out var action)) action();
    }

    public IosLaunchActivity? Copy(FakeActivity? activity) {
      if (activity is null) return null;
      Copies++;
      var ndef = activity.HasNdef ? new NfcNdefMessage([NfcNdefRtd.CreateUriRecord(activity.Url)]) : null;
      return new(activity, activity.Type, ndef, activity.Url);
    }

    public IosLaunchActivity? CopyLaunchActivity(FakeLaunchOptions? launchOptions) => Copy(launchOptions?.Activity);
  }
}
