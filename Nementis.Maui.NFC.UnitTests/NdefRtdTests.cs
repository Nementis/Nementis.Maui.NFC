using System.Text;

namespace Nementis.Maui.NFC.Tests;

public class NdefRtdTests {
  [Fact]
  public void Utf8TextHasExactStatusLanguageAndUnicodeBytes() {
    var record = NfcNdefRtd.CreateTextRecord("A\u00E9", "en");
    Assert.Equal(NfcNdefTypeNameFormat.WellKnown, record.TypeNameFormat);
    Assert.Equal(new byte[] { 0x54 }, record.Type);
    Assert.Empty(record.Identifier);
    Assert.Equal(new byte[] { 2, 0x65, 0x6E, 0x41, 0xC3, 0xA9 }, record.Payload);
    Assert.Equal(new NfcNdefText("en", "A\u00E9", NfcNdefTextEncoding.Utf8),
      NfcNdefRtd.DecodeTextRecord(record).Value);
  }

  [Fact]
  public void Utf16TextHasBigEndianBomAndEncodingBitSeparateFromLanguageLength() {
    var record = NfcNdefRtd.CreateTextRecord("A\U0001F600", "en", NfcNdefTextEncoding.Utf16);
    Assert.Equal(new byte[] { 0x82, 0x65, 0x6E, 0xFE, 0xFF, 0x00, 0x41, 0xD8, 0x3D, 0xDE, 0x00 },
      record.Payload);
    Assert.Equal(new NfcNdefText("en", "A\U0001F600", NfcNdefTextEncoding.Utf16),
      NfcNdefRtd.DecodeTextRecord(record).Value);
  }

  [Theory]
  [InlineData(new byte[] { 0x82, 0x65, 0x6E, 0xFE, 0xFF, 0x00, 0x41 })]
  [InlineData(new byte[] { 0x82, 0x65, 0x6E, 0xFF, 0xFE, 0x41, 0x00 })]
  [InlineData(new byte[] { 0x82, 0x65, 0x6E, 0x00, 0x41 })]
  public void Utf16AcceptsBothBomOrdersAndDefaultsToBigEndian(byte[] payload) {
    var decoded = NfcNdefRtd.DecodeTextRecord(Text(payload));
    Assert.True(decoded.IsSuccess);
    Assert.Equal(new NfcNdefText("en", "A", NfcNdefTextEncoding.Utf16), decoded.Value);
  }

  [Theory]
  [InlineData(NfcNdefTextEncoding.Utf8)]
  [InlineData(NfcNdefTextEncoding.Utf16)]
  public void EmptyTextAndMaximumLanguageLengthRoundTripThroughWireFormat(NfcNdefTextEncoding encoding) {
    var language = string.Join("-", Enumerable.Repeat("abcdefg", 8));
    Assert.Equal(63, language.Length);
    foreach (var text in new[] { "", "\u65E5\u672C\u8A9E \U0001F600" }) {
      var record = NfcNdefRtd.CreateTextRecord(text, language, encoding);
      Assert.Equal(encoding == NfcNdefTextEncoding.Utf8 ? 0x3F : 0xBF, record.Payload[0]);
      var bytes = NfcNdefSerializer.Serialize(new([record]));
      var parsed = Assert.Single(NfcNdefSerializer.Deserialize(bytes).Value.Records);
      Assert.Equal(new NfcNdefText(language, text, encoding), NfcNdefRtd.DecodeTextRecord(parsed).Value);
    }
  }

  [Fact]
  public void LanguageTagsRetainCaseAndSubtags() {
    var record = NfcNdefRtd.CreateTextRecord("hello", "en-US");
    Assert.Equal("en-US", NfcNdefRtd.DecodeTextRecord(record).Value.LanguageCode);
  }

  [Theory]
  [InlineData("")]
  [InlineData("e\u00E9")]
  [InlineData("en_US")]
  [InlineData("-en")]
  [InlineData("en-")]
  [InlineData("en--US")]
  [InlineData("1n")]
  [InlineData("en\0")]
  public void InvalidLanguageArgumentsAreRejected(string language) =>
    Assert.Throws<ArgumentException>(() => NfcNdefRtd.CreateTextRecord("text", language));

