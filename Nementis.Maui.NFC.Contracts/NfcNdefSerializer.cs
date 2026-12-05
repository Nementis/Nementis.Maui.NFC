using System.Buffers;
using System.Buffers.Binary;

namespace Nementis.Maui.NFC;

/// <summary>
///   Serializes complete NDEF records canonically and parses wire messages, reassembling valid chunks.
///   Binary payloads and unknown semantic types are preserved without text conversion.
/// </summary>
public static class NfcNdefSerializer {

  /// <summary>
  ///   Gets the exact canonical byte length, including message flags, length fields, types and identifiers.
  ///   Payloads of up to 255 bytes use short records; empty identifiers omit the identifier-length field.
  /// </summary>
  /// <exception cref="ArgumentNullException">The message is null.</exception>
  /// <exception cref="ArgumentException">
  ///   The message has no records, contains invalid TNF/field combinations, exceeds one-byte type/ID lengths,
  ///   or cannot be represented by a managed byte array.
  /// </exception>
  public static int GetSerializedLength(NfcNdefMessage message) {
    ArgumentNullException.ThrowIfNull(message);

    if (message.Records.IsEmpty) {
      throw new ArgumentException("An NDEF wire message requires at least one record.", nameof(message));
    }

    var length = 0;

    try {
      foreach (var record in message.Records) {
        if (record.Type.Length > byte.MaxValue || record.Identifier.Length > byte.MaxValue
          || !HasValidFields(record.TypeNameFormat, record.Type.Length, record.Identifier.Length, record.Payload.Length)) {
          throw new ArgumentException("The record has an invalid TNF, type, identifier or payload length.", nameof(message));
        }

        length = checked(length +
                          (record.Payload.Length <= byte.MaxValue ? 3 : 6) +
                          (record.Identifier.IsEmpty ? 0 : 1) +
                          record.Type.Length +
                          record.Identifier.Length +
                          record.Payload.Length);
      }
    }
    catch (OverflowException exception) {
      throw new ArgumentException("The serialized message exceeds the managed length limit.", nameof(message), exception);
    }

    if (length > Array.MaxLength) {
      throw new ArgumentException("The serialized message exceeds the managed array limit.", nameof(message));
    }

    return length;
  }

  /// <summary>
  ///   Serializes the entire message to a new buffer. Writes are never chunked, truncated or implicitly erased.
  ///   To encode an empty record, explicitly supply a TNF Empty record with empty fields.
  /// </summary>
  /// <exception cref="ArgumentNullException">The message is null.</exception>
  /// <exception cref="ArgumentException">The message fails <see cref="GetSerializedLength"/> validation.</exception>
  public static byte[] Serialize(NfcNdefMessage message) {
    var bytes = new byte[GetSerializedLength(message)];
    var offset = 0;

    for (var index = 0;
          index < message.Records.Length;
          index++) {
      var record = message.Records[index];
      var shortRecord = record.Payload.Length <= byte.MaxValue;

      bytes[offset++] = (byte)((index == 0 ? 0x80 : 0) |
                                 (index == message.Records.Length - 1 ? 0x40 : 0) |
                                 (shortRecord ? 0x10 : 0) |
                                 (record.Identifier.IsEmpty ? 0 : 0x08) |
                                 (byte)record.TypeNameFormat);

      bytes[offset++] = (byte)record.Type.Length;

      if (shortRecord) {
        bytes[offset++] = (byte)record.Payload.Length;
      }
      else {
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(offset), (uint)record.Payload.Length);
        offset += 4;
      }

      if (!record.Identifier.IsEmpty) {
        bytes[offset++] = (byte)record.Identifier.Length;
      }

      record.Type.AsSpan().CopyTo(bytes.AsSpan(offset));
      offset += record.Type.Length;
      record.Identifier.AsSpan().CopyTo(bytes.AsSpan(offset));
      offset += record.Identifier.Length;
      record.Payload.AsSpan().CopyTo(bytes.AsSpan(offset));
      offset += record.Payload.Length;
    }

