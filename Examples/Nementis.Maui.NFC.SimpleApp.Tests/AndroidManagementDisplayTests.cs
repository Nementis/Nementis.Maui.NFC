using Nementis.Maui.NFC.AndroidExtensions;
using Xunit;

namespace Nementis.Maui.NFC.SimpleApp.Tests;

/// <summary>Exercises the management sample's actual validation, capability gating and diagnostic presentation.</summary>
public sealed class AndroidManagementDisplayTests {
  /// <summary>Requires an explicit nonnegative 32-bit native debounce value without silent correction.</summary>
  /// <param name="text">The entered native millisecond interval.</param>
  /// <param name="valid">Whether the input is a valid exact native argument.</param>
  [Theory]
  [InlineData("0", true)]
  [InlineData("500", true)]
  [InlineData("2147483647", true)]
  [InlineData("2147483648", false)]
  [InlineData("-1", false)]
  [InlineData("1.5", false)]
  [InlineData(" 500", false)]
  [InlineData("", false)]
  [InlineData(null, false)]
  public void DebounceNeverUsesHiddenDefaults(string? text, bool valid) {
    Assert.Equal(valid, AndroidManagementDisplay.TryParseDebounce(text, out var milliseconds));
    if (valid) Assert.Equal(text, milliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
  }

  /// <summary>Does not turn a missing/versioned boolean into a claim of false device support.</summary>
  [Fact]
  public void MissingMetadataRemainsUnavailableNotFalse() {
    var info = new AndroidNfcAdapterInfo(26, AndroidNfcAdapterState.Unavailable,
      null, null, null, null, null, null, null, null, null);
    var text = AndroidManagementDisplay.Describe(info);
    Assert.Contains("Adapter: Unavailable", text);
    Assert.Contains("Reader option (API 35): supported=unavailable / not reported", text);
    Assert.Contains("Antenna metadata (API 34): unavailable / not reported", text);
    Assert.Contains("Settings navigation does not enable NFC", text);
    Assert.DoesNotContain("supported=No", text);
  }

  /// <summary>Displays native false, reader state and antenna coordinates without implying RF coverage.</summary>
  [Fact]
  public void KnownVersionedValuesAndCoordinatesArePreserved() {
    var info = new AndroidNfcAdapterInfo(36, AndroidNfcAdapterState.On,
      new(70, 150, true, [new(12, 34), new(56, 78)]), true, false, true, true, false, false, true, false);
    var text = AndroidManagementDisplay.Describe(info);
    Assert.Contains("Secure NFC (API 29): supported=Yes, enabled=No", text);
    Assert.Contains("Reader option (API 35): supported=Yes, enabled=Yes", text);
    Assert.Contains("Tag intent preference (API 36): supported=Yes, allowed=No", text);
    Assert.Contains("70 x 150 mm", text);
    Assert.Contains("(12, 34), (56, 78)", text);
  }

  /// <summary>Enables destructive controls only for the exact ready implemented feature.</summary>
  /// <param name="support">The feature's actual implementation support.</param>
  /// <param name="availability">The feature's current usability.</param>
  /// <param name="ready">Whether the sample may enable the destructive action.</param>
  [Theory]
  [InlineData(NfcImplementationSupport.Native, NfcAvailability.Ready, true)]
  [InlineData(NfcImplementationSupport.Adapted, NfcAvailability.Ready, true)]
  [InlineData(NfcImplementationSupport.NotImplemented, NfcAvailability.Ready, false)]
  [InlineData(NfcImplementationSupport.Native, NfcAvailability.Unknown, false)]
  [InlineData(NfcImplementationSupport.Native, NfcAvailability.Restricted, false)]
  public void DestructiveButtonsUseExactCapabilities(NfcImplementationSupport support, NfcAvailability availability, bool ready) {
    var snapshot = new NfcCapabilitySnapshot([new(NfcFeature.NdefFormat, support, availability, "test.capability")]);
    Assert.Equal(ready, AndroidManagementDisplay.IsReady(snapshot, NfcFeature.NdefFormat));
    Assert.False(AndroidManagementDisplay.IsReady(snapshot, NfcFeature.NdefMakeReadOnly));
  }
}
