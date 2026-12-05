using System.Collections.Immutable;
using System.Text;

namespace Nementis.Maui.NFC;

/// <summary>Identifies the Text RTD payload encoding, independently of its language identifier.</summary>
public enum NfcNdefTextEncoding {

  /// <summary>Strict UTF-8 without replacement of malformed sequences.</summary>
  Utf8,

  /// <summary>Strict UTF-16, with byte order determined by a BOM or big-endian when absent.</summary>
  Utf16

}

/// <summary>Contains a decoded Text RTD's language identifier, text and transfer encoding.</summary>
public sealed record NfcNdefText(string LanguageCode, string Text, NfcNdefTextEncoding Encoding);

/// <summary>Creates and decodes NFC Forum well-known Text and URI records without changing arbitrary binary records.</summary>
public static class NfcNdefRtd {

  private static readonly UTF8Encoding Utf8 = new(false, true);
  private static readonly UnicodeEncoding Utf16BigEndian = new(true, false, true);
  private static readonly UnicodeEncoding Utf16LittleEndian = new(false, false, true);

  // NFC Forum URI RTD wire-code order, not configurable endpoints or a network transport policy.
  private static readonly ImmutableArray<UriPrefix> UriPrefixes = [
      new( "" ),
        new( "http", "//www." ),
        new( "https", "//www." ),
        new( "http", "//" ),
        new( "https", "//" ),
        new( "tel" ),
        new( "mailto" ),
        new( "ftp", "//anonymous:anonymous@" ),
        new( "ftp", "//ftp." ),
        new( "ftps", "//" ),
        new( "sftp", "//" ),
        new( "smb", "//" ),
        new( "nfs", "//" ),
        new( "ftp", "//" ),
        new( "dav", "//" ),
        new( "news" ),
        new( "telnet", "//" ),
        new( "imap" ),
        new( "rtsp", "//" ),
        new( "urn" ),
        new( "pop" ),
        new( "sip" ),
        new( "sips" ),
        new( "tftp" ),
        new( "btspp", "//" ),
        new( "btl2cap", "//" ),
        new( "btgoep", "//" ),
        new( "tcpobex", "//" ),
        new( "irdaobex", "//" ),
        new( "file", "//" ),
        new( "urn", "epc:id:" ),
        new( "urn", "epc:tag:" ),
        new( "urn", "epc:pat:" ),
        new( "urn", "epc:raw:" ),
        new( "urn", "epc:" ),
        new( "urn", "nfc:" )
  ];

  /// <summary>
  ///   Creates a Text RTD with an ASCII language tag of 1-63 bytes.
  ///   UTF-16 output uses a big-endian BOM; invalid Unicode, language tags and encoding values are argument errors.
  /// </summary>
  public static NfcNdefRecord CreateTextRecord(string text, string languageCode = "en",
    NfcNdefTextEncoding encoding = NfcNdefTextEncoding.Utf8) {
    ArgumentNullException.ThrowIfNull(text);
    ArgumentNullException.ThrowIfNull(languageCode);

    if (!IsLanguageCode(languageCode)) {
      throw new ArgumentException("Use an ASCII language tag of 1-63 bytes with nonempty alphanumeric subtags.", nameof(languageCode));
    }

    if (encoding is not (NfcNdefTextEncoding.Utf8 or NfcNdefTextEncoding.Utf16)) {
      throw new ArgumentOutOfRangeException(nameof(encoding));
    }

    var utf16 = encoding == NfcNdefTextEncoding.Utf16;
    var textBytes = (utf16 ? (Encoding)Utf16BigEndian : Utf8).GetBytes(text);
    var payload = new byte[1 + languageCode.Length + (utf16 ? 2 : 0) + textBytes.Length];
    payload[0] = (byte)(languageCode.Length | (utf16 ? 0x80 : 0));
    Encoding.ASCII.GetBytes(languageCode, payload.AsSpan(1));
    var offset = 1 + languageCode.Length;

    if (utf16) {
      payload[offset++] = 0xFE;
      payload[offset++] = 0xFF;
    }

    textBytes.CopyTo(payload, offset);
    return new NfcNdefRecord(NfcNdefTypeNameFormat.WellKnown, [0x54], null, payload);
  }

