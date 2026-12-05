using System.Collections.Immutable;
using Nementis.Maui.NFC.IosExtensions;

namespace Nementis.Maui.NFC.Platforms.iOS;

/// <summary>Copies host configuration independently of hardware support or signed-entitlement authorization.</summary>
/// <param name="UsageDescription">NFCReaderUsageDescription from the application's Info.plist.</param>
/// <param name="DeclaredFormats">Explicit host declarations, not proof of effective signed entitlements.</param>
/// <param name="ApplicationIdentifiers">ISO 7816 select identifiers from Info.plist.</param>
/// <param name="SystemCodes">FeliCa system codes from Info.plist.</param>
internal sealed record IosNfcHostConfiguration(string? UsageDescription,
  ImmutableHashSet<string> DeclaredFormats, ImmutableArray<string> ApplicationIdentifiers,
  ImmutableArray<string> SystemCodes) {
  /// <summary>Gets malformed or uninitialized protocol configuration independently of other missing host requirements.</summary>
  internal bool HasInvalidProtocolIdentifiers => ApplicationIdentifiers.IsDefault || SystemCodes.IsDefault
    || ApplicationIdentifiers.Any(aid => !IsHex(aid, 10, 32))
    || SystemCodes.Any(code => !IsHex(code, 4, 4) || code.Equals("FFFF", StringComparison.OrdinalIgnoreCase));

  /// <summary>Finds missing or malformed host configuration before native presentation.</summary>
  /// <param name="backend">The exact native session format being requested.</param>
  /// <param name="polling">The exact polling families for tag sessions.</param>
  /// <param name="protocols">The caller's any-of discovery requirements.</param>
  /// <returns>An actionable failure, or null when declared configuration is usable but not certified signed.</returns>
  internal NfcError? Validate(NfcBackend backend, IosNfcPollingOptions polling, ImmutableHashSet<NfcProtocol> protocols) {
    if (string.IsNullOrWhiteSpace(UsageDescription))
      return new(NfcErrorCode.Configuration, "ios.configuration.NFCReaderUsageDescription");
    if (!DeclaredFormats.SetEquals(["TAG"]))
      return new(NfcErrorCode.Configuration, "ios.configuration.readerSessionFormats.declarationAndEntitlement");
    if (HasInvalidProtocolIdentifiers)
      return new(NfcErrorCode.Configuration, "ios.configuration.protocolIdentifiers.invalid");
    if (protocols.Contains(NfcProtocol.Iso7816) && ApplicationIdentifiers.IsEmpty)
      return new(NfcErrorCode.Configuration, "ios.configuration.iso7816.selectIdentifiers");
    if (backend == NfcBackend.IosTagSession && polling.HasFlag(IosNfcPollingOptions.Iso18092) && SystemCodes.IsEmpty)
      return new(NfcErrorCode.Configuration, "ios.configuration.felica.systemCodes");
    return null;
  }

  /// <summary>Checks complete, non-wildcard hexadecimal configuration values.</summary>
  /// <param name="value">The configured identifier.</param>
  /// <param name="minimum">The minimum number of hexadecimal characters.</param>
  /// <param name="maximum">The maximum number of hexadecimal characters.</param>
  /// <returns>True only for an even-length value within bounds.</returns>
  private static bool IsHex(string value, int minimum, int maximum) =>
    value is not null && value.Length >= minimum && value.Length <= maximum
      && value.Length % 2 == 0 && value.All(Uri.IsHexDigit);
}

/// <summary>Separates Core NFC availability and native session creation from deterministic provider logic.</summary>
internal interface IIosNfcReaderApi {
  /// <summary>Gets Core NFC's NDEF availability, without a model whitelist or a scanning side effect.</summary>
  bool NdefReadingAvailable { get; }
  /// <summary>Gets Core NFC's tag-reading availability.</summary>
  bool TagReadingAvailable { get; }
  /// <summary>Gets copied host declarations and Info.plist protocol configuration.</summary>
  IosNfcHostConfiguration Configuration { get; }
  /// <summary>Creates an owned native session without beginning it.</summary>
  /// <param name="backend">The prepared NDEF or Tag backend.</param>
  /// <param name="options">The exact native polling policy.</param>
  /// <param name="alertMessage">The resolved localized instruction displayed before detection.</param>
  /// <param name="active">Reports native activation, not merely a successful Begin request.</param>
  /// <param name="detected">Reports all candidates; no arbitrary first-tag selection is performed.</param>
  /// <param name="invalidated">Reports actual native invalidation and its classified native error.</param>
  /// <returns>The retained native session and delegate lifetime.</returns>
  IIosNfcReaderSession Create(NfcBackend backend, IosNfcScanOptions options, string alertMessage, Action active,
    Action<IIosNfcTag[]> detected, Action<NfcError> invalidated);
}

