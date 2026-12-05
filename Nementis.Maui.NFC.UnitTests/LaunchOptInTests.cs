using Microsoft.Extensions.DependencyInjection;
using Nementis.Maui.NFC.Configuration;
using Nementis.Maui.NFC.Platforms.iOS;

namespace Nementis.Maui.NFC.Tests;

public class LaunchOptInTests {
  private static readonly DateTimeOffset Now = new(2026, 11, 2, 10, 0, 0, TimeSpan.Zero);

  private static NfcNdefMessage UriMessage(string uri) => new([NfcNdefRtd.CreateUriRecord(uri)]);

  private static IosLaunchActivity Activity(string uri = "https://example.com/tag", object? identity = null) =>
    new(identity ?? new object(), IosLaunchInbox.BrowsingWebActivityType, UriMessage(uri), uri);

  [Fact]
  public void NoOptInResolvesToNoPolicy() => Assert.Null(NfcLaunchEntryResolution.Resolve(null, null));

  [Fact]
  public void ExplicitLaunchEntryIsKept() {
    var policy = new NfcLaunchEntryOptions();

    Assert.Same(policy, NfcLaunchEntryResolution.Resolve(policy, null));
    Assert.Same(policy, NfcLaunchEntryResolution.Resolve(policy, true));
  }

  [Fact]
  public void LegacyAndroidFlagAloneOptsInWithTheDefaultPolicy() =>
    Assert.NotNull(NfcLaunchEntryResolution.Resolve(null, true));

  [Fact]
  public void ExplicitFalseFlagAloneStaysOptedOut() => Assert.Null(NfcLaunchEntryResolution.Resolve(null, false));

  [Fact]
  public void ConflictingOptInAndExplicitFalseFlagFailsFastWithAnActionableMessage() {
    var error = Assert.Throws<ArgumentException>(() =>
      NfcLaunchEntryResolution.Resolve(new NfcLaunchEntryOptions(), false));

    Assert.Contains("LaunchEntry", error.Message);
    Assert.Contains("EnableIntentLaunch", error.Message);
  }

  private static readonly NfcLaunchEntryOptions[] InvalidPolicies = [
    new() { UriFilters = [new("HTTPS", "example.com", null)] },
    new() { UriFilters = [new("https:", "example.com", null)] },
    new() { UriFilters = [new("https", "", null)] },
    new() { UriFilters = [new("https", "example.com", "tag")] },
    new() { MimeTypes = ["text"] },
    new() { MimeTypes = ["text/"] },
    new() { MimeTypes = ["*/json"] }
  ];

  public static TheoryData<int> InvalidLaunchEntryPolicies {
    get {
      var data = new TheoryData<int>();
      for (var index = 0; index < InvalidPolicies.Length; index++) data.Add(index);
      return data;
    }
  }

  [Theory]
  [MemberData(nameof(InvalidLaunchEntryPolicies))]
  public void InvalidLaunchEntryPolicyFailsFastAtRegistration(int policy) {
    Assert.Throws<ArgumentException>(() => NfcLaunchEntryResolution.Resolve(InvalidPolicies[policy], null));
  }

  [Fact]
  public void ValidLaunchEntryPolicyIsAccepted() {
    var policy = new NfcLaunchEntryOptions {
      UriFilters = [new("https", "example.com", "/tag")],
      MimeTypes = ["text/plain", "application/json"]
    };

    Assert.Same(policy, NfcLaunchEntryResolution.Resolve(policy, null));
  }

  [Fact]
  public void RegistrationWithoutOptInHasNoLaunchPolicy() {
    var services = new ServiceCollection();
    services.AddNfc();

    Assert.Null(RegistrationOf(services).LaunchEntry);
  }

  [Fact]
  public void RegistrationWithOptInRetainsPolicyWithoutResolvingServices() {
    var policy = new NfcLaunchEntryOptions();
    var services = new ServiceCollection();
    services.AddNfc(new() { LaunchEntry = policy });

    Assert.Same(policy, RegistrationOf(services).LaunchEntry);
  }

  [Fact]
  public void FirstRegistrationWins() {
    var policy = new NfcLaunchEntryOptions();
    var services = new ServiceCollection();
    services.AddNfc(new() { LaunchEntry = policy });
    services.AddNfc();
    services.AddNfc(new() { LaunchEntry = new() });

    Assert.Same(policy, RegistrationOf(services).LaunchEntry);
  }

  [Fact]
  public void FirstRegistrationWithoutOptInIsNotUpgradedByALaterOne() {
    var services = new ServiceCollection();
    services.AddNfc();
    services.AddNfc(new() { LaunchEntry = new() });

    Assert.Null(RegistrationOf(services).LaunchEntry);
  }

  [Fact]
  public void UseNfcCarriesTheOptInWithoutCreatingTheCoordinator() {
    var builder = Microsoft.Maui.Hosting.MauiApp.CreateBuilder();
    builder.UseNfc(new() { LaunchEntry = new() });

    Assert.NotNull(RegistrationOf(builder.Services).LaunchEntry);
    Assert.DoesNotContain(builder.Services, service => service.ImplementationInstance is NfcCoordinator);
  }

