using System.Collections.Immutable;

namespace Nementis.Maui.NFC.Tests;

/// <summary>
///   Verifies the production contract assembly's headless boundary, immutable data carriers and result semantics.
///   These tests do not construct a scanner, simulate native success or establish device behavior.
/// </summary>
public class ContractTests {
  /// <summary>Verifies that portable contracts reference neither native/UI assemblies nor the integration assembly.</summary>
  [Fact]
  public void ContractsAreHeadlessAndIndependentOfTheIntegrationAssembly() {
    var references = typeof(INfcService).Assembly.GetReferencedAssemblies().Select(reference => reference.Name).ToArray();
    Assert.DoesNotContain("Mono.Android", references);
    Assert.DoesNotContain("Microsoft.iOS", references);
    Assert.DoesNotContain("Microsoft.Maui.Controls", references);
    Assert.DoesNotContain("Microsoft.Maui.Controls.Compatibility", references);
    Assert.DoesNotContain("Nementis.Maui.NFC", references);
    Assert.DoesNotContain(typeof(INfcService).Assembly.GetTypes(),
      type => type.IsClass && !type.IsAbstract && typeof(INfcService).IsAssignableFrom(type));
  }

  /// <summary>Verifies NDEF defaults and that narrowing a copied policy does not mutate the original policy.</summary>
  [Fact]
  public void DefaultScanIsNdefWithoutAnArtificialRadioFilter() {
    var options = new NfcScanOptions();
    Assert.Equal(NfcDiscoveryMode.Ndef, options.Mode);
    Assert.Equal(NfcNonNdefPolicy.Ignore, options.NonNdefPolicy);
    Assert.Empty(options.Protocols);
    var narrowed = options with { Protocols = ImmutableHashSet.Create(NfcProtocol.Iso7816) };
    Assert.Empty(options.Protocols);
    Assert.Contains(NfcProtocol.Iso7816, narrowed.Protocols);
  }

  /// <summary>Verifies that cancellation preserves correlation and uncertain write effects without exposing a value.</summary>
  [Fact]
  public void FailureHasNoValueAndRetainsCorrelationAndKnownWriteEffects() {
    var context = NfcOperationContext.Create(Guid.NewGuid(), Guid.NewGuid());
    var error = new NfcError(NfcErrorCode.Cancelled, "operation.cancelled");
    var effects = new NfcOperationEffects(NfcMutationDisposition.OutcomeUnknown);
    var result = NfcResult<NfcNdefData>.Failure(context, error, effects);
    Assert.False(result.IsSuccess);
    Assert.Same(context, result.Context);
    Assert.Same(error, result.Error);
    Assert.Equal(NfcMutationDisposition.OutcomeUnknown, result.Effects.Mutation);
    Assert.Throws<InvalidOperationException>(() => result.Value);
  }

  /// <summary>Verifies that a read-back mismatch does not change a completed native write into an unattempted write.</summary>
  [Fact]
  public void CompletedWriteCanHaveFailedVerificationWithoutReclassifyingItsEffect() {
    var result = NfcResult.Success(NfcOperationContext.Create(),
      new(NfcMutationDisposition.Completed, new(NfcVerificationState.Mismatched)));
    Assert.True(result.IsSuccess);
    Assert.Equal(NfcMutationDisposition.Completed, result.Effects.Mutation);
    Assert.Equal(NfcVerificationState.Mismatched, result.Effects.Verification!.State);
  }

  /// <summary>Verifies that failed cleanup rejects success-shaped outcomes while preserving completed mutation effects.</summary>
  [Fact]
  public void CleanupFailureCannotBeReportedAsSuccess() {
    var cleanupError = new NfcError(NfcErrorCode.ResourceFailure, "connection.close.failed");
    var effects = new NfcOperationEffects(NfcMutationDisposition.Completed, CleanupError: cleanupError);
    Assert.Throws<ArgumentException>(() => NfcResult.Success(NfcOperationContext.Create(), effects));
    Assert.Throws<ArgumentException>(() => NfcResult<int>.Success(NfcOperationContext.Create(), 1, effects));
    var result = NfcResult.Failure(NfcOperationContext.Create(), cleanupError, effects);
    Assert.Equal(NfcMutationDisposition.Completed, result.Effects.Mutation);
    Assert.Same(cleanupError, result.Effects.CleanupError);
  }