/// <summary>Owns one native system sheet until its invalidation callback confirms release.</summary>
internal interface IIosNfcReaderSession : IDisposable {
  /// <summary>Requests native presentation; the active callback confirms actual readiness.</summary>
  void Begin();
  /// <summary>Updates localized status and restarts native polling after multiple-tag detection.</summary>
  /// <param name="message">The host-supplied instruction to isolate one tag.</param>
  void RestartPolling(string message);
  /// <summary>Updates the system sheet without invalidating the selected tag.</summary>
  /// <param name="message">The host-supplied connection status.</param>
  void SetAlertMessage(string message);
  /// <summary>Requests actual native invalidation; completion is reported by the retained delegate.</summary>
  void Invalidate();
  /// <summary>
  ///   Requests actual native invalidation while the system sheet shows an error-styled final message; completion is
  ///   reported by the retained delegate.
  /// </summary>
  /// <param name="errorMessage">The non-blank, host-supplied failure text.</param>
  void Invalidate(string errorMessage);
}

/// <summary>Retains the exact detected native tag and completion APIs without leaking a native object to portable consumers.</summary>
internal interface IIosNfcTag {
  /// <summary>Gets copied discovery metadata; NDEF support remains unknown until native status completes.</summary>
  NfcTagSnapshot Snapshot { get; }
  /// <summary>Gets whether this native tag supplies ISO 7816 commands.</summary>
  bool SupportsIso7816 { get; }
  /// <summary>Connects the original candidate, or completes immediately if it is still selected.</summary>
  /// <returns>Completion of the native connection, never a UID-based replacement lookup.</returns>
  Task ConnectAsync();
  /// <summary>Queries live native NDEF status and capacity.</summary>
  /// <returns>Copied native status with Live provenance.</returns>
  Task<NfcNdefStatus> QueryStatusAsync();
  /// <summary>Reads current NDEF data through native completion without consulting a discovery cache.</summary>
  /// <returns>The copied message or a native absence of data.</returns>
  Task<NfcNdefData> ReadAsync();
  /// <summary>Constructs native records without transmission and reports their exact serialized size.</summary>
  /// <param name="message">The already validated portable message.</param>
  /// <returns>The native complete NDEF size used for capacity preflight.</returns>
  int GetWriteLength(NfcNdefMessage message);
  /// <summary>Writes one validated message with no retry, formatting or locking.</summary>
  /// <param name="message">The complete immutable portable message.</param>
  /// <returns>Native write completion.</returns>
  Task WriteAsync(NfcNdefMessage message);
  /// <summary>Permanently locks the NDEF area through one native writeLock command, with no retry.</summary>
  /// <returns>Native lock completion; an error after transmission may still have locked the tag.</returns>
  Task MakeReadOnlyAsync();
  /// <summary>Sends one structured APDU and preserves separate data and status bytes.</summary>
  /// <param name="command">The validated command, without implicit GET RESPONSE or corrected-Le replay.</param>
  /// <returns>The complete native response.</returns>
  Task<NfcApduResponse> SendAsync(NfcApduCommand command);
  /// <summary>Gets whether Core NFC reported this candidate's native type as ISO 15693; identifiers are never inspected.</summary>
  bool SupportsIso15693 { get; }
  /// <summary>Gets the native ISO 15693 IC manufacturer code, or null for another native tag family.</summary>
  byte? Iso15693ManufacturerCode { get; }
  /// <summary>Sends one native addressed Read Single Block (0x20) with no retry.</summary>
  /// <param name="requestFlags">The complete native request flags from <see cref="IosIso15693.RequestFlags" />.</param>
  /// <param name="blockNumber">The one-byte block address.</param>
  /// <returns>The block data, or a tag rejection reported as protocol data.</returns>
  Task<NfcIso15693Response> ReadSingleBlockAsync(byte requestFlags, byte blockNumber);
  /// <summary>Sends one native addressed Write Single Block (0x21) without option, lock or retry.</summary>
  /// <param name="requestFlags">The complete native request flags from <see cref="IosIso15693.RequestFlags" />.</param>
  /// <param name="blockNumber">The one-byte block address.</param>
  /// <param name="data">The validated complete block.</param>
  /// <returns>The confirmed write, or a tag rejection reported as protocol data.</returns>
  Task<NfcIso15693Response> WriteSingleBlockAsync(byte requestFlags, byte blockNumber, ImmutableArray<byte> data);
  /// <summary>Sends one native manufacturer custom command; Core NFC inserts the manufacturer code and UID.</summary>
  /// <param name="requestFlags">The complete native request flags from <see cref="IosIso15693.RequestFlags" />.</param>
  /// <param name="commandCode">The validated custom command code.</param>
  /// <param name="parameters">Parameters excluding flags, command, manufacturer, UID and CRC.</param>
  /// <returns>The custom response data, or a tag rejection reported as protocol data.</returns>
  Task<NfcIso15693Response> CustomCommandAsync(byte requestFlags, byte commandCode, ImmutableArray<byte> parameters);
  /// <summary>Gets whether Core NFC reported this candidate's native type as FeliCa; identifiers are never inspected.</summary>
  bool SupportsFeliCa { get; }
  /// <summary>Sends one native Read Without Encryption with no retry.</summary>
  /// <param name="serviceCodeList">The service codes encoded by <see cref="FeliCaCodec.EncodeServiceCodes" />.</param>
  /// <param name="blockList">The block-list elements encoded by <see cref="FeliCaCodec.EncodeBlockList" />.</param>
  /// <returns>Both tag status flags and the ordered blocks; a tag status error is protocol data.</returns>
  Task<NfcFeliCaResponse> ReadWithoutEncryptionAsync(ImmutableArray<ImmutableArray<byte>> serviceCodeList,
    ImmutableArray<ImmutableArray<byte>> blockList);
  /// <summary>Sends one native Write Without Encryption with no retry.</summary>
  /// <param name="serviceCodeList">The service codes encoded by <see cref="FeliCaCodec.EncodeServiceCodes" />.</param>
  /// <param name="blockList">The block-list elements encoded by <see cref="FeliCaCodec.EncodeBlockList" />.</param>
  /// <param name="data">The validated data, sixteen bytes per block in block-list order.</param>
  /// <returns>Both tag status flags; a tag status error is protocol data.</returns>
  Task<NfcFeliCaResponse> WriteWithoutEncryptionAsync(ImmutableArray<ImmutableArray<byte>> serviceCodeList,
    ImmutableArray<ImmutableArray<byte>> blockList, ImmutableArray<byte> data);
  /// <summary>Gets whether Core NFC reported this candidate as a MIFARE tag
  ///   of the Ultralight family; identifiers are never inspected.</summary>
  bool SupportsMifareUltralight { get; }
  /// <summary>Sends one native MIFARE command packet with no retry and no interpretation of its reply.</summary>
  /// <param name="command">The complete semantic command, for example READ <c>30 page</c> or WRITE <c>A2 page data</c>.</param>
  /// <returns>The raw native reply, or null when the completion carried no response data.</returns>
  Task<ImmutableArray<byte>?> SendMifareCommandAsync(ImmutableArray<byte> command);
}

