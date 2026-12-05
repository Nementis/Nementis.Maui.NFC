using System.Collections.Immutable;

namespace Nementis.Maui.NFC;

/// <summary>
///   Implements FeliCa read/write without encryption with one set of service and block-list semantics shared by
///   Android (complete NFC-F frames) and iOS (Core NFC service-code and block-list arrays).
/// </summary>
internal static class FeliCaCodec {
  /// <summary>Gets the number of bytes in one FeliCa block.</summary>
  internal const int BlockLength = 16;
  /// <summary>Gets the largest complete FeliCa frame, because its native length field is one byte.</summary>
  internal const int MaximumFrameLength = 255;
  /// <summary>Counts the length byte, command code, IDm, service count and block count of every frame.</summary>
  private const int FrameOverhead = 1 + 1 + 8 + 1 + 1;

  /// <summary>Validates semantic lists without exposing arbitrary raw NFC-F frames.</summary>
  /// <param name="services">The initialized list of 1-16 service codes.</param>
  /// <param name="blocks">The initialized list of 1-15 non-null access-mode-zero block descriptors.</param>
  /// <exception cref="ArgumentException">A list length or descriptor/service index is invalid.</exception>
  internal static void Validate(ImmutableArray<ushort> services, ImmutableArray<NfcFeliCaBlock> blocks) {
    if (services.IsDefaultOrEmpty || services.Length > 16 || blocks.IsDefaultOrEmpty || blocks.Length > 15
      || blocks.Any(block => block is null || block.ServiceIndex >= services.Length))
      throw new ArgumentException("FeliCa requires 1-16 services and 1-15 valid block descriptors.");
  }

  /// <summary>Requires exactly one complete block of write data per descriptor.</summary>
  /// <param name="blockCount">The validated number of block descriptors.</param>
  /// <param name="data">The supplied write data.</param>
  /// <exception cref="ArgumentException">The data is not sixteen bytes per block.</exception>
  internal static void ValidateWriteData(int blockCount, ReadOnlyMemory<byte> data) {
    if (data.Length != blockCount * BlockLength)
      throw new ArgumentException("Supply exactly sixteen bytes per FeliCa block.", nameof(data));
  }

  /// <summary>Encodes one service code as two little-endian bytes.</summary>
  /// <param name="service">The semantic service code.</param>
  /// <returns>The least-significant byte followed by the most-significant byte.</returns>
  internal static ImmutableArray<byte> EncodeServiceCode(ushort service) => [(byte)service, (byte)(service >> 8)];

  /// <summary>Encodes every service code in the requested order.</summary>
  /// <param name="services">The validated service codes.</param>
  /// <returns>One two-byte little-endian array per service.</returns>
  internal static ImmutableArray<ImmutableArray<byte>> EncodeServiceCodes(ImmutableArray<ushort> services) =>
    [.. services.Select(EncodeServiceCode)];

  /// <summary>Encodes one access-mode-zero block-list element.</summary>
  /// <param name="block">The validated block descriptor.</param>
  /// <returns>Two bytes for a block up to 255, otherwise three bytes with the most-significant block byte last.</returns>
  internal static ImmutableArray<byte> EncodeBlockElement(NfcFeliCaBlock block) => block.BlockNumber <= 255
    ? [(byte)(block.ServiceIndex | 0x80), (byte)block.BlockNumber]
    : [block.ServiceIndex, (byte)block.BlockNumber, (byte)(block.BlockNumber >> 8)];

  /// <summary>Encodes every block-list element in the requested order.</summary>
  /// <param name="blocks">The validated block descriptors.</param>
  /// <returns>One element array per descriptor.</returns>
  internal static ImmutableArray<ImmutableArray<byte>> EncodeBlockList(ImmutableArray<NfcFeliCaBlock> blocks) =>
    [.. blocks.Select(EncodeBlockElement)];

  /// <summary>Checks that the complete request would fit the one-byte FeliCa length field.</summary>
  /// <param name="services">The validated service codes.</param>
  /// <param name="blocks">The validated block descriptors.</param>
  /// <param name="dataLength">The write data length, or zero for a read.</param>
  /// <exception cref="NfcConnectionException">The frame would exceed 255 bytes.</exception>
  internal static void EnsureCapacity(ImmutableArray<ushort> services, ImmutableArray<NfcFeliCaBlock> blocks, int dataLength) {
    var length = FrameOverhead + 2 * services.Length + blocks.Sum(block => block.BlockNumber <= 255 ? 2 : 3) + dataLength;
    if (length > MaximumFrameLength)
      throw new NfcConnectionException(new(NfcErrorCode.CapacityExceeded, "felica.command.capacity"));
  }

