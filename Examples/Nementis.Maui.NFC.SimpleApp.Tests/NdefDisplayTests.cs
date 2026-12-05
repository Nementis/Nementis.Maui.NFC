using Xunit;

namespace Nementis.Maui.NFC.SimpleApp.Tests;

/// <summary>Exercises the sample's actual NDEF outcome and freshness presentation without a native host.</summary>
public sealed class NdefDisplayTests {
  /// <summary>Never reports failed verification as an unattempted write.</summary>
  [Fact]
  public void CompletedWriteRetainsVerificationFailureAndCleanupDetails() {
    var cleanup = new NfcError(NfcErrorCode.ResourceFailure, "test.close.failed");
    var verification = new NfcError(NfcErrorCode.InvalidData, "ndef.verify.mismatch");
    var result = NfcResult.Failure(NfcOperationContext.Create(), cleanup,
      new(NfcMutationDisposition.Completed, new(NfcVerificationState.Mismatched, verification), cleanup));
    var text = NfcDisplay.DescribeResult(result);
    Assert.Contains("Operation failed: ResourceFailure", text);
    Assert.Contains("Mutation: Completed", text);
    Assert.Contains("Verification: Mismatched", text);
    Assert.Contains($"Verification error: InvalidData / {NfcReasonCodes.InvalidData} (ndef.verify.mismatch)", text);
    Assert.Contains($"Cleanup error: ResourceFailure / {NfcReasonCodes.ResourceFailure} (test.close.failed)", text);
    Assert.Contains($"Operation failed: ResourceFailure / {NfcReasonCodes.ResourceFailure} (test.close.failed)", text);
  }

  /// <summary>Shows the detailed reason next to the portable one only when it adds information.</summary>
  [Fact]
  public void ErrorShowsDetailedReasonOnlyWhenDifferent() {
    Assert.Equal($"CapacityExceeded / {NfcReasonCodes.CapacityExceeded} (ndef.write.capacity)",
      NfcDisplay.DescribeError(new(NfcErrorCode.CapacityExceeded, "ndef.write.capacity")));
    Assert.Equal($"TagLost / {NfcReasonCodes.TagRequired}",
      NfcDisplay.DescribeError(new(NfcErrorCode.TagLost, NfcReasonCodes.TagRequired)));
  }

  /// <summary>Warns explicitly against replay after cancellation leaves uncertain tag contents.</summary>
  [Fact]
  public void UncertainWriteWarnsAgainstAutomaticRetry() {
    var result = NfcResult.Failure(NfcOperationContext.Create(),
      new(NfcErrorCode.Cancelled, "test.cancelled"), new(NfcMutationDisposition.OutcomeUnknown));
    var text = NfcDisplay.DescribeResult(result);
    Assert.Contains("Mutation: OutcomeUnknown", text);
    Assert.Contains("Verification: NotRequested", text);
    Assert.Contains("The tag may have changed. Do not automatically retry.", text);
  }

  /// <summary>Displays cached metadata explicitly rather than claiming a live writability guarantee.</summary>
  [Fact]
  public void StatusShowsCachedLimitsAndUnknownWritability() {
    var text = NfcDisplay.DescribeStatus(new(NfcNdefSupport.Supported, null, 144, null, NfcDataProvenance.Cached));
    Assert.Contains("Writable: Unknown", text);
    Assert.Contains("Capacity: 144 bytes", text);
    Assert.Contains("Status provenance: Cached", text);
  }
}
