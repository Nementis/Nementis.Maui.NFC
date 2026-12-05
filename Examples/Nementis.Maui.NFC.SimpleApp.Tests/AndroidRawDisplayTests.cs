using Nementis.Maui.NFC.AndroidExtensions;
using Xunit;

namespace Nementis.Maui.NFC.SimpleApp.Tests;

/// <summary>Verifies the sample's actual raw input and metadata presentation without a native UI or NFC hardware.</summary>
public sealed class AndroidRawDisplayTests {
  /// <summary>Preserves native command bytes without constructing protocol-specific headers, CRC or length prefixes.</summary>
  [Fact]
  public void ParsesOnlyExplicitCompleteHexadecimalCommand() {
    Assert.Equal(new byte[] { 0, 0xA4, 0x80, 0xFF }, AndroidRawDisplay.ParseCommand("00 a4\t80\nFF"));
  }

  /// <summary>Rejects absent, malformed and incomplete commands rather than selecting a sample write or default APDU.</summary>
  /// <param name="text">The invalid command input.</param>
  [Theory]
  [InlineData(null)]
  [InlineData("")]
  [InlineData(" ")]
  [InlineData("0")]
  [InlineData("0x00")]
  [InlineData("00-GG")]
  public void RejectsInvalidCommandsBeforeConfirmationOrTransmission(string? text) {
    Assert.Throws<FormatException>(() => AndroidRawDisplay.ParseCommand(text));
  }

  /// <summary>Leaves deadlines unspecified unless the user explicitly supplies a positive native or software timeout.</summary>
  [Fact]
  public void ParsesOptionalTimeoutWithoutHiddenDefault() {
    Assert.Null(AndroidRawDisplay.ParseMilliseconds(null));
    Assert.Null(AndroidRawDisplay.ParseMilliseconds(" "));
    Assert.Equal(1, AndroidRawDisplay.ParseMilliseconds("1"));
    Assert.Equal(int.MaxValue, AndroidRawDisplay.ParseMilliseconds("2147483647"));
  }

  /// <summary>Rejects values that cannot become a precise positive native or software millisecond timeout.</summary>
  /// <param name="text">The invalid duration input.</param>
  [Theory]
  [InlineData("0")]
  [InlineData("-1")]
  [InlineData("1.5")]
  [InlineData("2147483648")]
  [InlineData("native default")]
  public void RejectsInvalidTimeouts(string text) {
    Assert.Throws<FormatException>(() => AndroidRawDisplay.ParseMilliseconds(text));
  }

  /// <summary>Does not present invented native timeouts for the NFC-B/V Android APIs.</summary>
  /// <param name="nfcV">Whether to show NFC-V flags instead of NFC-B activation data.</param>
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public void ShowsNativeTimeoutAbsenceAndPreservesActivationFields(bool nfcV) {
    AndroidNfcRawMetadata metadata = nfcV ? new AndroidNfcVMetadata(253, 0xFF, 0x80)
      : new AndroidNfcBMetadata(64, [0x80, 0xFF], null);
    var text = AndroidRawDisplay.DescribeMetadata(metadata);
    Assert.Contains("Native timeout: Not exposed by Android", text);
    if (nfcV) {
      Assert.Contains("DSFID: FF", text);
      Assert.Contains("Discovery response flags: 80", text);
    }
    else {
      Assert.Contains("Application data: 80FF", text);
      Assert.Contains("Protocol info: Not supplied", text);
    }
  }

  /// <summary>Distinguishes device extended-APDU support from tag support and absent bytes from empty native metadata.</summary>
  [Fact]
  public void ShowsIsoDepMetadataWithoutPortableProtocolClaims() {
    var text = AndroidRawDisplay.DescribeMetadata(new AndroidIsoDepMetadata(261, 456, true, [], null));
    Assert.Contains("Max request: 261 bytes", text);
    Assert.Contains("Native timeout: 456 ms", text);
    Assert.Contains("Extended-length APDU device support: True", text);
    Assert.Contains("Historical bytes: (empty)", text);
    Assert.Contains("High-layer response: Not supplied", text);
  }

  /// <summary>Shows native NFC-A and NFC-F metadata in hexadecimal without decoding it as commands or a guessed manufacturer.</summary>
  [Fact]
  public void ShowsNfcAAndFNativeMetadata() {
    var a = AndroidRawDisplay.DescribeMetadata(new AndroidNfcAMetadata(64, 100, [0x44, 0], 0x20));
    Assert.Contains("ATQA: 4400", a);
    Assert.Contains("SAK: 0020", a);
    var f = AndroidRawDisplay.DescribeMetadata(new AndroidNfcFMetadata(255, 200, [0xFF, 0], [0xFE, 0xDC]));
    Assert.Contains("Manufacturer: FF00", f);
    Assert.Contains("System code: FEDC", f);
  }
}
