namespace Nementis.Maui.NFC;

/// <summary>
///   Extracts the NDEF message from the data area of an NFC Forum Type 2 tag (NFC Forum Type 2 Tag specification,
///   TLV blocks starting at page 4), reading only as many four-page blocks as the TLVs require.
/// </summary>
internal static class NfcType2NdefTlv {
  /// <summary>The first page of the Type 2 data area, after UID, lock bytes and Capability Container.</summary>
  internal const int FirstDataPage = 4;
  /// <summary>Bytes a READ (0x30) command returns: four consecutive four-byte pages.</summary>
  internal const int ReadLength = 16;
  /// <summary>Extra data-area bytes allowed beyond the NDEF capacity for TLV headers and control TLVs.</summary>
  internal const int HeaderAllowance = 32;

  private const byte NullTlv = 0x00;
  private const byte NdefTlv = 0x03;
  private const byte TerminatorTlv = 0xFE;

  /// <summary>Reads the first NDEF TLV value, skipping NULL, lock/memory control and proprietary TLVs.</summary>
  /// <param name="readFourPages">Issues one READ for the given page and returns its sixteen bytes.</param>
  /// <param name="maxDataBytes">The largest data-area span that may be read before the TLVs are declared invalid.</param>
  /// <returns>The serialized NDEF message, or null when the tag holds no message (empty NDEF TLV or Terminator).</returns>
  /// <exception cref="NfcConnectionException">The data area holds no well-formed NDEF TLV within the limit.</exception>
  internal static byte[]? ReadMessage(Func<int, byte[]> readFourPages, int maxDataBytes) {
    ArgumentNullException.ThrowIfNull(readFourPages);
    var area = new DataArea(readFourPages, maxDataBytes);
    var offset = 0;
    while (true) {
      var type = area.At(offset);
      if (type == NullTlv) {
        offset++;
        continue;
      }
      if (type == TerminatorTlv) return null;
      var (length, header) = ReadTlvLength(area, offset);
      if (type == NdefTlv) return length == 0 ? null : area.Slice(offset + header, length);
      offset += header + length;
    }
  }

  /// <summary>Reads the one-byte or three-byte TLV length field that follows the type byte.</summary>
  /// <param name="area">The lazily read data area.</param>
  /// <param name="offset">The offset of the TLV type byte.</param>
  /// <returns>The TLV value length and the total header size (type and length bytes).</returns>
  private static (int Length, int Header) ReadTlvLength(DataArea area, int offset) {
    int length = area.At(offset + 1);
    return length == 0xFF ? (area.At(offset + 2) << 8 | area.At(offset + 3), 4) : (length, 2);
  }

  /// <summary>Reads the Type 2 data area in four-page blocks, only as far as the TLV parser requires.</summary>
  /// <param name="readFourPages">Issues one READ for the given page and returns its sixteen bytes.</param>
  /// <param name="maxDataBytes">The largest span that may be read before the TLVs are declared invalid.</param>
  private sealed class DataArea(Func<int, byte[]> readFourPages, int maxDataBytes) {
    private readonly List<byte> data = new(ReadLength * 4);
    private int page = FirstDataPage;

    /// <summary>Returns the byte at an offset, reading further blocks when needed.</summary>
    /// <param name="offset">The data-area offset.</param>
    /// <returns>The byte value.</returns>
    public byte At(int offset) {
      Ensure(offset + 1);
      return data[offset];
    }

    /// <summary>Returns a copy of a data-area span, reading further blocks when needed.</summary>
    /// <param name="offset">The first data-area offset.</param>
    /// <param name="length">The number of bytes.</param>
    /// <returns>The copied bytes.</returns>
    public byte[] Slice(int offset, int length) {
      Ensure(offset + length);
      return data.GetRange(offset, length).ToArray();
    }

    private void Ensure(int count) {
      while (data.Count < count) {
        if (data.Count >= maxDataBytes) throw Invalid();
        var block = readFourPages(page);
        if (block is not { Length: ReadLength }) throw Invalid();
        data.AddRange(block);
        page += ReadLength / 4;
      }
    }

    /// <summary>Creates the failure for a data area that cannot be parsed as Type 2 TLVs.</summary>
    /// <returns>The typed invalid-data failure.</returns>
    private static NfcConnectionException Invalid() =>
      new(new(NfcErrorCode.InvalidData, "ndef.type2.tlv.invalid"));
  }
}