    return bytes;
  }

  /// <summary>
  ///   Parses exactly one complete wire message into copied logical records.
  ///   Malformed flags, lengths, TNFs, chunks, missing message boundaries and trailing bytes return InvalidData.
  ///   Chunk layout and noncanonical length fields are not retained; serialization uses canonical unchunked records.
  /// </summary>
  public static NfcResult<NfcNdefMessage> Deserialize(ReadOnlySpan<byte> bytes) {
    var assembler = new RecordAssembler();
    var offset = 0;
    var first = true;

    while (offset < bytes.Length) {
      var failure = ReadRecord(bytes, ref offset, first, out var record) ?? assembler.Add(record);

      if (failure is not null) {
        return InvalidMessage(failure);
      }

      first = false;

      if (record.End) {
        return offset == bytes.Length
          ? NfcResult<NfcNdefMessage>.Success(NfcOperationContext.Create(), new NfcNdefMessage(assembler.Records))
          : InvalidMessage("ndef.message.trailingData");
      }
    }

    return InvalidMessage("ndef.message.unterminated");
  }

  /// <summary>Reads one wire record, validating its flags and bounding its lengths against the remaining input.</summary>
  /// <param name="bytes">The complete wire message.</param>
  /// <param name="offset">The offset of the record header, advanced past the record when it is valid.</param>
  /// <param name="first">Whether this is the first record of the message.</param>
  /// <param name="record">The record fields, sliced from <paramref name="bytes"/>.</param>
  /// <returns>The InvalidData reason, or null when the record is well-formed.</returns>
  private static string? ReadRecord(ReadOnlySpan<byte> bytes, ref int offset, bool first, out WireRecord record) {
    record = default;
    var header = bytes[offset++];
    var begin = (header & 0x80) != 0;
    var end = (header & 0x40) != 0;
    var continues = (header & 0x20) != 0;
    var shortRecord = (header & 0x10) != 0;
    var hasIdentifier = (header & 0x08) != 0;

    if (begin != first || (continues && end)) {
      return "ndef.message.flags";
    }

    var lengthFieldBytes = 1 + (shortRecord ? 1 : 4) + (hasIdentifier ? 1 : 0);

    if (bytes.Length - offset < lengthFieldBytes) {
      return "ndef.message.truncatedLength";
    }

    var typeLength = bytes[offset++];
    uint payloadLength;

    if (shortRecord) {
      payloadLength = bytes[offset++];
    }
    else {
      payloadLength = BinaryPrimitives.ReadUInt32BigEndian(bytes[offset..]);
      offset += 4;
    }

    var identifierLength = hasIdentifier ? bytes[offset++] : 0;

    // Validate unsigned wire lengths against remaining input before any narrowing or allocation.
    if ((long)typeLength + identifierLength + payloadLength > bytes.Length - offset) {
      return "ndef.message.truncatedBody";
    }

    var type = bytes.Slice(offset, typeLength);
    offset += typeLength;
    var identifier = bytes.Slice(offset, identifierLength);
    offset += identifierLength;
    var payload = bytes.Slice(offset, (int)payloadLength);
    offset += (int)payloadLength;
    record = new WireRecord((NfcNdefTypeNameFormat)(header & 0x07), end, continues, hasIdentifier, type, identifier, payload);
    return null;
  }

  private static bool HasValidFields(NfcNdefTypeNameFormat format, int typeLength, int identifierLength, int payloadLength) {
    return format switch {
      NfcNdefTypeNameFormat.Empty => typeLength == 0 && identifierLength == 0 && payloadLength == 0,
      NfcNdefTypeNameFormat.Unknown => typeLength == 0,
      NfcNdefTypeNameFormat.WellKnown or NfcNdefTypeNameFormat.Mime or NfcNdefTypeNameFormat.AbsoluteUri
        or NfcNdefTypeNameFormat.External => typeLength > 0,
      _ => false
    };
  }

  private static NfcResult<NfcNdefMessage> InvalidMessage(string reason) {
    return NfcResult<NfcNdefMessage>.Failure(NfcOperationContext.Create(), new NfcError(NfcErrorCode.InvalidData, reason));
  }

  /// <summary>Holds the fields of one wire record, sliced from the parsed message.</summary>
  /// <param name="format">The record's type name format.</param>
  /// <param name="end">Whether the message-end flag is set.</param>
  /// <param name="continues">Whether the chunk flag announces a following continuation chunk.</param>
  /// <param name="hasIdentifier">Whether the identifier-length flag is set.</param>
  /// <param name="type">The record type.</param>
  /// <param name="identifier">The record identifier.</param>
  /// <param name="payload">The record payload or chunk.</param>
  private readonly ref struct WireRecord(NfcNdefTypeNameFormat format, bool end, bool continues, bool hasIdentifier,
    ReadOnlySpan<byte> type, ReadOnlySpan<byte> identifier, ReadOnlySpan<byte> payload) {
    /// <summary>Gets the record's type name format.</summary>
    internal NfcNdefTypeNameFormat Format { get; } = format;
    /// <summary>Gets whether the message-end flag is set.</summary>
    internal bool End { get; } = end;
    /// <summary>Gets whether the chunk flag announces a following continuation chunk.</summary>
    internal bool Continues { get; } = continues;
    /// <summary>Gets whether the identifier-length flag is set.</summary>
    internal bool HasIdentifier { get; } = hasIdentifier;
    /// <summary>Gets the record type.</summary>
    internal ReadOnlySpan<byte> Type { get; } = type;
    /// <summary>Gets the record identifier.</summary>
    internal ReadOnlySpan<byte> Identifier { get; } = identifier;
    /// <summary>Gets the record payload or chunk.</summary>
    internal ReadOnlySpan<byte> Payload { get; } = payload;
  }

  /// <summary>Collects logical records, reassembling a chunked record from its initial and continuation chunks.</summary>
  private sealed class RecordAssembler {
    /// <summary>Accumulates the payload of the chunked record in progress, or null between logical records.</summary>
    private ArrayBufferWriter<byte>? _chunks;
    /// <summary>Stores the type name format of the chunked record in progress.</summary>
    private NfcNdefTypeNameFormat _chunkFormat = NfcNdefTypeNameFormat.Empty;
    /// <summary>Stores the type of the chunked record in progress.</summary>
    private byte[] _chunkType = [];
    /// <summary>Stores the identifier of the chunked record in progress.</summary>
    private byte[] _chunkIdentifier = [];

    /// <summary>Gets the completed logical records in message order.</summary>
    internal List<NfcNdefRecord> Records { get; } = [];

    /// <summary>Adds a complete record, an initial chunk or a continuation chunk.</summary>
    /// <param name="record">The well-formed wire record.</param>
    /// <returns>The InvalidData reason, or null when the record is valid in its position.</returns>
    internal string? Add(WireRecord record) {
      if (_chunks is not null) {
        return Continue(_chunks, record);
      }

      if (!HasValidFields(record.Format, record.Type.Length, record.Identifier.Length, record.Payload.Length)
        || (record.Continues && record.Format == NfcNdefTypeNameFormat.Empty)) {
        return "ndef.message.recordFields";
      }

      if (record.Continues) {
        _chunkFormat = record.Format;
        _chunkType = record.Type.ToArray();
        _chunkIdentifier = record.Identifier.ToArray();
        _chunks = new ArrayBufferWriter<byte>();
        _chunks.Write(record.Payload);
      }
      else {
        Records.Add(new NfcNdefRecord(record.Format, record.Type.ToArray(), record.Identifier.ToArray(),
          record.Payload.ToArray()));
      }

      return null;
    }

    /// <summary>Appends a continuation chunk, completing the logical record at its final chunk.</summary>
    /// <param name="chunks">The payload accumulated so far.</param>
    /// <param name="record">The well-formed continuation chunk.</param>
    /// <returns>The InvalidData reason, or null when the chunk is a valid continuation.</returns>
    private string? Continue(ArrayBufferWriter<byte> chunks, WireRecord record) {
      if (record.Format != NfcNdefTypeNameFormat.Unchanged || record.Type.Length != 0 || record.HasIdentifier) {
        return "ndef.message.chunkContinuation";
      }

      chunks.Write(record.Payload);

      if (!record.Continues) {
        Records.Add(new NfcNdefRecord(_chunkFormat, _chunkType, _chunkIdentifier, chunks.WrittenSpan.ToArray()));
        _chunks = null;
      }

      return null;
    }
  }

}
