namespace Nementis.Maui.NFC.LaunchConformance;

/// <summary>How the launch parity matrix classifies the outcome of one launch fixture.</summary>
internal enum LaunchFixtureParity {
  /// <summary>Both inboxes must produce the same portable outcome.</summary>
  Same,
  /// <summary>Only Android turns the delivery into an entry; iOS leaves it to the host as an ordinary universal link.</summary>
  AndroidOnly
}

/// <summary>The portable members of a launch entry that the parity matrix compares across platforms.</summary>
/// <param name="Activation">The cold/warm classification.</param>
/// <param name="Provenance">The provenance of the delivered NDEF data.</param>
/// <param name="PrimaryUri">The primary URI.</param>
/// <param name="Message">A byte-exact rendering of every delivered record, or null when no message was delivered.</param>
internal sealed record LaunchPortableOutcome(
  NfcLaunchActivation Activation, NfcDataProvenance Provenance, string? PrimaryUri, string? Message) {
  /// <summary>Extracts the portable outcome of a captured entry.</summary>
  /// <param name="entry">The entry taken from an inbox, or null when nothing was captured.</param>
  /// <returns>The outcome, or null when no entry was captured.</returns>
  internal static LaunchPortableOutcome? Of(NfcLaunchEntry? entry) => entry is null ? null
    : new(entry.Activation, entry.Ndef.Provenance, entry.PrimaryUri, Render(entry.Ndef.Message));

  /// <summary>Renders every record field so that two messages compare equal only when they are byte-identical.</summary>
  /// <param name="message">The message, or null.</param>
  /// <returns>The rendering, or null for a null message.</returns>
  internal static string? Render(NfcNdefMessage? message) => message is null ? null
    : string.Join(" | ", message.Records.Select(record => string.Join(':', (int)record.TypeNameFormat,
      Convert.ToHexString(record.Type.AsSpan()), Convert.ToHexString(record.Identifier.AsSpan()),
      Convert.ToHexString(record.Payload.AsSpan()))));
}

/// <summary>
///   One launch fixture: the same tag content as Android delivers it in an intent and as iOS delivers it
///   in a background tag reading activity, with the outcome both inboxes must produce. The unit tests run it through
///   the iOS inbox and the portable Android projection; the Android instrumentation runs it through the native inbox.
/// </summary>
/// <param name="Name">The fixture name.</param>
/// <param name="Message">The delivered NDEF message, or null when the delivery carries none.</param>
/// <param name="AndroidAction">The intent action Android uses for this content.</param>
/// <param name="AndroidHasTag">Whether the Android intent carries <c>EXTRA_TAG</c>.</param>
/// <param name="AndroidDataUri">The intent data URI, or null.</param>
/// <param name="IosWebpageUrl">The <c>webpageURL</c> of the iOS activity.</param>
/// <param name="Parity">The parity classification.</param>
/// <param name="ExpectedPrimaryUri">The primary URI of the captured entry.</param>
internal sealed record LaunchEntryFixture(string Name, NfcNdefMessage? Message, string AndroidAction, bool AndroidHasTag,
  string? AndroidDataUri, string? IosWebpageUrl, LaunchFixtureParity Parity, string? ExpectedPrimaryUri) {
  private const string NdefDiscovered = "android.nfc.action.NDEF_DISCOVERED";
  private const string TechDiscovered = "android.nfc.action.TECH_DISCOVERED";
  private const string View = "android.intent.action.VIEW";

  /// <summary>The universal link carried by the URI fixtures.</summary>
  internal const string Link = "https://example.com/tag/1";
  /// <summary>The MIME type carried by the MIME-only fixture.</summary>
  internal const string MimeType = "application/vnd.example";
  /// <summary>The package of the Android application record fixture.</summary>
  internal const string AndroidPackage = "com.example.app";

  /// <summary>Gets the required fixture set: URI-first, MIME-only, AAR, empty, malformed and Safari-style.</summary>
  internal static IReadOnlyList<LaunchEntryFixture> All { get; } = [
    new("uri-first", new([NfcNdefRtd.CreateUriRecord(Link)]), NdefDiscovered, true, Link, Link,
      LaunchFixtureParity.Same, Link),
    // iOS launches only through a URI; the MIME row is the content-routing simulation of the delivered message.
    new("mime-only", new([new NfcNdefRecord(NfcNdefTypeNameFormat.Mime, MimeType.Select(c => (byte)c), null, [0x01, 0x02])]),
      NdefDiscovered, true, null, null, LaunchFixtureParity.Same, null),
    new("aar", new([NfcNdefRtd.CreateUriRecord(Link), NfcNdefRtd.CreateAndroidApplicationRecord(AndroidPackage)]),
      NdefDiscovered, true, Link, Link, LaunchFixtureParity.Same, Link),
    // An empty record is also what iOS reports for an ordinary universal-link activation.
    new("empty", new([new NfcNdefRecord(NfcNdefTypeNameFormat.Empty, [], null, [])]), TechDiscovered, true, null, Link,
      LaunchFixtureParity.AndroidOnly, null),
    new("malformed", new([new NfcNdefRecord(NfcNdefTypeNameFormat.WellKnown, [0x55], null, [])]), TechDiscovered, true,
      null, null, LaunchFixtureParity.Same, null),
    new("safari-style", null, View, false, Link, Link, LaunchFixtureParity.Same, null)
  ];

  /// <summary>Gets whether Android must capture this delivery as an entry.</summary>
  internal bool CapturedOnAndroid => AndroidHasTag;

  /// <summary>Gets whether iOS must capture this delivery as an entry.</summary>
  internal bool CapturedOnIos => Parity == LaunchFixtureParity.Same && Message is not null;

  /// <summary>Finds a fixture by name.</summary>
  /// <param name="name">The fixture name.</param>
  /// <returns>The fixture.</returns>
  internal static LaunchEntryFixture Named(string name) => All.Single(fixture => fixture.Name == name);

  /// <summary>Gets the portable outcome a platform that captures this fixture must produce.</summary>
  /// <param name="activation">The activation the fixture was delivered with.</param>
  /// <returns>The expected outcome.</returns>
  internal LaunchPortableOutcome ExpectedOutcome(NfcLaunchActivation activation) => new(activation,
    Message is null ? NfcDataProvenance.NoData : NfcDataProvenance.Cached, ExpectedPrimaryUri,
    LaunchPortableOutcome.Render(Message));
}
