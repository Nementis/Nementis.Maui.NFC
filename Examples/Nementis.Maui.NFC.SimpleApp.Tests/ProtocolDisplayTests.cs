using Nementis.Maui.NFC;
using Xunit;

namespace Nementis.Maui.NFC.SimpleApp.Tests;

/// <summary>Tests the sample's actual semantic protocol input and status presentation without native UI or RF hardware.</summary>
public sealed class ProtocolDisplayTests {
  /// <summary>Parses header/data/semantic Le without accepting encoded Lc, assuming zero Le or inserting a default command.</summary>
  [Fact]
  public void ParsesSemanticApduFieldsExactly() {
    var command = ProtocolDisplay.ParseApdu("80 A4 04 00", "FF 00 80", "65536");
    Assert.Equal(0x80, command.Class);
    Assert.Equal(0xA4, command.Instruction);
    Assert.Equal(new byte[] { 0xFF, 0, 0x80 }, command.Data.ToArray());
    Assert.Equal(65536, command.ExpectedResponseLength);
    Assert.True(command.MayMutate);
    Assert.Null(ProtocolDisplay.ParseApdu("00000000", null, "").ExpectedResponseLength);
    Assert.Empty(ProtocolDisplay.ParseApdu("00000000", null, null).Data);
  }

  /// <summary>Rejects absent/invalid headers and invalid semantic Le before showing consent or acquiring NFC resources.</summary>
  /// <param name="header">The invalid or valid four-byte header.</param>
  /// <param name="expectedLength">The absent or invalid semantic response length.</param>
  [Theory]
  [InlineData(null, null)]
  [InlineData("00A400", null)]
  [InlineData("00A4000001", null)]
  [InlineData("00A4GG00", null)]
  [InlineData("00A40000", "0")]
  [InlineData("00A40000", "65537")]
  [InlineData("00A40000", "-1")]
  public void RejectsInvalidSemanticApdu(string? header, string? expectedLength) =>
    Assert.Throws<FormatException>(() => ProtocolDisplay.ParseApdu(header, null, expectedLength));

  /// <summary>Validates exact page/block byte counts and explicit decimal addresses without padding or defaults.</summary>
  [Fact]
  public void ParsesOnlyExplicitBytesAndAddresses() {
    Assert.Equal(new byte[] { 0xFF, 0, 0x80, 1 }, ProtocolDisplay.ParseBytes("FF 00 80 01", 4));
    Assert.Empty(ProtocolDisplay.ParseBytes(null));
    Assert.Throws<FormatException>(() => ProtocolDisplay.ParseBytes(null, 4));
    Assert.Throws<FormatException>(() => ProtocolDisplay.ParseBytes("0000", 4));
    Assert.Equal(255, ProtocolDisplay.ParseNumber("255", 255));
    Assert.Equal(65535, ProtocolDisplay.ParseNumber("65535", 65535));
    Assert.Throws<FormatException>(() => ProtocolDisplay.ParseNumber(null, 255));
    Assert.Throws<FormatException>(() => ProtocolDisplay.ParseNumber("256", 255));
  }

  /// <summary>Shows exact application-protocol failure fields rather than reporting native transport success as tag acceptance.</summary>
  [Fact]
  public void DisplaysProtocolStatusesWithoutInventingSuccessOrReplay() {
    var apdu = ProtocolDisplay.Describe(new NfcApduResponse([0x80, 0xFF], 0x6C, 0));
    Assert.Contains("80FF", apdu);
    Assert.Contains("6C00", apdu);
    Assert.Contains("No 61xx/6Cxx follow-up", apdu);
    var vicinity = ProtocolDisplay.Describe(new NfcIso15693Response(1, 0xA2, [0xFF]));
    Assert.Contains("Flags: 01; tag error: A2", vicinity);
    Assert.Contains("Data: FF", vicinity);
    var felica = ProtocolDisplay.Describe(new NfcFeliCaResponse(1, 0xA2, []));
    Assert.Contains("StatusFlag1/2: 01/A2", felica);
  }

  /// <summary>Exposes native size, evidence and configuration restrictions without claiming blanket cross-platform support.</summary>
  [Fact]
  public void DisplaysExactCommandSupportAndExperimentalEvidence() {
    var text = ProtocolDisplay.Describe(new NfcProtocolCapabilities(NfcImplementationSupport.Adapted,
      ["iso15693.readSingleBlock"], 253, null, true, ["iso15693.option.unsupported"]));
    Assert.Contains("Adapted; experimental: True", text);
    Assert.Contains("maximum complete request: 253", text);
    Assert.Contains("iso15693.readSingleBlock", text);
    Assert.Contains("iso15693.option.unsupported", text);
    Assert.Contains("not applicable", text);
  }

  /// <summary>Does not fabricate a numeric request limit or device extended-APDU support when Core NFC does not report them.</summary>
  [Fact]
  public void DisplaysUnknownNativeLimitsExplicitly() {
    var text = ProtocolDisplay.Describe(new NfcProtocolCapabilities(NfcImplementationSupport.Native,
      ["iso7816.send"], null, null, false, ["ios.iso7816.nativeLimits.notReported"]));
    Assert.Contains("maximum complete request: not reported", text);
    Assert.Contains("Extended APDU device support: unknown", text);
  }
}
