using Nementis.Maui.NFC.AndroidExtensions;
using Nementis.Maui.NFC.LaunchConformance;
using Nementis.Maui.NFC.Platforms.iOS;

namespace Nementis.Maui.NFC.UnitTests;

/// <summary>
///   The shared launch fixtures give the same portable outcome on the Android and iOS inboxes wherever the
///   parity matrix says "Same", and the documented outcome where it does not. The iOS side is the real
///   <see cref="IosLaunchInbox"/>; the Android side is the portable half of <c>AndroidIntentInbox</c>
///   (<see cref="AndroidLaunchProjection"/>), whose native half runs the same fixtures in <c>DispatchInstrumentation</c>.
/// </summary>
public class LaunchEntryConformanceTests {
  private static readonly DateTimeOffset Now = new(2026, 11, 15, 9, 0, 0, TimeSpan.Zero);
  private static readonly byte[] TagId = [0x04, 0x17, 0xB6];
  private const string Technology = "android.nfc.tech.Ndef";
  private const string Component = "org.example/.MainActivity";

  /// <summary>Gets every fixture with both activations.</summary>
  public static TheoryData<string, NfcLaunchActivation> Deliveries {
    get {
      var data = new TheoryData<string, NfcLaunchActivation>();
      foreach (var fixture in LaunchEntryFixture.All) {
        data.Add(fixture.Name, NfcLaunchActivation.Cold);
        data.Add(fixture.Name, NfcLaunchActivation.Warm);
      }
      return data;
    }
  }

  /// <summary>The same fixture produces the portable outcome required by the parity matrix on both inboxes.</summary>
  /// <param name="name">The fixture name.</param>
  /// <param name="activation">The activation of the delivery.</param>
  [Theory]
  [MemberData(nameof(Deliveries))]
  public void SameFixtureHasTheParityOutcomeOnAndroidAndIos(string name, NfcLaunchActivation activation) {
    var fixture = LaunchEntryFixture.Named(name);

    var android = ThroughAndroid(fixture, activation);
    var ios = ThroughIos(fixture, activation);

    var expected = fixture.ExpectedOutcome(activation);
    Assert.Equal(fixture.CapturedOnAndroid ? expected : null, LaunchPortableOutcome.Of(android));
    Assert.Equal(fixture.CapturedOnIos ? expected : null, LaunchPortableOutcome.Of(ios));
    if (fixture.Parity == LaunchFixtureParity.Same) {
      Assert.Equal(LaunchPortableOutcome.Of(android), LaunchPortableOutcome.Of(ios));
    }
  }

  /// <summary>Captured entries differ only in the documented Android-only data and platform source.</summary>
  /// <param name="name">The fixture name.</param>
  /// <param name="activation">The activation of the delivery.</param>
  [Theory]
  [MemberData(nameof(Deliveries))]
  public void OnlyTheDocumentedPlatformDataDiffers(string name, NfcLaunchActivation activation) {
    var fixture = LaunchEntryFixture.Named(name);

    if (ThroughAndroid(fixture, activation) is { } android) {
      Assert.Equal(AndroidLaunchProjection.Source(fixture.AndroidAction), android.Source);
      Assert.True(android.CanContinueWithTag);
      Assert.Equal(TagId, android.Snapshot!.Identifier);
      var details = android.GetAndroidDetails();
      Assert.NotNull(details);
      Assert.Equal(fixture.AndroidAction, details.Action);
      Assert.Equal(fixture.Message is null ? 0 : 1, details.NdefMessages.Length);
      Assert.Equal(fixture.AndroidDataUri, details.DataUri);
      Assert.Equal([Technology], details.Technologies.ToArray());
      Assert.Equal(Component, details.ComponentName);
    }
    if (ThroughIos(fixture, activation) is { } ios) {
      Assert.Equal(NfcLaunchSource.IosBackgroundTagReading, ios.Source);
      Assert.False(ios.CanContinueWithTag);
      Assert.Null(ios.Snapshot);
      Assert.Null(ios.GetAndroidDetails());
    }
  }