  [Fact]
  public void InvalidCreationArgumentsAreDotNetExceptions() {
    Assert.Throws<ArgumentNullException>(() => NfcNdefRtd.CreateTextRecord(null!));
    Assert.Throws<ArgumentNullException>(() => NfcNdefRtd.CreateTextRecord("text", null!));
    Assert.Throws<ArgumentException>(() => NfcNdefRtd.CreateTextRecord("text", new string('a', 64)));
    Assert.Throws<ArgumentOutOfRangeException>(() => NfcNdefRtd.CreateTextRecord("text", "en", (NfcNdefTextEncoding)2));
    Assert.Throws<EncoderFallbackException>(() => NfcNdefRtd.CreateTextRecord("\uD800"));
    Assert.Throws<EncoderFallbackException>(() => NfcNdefRtd.CreateTextRecord("\uDC00", "en", NfcNdefTextEncoding.Utf16));
    Assert.Throws<ArgumentNullException>(() => NfcNdefRtd.CreateUriRecord(null!));
    Assert.Throws<ArgumentException>(() => NfcNdefRtd.CreateUriRecord(""));
    Assert.Throws<EncoderFallbackException>(() => NfcNdefRtd.CreateUriRecord("custom:\uD800"));
    Assert.Throws<ArgumentNullException>(() => NfcNdefRtd.DecodeTextRecord(null!));
    Assert.Throws<ArgumentNullException>(() => NfcNdefRtd.DecodeUriRecord(null!));
  }

  public static TheoryData<byte[]> MalformedTextPayloads => new() {
    Array.Empty<byte>(),
    new byte[] { 0 },                                  // No language.
    new byte[] { 3, 0x65, 0x6E },                       // Truncated language.
    new byte[] { 0x42, 0x65, 0x6E },                    // Reserved status bit.
    new byte[] { 0xC2, 0x65, 0x6E },
    new byte[] { 2, 0xC3, 0xA9 },                       // Non-ASCII language.
    new byte[] { 2, 0x65, 0 },
    new byte[] { 2, 0x65, 0x6E, 0xC0, 0xAF },           // Overlong UTF-8.
    new byte[] { 2, 0x65, 0x6E, 0xED, 0xA0, 0x80 },     // UTF-8 surrogate.
    new byte[] { 2, 0x65, 0x6E, 0xE2, 0x82 },           // Truncated UTF-8.
    new byte[] { 0x82, 0x65, 0x6E, 0x00 },               // Odd UTF-16 byte length.
    new byte[] { 0x82, 0x65, 0x6E, 0xD8, 0x00 },         // Unpaired high surrogate.
    new byte[] { 0x82, 0x65, 0x6E, 0xDC, 0x00 },         // Unpaired low surrogate.
    new byte[] { 0x82, 0x65, 0x6E, 0xFF, 0xFE, 0x00, 0xD8 }
  };

  [Theory]
  [MemberData(nameof(MalformedTextPayloads))]
  public void MalformedTextReturnsInvalidDataWithoutReplacementCharacters(byte[] payload) =>
    AssertInvalid(NfcNdefRtd.DecodeTextRecord(Text(payload)));

  public static TheoryData<byte, string> UriCases => new() {
    { 0x00, "custom:unchanged" },
    { 0x01, "http://www.example.test" },
    { 0x02, "https://www.example.test" },
    { 0x03, "http://example.test" },
    { 0x04, "https://example.test" },
    { 0x05, "tel:123" },
    { 0x06, "mailto:user@example.test" },
    { 0x07, "ftp://anonymous:anonymous@example.test" },
    { 0x08, "ftp://ftp.example.test" },
    { 0x09, "ftps://example.test" },
    { 0x0A, "sftp://example.test" },
    { 0x0B, "smb://example.test" },
    { 0x0C, "nfs://example.test" },
    { 0x0D, "ftp://example.test" },
    { 0x0E, "dav://example.test" },
    { 0x0F, "news:example.test" },
    { 0x10, "telnet://example.test" },
    { 0x11, "imap:example.test" },
    { 0x12, "rtsp://example.test" },
    { 0x13, "urn:example:test" },
    { 0x14, "pop:example.test" },
    { 0x15, "sip:user@example.test" },
    { 0x16, "sips:user@example.test" },
    { 0x17, "tftp:example.test" },
    { 0x18, "btspp://example.test" },
    { 0x19, "btl2cap://example.test" },
    { 0x1A, "btgoep://example.test" },
    { 0x1B, "tcpobex://example.test" },
    { 0x1C, "irdaobex://example.test" },
    { 0x1D, "file://example.test" },
    { 0x1E, "urn:epc:id:example" },
    { 0x1F, "urn:epc:tag:example" },
    { 0x20, "urn:epc:pat:example" },
    { 0x21, "urn:epc:raw:example" },
    { 0x22, "urn:epc:example" },
    { 0x23, "urn:nfc:example" }
  };