  [Fact]
  public void ColdLaunchActivityIsCopiedAndConsumedOnce() {
    var inbox = new IosLaunchInbox(() => Now);
    var application = new object();

    Assert.True(inbox.CaptureLaunch(application, Activity()));
    var entry = inbox.TakePending(application);

    Assert.NotNull(entry);
    Assert.Equal(NfcLaunchActivation.Cold, entry.Activation);
    Assert.Equal(Now, entry.ReceivedAt);
    Assert.Equal("https://example.com/tag", entry.PrimaryUri);
    Assert.Null(inbox.TakePending(application));
  }

  [Fact]
  public void ContinuedActivityIsWarm() {
    var inbox = new IosLaunchInbox(() => Now);
    var application = new object();

    Assert.True(inbox.CaptureContinue(application, Activity()));

    Assert.Equal(NfcLaunchActivation.Warm, inbox.TakePending(application)?.Activation);
  }

  [Fact]
  public void SameNativeActivityDeliveredTwiceCreatesOneEntry() {
    var inbox = new IosLaunchInbox(() => Now);
    var application = new object();
    var native = new object();

    Assert.True(inbox.CaptureLaunch(application, Activity(identity: native)));
    var first = inbox.TakePending(application);
    Assert.True(inbox.CaptureContinue(application, Activity(identity: native)));

    Assert.NotNull(first);
    Assert.Equal(NfcLaunchActivation.Cold, first.Activation);
    Assert.Null(inbox.TakePending(application));
  }

  [Fact]
  public void NewerActivityReplacesTheUnconsumedPendingEntry() {
    var inbox = new IosLaunchInbox(() => Now);
    var application = new object();

    inbox.CaptureLaunch(application, Activity("https://example.com/first"));
    inbox.CaptureContinue(application, Activity("https://example.com/second"));

    var entry = inbox.TakePending(application);
    Assert.Equal("https://example.com/second", entry?.PrimaryUri);
    Assert.Null(inbox.TakePending(application));
  }

  [Fact]
  public void ActivitiesWithoutNdefStayWithTheHost() {
    var inbox = new IosLaunchInbox(() => Now);
    var application = new object();

    Assert.False(inbox.CaptureLaunch(application, null));
    Assert.False(inbox.CaptureContinue(application,
      new(new object(), IosLaunchInbox.BrowsingWebActivityType, null, "https://example.com/deep-link")));
    Assert.Null(inbox.TakePending(application));
  }

  [Fact]
  public void FirstSceneIsColdAndLaterScenesAreWarmWithIndependentEntries() {
    var inbox = new IosLaunchInbox(() => Now);
    var first = new object();
    var second = new object();

    Assert.True(inbox.CaptureSceneConnect(first, [Activity("https://example.com/a")]));
    Assert.True(inbox.CaptureSceneConnect(second, [Activity("https://example.com/b")]));

    Assert.Equal(NfcLaunchActivation.Cold, inbox.TakePending(first)?.Activation);
    var warm = inbox.TakePending(second);
    Assert.Equal(NfcLaunchActivation.Warm, warm?.Activation);
    Assert.Equal("https://example.com/b", warm?.PrimaryUri);
  }

  [Fact]
  public void SceneContinuationIsWarmAndDestroyedOwnerDiscardsItsPendingEntry() {
    var inbox = new IosLaunchInbox(() => Now);
    var scene = new object();

    Assert.True(inbox.CaptureSceneContinue(scene, Activity()));
    inbox.Destroyed(scene);

    Assert.Null(inbox.TakePending(scene));
  }

  [Fact]
  public void SceneConnectWithoutNfcActivitiesIsNotAccepted() {
    var inbox = new IosLaunchInbox(() => Now);
    var scene = new object();

    Assert.False(inbox.CaptureSceneConnect(scene, []));
    Assert.Null(inbox.TakePending(scene));
  }

  [Fact]
  public void ObservedReportsCapturedDuplicateAndIgnoredWithoutExposingNativeObjects() {
    var inbox = new IosLaunchInbox(() => Now);
    var seen = new List<IosLaunchObservation>();
    inbox.Observed += seen.Add;
    var application = new object();
    var native = new object();

    inbox.CaptureLaunch(application, Activity(identity: native));
    inbox.CaptureContinue(application, Activity(identity: native));
    inbox.CaptureContinue(application,
      new(new object(), IosLaunchInbox.BrowsingWebActivityType, null, "https://example.com/deep-link"));
    inbox.CaptureLaunch(application, null);

    Assert.Equal([IosLaunchOutcome.Captured, IosLaunchOutcome.Duplicate, IosLaunchOutcome.Ignored],
      seen.Select(item => item.Outcome));
    Assert.Equal(NfcLaunchActivation.Cold, seen[0].Activation);
    Assert.NotNull(seen[0].EntryId);
    Assert.Equal(1, seen[0].RecordCount);
    Assert.Null(seen[1].EntryId);
    Assert.Null(seen[2].EntryId);
    Assert.Equal(0, seen[2].RecordCount);
    Assert.All(seen, item => Assert.DoesNotContain("example.com", item.ToString(), StringComparison.Ordinal));
  }

  private static NfcRegistration RegistrationOf(IServiceCollection services) =>
    services.Select(service => service.ImplementationInstance).OfType<NfcRegistration>().Single();
}
