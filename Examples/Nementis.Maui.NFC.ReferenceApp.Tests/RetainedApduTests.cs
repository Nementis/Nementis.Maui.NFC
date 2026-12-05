using System.Collections.Immutable;
using Xunit;

namespace Nementis.Maui.NFC.ReferenceApp.Tests;

/// <summary>Verifies that retained consumer sequences preserve response status and release one shared connection.</summary>
public sealed class RetainedApduTests {
  /// <summary>Sends the second command only for the user-specified status, not hidden 61xx/6Cxx replay.</summary>
  /// <param name="firstStatus">The first command's native response status.</param>
  /// <param name="expectedCommands">The number of explicitly admitted commands.</param>
  /// <returns>Completion of the conditional workflow and deterministic disposal.</returns>
  [Theory]
  [InlineData(0x9000, 2)]
  [InlineData(0x6101, 1)]
  [InlineData(0x6C10, 1)]
  public async Task SequenceRetainsLeaseAndChecksExplicitStatus(int firstStatus, int expectedCommands) {
    using var prepared = PortableOperationsTests.Prepare("apdu.retained", new() {
      ["Header"] = "00A40000",
      ["Data"] = "010203",
      ["Le"] = "",
      ["Second header"] = "00B00000",
      ["Second data"] = "",
      ["Second Le"] = "256",
      ["Continue only on SW"] = "9000"
    });
    var iso = new RecordingIso7816((byte)(firstStatus >> 8), (byte)firstStatus);
    var tag = new ConsumerTag();
    tag.Views.Add(typeof(INfcIso7816Tag), iso);
    var output = new List<string>();
    await prepared.Execute(tag, (_, details) => { if (details is not null) output.Add(details); }, default);
    Assert.Equal(1, iso.Opens);
    Assert.Equal(expectedCommands, iso.Commands.Count);
    Assert.True(iso.Disposed);
    Assert.Contains(output, text => text.Contains(firstStatus.ToString("X4"), StringComparison.Ordinal));
    Assert.Equal([1, 2, 3], iso.Commands[0].Data.Select(value => (int)value).ToArray());
    if (expectedCommands == 2) Assert.Equal(256, iso.Commands[1].ExpectedResponseLength);
  }

  /// <summary>Records ISO 7816 contract calls without supplying an independent success-shaped NFC runtime.</summary>
  /// <param name="sw1">The scripted first response status byte.</param>
  /// <param name="sw2">The scripted second response status byte.</param>
  private sealed class RecordingIso7816(byte sw1, byte sw2) : INfcIso7816Tag, INfcIso7816Connection {
    /// <summary>Gets the exact submitted command sequence.</summary>
    internal List<NfcApduCommand> Commands { get; } = [];
    /// <summary>Gets the retained acquisition count.</summary>
    internal int Opens { get; private set; }
    /// <summary>Gets whether the sole lease was asynchronously disposed.</summary>
    internal bool Disposed { get; private set; }
    /// <inheritdoc />
    public Guid TagId { get; } = Guid.NewGuid();
    /// <inheritdoc />
    public Guid Id { get; } = Guid.NewGuid();
    /// <inheritdoc />
    public bool IsValid => !Disposed;
    /// <inheritdoc />
    public event EventHandler<NfcInvalidatedEventArgs>? Invalidated { add { } remove { } }
    /// <inheritdoc />
    public Task<NfcResult<NfcProtocolCapabilities>> QueryCapabilitiesAsync(CancellationToken cancellationToken = default) =>
      throw new NotSupportedException("The scripted consumer does not request capabilities here.");
    /// <inheritdoc />
    public Task<NfcResult<INfcIso7816Connection>> OpenConnectionAsync(CancellationToken cancellationToken = default) {
      Opens++;
      return Task.FromResult(NfcResult<INfcIso7816Connection>.Success(NfcOperationContext.Create(), this));
    }
    /// <inheritdoc />
    public Task<NfcResult<NfcApduResponse>> SendAsync(NfcApduCommand command, CancellationToken cancellationToken = default) {
      Commands.Add(command);
      return Task.FromResult(NfcResult<NfcApduResponse>.Success(NfcOperationContext.Create(),
        new(ImmutableArray.Create<byte>(0x12, 0x34), sw1, sw2)));
    }
    /// <inheritdoc />
    public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
  }
}