  [Theory]
  [MemberData(nameof(UriCases))]
  public void CompleteUriPrefixTableIsEncodedExactlyAndDecoded(byte prefix, string uri) {
    var record = NfcNdefRtd.CreateUriRecord(uri);
    Assert.Equal(NfcNdefTypeNameFormat.WellKnown, record.TypeNameFormat);
    Assert.Equal(new byte[] { 0x55 }, record.Type);
    Assert.Empty(record.Identifier);
    Assert.Equal(prefix, record.Payload[0]);
    Assert.Equal(uri, NfcNdefRtd.DecodeUriRecord(record).Value);
    var parsed = Assert.Single(NfcNdefSerializer.Deserialize(NfcNdefSerializer.Serialize(new([record]))).Value.Records);
    Assert.Equal(uri, NfcNdefRtd.DecodeUriRecord(parsed).Value);
  }

  [Theory]
  [InlineData(0x01, "http://www.")]
  [InlineData(0x02, "https://www.")]
  [InlineData(0x03, "http://")]
  [InlineData(0x04, "https://")]
  [InlineData(0x07, "ftp://anonymous:anonymous@")]
  [InlineData(0x08, "ftp://ftp.")]
  [InlineData(0x13, "urn:")]
  [InlineData(0x1E, "urn:epc:id:")]
  [InlineData(0x1F, "urn:epc:tag:")]
  [InlineData(0x20, "urn:epc:pat:")]
  [InlineData(0x21, "urn:epc:raw:")]
  [InlineData(0x22, "urn:epc:")]
  [InlineData(0x23, "urn:nfc:")]
  public void WirePrefixCodesExpandIndependentlyOfEncoderSelection(byte prefix, string expected) {
    var record = new NfcNdefRecord(NfcNdefTypeNameFormat.WellKnown, [0x55], [], [prefix]);
    Assert.Equal(expected, NfcNdefRtd.DecodeUriRecord(record).Value);
  }

  [Fact]
  public void EveryReservedUriPrefixCodeIsRejected() {
    for (var prefix = 0x24; prefix <= byte.MaxValue; prefix++) {
      var record = new NfcNdefRecord(NfcNdefTypeNameFormat.WellKnown, [0x55], [], [(byte)prefix, 0x61]);
      AssertInvalid(NfcNdefRtd.DecodeUriRecord(record));
    }
  }

  [Theory]
  [InlineData("HTTPS://Example.test/A%2fb", 0)]
  [InlineData("https://example.test/\u65E5\u672C\u8A9E", 4)]
  [InlineData("urn:epc:id:sgtin:123", 30)]
  [InlineData("https://www.example.test", 2)]
  [InlineData("tel:", 5)]
  public void UriCompressionUsesLongestOrdinalPrefixWithoutNormalization(string uri, byte prefix) {
    var record = NfcNdefRtd.CreateUriRecord(uri);
    Assert.Equal(prefix, record.Payload[0]);
    Assert.Equal(uri, NfcNdefRtd.DecodeUriRecord(record).Value);
  }

  [Fact]
  public void UncompressedUriIsDecodedWithoutAutomaticRewriting() {
    var record = new NfcNdefRecord(NfcNdefTypeNameFormat.WellKnown, [0x55], [0x01],
      new byte[] { 0 }.Concat(Encoding.UTF8.GetBytes("https://www.example.test")));
    Assert.Equal("https://www.example.test", NfcNdefRtd.DecodeUriRecord(record).Value);
  }

  [Theory]
  [InlineData(new byte[] { })]
  [InlineData(new byte[] { 0 })]
  [InlineData(new byte[] { 0x24, 0x61 })]
  [InlineData(new byte[] { 0xFF, 0x61 })]
  [InlineData(new byte[] { 4, 0xC0, 0xAF })]
  [InlineData(new byte[] { 4, 0xF0, 0x9F })]
  public void InvalidUriPayloadsDoNotBecomePlausibleUriStrings(byte[] payload) =>
    AssertInvalid(NfcNdefRtd.DecodeUriRecord(new(NfcNdefTypeNameFormat.WellKnown, [0x55], [], payload)));

  [Fact]
  public void RtdDecodersRequireBothWellKnownTnfAndTheExactRecordType() {
    foreach (var record in new NfcNdefRecord[] {
      new(NfcNdefTypeNameFormat.Mime, [0x54], [], [2, 0x65, 0x6E]),
      new(NfcNdefTypeNameFormat.WellKnown, [0x54, 0x55], [], [2, 0x65, 0x6E]),
      new(NfcNdefTypeNameFormat.Unknown, [], [], [0xFF, 0x80])
    }) {
      AssertInvalid(NfcNdefRtd.DecodeTextRecord(record));
      AssertInvalid(NfcNdefRtd.DecodeUriRecord(record));
    }
    AssertInvalid(NfcNdefRtd.DecodeUriRecord(NfcNdefRtd.CreateTextRecord("text")));
    AssertInvalid(NfcNdefRtd.DecodeTextRecord(NfcNdefRtd.CreateUriRecord("https://example.test")));
  }