  /// <summary>
  ///   Decodes a Text RTD, masking the language-length bits independently of the encoding flag.
  ///   Invalid record types, reserved status bits, lengths, language bytes or Unicode return InvalidData.
  /// </summary>
  /// <exception cref="ArgumentNullException">The record is null.</exception>
  public static NfcResult<NfcNdefText> DecodeTextRecord(NfcNdefRecord record) {
    ArgumentNullException.ThrowIfNull(record);
    var payload = record.Payload.AsSpan();

    if (!IsWellKnown(record, 0x54) || payload.IsEmpty || (payload[0] & 0x40) != 0) {
      return Invalid<NfcNdefText>("ndef.text.recordOrStatus");
    }

    var languageLength = payload[0] & 0x3F;

    if (languageLength > payload.Length - 1) {
      return Invalid<NfcNdefText>("ndef.text.languageLength");
    }

    var languageBytes = payload.Slice(1, languageLength);

    if (languageBytes.ContainsAnyInRange((byte)0x80, byte.MaxValue)) {
      return Invalid<NfcNdefText>("ndef.text.language");
    }

    var language = Encoding.ASCII.GetString(languageBytes);

    if (!IsLanguageCode(language)) {
      return Invalid<NfcNdefText>("ndef.text.language");
    }

    var textBytes = payload[(1 + languageLength)..];
    var encoding = (payload[0] & 0x80) != 0 ? NfcNdefTextEncoding.Utf16 : NfcNdefTextEncoding.Utf8;
    Encoding decoder = Utf8;

    if (encoding == NfcNdefTextEncoding.Utf16) {
      decoder = Utf16BigEndian;

      if (textBytes is [0xFE, 0xFF, ..]) {
        textBytes = textBytes[2..];
      }
      else if (textBytes is [0xFF, 0xFE, ..]) {
        decoder = Utf16LittleEndian;
        textBytes = textBytes[2..];
      }
    }

    try {
      return NfcResult<NfcNdefText>.Success(NfcOperationContext.Create(),
                                             new NfcNdefText(language, decoder.GetString(textBytes), encoding));
    }
    catch (DecoderFallbackException) {
      return Invalid<NfcNdefText>("ndef.text.encoding");
    }
  }

  /// <summary>
  ///   Creates a URI RTD using the longest matching prefix from the complete 0x00-0x23 table.
  ///   The nonempty URI string is preserved literally, without normalization or scheme substitution.
  /// </summary>
  /// <exception cref="ArgumentNullException">The URI is null.</exception>
  /// <exception cref="ArgumentException">The URI is empty or contains invalid Unicode.</exception>
  public static NfcNdefRecord CreateUriRecord(string uri) {
    ArgumentException.ThrowIfNullOrEmpty(uri);
    var prefix = 0;

    for (var index = 1;
          index < UriPrefixes.Length;
          index++) {
      if (UriPrefixes[index].Text.Length > UriPrefixes[prefix].Text.Length
        && uri.StartsWith(UriPrefixes[index].Text, StringComparison.Ordinal)) {
        prefix = index;
      }
    }

    var suffix = Utf8.GetBytes(uri[UriPrefixes[prefix].Text.Length..]);
    var payload = new byte[1 + suffix.Length];
    payload[0] = (byte)prefix;
    suffix.CopyTo(payload, 1);
    return new NfcNdefRecord(NfcNdefTypeNameFormat.WellKnown, [0x55], null, payload);
  }

  /// <summary>
  ///   Decodes a URI RTD without interpreting reserved prefix codes as uncompressed URIs.
  ///   Wrong record types, absent/unknown prefix bytes, empty URIs and malformed UTF-8 return InvalidData.
  /// </summary>
  /// <exception cref="ArgumentNullException">The record is null.</exception>
  public static NfcResult<string> DecodeUriRecord(NfcNdefRecord record) {
    ArgumentNullException.ThrowIfNull(record);
    var payload = record.Payload.AsSpan();

    if (!IsWellKnown(record, 0x55) || payload.IsEmpty || payload[0] >= UriPrefixes.Length) {
      return Invalid<string>("ndef.uri.recordOrPrefix");
    }

    try {
      var uri = UriPrefixes[payload[0]].Text + Utf8.GetString(payload[1..]);
      return uri.Length == 0 ? Invalid<string>("ndef.uri.empty") : NfcResult<string>.Success(NfcOperationContext.Create(), uri);
    }
    catch (DecoderFallbackException) {
      return Invalid<string>("ndef.uri.encoding");
    }
  }