/// <summary>Defines the MIFARE Ultralight native frames and reply classification shared by the iOS view.</summary>
internal static class IosMifareUltralight {
  /// <summary>Identifies the READ command, which returns four consecutive pages.</summary>
  internal const byte ReadCommand = 0x30;
  /// <summary>Identifies the WRITE command, which writes one four-byte page.</summary>
  internal const byte WriteCommand = 0xA2;
  /// <summary>Gets the exact byte count of a four-page read reply.</summary>
  internal const int ReadLength = 16;
  /// <summary>Gets the four-bit acknowledgement value carried in the low nibble of the single-byte reply.</summary>
  internal const byte Ack = 0x0A;

  /// <summary>Classifies a write reply independently of any native transport failure.</summary>
  internal enum WriteReply {
    /// <summary>The tag acknowledged the write.</summary>
    Acknowledged,
    /// <summary>The tag explicitly refused the write, so no data was stored.</summary>
    Refused,
    /// <summary>The reply is missing or not a recognized ACK or NAK, so the effect is unknown.</summary>
    Unrecognized
  }

  /// <summary>Builds the READ frame.</summary>
  /// <param name="page">The first page address.</param>
  /// <returns>The two-byte command packet.</returns>
  internal static ImmutableArray<byte> ReadFrame(byte page) => [ReadCommand, page];