  [Fact]
  public void AndroidApplicationRecordRoundTripsThroughWireFormat() {
    var record = NfcNdefRtd.CreateAndroidApplicationRecord("com.example.app");
    Assert.Equal(NfcNdefTypeNameFormat.External, record.TypeNameFormat);
    Assert.Equal(Encoding.ASCII.GetBytes("android.com:pkg"), record.Type);
    Assert.Equal(Encoding.UTF8.GetBytes("com.example.app"), record.Payload);
    var parsed = Assert.Single(NfcNdefSerializer.Deserialize(NfcNdefSerializer.Serialize(new([record]))).Value.Records);
    Assert.Equal("com.example.app", NfcNdefRtd.TryDecodeAndroidApplicationRecord(parsed).Value);
  }

  [Fact]
  public void AndroidApplicationRecordRejectsInvalidInputAndRecords() {
    Assert.Throws<ArgumentNullException>(() => NfcNdefRtd.CreateAndroidApplicationRecord(null!));
    Assert.Throws<ArgumentException>(() => NfcNdefRtd.CreateAndroidApplicationRecord(" "));
    AssertInvalid(NfcNdefRtd.TryDecodeAndroidApplicationRecord(NfcNdefRtd.CreateUriRecord("https://example.test")));
    AssertInvalid(NfcNdefRtd.TryDecodeAndroidApplicationRecord(
      new(NfcNdefTypeNameFormat.External, "android.com:pkg"u8.ToArray(), null, new byte[] { 0xC0, 0xAF })));
    AssertInvalid(NfcNdefRtd.TryDecodeAndroidApplicationRecord(
      new(NfcNdefTypeNameFormat.External, "android.com:pkg"u8.ToArray(), null, Array.Empty<byte>())));
    AssertInvalid(NfcNdefRtd.TryDecodeAndroidApplicationRecord(
      new(NfcNdefTypeNameFormat.Mime, "android.com:pkg"u8.ToArray(), null, "a"u8.ToArray())));
  }

  [Fact]
  public void LaunchTagPutsUriFirstPayloadNextAndAarLast() {
    var payload = new[] { NfcNdefRtd.CreateTextRecord("one"), NfcNdefRtd.CreateTextRecord("two") };
    var launch = NfcLaunchTag.CreateMessage("https://example.test/open?id=1", payload, "com.example.app");
    var records = launch.Message.Records;
    Assert.Equal(4, records.Length);
    Assert.Equal("https://example.test/open?id=1", NfcNdefRtd.DecodeUriRecord(records[0]).Value);
    Assert.Same(payload[0], records[1]);
    Assert.Same(payload[1], records[2]);
    Assert.Equal("com.example.app", NfcNdefRtd.TryDecodeAndroidApplicationRecord(records[3]).Value);
  }

  [Fact]
  public void LaunchTagOmitsOptionalRecordsAndReportsSerializedSize() {
    var launch = NfcLaunchTag.CreateMessage("https://example.test");
    Assert.Single(launch.Message.Records);
    Assert.Equal(NfcNdefSerializer.Serialize(launch.Message).Length, launch.SerializedLength);
    var full = NfcLaunchTag.CreateMessage("https://example.test", [NfcNdefRtd.CreateTextRecord("x")], "com.example.app");
    Assert.Equal(NfcNdefSerializer.Serialize(full.Message).Length, full.SerializedLength);
    Assert.True(full.SerializedLength > launch.SerializedLength);
  }

  [Theory]
  [InlineData("http://example.test")]
  [InlineData("tel:+390000000")]
  [InlineData("example.test/path")]
  [InlineData("https://")]
  [InlineData("")]
  public void LaunchTagRejectsNonHttpsLinks(string link) =>
    Assert.Throws<ArgumentException>(() => NfcLaunchTag.CreateMessage(link));

  [Fact]
  public void LaunchTagRejectsNullLinkAndNullPayloadRecords() {
    Assert.Throws<ArgumentNullException>(() => NfcLaunchTag.CreateMessage(null!));
    Assert.Throws<ArgumentNullException>(() => NfcLaunchTag.CreateMessage("https://example.test", new NfcNdefRecord[] { null! }));
  }

  private static NfcNdefRecord Text(byte[] payload) =>
    new(NfcNdefTypeNameFormat.WellKnown, [0x54], null, payload);

  private static void AssertInvalid<T>(NfcResult<T> result) where T : notnull {
    Assert.False(result.IsSuccess);
    Assert.Equal(NfcErrorCode.InvalidData, result.Error!.Code);
    Assert.NotEqual(Guid.Empty, result.Context.OperationId);
    Assert.Equal(NfcMutationDisposition.NotAttempted, result.Effects.Mutation);
    Assert.Throws<InvalidOperationException>(() => result.Value);
  }
}
