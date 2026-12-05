using Nementis.Maui.NFC.AndroidExtensions;
using Nementis.Maui.NFC.Platforms.iOS;

namespace Nementis.Maui.NFC.UnitTests;

/// <summary>
///   The portable content filters (MIME on any record, URI on the primary URI) give the same accept/reject
///   outcome on the Android and iOS inboxes for the same delivered message. Android's native inbox needs an
///   <c>Intent</c>, so the Android side runs the same copied data through the inbox's portable projection
///   (<see cref="AndroidLaunchProjection"/>) into the shared buffer; the iOS side goes through the real
///   <see cref="IosLaunchInbox"/>.
/// </summary>
public class LaunchContentRoutingConformanceTests {
  private static readonly DateTimeOffset Now = new(2026, 11, 6, 10, 0, 0, TimeSpan.Zero);

  private static readonly NfcLaunchEntryOptions Filters = new() {
    UriFilters = [new("https", "example.com", "/tag")],
    MimeTypes = ["application/vnd.example"]
  };

  /// <summary>Gets the shared fixture messages and their expected portable outcome.</summary>
  public static TheoryData<string, bool> Fixtures => new() {
    { "uri-first", true },
    { "uri-first-other-host", false },
    { "mime-only", true },
    { "mime-after-foreign-uri", true },
    { "mime-other-type", false },
    { "uri-first-with-aar", true },
    { "aar-only", false },
    { "empty-record", false },
    { "malformed-uri", false },
    { "safari-style-no-ndef", false }
  };

  /// <summary>The same fixture produces the same accept/reject result on both platform inboxes.</summary>
  /// <param name="name">The fixture name.</param>
  /// <param name="expected">The expected shared outcome.</param>
  [Theory]
  [MemberData(nameof(Fixtures))]
  public void SameFixtureHasSameOutcomeOnAndroidAndIos(string name, bool expected) {
    var message = Message(name);

    Assert.Equal(expected, AcceptedByAndroid(message));
    Assert.Equal(expected, AcceptedByIos(message));
  }

  /// <summary>A MIME filter matches any record of the iOS message after launch, not only the first one.</summary>
  [Fact]
  public void IosEvaluatesMimeFiltersOnAllRecordsAfterLaunch() {
    var buffer = new NfcLaunchEntryBuffer { Accept = NfcLaunchEntryResolution.CreateAcceptanceRule(Filters) };
    var inbox = new IosLaunchInbox(() => Now, buffer);
    var owner = new object();
    var message = Message("mime-after-foreign-uri");

    Assert.True(inbox.CaptureLaunch(owner, Activity(message)));
    var entry = inbox.TakePending(owner);

    Assert.NotNull(entry);
    Assert.Equal("https://other.example/x", entry.PrimaryUri);
    Assert.Equal(2, entry.Ndef.Message?.Records.Length);
  }

  /// <summary>Without any filter the iOS inbox still rejects non-NFC universal links, which stay with the host.</summary>
  [Fact]
  public void IosKeepsSafariStyleLinksWithTheHostWhateverTheFilters() {
    var inbox = new IosLaunchInbox(() => Now, new());

    Assert.False(inbox.CaptureLaunch(new object(), Activity(null)));
  }

  private static bool AcceptedByIos(NfcNdefMessage? message) {
    var buffer = new NfcLaunchEntryBuffer { Accept = NfcLaunchEntryResolution.CreateAcceptanceRule(Filters) };
    return new IosLaunchInbox(() => Now, buffer).CaptureLaunch(new object(), Activity(message));
  }

  private static bool AcceptedByAndroid(NfcNdefMessage? message) {
    var buffer = new NfcLaunchEntryBuffer { Accept = NfcLaunchEntryResolution.CreateAcceptanceRule(Filters) };
    var snapshot = new NfcTagSnapshot(
      [0x01], ["android.nfc.tech.Ndef"], [NfcProtocol.Ndef],
      new(NfcNdefSupport.NotInspected, null, null, null, NfcDataProvenance.NotInspected),
      new(NfcDataProvenance.NoData, null));
    var details = new AndroidNfcLaunchDetails(AndroidLaunchProjection.ActionNdefDiscovered,
      message is null ? [] : [message], null, ["android.nfc.tech.Ndef"], null, null, null);
    var entry = AndroidLaunchProjection.Project(details, NfcLaunchActivation.Warm, Now, snapshot, false);
    return buffer.Buffer(new object(), NfcLaunchSlot.ForEntry(entry));
  }

  private static IosLaunchActivity Activity(NfcNdefMessage? message) => new(
    new object(), IosLaunchInbox.BrowsingWebActivityType, message,
    message is null ? "https://example.com/tag" : FirstUri(message));

  private static string? FirstUri(NfcNdefMessage message) {
    var record = message.Records.FirstOrDefault(item =>
      item.TypeNameFormat == NfcNdefTypeNameFormat.WellKnown && item.Type is [0x55]);
    if (record is null) return null;
    var decoded = NfcNdefRtd.DecodeUriRecord(record);
    return decoded.IsSuccess ? decoded.Value : null;
  }

  private static NfcNdefRecord MimeRecord(string mime) =>
    new(NfcNdefTypeNameFormat.Mime, mime.Select(character => (byte)character), null, [0x01, 0x02]);

  private static NfcNdefMessage? Message(string name) => name switch {
    "uri-first" => new([NfcNdefRtd.CreateUriRecord("https://example.com/tag/1")]),
    "uri-first-other-host" => new([NfcNdefRtd.CreateUriRecord("https://other.example/tag/1")]),
    "mime-only" => new([MimeRecord("application/vnd.example")]),
    "mime-after-foreign-uri" => new([NfcNdefRtd.CreateUriRecord("https://other.example/x"),
      MimeRecord("application/vnd.example")]),
    "mime-other-type" => new([MimeRecord("text/plain")]),
    "uri-first-with-aar" => new([NfcNdefRtd.CreateUriRecord("https://example.com/tag/1"),
      NfcNdefRtd.CreateAndroidApplicationRecord("com.example.app")]),
    "aar-only" => new([NfcNdefRtd.CreateAndroidApplicationRecord("com.example.app")]),
    "empty-record" => new([new NfcNdefRecord(NfcNdefTypeNameFormat.Empty, [], null, [])]),
    "malformed-uri" => new([new NfcNdefRecord(NfcNdefTypeNameFormat.WellKnown, [0x55], null, [])]),
    "safari-style-no-ndef" => null,
    _ => throw new ArgumentOutOfRangeException(nameof(name), name, null)
  };
}
