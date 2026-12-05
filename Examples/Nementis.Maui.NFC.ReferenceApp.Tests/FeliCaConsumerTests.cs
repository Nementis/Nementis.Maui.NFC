using System.Collections.Immutable;
using Xunit;

namespace Nementis.Maui.NFC.ReferenceApp.Tests;

/// <summary>Asserts that the reference form produces semantic multi-service requests, not raw NFC-F frames.</summary>
public sealed class FeliCaConsumerTests {
  /// <summary>Preserves service/block ordering and both tag status flags independently of transport success.</summary>
  /// <param name="write">Whether to exercise write data validation or a read-only request.</param>
  /// <returns>Completion of one portable FeliCa workflow.</returns>
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task MultiServiceWorkflowPreservesSemanticCodesAndStatuses(bool write) {
    var values = new Dictionary<string, string> {
      ["Services"] = "090F 000B",
      ["Blocks"] = "1:256 0:12",
      ["Data"] = Convert.ToHexString(Enumerable.Range(0, 32).Select(value => (byte)value).ToArray())
    };
    using var prepared = PortableOperationsTests.Prepare(write ? "f.write" : "f.read", values);
    var felica = new RecordingFeliCa();
    var tag = new ConsumerTag();
    tag.Views.Add(typeof(INfcFeliCaTag), felica);
    string? response = null;
    await prepared.Execute(tag, (_, details) => response = details, default);
    Assert.Equal([0x090F, 0x000B], felica.Services.Select(value => (int)value).ToArray());
    Assert.Equal(new NfcFeliCaBlock(1, 256), felica.Blocks[0]);
    Assert.Equal(new NfcFeliCaBlock(0, 12), felica.Blocks[1]);
    Assert.Equal(write ? 32 : 0, felica.Written.Length);
    Assert.Contains("01/02", response);
    Assert.Equal(write, prepared.Warning is not null);
  }

  /// <summary>Rejects mismatched block data and invalid service references before acquiring NFC.</summary>
  /// <param name="blocks">The proposed block descriptors.</param>
  /// <param name="data">The proposed write bytes.</param>
  [Theory]
  [InlineData("1:0", "00000000000000000000000000000000")]
  [InlineData("0:0", "0000")]
  [InlineData("0:65536", "00000000000000000000000000000000")]
  public void InvalidDescriptorsOrWriteSizesAreRejected(string blocks, string data) =>
    Assert.Throws<FormatException>(() => PortableOperationsTests.Prepare("f.write", new() {
      ["Services"] = "090F",
      ["Blocks"] = blocks,
      ["Data"] = data
    }));

  /// <summary>Records only the semantic FeliCa interface; no native RF support is inferred.</summary>
  private sealed class RecordingFeliCa : INfcFeliCaTag {
    /// <summary>Gets the ordered semantic service codes passed by the actual consumer.</summary>
    internal ImmutableArray<ushort> Services { get; private set; } = [];
    /// <summary>Gets the ordered descriptors passed by the actual consumer.</summary>
    internal ImmutableArray<NfcFeliCaBlock> Blocks { get; private set; } = [];
    /// <summary>Gets the exact copied write bytes.</summary>
    internal byte[] Written { get; private set; } = [];
    /// <inheritdoc />
    public Guid TagId { get; } = Guid.NewGuid();
    /// <inheritdoc />
    public Task<NfcResult<NfcProtocolCapabilities>> QueryCapabilitiesAsync(CancellationToken cancellationToken = default) =>
      throw new NotSupportedException("Capabilities are not requested by this scripted command.");
    /// <inheritdoc />
    public Task<NfcResult<NfcFeliCaResponse>> ReadWithoutEncryptionAsync(ImmutableArray<ushort> serviceCodes,
      ImmutableArray<NfcFeliCaBlock> blocks, CancellationToken cancellationToken = default) {
      Services = serviceCodes;
      Blocks = blocks;
      return Task.FromResult(NfcResult<NfcFeliCaResponse>.Success(NfcOperationContext.Create(), new(1, 2, [])));
    }
    /// <inheritdoc />
    public Task<NfcResult<NfcFeliCaResponse>> WriteWithoutEncryptionAsync(ImmutableArray<ushort> serviceCodes,
      ImmutableArray<NfcFeliCaBlock> blocks, ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default) {
      Written = data.ToArray();
      return ReadWithoutEncryptionAsync(serviceCodes, blocks, cancellationToken);
    }
  }
}