  /// <summary>Constructs native length, command, IDm, little-endian services, block elements and optional write data.</summary>
  /// <param name="idm">The discovered eight-byte IDm; not reversed or replaced by manufacturer data.</param>
  /// <param name="services">Validated semantic service codes.</param>
  /// <param name="blocks">Validated access-mode-zero block descriptors.</param>
  /// <param name="data">Write data, or null for a read.</param>
  /// <returns>One complete NFC-F frame, including its native length byte and excluding SoD/CRC.</returns>
  /// <exception cref="NfcConnectionException">IDm is missing or the frame exceeds the one-byte FeliCa length field.</exception>
  internal static byte[] Encode(ImmutableArray<byte> idm, ImmutableArray<ushort> services,
    ImmutableArray<NfcFeliCaBlock> blocks, byte[]? data) {
    if (idm.Length != 8) throw new NfcConnectionException(new(NfcErrorCode.Unsupported, "felica.idm.invalid"));
    EnsureCapacity(services, blocks, data?.Length ?? 0);
    var frame = new List<byte> { 0, data is null ? (byte)0x06 : (byte)0x08 };
    frame.AddRange(idm);
    frame.Add((byte)services.Length);
    foreach (var service in EncodeServiceCodes(services)) frame.AddRange(service);
    frame.Add((byte)blocks.Length);
    foreach (var element in EncodeBlockList(blocks)) frame.AddRange(element);
    if (data is not null) frame.AddRange(data);
    frame[0] = (byte)frame.Count;
    return frame.ToArray();
  }

  /// <summary>Checks native length, response command, echoed IDm, status flags and complete ordered read blocks.</summary>
  /// <param name="response">The complete native response including its length byte.</param>
  /// <param name="idm">The exact IDm used by the request.</param>
  /// <param name="blockCount">The requested number of blocks.</param>
  /// <param name="write">Whether the request was Write Without Encryption.</param>
  /// <returns>Both unmodified tag flags and copied data; a well-framed tag error remains a protocol response.</returns>
  /// <exception cref="NfcConnectionException">The frame is truncated, mismatched, overlong or has inconsistent block counts.</exception>
  internal static NfcFeliCaResponse Decode(byte[] response, ImmutableArray<byte> idm, int blockCount, bool write) {
    if (response.Length < 12 || response.Length != response[0] || response[1] != (write ? 0x09 : 0x07)
      || !response.AsSpan(2, 8).SequenceEqual(idm.AsSpan())) throw InvalidResponse();
    var error = response[10] != 0 || response[11] != 0;
    if (error || write) {
      if (response.Length != 12) throw InvalidResponse();
      return new(response[10], response[11], []);
    }
    if (response.Length != 13 + BlockLength * blockCount || response[12] != blockCount) throw InvalidResponse();
    return new(response[10], response[11], response.AsSpan(13).ToArray().ToImmutableArray());
  }

  /// <summary>Checks the response shape of a platform that has already separated status flags from block data.</summary>
  /// <param name="response">The copied response, or null when the native completion carried none.</param>
  /// <param name="blockCount">The requested number of blocks.</param>
  /// <param name="write">Whether the request was Write Without Encryption.</param>
  /// <returns>The same response; a non-zero status is protocol data, not a transport failure.</returns>
  /// <exception cref="NfcConnectionException">The response is missing, or its data does not match the status and request.</exception>
  internal static NfcFeliCaResponse ValidateResponse(NfcFeliCaResponse? response, int blockCount, bool write) {
    if (response is null || response.Data.IsDefault) throw InvalidResponse();
    var error = response.StatusFlag1 != 0 || response.StatusFlag2 != 0;
    if (error || write ? !response.Data.IsEmpty : response.Data.Length != BlockLength * blockCount) throw InvalidResponse();
    return response;
  }

  /// <summary>Creates the sanitized FeliCa framing failure.</summary>
  /// <returns>The classified invalid-data exception for the worker engine.</returns>
  private static NfcConnectionException InvalidResponse() => new(new(NfcErrorCode.InvalidData, "felica.response.invalid"));
}