  /// <summary>Builds the WRITE frame.</summary>
  /// <param name="page">The page address.</param>
  /// <param name="data">The four validated data bytes.</param>
  /// <returns>The six-byte command packet.</returns>
  internal static ImmutableArray<byte> WriteFrame(byte page, ReadOnlySpan<byte> data) =>
    [WriteCommand, page, data[0], data[1], data[2], data[3]];

  /// <summary>Requires exactly sixteen bytes of read data.</summary>
  /// <param name="response">The native reply, or null when none was delivered.</param>
  /// <returns>The validated page data.</returns>
  /// <exception cref="NfcConnectionException">The reply is missing or has another length.</exception>
  internal static ImmutableArray<byte> ValidateRead(ImmutableArray<byte>? response) =>
    response is { IsDefault: false, Length: ReadLength } data ? data
      : throw new NfcConnectionException(new(NfcErrorCode.InvalidData, "mifare.ultralight.response.invalid"));

  /// <summary>Distinguishes ACK, NAK (0x0, 0x1, 0x4, 0x5) and anything else.</summary>
  /// <param name="response">The native reply, or null when none was delivered.</param>
  /// <returns>The classification of the reply.</returns>
  internal static WriteReply ClassifyWrite(ImmutableArray<byte>? response) {
    if (response is not { IsDefault: false, Length: 1 } reply) return WriteReply.Unrecognized;
    return (reply[0] & 0x0F) switch {
      Ack => WriteReply.Acknowledged,
      0x0 or 0x1 or 0x4 or 0x5 => WriteReply.Refused,
      _ => WriteReply.Unrecognized
    };
  }
}

/// <summary>Maps portable addressed ISO 15693 semantics to Core NFC's high-level tag API without parsing native error text.</summary>
/// <remarks>
/// Core NFC strips response flags from successful replies and reports tag rejections as NSError values carrying
/// NFCISO15693TagResponseErrorKey; both are converted back to the portable flags/error-code representation.
/// </remarks>
internal static class IosIso15693 {
  /// <summary>Identifies the standard Read Single Block command.</summary>
  internal const byte ReadSingleBlockCommand = 0x20;
  /// <summary>Identifies the standard Write Single Block command.</summary>
  internal const byte WriteSingleBlockCommand = 0x21;
  /// <summary>Identifies the native NFCISO15693RequestFlag high-data-rate bit.</summary>
  internal const byte HighDataRateFlag = 0x02;
  /// <summary>Identifies the native NFCISO15693RequestFlag address bit; Core NFC inserts the selected tag's UID.</summary>
  internal const byte AddressFlag = 0x20;
  /// <summary>Identifies the response error bit synthesized for a native tag rejection.</summary>
  internal const byte ErrorResponseFlag = 0x01;

  /// <summary>Validates the restricted portable flag set and adds addressed mode, matching the Android frames.</summary>
  /// <param name="flags">The portable single-subcarrier data-rate selection.</param>
  /// <returns>The complete native NFCISO15693RequestFlag value.</returns>
  /// <exception cref="ArgumentOutOfRangeException">Unsupported request bits are set.</exception>
  internal static byte RequestFlags(NfcIso15693RequestOptions flags) {
    if ((flags & ~NfcIso15693RequestOptions.HighDataRate) != 0) throw new ArgumentOutOfRangeException(nameof(flags));
    return (byte)(AddressFlag | (flags.HasFlag(NfcIso15693RequestOptions.HighDataRate) ? HighDataRateFlag : 0));
  }

  /// <summary>Represents an error-free native reply, whose flags Core NFC has already consumed.</summary>
  /// <param name="data">The copied response data following the flags.</param>
  /// <returns>A response with clear flags and no tag error code.</returns>
  internal static NfcIso15693Response Success(ImmutableArray<byte> data) => new(0, null, data);