  private static readonly byte[] AndroidApplicationRecordType = "android.com:pkg"u8.ToArray();

  /// <summary>
  ///   Creates an Android Application Record (AAR; TNF External, type <c>android.com:pkg</c>) carrying the UTF-8 package name.
  ///   Writing it is portable: any platform may write a tag that launches the Android app.
  /// </summary>
  /// <remarks>
  ///   The AAR is the Android way to force the target package: Android dispatches a tag that contains one to that
  ///   package only (using <c>NDEF_DISCOVERED</c>, <c>TECH_DISCOVERED</c> or <c>TAG_DISCOVERED</c> in that order of
  ///   match) and offers the Play Store when the package is not installed. Place it last in the message, after the
  ///   records that other platforms read. Manifest routing (MIME, URI of any scheme including custom, tech list,
  ///   <c>TAG_DISCOVERED</c>) stays fully supported and is independent of this record; the library's portable
  ///   launch filters never narrow the manifest, only what the library delivers to the host.
  /// </remarks>
  /// <exception cref="ArgumentNullException">The package name is null.</exception>
  /// <exception cref="ArgumentException">The package name is empty, whitespace or contains invalid Unicode.</exception>
  public static NfcNdefRecord CreateAndroidApplicationRecord(string packageName) {
    ArgumentException.ThrowIfNullOrWhiteSpace(packageName);

    try {
      return new NfcNdefRecord(NfcNdefTypeNameFormat.External, AndroidApplicationRecordType, null, Utf8.GetBytes(packageName));
    }
    catch (EncoderFallbackException exception) {
      throw new ArgumentException("The package name contains invalid Unicode.", nameof(packageName), exception);
    }
  }

  /// <summary>
  ///   Decodes an Android Application Record's package name.
  ///   Wrong TNF or type, empty payloads and malformed UTF-8 return InvalidData.
  /// </summary>
  /// <exception cref="ArgumentNullException">The record is null.</exception>
  public static NfcResult<string> TryDecodeAndroidApplicationRecord(NfcNdefRecord record) {
    ArgumentNullException.ThrowIfNull(record);

    if (record.TypeNameFormat != NfcNdefTypeNameFormat.External
      || !record.Type.AsSpan().SequenceEqual(AndroidApplicationRecordType) || record.Payload.IsEmpty) {
      return Invalid<string>("ndef.aar.recordOrPayload");
    }

    try {
      var packageName = Utf8.GetString(record.Payload.AsSpan());
      return string.IsNullOrWhiteSpace(packageName)
          ? Invalid<string>("ndef.aar.empty")
          : NfcResult<string>.Success(NfcOperationContext.Create(), packageName);
    }
    catch (DecoderFallbackException) {
      return Invalid<string>("ndef.aar.encoding");
    }
  }

  private readonly struct UriPrefix(string scheme, string schemeSpecificPrefix = "") {

    public string Text { get; } = scheme.Length == 0 ? string.Empty : $"{scheme}:{schemeSpecificPrefix}";

  }

  private static bool IsWellKnown(NfcNdefRecord record, byte type) {
    return record.TypeNameFormat == NfcNdefTypeNameFormat.WellKnown && record.Type.Length == 1 && record.Type[0] == type;
  }

  private static bool IsLanguageCode(string language) {
    if (language.Length is < 1 or > 63 || !char.IsAsciiLetter(language[0])) {
      return false;
    }

    var afterSeparator = false;

    foreach (var character in language) {
      if (character == '-') {
        if (afterSeparator) {
          return false;
        }

        afterSeparator = true;
      }
      else {
        if (!char.IsAsciiLetterOrDigit(character)) {
          return false;
        }

        afterSeparator = false;
      }
    }

    return !afterSeparator;
  }

  private static NfcResult<T> Invalid<T>(string reason) where T : notnull {
    return NfcResult<T>.Failure(NfcOperationContext.Create(), new NfcError(NfcErrorCode.InvalidData, reason));
  }

}
