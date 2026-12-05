namespace Nementis.Maui.NFC.Tests;

public class NfcLaunchEntryTests {
  private static readonly string[] AndroidTechnologies = ["android.nfc.tech.NfcA", "android.nfc.tech.Ndef"];
  private static readonly string[] EntryProperties = [
    "Activation:NfcLaunchActivation", "CanContinueWithTag:Boolean", "Id:Guid", "Ndef:NfcNdefData",
    "PrimaryUri:String", "ReceivedAt:DateTimeOffset", "Snapshot:NfcTagSnapshot", "Source:NfcLaunchSource"
  ];

  private static readonly DateTimeOffset Captured = new(2026, 11, 2, 10, 0, 0, TimeSpan.Zero);

  // Plain-data stand-ins for the native objects the platform layers will read.
  private sealed record FakeAndroidIntent(string Action, NfcNdefMessage[]? NdefMessages, bool HasTagHandle = true);

  private sealed record FakeIosActivity(string ActivityType, string? WebpageUrl, NfcNdefMessage? NdefMessagePayload);

  private static NfcLaunchSource AndroidSource(string action) => action switch {
    "android.nfc.action.NDEF_DISCOVERED" => NfcLaunchSource.AndroidNdefDiscovered,
    "android.nfc.action.TECH_DISCOVERED" => NfcLaunchSource.AndroidTechDiscovered,
    "android.nfc.action.TAG_DISCOVERED" => NfcLaunchSource.AndroidTagDiscovered,
    _ => NfcLaunchSource.AndroidViewWithTag
  };

  private static NfcTagSnapshot AndroidSnapshot(NfcNdefMessage? message) => new(
    [0x04, 0xA1, 0xB2, 0xC3], ["android.nfc.tech.NfcA", "android.nfc.tech.Ndef"], [NfcProtocol.Ndef],
    new(NfcNdefSupport.Supported, true, 137, true, NfcDataProvenance.Cached),
    new(message is null ? NfcDataProvenance.NoData : NfcDataProvenance.Cached, message));

  private static NfcLaunchEntry FromIntent(FakeAndroidIntent intent, NfcLaunchActivation activation) {
    var first = intent.NdefMessages?.FirstOrDefault();
    return NfcLaunchEntry.FromAndroid(AndroidSource(intent.Action), activation, Captured, first,
      AndroidSnapshot(first), intent.HasTagHandle);
  }

  private static NfcLaunchEntry FromActivity(FakeIosActivity activity, NfcLaunchActivation activation) =>
    NfcLaunchEntry.FromIos(activation, Captured, activity.NdefMessagePayload, activity.WebpageUrl);

  private static NfcNdefMessage UriMessage(string uri) => new([NfcNdefRtd.CreateUriRecord(uri)]);

  private static NfcNdefRecord MalformedUri() => new(NfcNdefTypeNameFormat.WellKnown, [0x55], null, [0x24, 0x41]);

  [Theory]
  [InlineData("android.nfc.action.NDEF_DISCOVERED", NfcLaunchSource.AndroidNdefDiscovered, NfcLaunchActivation.Cold)]
  [InlineData("android.nfc.action.TECH_DISCOVERED", NfcLaunchSource.AndroidTechDiscovered, NfcLaunchActivation.Warm)]
  [InlineData("android.nfc.action.TAG_DISCOVERED", NfcLaunchSource.AndroidTagDiscovered, NfcLaunchActivation.Cold)]
  [InlineData("android.intent.action.VIEW", NfcLaunchSource.AndroidViewWithTag, NfcLaunchActivation.Warm)]
  public void AndroidIntentProjectsEveryMemberOfTheTable(
    string action, NfcLaunchSource source, NfcLaunchActivation activation) {
    var message = UriMessage("https://example.com/tag");
    var entry = FromIntent(new(action, [message]), activation);

    Assert.NotEqual(Guid.Empty, entry.Id);
    Assert.Equal(source, entry.Source);
    Assert.Equal(activation, entry.Activation);
    Assert.Equal(Captured, entry.ReceivedAt);
    Assert.Equal(NfcDataProvenance.Cached, entry.Ndef.Provenance);
    Assert.Same(message, entry.Ndef.Message);
    Assert.Equal("https://example.com/tag", entry.PrimaryUri);
    Assert.NotNull(entry.Snapshot);
    Assert.Equal(new byte[] { 0x04, 0xA1, 0xB2, 0xC3 }, entry.Snapshot.Identifier.ToArray());
    Assert.Equal(AndroidTechnologies, entry.Snapshot.Technologies.ToArray());
    Assert.True(entry.CanContinueWithTag);
  }

  [Fact]
  public void AndroidIntentUsesOnlyTheFirstMessageAndTheFirstUriRecord() {
    var first = new NfcNdefMessage([
      NfcNdefRtd.CreateTextRecord("hello"), NfcNdefRtd.CreateUriRecord("https://first.example/a"),
      NfcNdefRtd.CreateUriRecord("https://second.example/b")]);
    var entry = FromIntent(new("android.nfc.action.NDEF_DISCOVERED", [first, UriMessage("https://other.example/")]),
      NfcLaunchActivation.Cold);

    Assert.Same(first, entry.Ndef.Message);
    Assert.Equal("https://first.example/a", entry.PrimaryUri);
  }

  [Fact]
  public void AndroidIntentWithoutNdefReportsNoDataAndNoPrimaryUriButKeepsSnapshot() {
    foreach (var messages in new NfcNdefMessage[]?[] { null, [] }) {
      var entry = FromIntent(new("android.nfc.action.TECH_DISCOVERED", messages), NfcLaunchActivation.Cold);

      Assert.Equal(new(NfcDataProvenance.NoData, null), entry.Ndef);
      Assert.Null(entry.PrimaryUri);
      Assert.NotNull(entry.Snapshot);
    }
  }