  /// <summary>Converts a native tag rejection to protocol data rather than a transport failure.</summary>
  /// <param name="tagErrorCode">The NFCISO15693TagResponseErrorKey value, or null when the native error has none.</param>
  /// <returns>The rejection with the error flag and code, or null for a transport/session failure to map normally.</returns>
  /// <exception cref="NfcConnectionException">The native error code cannot be a one-byte ISO 15693 error.</exception>
  internal static NfcIso15693Response? Rejection(long? tagErrorCode) => tagErrorCode switch {
    null => null,
    >= 0 and <= byte.MaxValue => new(ErrorResponseFlag, (byte)tagErrorCode.Value, []),
    _ => throw new NfcConnectionException(new(NfcErrorCode.InvalidData, "iso15693.response.invalid"))
  };

  /// <summary>Checks that a native reply has a consistent error state and the selected standard command's shape.</summary>
  /// <param name="response">The copied native reply.</param>
  /// <param name="command">The submitted command; custom data remains uninterpreted.</param>
  /// <returns>The validated response.</returns>
  /// <exception cref="NfcConnectionException">The reply is missing, inconsistent or has an invalid block length.</exception>
  internal static NfcIso15693Response Validate(NfcIso15693Response? response, byte command) {
    if (response is null || response.Data.IsDefault
      || ((response.Flags & ErrorResponseFlag) != 0) != response.ErrorCode.HasValue
      || response.ErrorCode is null && (command == ReadSingleBlockCommand && response.Data.Length is < 1 or > 32
        || command == WriteSingleBlockCommand && !response.Data.IsEmpty))
      throw new NfcConnectionException(new(NfcErrorCode.InvalidData, "iso15693.response.invalid"));
    return response;
  }
}

/// <summary>Maps stable Core NFC domain/code values without parsing native error text.</summary>
internal static class IosNfcErrors {
  /// <summary>Identifies the zero-length NDEF read completion that Core NFC reports for a formatted tag without a message.</summary>
  /// <param name="domain">The actual NSError domain.</param>
  /// <param name="code">The actual NSError code.</param>
  /// <returns>True when a read completion denotes a legitimate absence of data rather than a failure.</returns>
  internal static bool IsEmptyNdefMessage(string domain, long code) =>
    domain is "NFCError" or "NFCErrorDomain" && code == 403;

  /// <summary>Preserves native diagnostics and gives host-localizable, actionable outcomes.</summary>
  /// <param name="domain">The actual NSError domain.</param>
  /// <param name="code">The actual NSError code.</param>
  /// <returns>The classified shared failure; unknown domains remain I/O failures.</returns>
  internal static NfcError Map(string domain, long code) {
    var (category, reason) = domain != "NFCError" && domain != "NFCErrorDomain"
      ? (NfcErrorCode.IoFailure, "ios.native.failure")
      : code switch {
        1 => (NfcErrorCode.Unsupported, "ios.native.unsupportedFeature"),
        2 => (NfcErrorCode.Configuration, "ios.configuration.entitlementOrProvisioning"),
        3 or 4 or 5 or 300 => (NfcErrorCode.Configuration, "ios.native.invalidParameters"),
        6 => (NfcErrorCode.NotAvailable, "ios.native.radioDisabled"),
        100 => (NfcErrorCode.TagLost, "ios.native.tagLost"),
        103 or 202 or 204 => (NfcErrorCode.SessionEnded, "ios.native.sessionEnded"),
        104 => (NfcErrorCode.InvalidTag, "ios.native.tagNotConnected"),
        105 or 402 => (NfcErrorCode.CapacityExceeded, "ios.native.capacity"),
        200 => (NfcErrorCode.Cancelled, "ios.session.userCancelled"),
        201 => (NfcErrorCode.Timeout, "ios.session.nativeTimeout"),
        203 => (NfcErrorCode.Busy, "ios.session.systemBusy"),
        400 => (NfcErrorCode.ReadOnly, "ios.ndef.readOnly"),
        403 => (NfcErrorCode.InvalidData, "ios.ndef.emptyMessage"),
        _ => (NfcErrorCode.IoFailure, "ios.native.failure")
      };
    return new(category, reason, domain, code.ToString(System.Globalization.CultureInfo.InvariantCulture));
  }
}
