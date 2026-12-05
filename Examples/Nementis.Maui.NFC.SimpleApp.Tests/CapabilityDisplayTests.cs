using Xunit;

namespace Nementis.Maui.NFC.SimpleApp.Tests;

/// <summary>Exercises the shared initialization/tag presentation used by both native sample targets.</summary>
public sealed class CapabilityDisplayTests {
  /// <summary>Allows user-directed readiness/configuration retries but never
  ///   advertises missing implementations or competing ownership.</summary>
  /// <param name="support">The independent provider implementation classification.</param>
  /// <param name="availability">The current condition reported by discovery.</param>
  /// <param name="expected">Whether the sample may submit an explicit start through normal provider validation.</param>
  [Theory]
  [InlineData(NfcImplementationSupport.Native, NfcAvailability.Ready, true)]
  [InlineData(NfcImplementationSupport.Native, NfcAvailability.Disabled, true)]
  [InlineData(NfcImplementationSupport.Native, NfcAvailability.ConfigurationMissing, true)]
  [InlineData(NfcImplementationSupport.Adapted, NfcAvailability.Ready, true)]
  [InlineData(NfcImplementationSupport.Native, NfcAvailability.HardwareMissing, false)]
  [InlineData(NfcImplementationSupport.Native, NfcAvailability.Busy, false)]
  [InlineData(NfcImplementationSupport.Native, NfcAvailability.Restricted, false)]
  [InlineData(NfcImplementationSupport.NotImplemented, NfcAvailability.Ready, false)]
  [InlineData(NfcImplementationSupport.UnsupportedByPlatform, NfcAvailability.Ready, false)]
  public void ExplicitRetryRespectsImplementationAndOwnership(NfcImplementationSupport support,
    NfcAvailability availability, bool expected) =>
    Assert.Equal(expected, NfcDisplay.CanRequestSession(new(NfcFeature.Discovery, support, availability, "test")));

  /// <summary>Shows Native separately from disabled/configuration availability and unverified native authorization.</summary>
  [Fact]
  public void DisplaysIndependentSupportAvailabilityAndValidation() {
    var report = new NfcCapabilitySnapshot([
      new(NfcFeature.NdefRead, NfcImplementationSupport.Native, NfcAvailability.Disabled,
        "radio.disabled", NfcCancellationSupport.SessionInvalidation),
      new(NfcFeature.FeliCa, NfcImplementationSupport.NotImplemented, NfcAvailability.Unknown, "notImplemented")
    ], [new("signing.nativeValidation", NfcCapabilityDiagnosticKind.RequiresValidation)]);
    var display = NfcDisplay.DescribeCapabilities(report);
    Assert.Contains("NdefRead: Native / Disabled", display);
    Assert.Contains($"Reason: {NfcReasonCodes.RadioDisabled} (radio.disabled); cancellation: SessionInvalidation", display);
    Assert.Contains("cancellation: SessionInvalidation", display);
    Assert.Contains("FeliCa: NotImplemented / Unknown", display);
    Assert.Contains("RequiresValidation / Provider: signing.nativeValidation", display);
    Assert.Contains("not global radio guarantees", display);
  }

  /// <summary>Displays discovery behavior and tag-scoped configuration without requiring platform-specific types.</summary>
  [Fact]
  public void DisplaysProvenanceExactFiltersAndSystemUi() {
    var report = new NfcCapabilitySnapshot([], [
      new("aid.required", NfcCapabilityDiagnosticKind.ConfigurationRequired, NfcFeature.Iso7816)
    ], new([NfcBackend.IosTagSession], NfcFilterApplication.Software, true,
      NfcDataProvenance.NotInspected, NfcDataProvenance.Cached));
    var display = NfcDisplay.DescribeCapabilities(report);
    Assert.Contains("Current backend: None", display);
    Assert.Contains("Exact protocol filters: Software", display);
    Assert.Contains("System UI required: True", display);
    Assert.Contains("Discovery NDEF data/status provenance: NotInspected / Cached", display);
    Assert.Contains("ConfigurationRequired / Iso7816: aid.required", display);
  }
}
