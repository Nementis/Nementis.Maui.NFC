using Xunit;

namespace Nementis.Maui.NFC.SimpleApp.Tests;

/// <summary>Checks that system-sheet workflows capture explicit operation input before native presentation.</summary>
public sealed class IosSessionRequestTests {
  /// <summary>Separates discovery intent and required consent without prefilling a mutating operation.</summary>
  /// <param name="operation">The explicit operation selected by the user.</param>
  /// <param name="consent">Whether the operation requires mutation-risk confirmation.</param>
  /// <param name="mode">The appropriate discovery intent.</param>
  [Theory]
  [InlineData(0, false, NfcDiscoveryMode.Ndef)]
  [InlineData(1, false, NfcDiscoveryMode.Ndef)]
  [InlineData(2, true, NfcDiscoveryMode.Ndef)]
  [InlineData(3, true, NfcDiscoveryMode.Technology)]
  [InlineData(4, true, NfcDiscoveryMode.Ndef)]
  public void PreparationCapturesExactIntentAndConsent(int operation, bool consent, NfcDiscoveryMode mode) {
    var request = IosSessionRequest.Prepare((IosSampleOperation)operation, "Explicit text", "00 CA 00 00", "01", "256");
    Assert.Equal(consent, request.RequiresConsent);
    Assert.Equal(mode, request.Mode);
    Assert.Equal(operation == 2, request.Message is not null);
    Assert.Equal(operation == 3, request.Command is not null);
    if (request.Command is { } command) {
      Assert.Equal(256, command.ExpectedResponseLength);
      Assert.Equal(new byte[] { 1 }, command.Data);
      Assert.True(command.MayMutate);
    }
  }

  /// <summary>Rejects missing write content or malformed APDU fields before starting any native sheet.</summary>
  /// <param name="operation">The requested mutating operation.</param>
  /// <param name="text">The replacement-text field.</param>
  /// <param name="header">The APDU header field.</param>
  /// <param name="length">The semantic response length field.</param>
  [Theory]
  [InlineData(2, null, null, null)]
  [InlineData(2, "", null, null)]
  [InlineData(3, null, "", null)]
  [InlineData(3, null, "00 CA", null)]
  [InlineData(3, null, "00 CA 00 00", "0")]
  [InlineData(3, null, "00 CA 00 00", "65537")]
  public void InvalidInputCannotPresentASheet(int operation, string? text, string? header, string? length) =>
    Assert.Throws<FormatException>(() => IosSessionRequest.Prepare((IosSampleOperation)operation, text, header, null, length));

  /// <summary>Requires consent for the irreversible lock without carrying any write or APDU payload.</summary>
  [Fact]
  public void MakeReadOnlyRequiresConsentAndCarriesNoPayload() {
    var request = IosSessionRequest.Prepare(IosSampleOperation.MakeReadOnly, "ignored", "00 CA 00 00", "01", "256");
    Assert.True(request.RequiresConsent);
    Assert.Null(request.Message);
    Assert.Null(request.Command);
  }

  /// <summary>Does not turn an invalid picker selection into an automatic read or write.</summary>
  [Fact]
  public void UndefinedOperationIsRejected() =>
    Assert.Throws<ArgumentOutOfRangeException>(() => IosSessionRequest.Prepare((IosSampleOperation)(-1), null, null, null, null));
}