  [Fact]
  public void AndroidEntryWithoutRetainedHandleCannotContinueWithTag() {
    var entry = FromIntent(new("android.nfc.action.TAG_DISCOVERED", null, false), NfcLaunchActivation.Warm);

    Assert.False(entry.CanContinueWithTag);
    Assert.NotNull(entry.Snapshot);
  }

  [Fact]
  public void MalformedAndroidUriRecordYieldsNullPrimaryUriWithoutThrowing() {
    var message = new NfcNdefMessage([MalformedUri(), NfcNdefRtd.CreateUriRecord("https://later.example/")]);
    var entry = FromIntent(new("android.nfc.action.NDEF_DISCOVERED", [message]), NfcLaunchActivation.Cold);

    Assert.Null(entry.PrimaryUri);
    Assert.Same(message, entry.Ndef.Message);
  }

  [Theory]
  [InlineData(NfcLaunchActivation.Cold)]
  [InlineData(NfcLaunchActivation.Warm)]
  public void IosActivityProjectsEveryMemberOfTheTable(NfcLaunchActivation activation) {
    var message = UriMessage("https://example.com/tag");
    var entry = FromActivity(new("NSUserActivityTypeBrowsingWeb", "https://example.com/tag", message), activation);

    Assert.NotEqual(Guid.Empty, entry.Id);
    Assert.Equal(NfcLaunchSource.IosBackgroundTagReading, entry.Source);
    Assert.Equal(activation, entry.Activation);
    Assert.Equal(Captured, entry.ReceivedAt);
    Assert.Equal(NfcDataProvenance.Cached, entry.Ndef.Provenance);
    Assert.Same(message, entry.Ndef.Message);
    Assert.Equal("https://example.com/tag", entry.PrimaryUri);
    Assert.Null(entry.Snapshot);
    Assert.False(entry.CanContinueWithTag);
  }

  [Fact]
  public void IosActivityWithoutPayloadOrUrlHasNoDataAndNoPrimaryUri() {
    var entry = FromActivity(new("NSUserActivityTypeBrowsingWeb", null, null), NfcLaunchActivation.Cold);

    Assert.Equal(new(NfcDataProvenance.NoData, null), entry.Ndef);
    Assert.Null(entry.PrimaryUri);
    Assert.Null(entry.Snapshot);
    Assert.False(entry.CanContinueWithTag);
  }

  [Fact]
  public void SharedCodeDetectsAndroidOnlyDataFromTheSnapshotAlone() {
    var message = UriMessage("https://example.com/tag");
    var android = FromIntent(new("android.nfc.action.NDEF_DISCOVERED", [message]), NfcLaunchActivation.Cold);
    var ios = FromActivity(new("NSUserActivityTypeBrowsingWeb", "https://example.com/tag", message), NfcLaunchActivation.Cold);

    Assert.True(android.Snapshot is not null);
    Assert.True(ios.Snapshot is null);
  }

  [Fact]
  public void EachNativeDeliveryReceivesANewIdUnlessOneIsSupplied() {
    var intent = new FakeAndroidIntent("android.nfc.action.NDEF_DISCOVERED", null);
    var supplied = Guid.NewGuid();

    Assert.NotEqual(FromIntent(intent, NfcLaunchActivation.Cold).Id, FromIntent(intent, NfcLaunchActivation.Cold).Id);
    Assert.Equal(supplied, NfcLaunchEntry.FromIos(NfcLaunchActivation.Cold, Captured, null, null, supplied).Id);
  }

  [Fact]
  public void EntryIsAnImmutableRecordThatExposesNoNativeTypes() {
    var type = typeof(NfcLaunchEntry);
    var properties = type.GetProperties();

    Assert.All(properties, property => Assert.True(property.SetMethod is null || property.SetMethod.ReturnParameter
      .GetRequiredCustomModifiers().Any(modifier => modifier.Name == "IsExternalInit")));
    Assert.Equal(EntryProperties,
      properties.Where(property => property.Name != "EqualityContract")
        .Select(property => $"{property.Name}:{property.PropertyType.Name}").Order(StringComparer.Ordinal));
  }

  [Fact]
  public void FactoriesRejectInvalidArguments() {
    var snapshot = AndroidSnapshot(null);

    Assert.Throws<ArgumentNullException>(() => NfcLaunchEntry.FromAndroid(
      NfcLaunchSource.AndroidNdefDiscovered, NfcLaunchActivation.Cold, Captured, null, null!, true));
    Assert.Throws<ArgumentOutOfRangeException>(() => NfcLaunchEntry.FromAndroid(
      NfcLaunchSource.IosBackgroundTagReading, NfcLaunchActivation.Cold, Captured, null, snapshot, true));
    Assert.Throws<ArgumentOutOfRangeException>(() => NfcLaunchEntry.FromAndroid(
      (NfcLaunchSource)99, NfcLaunchActivation.Cold, Captured, null, snapshot, true));
    Assert.Throws<ArgumentOutOfRangeException>(() => NfcLaunchEntry.FromAndroid(
      NfcLaunchSource.AndroidNdefDiscovered, (NfcLaunchActivation)9, Captured, null, snapshot, true));
    Assert.Throws<ArgumentOutOfRangeException>(() => NfcLaunchEntry.FromIos(
      (NfcLaunchActivation)9, Captured, null, null));
  }
}
