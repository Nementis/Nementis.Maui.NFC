using Nementis.Maui.NFC.AndroidExtensions;
using Xunit;

namespace Nementis.Maui.NFC.SimpleApp.Tests;

/// <summary>Exercises the sample's actual explicit address/credential/payload parsing and typed metadata presentation.</summary>
public sealed class MifareSampleInputTests {
  /// <summary>Never substitutes a default block, page, amount or credential when user input is absent or malformed.</summary>
  /// <param name="text">The invalid decimal input.</param>
  [Theory]
  [InlineData(null)]
  [InlineData("")]
  [InlineData(" ")]
  [InlineData("-1")]
  [InlineData("+1")]
  [InlineData("1.0")]
  [InlineData("0x10")]
  [InlineData("2147483648")]
  public void RejectsInvalidNumbers(string? text) {
    Assert.Throws<FormatException>(() => MifareSampleInput.ParseNumber(text));
  }

  /// <summary>Allows native boundary addresses and zero value amounts without claiming physical capacity.</summary>
  [Fact]
  public void ParsesNativeAddressAndAmountBoundaries() {
    Assert.Equal(0, MifareSampleInput.ParseNumber("0", 255));
    Assert.Equal(255, MifareSampleInput.ParseNumber("255", 255));
    Assert.Equal(int.MaxValue, MifareSampleInput.ParseNumber("2147483647"));
    Assert.Throws<FormatException>(() => MifareSampleInput.ParseNumber("256", 255));
  }

  /// <summary>Requires exactly the requested native key, page or block byte count with no padding or framing.</summary>
  /// <param name="length">The exact native input size.</param>
  [Theory]
  [InlineData(4)]
  [InlineData(6)]
  [InlineData(16)]
  public void ParsesOnlyExactExplicitByteCounts(int length) {
    var expected = Enumerable.Range(0, length).Select(value => (byte)value).ToArray();
    var text = string.Join(" ", expected.Select(value => value.ToString("X2")));
    Assert.Equal(expected, MifareSampleInput.ParseBytes(text, length));
    Assert.Throws<FormatException>(() => MifareSampleInput.ParseBytes(text, length + 1));
    Assert.Throws<FormatException>(() => MifareSampleInput.ParseBytes(null, length));
    Assert.Throws<FormatException>(() => MifareSampleInput.ParseBytes("GG", length));
    Assert.Throws<FormatException>(() => MifareSampleInput.ParseBytes("0", length));
  }

  /// <summary>Shows actual Classic native geometry without describing it as authenticated or writable capacity.</summary>
  [Fact]
  public void DisplaysClassicGeometryAndUltralightTypeAsAHint() {
    var classic = AndroidRawDisplay.DescribeMetadata(new AndroidMifareClassicMetadata(1, 4096, 40, 256, 253, 500));
    Assert.Contains("Native Classic type: 1", classic);
    Assert.Contains("Size: 4096 bytes", classic);
    Assert.Contains("Sectors: 40", classic);
    Assert.Contains("Blocks: 256 (16 bytes each)", classic);
    var ultralight = AndroidRawDisplay.DescribeMetadata(new AndroidMifareUltralightMetadata(-1, 253, 500));
    Assert.Contains("Native Ultralight type hint: -1", ultralight);
    Assert.Contains("ReadPages returns 4 pages", ultralight);
    Assert.Contains("Capacity/writable ranges are tag-dependent", ultralight);
  }
}