  /// <summary>Verifies normal .NET argument exceptions for invalid result-factory inputs.</summary>
  [Fact]
  public void InvalidResultArgumentsUseNormalDotNetExceptions() {
    Assert.Throws<ArgumentNullException>(() => NfcResult.Success(null!));
    Assert.Throws<ArgumentException>(() => NfcResult.Success(new(Guid.Empty)));
    Assert.Throws<ArgumentNullException>(() => NfcResult.Failure(NfcOperationContext.Create(), null!));
    Assert.Throws<ArgumentNullException>(() => NfcResult<string>.Success(NfcOperationContext.Create(), null!));
  }

  /// <summary>Verifies copied discovery metadata, absent identifiers and explicit uninspected NDEF support.</summary>
  [Fact]
  public void SnapshotsDoNotInferSupportFromAnIdentifierOrRecordCount() {
    byte[] identifier = [1, 2];
    string[] technologies = ["vendor.future.Technology"];
    var snapshot = new NfcTagSnapshot(identifier, technologies, [],
      new(NfcNdefSupport.NotInspected, null, null, null, NfcDataProvenance.NotInspected),
      new(NfcDataProvenance.NotInspected, null));
    identifier[0] = 99;
    technologies[0] = "changed";
    Assert.Equal(1, snapshot.Identifier[0]);
    Assert.Equal("vendor.future.Technology", Assert.Single(snapshot.Technologies));
    Assert.Empty(snapshot.Protocols);
    Assert.Equal(NfcNdefSupport.NotInspected, snapshot.NdefStatus.Support);
    Assert.Null(snapshot.NdefData.Message);
    Assert.Empty(new NfcTagSnapshot(null, [], [], snapshot.NdefStatus, snapshot.NdefData).Identifier);
  }

  /// <summary>Verifies that mutating source buffers or record arrays cannot change an existing message snapshot.</summary>
  [Fact]
  public void RecordBuffersAndMessageCollectionsAreCopied() {
    byte[] source = [1];
    var record = new NfcNdefRecord(NfcNdefTypeNameFormat.Unknown, source, source, source);
    NfcNdefRecord[] records = [record];
    var message = new NfcNdefMessage(records);
    source[0] = 2;
    records[0] = new(NfcNdefTypeNameFormat.Empty, [], [], []);
    Assert.Same(record, Assert.Single(message.Records));
    Assert.Equal(1, record.Type[0]);
    Assert.Equal(1, record.Identifier[0]);
    Assert.Equal(1, record.Payload[0]);
  }

  /// <summary>Verifies independent support/availability dimensions, copied
  ///   reports, stable ordering and unique feature identifiers.</summary>
  [Fact]
  public void CapabilitySupportAndAvailabilityAreIndependentAndOrdered() {
    var write = new NfcFeatureCapability(NfcFeature.NdefWrite, NfcImplementationSupport.Native,
      NfcAvailability.Disabled, "adapter.disabled");
    var discovery = new NfcFeatureCapability(NfcFeature.Discovery, NfcImplementationSupport.NotImplemented,
      NfcAvailability.Unknown, "provider.notImplemented");
    NfcFeatureCapability[] source = [write, discovery];
    var snapshot = new NfcCapabilitySnapshot(source);
    source[0] = discovery;
    Assert.Equal(discovery, snapshot.Features[0]);
    Assert.Equal(write, snapshot.Features[1]);
    Assert.Throws<ArgumentException>(() => new NfcCapabilitySnapshot([write, write]));
  }

  /// <summary>Verifies the observer contract can retain the identical committed result without constructing a replacement.</summary>
  [Fact]
  public void ObserverReceivesTheSameCommittedOutcome() {
    var result = NfcResult.Success(NfcOperationContext.Create());
    var observer = new RecordingObserver();
    observer.OnCompleted(result);
    Assert.Same(result, observer.Result);
  }

  /// <summary>Records an explicitly supplied outcome to exercise observer result identity without an execution engine.</summary>
  private sealed class RecordingObserver : INfcOperationObserver {
    /// <summary>Gets the last supplied outcome, or null before any completion is observed.</summary>
    public NfcResult? Result { get; private set; }
    /// <summary>Stores the supplied outcome by reference rather than transforming or resubmitting it.</summary>
    /// <param name="result">The committed outcome whose object identity is asserted by the test.</param>
    public void OnCompleted(NfcResult result) => Result = result;
  }
}
