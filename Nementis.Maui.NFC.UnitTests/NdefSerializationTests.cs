using System.Buffers.Binary;

namespace Nementis.Maui.NFC.Tests;

public class NdefSerializationTests {
  [Fact]
  public void BinaryMultiRecordMessageHasExactFlagsTypesIdentifiersAndPayloads() {
    var message = new NfcNdefMessage([
      new(NfcNdefTypeNameFormat.Mime, [0x61, 0x2F, 0x62], [0x01, 0xFF], [0x00, 0x80, 0xFF]),
      new(NfcNdefTypeNameFormat.External, [0x78], null, [0x41])
    ]);
    byte[] expected = [
      0x9A, 3, 3, 2, 0x61, 0x2F, 0x62, 0x01, 0xFF, 0x00, 0x80, 0xFF,
      0x54, 1, 1, 0x78, 0x41
    ];
    Assert.Equal(expected.Length, NfcNdefSerializer.GetSerializedLength(message));
    Assert.Equal(expected, NfcNdefSerializer.Serialize(message));
    var parsed = NfcNdefSerializer.Deserialize(expected);
    Assert.True(parsed.IsSuccess);
    AssertMessageEqual(message, parsed.Value);
  }

  [Theory]
  [InlineData(0)]
  [InlineData(1)]
  [InlineData(254)]
  [InlineData(255)]
  [InlineData(256)]
  [InlineData(257)]
  [InlineData(65535)]
  [InlineData(65536)]
  public void PayloadBoundariesUseExactShortOrBigEndianLongLengths(int payloadLength) {
    var payload = Enumerable.Range(0, payloadLength).Select(index => (byte)index).ToArray();
    var message = new NfcNdefMessage([new(NfcNdefTypeNameFormat.Unknown, [], [], payload)]);
    var bytes = NfcNdefSerializer.Serialize(message);
    var shortRecord = payloadLength <= 255;
    Assert.Equal((shortRecord ? 3 : 6) + payloadLength, bytes.Length);
    Assert.Equal(bytes.Length, NfcNdefSerializer.GetSerializedLength(message));
    Assert.Equal(shortRecord ? 0xD5 : 0xC5, bytes[0]);
    Assert.Equal(0, bytes[1]);
    if (shortRecord) {
      Assert.Equal(payloadLength, bytes[2]);
    }
    else {
      Assert.Equal((uint)payloadLength, BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(2, 4)));
    }
    AssertMessageEqual(message, NfcNdefSerializer.Deserialize(bytes).Value);
  }

  [Theory]
  [InlineData(NfcNdefTypeNameFormat.WellKnown)]
  [InlineData(NfcNdefTypeNameFormat.Mime)]
  [InlineData(NfcNdefTypeNameFormat.AbsoluteUri)]
  [InlineData(NfcNdefTypeNameFormat.External)]
  public void FullByteLengthTypesAndIdentifiersArePreserved(NfcNdefTypeNameFormat format) {
    var field = Enumerable.Range(0, 255).Select(index => (byte)index).ToArray();
    var message = new NfcNdefMessage([new(format, field, field, [0xFF])]);
    var bytes = NfcNdefSerializer.Serialize(message);
    Assert.Equal(515, bytes.Length);
    Assert.Equal(255, bytes[1]);
    Assert.Equal(255, bytes[3]);
    AssertMessageEqual(message, NfcNdefSerializer.Deserialize(bytes).Value);
  }

  [Fact]
  public void ManyRecordsHaveOnlyOneBeginAndEndFlag() {
    var message = new NfcNdefMessage(Enumerable.Range(0, 300)
      .Select(index => new NfcNdefRecord(NfcNdefTypeNameFormat.Unknown, [], [], [(byte)index])));
    var bytes = NfcNdefSerializer.Serialize(message);
    Assert.Equal(0x95, bytes[0]);
    Assert.Equal(0x15, bytes[4]);
    Assert.Equal(0x55, bytes[^4]);
    AssertMessageEqual(message, NfcNdefSerializer.Deserialize(bytes).Value);
  }

  [Fact]
  public void EmptyMessageRequiresAnExplicitEmptyRecordAndDoesNotMeanEraseOrFormat() {
    var emptyMessage = new NfcNdefMessage([]);
    Assert.Empty(emptyMessage.Records);
    Assert.Throws<ArgumentException>(() => NfcNdefSerializer.GetSerializedLength(emptyMessage));
    Assert.Throws<ArgumentException>(() => NfcNdefSerializer.Serialize(emptyMessage));
    var message = new NfcNdefMessage([new(NfcNdefTypeNameFormat.Empty, [], null, [])]);
    byte[] expected = [0xD0, 0, 0];
    Assert.Equal(expected, NfcNdefSerializer.Serialize(message));
    AssertMessageEqual(message, NfcNdefSerializer.Deserialize(expected).Value);
    AssertInvalid(NfcNdefSerializer.Deserialize([]));
  }

  [Theory]
  [InlineData(NfcNdefTypeNameFormat.Empty, 1, 0, 0)]
  [InlineData(NfcNdefTypeNameFormat.Empty, 0, 1, 0)]
  [InlineData(NfcNdefTypeNameFormat.Empty, 0, 0, 1)]
  [InlineData(NfcNdefTypeNameFormat.Unknown, 1, 0, 0)]
  [InlineData(NfcNdefTypeNameFormat.WellKnown, 0, 0, 0)]
  [InlineData(NfcNdefTypeNameFormat.Mime, 0, 0, 1)]
  [InlineData(NfcNdefTypeNameFormat.AbsoluteUri, 0, 0, 1)]
  [InlineData(NfcNdefTypeNameFormat.External, 0, 0, 1)]
  [InlineData(NfcNdefTypeNameFormat.Unchanged, 0, 0, 1)]
  [InlineData(NfcNdefTypeNameFormat.Reserved, 0, 0, 1)]
  [InlineData((NfcNdefTypeNameFormat)8, 1, 0, 1)]
  [InlineData((NfcNdefTypeNameFormat)255, 1, 0, 1)]
  [InlineData(NfcNdefTypeNameFormat.Mime, 256, 0, 1)]
  [InlineData(NfcNdefTypeNameFormat.Unknown, 0, 256, 1)]
  public void SerializationRejectsInvalidTnfAndFieldLengths(
    NfcNdefTypeNameFormat format, int typeLength, int identifierLength, int payloadLength) {
    var message = new NfcNdefMessage([
      new(format, new byte[typeLength], new byte[identifierLength], new byte[payloadLength])
    ]);
    Assert.Throws<ArgumentException>(() => NfcNdefSerializer.Serialize(message));
    Assert.Throws<ArgumentException>(() => NfcNdefSerializer.GetSerializedLength(message));
  }

  [Fact]
  public void NullArgumentsAreDotNetErrorsButAbsentRecordIdentifiersAreValid() {
    Assert.Throws<ArgumentNullException>(() => NfcNdefSerializer.Serialize(null!));
    Assert.Throws<ArgumentNullException>(() => NfcNdefSerializer.GetSerializedLength(null!));
    Assert.Throws<ArgumentNullException>(() => new NfcNdefRecord(NfcNdefTypeNameFormat.Empty, null!, null, []));
    Assert.Throws<ArgumentNullException>(() => new NfcNdefRecord(NfcNdefTypeNameFormat.Empty, [], null, null!));
    Assert.Throws<ArgumentNullException>(() => new NfcNdefMessage(null!));
    Assert.Throws<ArgumentException>(() => new NfcNdefMessage([null!]));
    Assert.Empty(new NfcNdefRecord(NfcNdefTypeNameFormat.Empty, [], null, []).Identifier);
    Assert.Empty(new NfcNdefRecord(NfcNdefTypeNameFormat.Empty, [], [], []).Identifier);
  }

  [Fact]
  public void ValidChunksRetainFirstTypeAndIdentifierAndAreCanonicallyReassembled() {
    byte[] bytes = [
      0xBA, 1, 2, 1, 0x78, 0x0A, 0x11, 0x22,
      0x36, 0, 1, 0x33,
      0x56, 0, 1, 0x44
    ];
    var parsed = NfcNdefSerializer.Deserialize(bytes);
    Assert.True(parsed.IsSuccess);
    var record = Assert.Single(parsed.Value.Records);
    Assert.Equal(NfcNdefTypeNameFormat.Mime, record.TypeNameFormat);
    Assert.Equal(new byte[] { 0x78 }, record.Type);
    Assert.Equal(new byte[] { 0x0A }, record.Identifier);
    Assert.Equal(new byte[] { 0x11, 0x22, 0x33, 0x44 }, record.Payload);
    Assert.Equal(new byte[] { 0xDA, 1, 4, 1, 0x78, 0x0A, 0x11, 0x22, 0x33, 0x44 },
      NfcNdefSerializer.Serialize(parsed.Value));
    AssertAllTruncationsInvalid(bytes);
  }

  [Fact]
  public void ChunkedUnknownRecordsCanPrecedeAnotherChunkedRecord() {
    byte[] bytes = [
      0xB5, 0, 1, 0xFF, 0x16, 0, 1, 0x80,
      0x31, 1, 1, 0x54, 0x01, 0x56, 0, 0
    ];
    var parsed = NfcNdefSerializer.Deserialize(bytes);
    Assert.True(parsed.IsSuccess);
    Assert.Equal(2, parsed.Value.Records.Length);
    Assert.Equal(NfcNdefTypeNameFormat.Unknown, parsed.Value.Records[0].TypeNameFormat);
    Assert.Equal(new byte[] { 0xFF, 0x80 }, parsed.Value.Records[0].Payload);
    Assert.Equal(new byte[] { 0x54 }, parsed.Value.Records[1].Type);
    Assert.Equal(new byte[] { 0x01 }, parsed.Value.Records[1].Payload);
    AssertMessageEqual(parsed.Value, NfcNdefSerializer.Deserialize(NfcNdefSerializer.Serialize(parsed.Value)).Value);
  }

  [Theory]
  [InlineData(new byte[] { 0xDD, 0, 0, 0 })]
  [InlineData(new byte[] { 0xC5, 0, 0, 0, 0, 0 })]
  public void NoncanonicalLengthFieldsParseButSerializeCanonically(byte[] bytes) {
    var parsed = NfcNdefSerializer.Deserialize(bytes);
    Assert.True(parsed.IsSuccess);
    Assert.Equal(new byte[] { 0xD5, 0, 0 }, NfcNdefSerializer.Serialize(parsed.Value));
  }

  [Fact]
  public void ParsedSnapshotsAndSerializedBuffersAreIndependent() {
    byte[] bytes = [0xDA, 1, 2, 1, 0x78, 0x01, 0x00, 0xFF];
    var original = bytes.ToArray();
    var message = NfcNdefSerializer.Deserialize(bytes).Value;
    Array.Fill(bytes, (byte)0);
    var serialized = NfcNdefSerializer.Serialize(message);
    Assert.Equal(original, serialized);
    Array.Fill(serialized, (byte)0);
    Assert.Equal(original, NfcNdefSerializer.Serialize(message));
    AssertAllTruncationsInvalid(original);
  }

  public static TheoryData<byte[]> MalformedMessages => new() {
    new byte[] { 0x50, 0, 0 },                         // Missing MB.
    new byte[] { 0x90, 0, 0 },                         // Missing ME.
    new byte[] { 0x95, 0, 0, 0xD5, 0, 0 },             // Repeated MB.
    new byte[] { 0xD0, 0, 0, 0 },                      // Trailing data.
    new byte[] { 0xD8, 0, 0 },                         // Missing ID length.
    new byte[] { 0xC5, 0, 0, 0, 0 },                   // Truncated long length.
    new byte[] { 0xC5, 0, 0xFF, 0xFF, 0xFF, 0xFF },   // Unsigned payload overflow.
    new byte[] { 0xC5, 0, 0x80, 0, 0, 0 },
    new byte[] { 0xD1, 1, 0 },                         // Missing type.
    new byte[] { 0xDD, 0, 0, 1 },                      // Missing ID.
    new byte[] { 0xD5, 0, 1 },                         // Missing payload.
    new byte[] { 0xD0, 1, 0, 0x54 },                   // Empty TNF with type.
    new byte[] { 0xD0, 0, 1, 0x00 },                   // Empty TNF with payload.
    new byte[] { 0xD8, 0, 0, 1, 0x01 },                // Empty TNF with ID.
    new byte[] { 0xD1, 0, 0 },                         // Typed TNF without type.
    new byte[] { 0xD5, 1, 0, 0x54 },                   // Unknown TNF with type.
    new byte[] { 0xD6, 0, 0 },                         // Standalone Unchanged.
    new byte[] { 0xD7, 0, 0 },                         // Reserved TNF.
    new byte[] { 0xF5, 0, 0 },                         // CF and ME together.
    new byte[] { 0xB0, 0, 0, 0x56, 0, 0 },             // Chunked Empty.
    new byte[] { 0xB1, 0, 0, 0x56, 0, 0 },             // Chunked typed TNF without type.
    new byte[] { 0xB5, 0, 1, 0xAA },                   // Unfinished chunk.
    new byte[] { 0xB5, 0, 1, 0xAA, 0x16, 0, 0 },       // Final chunk without ME.
    new byte[] { 0xB5, 0, 1, 0xAA, 0x55, 0, 0 },       // Changed continuation TNF.
    new byte[] { 0xB5, 0, 1, 0xAA, 0x56, 1, 0, 0x54 }, // Continuation with type.
    new byte[] { 0xB5, 0, 1, 0xAA, 0x5E, 0, 0, 0 },    // Continuation with IL, even zero.
    new byte[] { 0xB5, 0, 1, 0xAA, 0xD6, 0, 0 },       // Continuation with MB.
    new byte[] { 0xB5, 0, 1, 0xAA, 0x76, 0, 0 }        // Continuation with CF and ME.
  };

  [Theory]
  [MemberData(nameof(MalformedMessages))]
  public void MalformedWireDataReturnsTypedFailuresWithoutPartialMessages(byte[] bytes) =>
    AssertInvalid(NfcNdefSerializer.Deserialize(bytes));

  [Fact]
  public void AllOneAndTwoByteInputsFailWithoutExceptions() {
    for (var first = 0; first <= 255; first++) {
      AssertInvalid(NfcNdefSerializer.Deserialize([(byte)first]));
      for (var second = 0; second <= 255; second++) {
        AssertInvalid(NfcNdefSerializer.Deserialize([(byte)first, (byte)second]));
      }
    }
  }

  [Fact]
  public void GeneratedMessagesRoundTripAcrossFieldAndPayloadBoundaries() {
    var random = new Random(20261024);
    int[] sizes = [0, 1, 254, 255, 256, 1024];
    for (var iteration = 0; iteration < 100; iteration++) {
      var records = new List<NfcNdefRecord>();
      for (var index = 0; index < random.Next(1, 8); index++) {
        var format = (NfcNdefTypeNameFormat)random.Next(1, 6);
        var type = new byte[format == NfcNdefTypeNameFormat.Unknown ? 0 : random.Next(1, 256)];
        var identifier = new byte[random.Next(256)];
        var payload = new byte[sizes[random.Next(sizes.Length)]];
        random.NextBytes(type);
        random.NextBytes(identifier);
        random.NextBytes(payload);
        records.Add(new(format, type, identifier, payload));
      }
      var message = new NfcNdefMessage(records);
      var bytes = NfcNdefSerializer.Serialize(message);
      Assert.Equal(bytes.Length, NfcNdefSerializer.GetSerializedLength(message));
      AssertMessageEqual(message, NfcNdefSerializer.Deserialize(bytes).Value);
    }
  }

  private static void AssertAllTruncationsInvalid(byte[] bytes) {
    for (var length = 0; length < bytes.Length; length++) {
      AssertInvalid(NfcNdefSerializer.Deserialize(bytes.AsSpan(0, length)));
    }
  }

  private static void AssertInvalid(NfcResult<NfcNdefMessage> result) {
    Assert.False(result.IsSuccess);
    Assert.Equal(NfcErrorCode.InvalidData, result.Error!.Code);
    Assert.StartsWith("ndef.message.", result.Error.ReasonCode);
    Assert.NotEqual(Guid.Empty, result.Context.OperationId);
    Assert.Equal(NfcMutationDisposition.NotAttempted, result.Effects.Mutation);
    Assert.Throws<InvalidOperationException>(() => result.Value);
  }

  private static void AssertMessageEqual(NfcNdefMessage expected, NfcNdefMessage actual) {
    Assert.Equal(expected.Records.Length, actual.Records.Length);
    for (var index = 0; index < expected.Records.Length; index++) {
      Assert.Equal(expected.Records[index].TypeNameFormat, actual.Records[index].TypeNameFormat);
      Assert.Equal<byte>(expected.Records[index].Type, actual.Records[index].Type);
      Assert.Equal<byte>(expected.Records[index].Identifier, actual.Records[index].Identifier);
      Assert.Equal<byte>(expected.Records[index].Payload, actual.Records[index].Payload);
    }
  }
}