  /// <summary>Only the three discovery actions, and <c>ACTION_VIEW</c> with <c>EXTRA_TAG</c>, are NFC entries.</summary>
  /// <param name="action">The intent action.</param>
  /// <param name="hasTag">Whether the intent carries <c>EXTRA_TAG</c>.</param>
  /// <param name="expected">Whether the intent is an NFC entry.</param>
  /// <param name="source">The launch source of an accepted action.</param>
  [Theory]
  [InlineData(AndroidLaunchProjection.ActionNdefDiscovered, false, true, NfcLaunchSource.AndroidNdefDiscovered)]
  [InlineData(AndroidLaunchProjection.ActionTechDiscovered, false, true, NfcLaunchSource.AndroidTechDiscovered)]
  [InlineData(AndroidLaunchProjection.ActionTagDiscovered, false, true, NfcLaunchSource.AndroidTagDiscovered)]
  [InlineData(AndroidLaunchProjection.ActionView, true, true, NfcLaunchSource.AndroidViewWithTag)]
  [InlineData(AndroidLaunchProjection.ActionView, false, false, null)]
  [InlineData("android.intent.action.MAIN", true, false, null)]
  [InlineData(null, true, false, null)]
  public void AndroidEntryActionsMatchTheNativeInbox(string? action, bool hasTag, bool expected, NfcLaunchSource? source) {
    var tagQueried = false;

    Assert.Equal(expected, AndroidLaunchProjection.IsNfcEntry(action, () => {
      tagQueried = true;
      return hasTag;
    }));
    Assert.Equal(action == AndroidLaunchProjection.ActionView, tagQueried);
    if (source is { } value) Assert.Equal(value, AndroidLaunchProjection.Source(action!));
  }

  /// <summary>Projects one fixture through the portable half of the Android inbox and the shared buffer.</summary>
  /// <param name="fixture">The fixture.</param>
  /// <param name="activation">The activation of the delivery.</param>
  /// <returns>The buffered entry, or null when the intent is not an NFC entry.</returns>
  private static NfcLaunchEntry? ThroughAndroid(LaunchEntryFixture fixture, NfcLaunchActivation activation) {
    if (!AndroidLaunchProjection.IsNfcEntry(fixture.AndroidAction, () => fixture.AndroidHasTag)) return null;
    var details = new AndroidNfcLaunchDetails(fixture.AndroidAction, fixture.Message is null ? [] : [fixture.Message],
      TagId, [Technology], fixture.AndroidDataUri, null, Component);
    var snapshot = new NfcTagSnapshot(TagId, [Technology], [NfcProtocol.Ndef],
      new(NfcNdefSupport.NotInspected, null, null, null, NfcDataProvenance.NotInspected),
      new(NfcDataProvenance.NoData, null));
    var buffer = new NfcLaunchEntryBuffer();
    var owner = new object();
    Assert.True(buffer.Buffer(owner,
      NfcLaunchSlot.ForEntry(AndroidLaunchProjection.Project(details, activation, Now, snapshot, true))));
    return buffer.Take(owner)?.Entry;
  }

  /// <summary>Delivers one fixture to the iOS inbox through the launch or continuation callback.</summary>
  /// <param name="fixture">The fixture.</param>
  /// <param name="activation">Cold delivers through launch options, warm through a continuation.</param>
  /// <returns>The pending entry, or null when the activity stayed with the host.</returns>
  private static NfcLaunchEntry? ThroughIos(LaunchEntryFixture fixture, NfcLaunchActivation activation) {
    var inbox = new IosLaunchInbox(() => Now, new());
    var owner = new object();
    var activity = new IosLaunchActivity(new object(), IosLaunchInbox.BrowsingWebActivityType, fixture.Message,
      fixture.IosWebpageUrl);
    var captured = activation == NfcLaunchActivation.Cold
      ? inbox.CaptureLaunch(owner, activity) : inbox.CaptureContinue(owner, activity);
    var entry = inbox.TakePending(owner);
    Assert.Equal(captured, entry is not null);
    return entry;
  }
}
