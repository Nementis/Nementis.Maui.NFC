namespace Nementis.Maui.NFC.Tests;

public class NdefModelTests {
  private static readonly string[] SnapshotTechnologies = ["vendor.future.Technology", "123", "android.nfc.tech.NdefFormatable"];

  [Fact]
  public void AllSnapshotSourceCollectionsAreCopiedWithoutGuessingProtocolsOrManufacturers() {
    byte[] identifier = [0x04, 0x00];
    string[] technologies = ["vendor.future.Technology", "123", "android.nfc.tech.NdefFormatable"];
    var protocols = new List<NfcProtocol>();
    byte[] type = [0x78];
    byte[] id = [0x01];
    byte[] payload = [0x00, 0xFF];
    NfcNdefRecord[] records = [new(NfcNdefTypeNameFormat.External, type, id, payload)];
    var message = new NfcNdefMessage(records);
    var snapshot = new NfcTagSnapshot(identifier, technologies, protocols,
      new(NfcNdefSupport.Unknown, null, null, null, NfcDataProvenance.NotInspected),
      new(NfcDataProvenance.Cached, message));
    Array.Fill(identifier, (byte)0xFF);
    technologies[0] = "changed";
    protocols.Add(NfcProtocol.Ndef);
    Array.Fill(type, (byte)0);
    Array.Fill(id, (byte)0);
    Array.Fill(payload, (byte)0);
    records[0] = new(NfcNdefTypeNameFormat.Empty, [], [], []);

    Assert.Equal(new byte[] { 0x04, 0x00 }, snapshot.Identifier);
    Assert.Equal(SnapshotTechnologies, snapshot.Technologies);
    Assert.Empty(snapshot.Protocols);
    Assert.Equal(NfcNdefSupport.Unknown, snapshot.NdefStatus.Support);
    var record = Assert.Single(snapshot.NdefData.Message!.Records);
    Assert.Equal(new byte[] { 0x78 }, record.Type);
    Assert.Equal(new byte[] { 0x01 }, record.Identifier);
    Assert.Equal(new byte[] { 0x00, 0xFF }, record.Payload);
    Assert.Empty(new NfcTagSnapshot(null, [], [], snapshot.NdefStatus, snapshot.NdefData).Identifier);
    Assert.Empty(new NfcTagSnapshot([], [], [], snapshot.NdefStatus, snapshot.NdefData).Identifier);
  }

  [Fact]
  public void NdefSupportAndWritabilityDoNotDependOnRecordCountOrCacheAvailability() {
    var status = new NfcNdefStatus(NfcNdefSupport.Supported, true, 512, true, NfcDataProvenance.Cached);
    foreach (var message in new NfcNdefMessage?[] {
      null, new([]), new([new(NfcNdefTypeNameFormat.Empty, [], [], [])])
    }) {
      var snapshot = new NfcTagSnapshot([], [], [NfcProtocol.Ndef], status,
        new(message is null ? NfcDataProvenance.NoData : NfcDataProvenance.Cached, message));
      Assert.Equal(NfcNdefSupport.Supported, snapshot.NdefStatus.Support);
      Assert.True(snapshot.NdefStatus.IsWritable);
      Assert.Equal(512, snapshot.NdefStatus.CapacityBytes);
      Assert.True(snapshot.NdefStatus.CanMakeReadOnly);
      Assert.Same(message, snapshot.NdefData.Message);
    }
  }

  [Fact]
  public void LiveReadAndStatusResultsPreserveProvenanceWithoutChangingDiscoveryData() {
    var cached = new NfcNdefMessage([NfcNdefRtd.CreateTextRecord("cached A")]);
    var live = new NfcNdefMessage([NfcNdefRtd.CreateTextRecord("live B")]);
    var snapshot = new NfcTagSnapshot(null, [], [],
      new(NfcNdefSupport.Supported, true, 256, null, NfcDataProvenance.Cached),
      new(NfcDataProvenance.Cached, cached));
    var context = NfcOperationContext.Create(Guid.NewGuid(), Guid.NewGuid());
    var result = NfcResult<NfcNdefData>.Success(context, new(NfcDataProvenance.Live, live));
    var noMessage = NfcResult<NfcNdefData>.Success(context, new(NfcDataProvenance.Live, null));
    var status = NfcResult<NfcNdefStatus>.Success(context,
      new(NfcNdefSupport.Supported, false, 256, false, NfcDataProvenance.Live));

    Assert.Same(cached, snapshot.NdefData.Message);
    Assert.Equal(NfcDataProvenance.Cached, snapshot.NdefData.Provenance);
    Assert.Equal(NfcDataProvenance.Cached, snapshot.NdefStatus.Provenance);
    Assert.True(snapshot.NdefStatus.IsWritable);
    Assert.Same(context, result.Context);
    Assert.Same(live, result.Value.Message);
    Assert.Equal(NfcDataProvenance.Live, result.Value.Provenance);
    Assert.Equal(NfcDataProvenance.Live, noMessage.Value.Provenance);
    Assert.Null(noMessage.Value.Message);
    Assert.Equal(NfcDataProvenance.Live, status.Value.Provenance);
    Assert.False(status.Value.IsWritable);
  }

  [Theory]
  [InlineData(NfcErrorCode.ReadOnly, NfcMutationDisposition.NotAttempted)]
  [InlineData(NfcErrorCode.CapacityExceeded, NfcMutationDisposition.NotAttempted)]
  [InlineData(NfcErrorCode.Cancelled, NfcMutationDisposition.NotAttempted)]
  [InlineData(NfcErrorCode.Cancelled, NfcMutationDisposition.OutcomeUnknown)]
  [InlineData(NfcErrorCode.TagLost, NfcMutationDisposition.OutcomeUnknown)]
  [InlineData(NfcErrorCode.Timeout, NfcMutationDisposition.Completed)]
  public void MutatingFailuresRetainTheKnownWriteOrReadOnlyConversionDisposition(
    NfcErrorCode errorCode, NfcMutationDisposition mutation) {
    var context = NfcOperationContext.Create(Guid.NewGuid(), Guid.NewGuid());
    var effects = new NfcOperationEffects(mutation);
    var result = NfcResult.Failure(context, new(errorCode, "ndef.operation.failed"), effects);
    Assert.False(result.IsSuccess);
    Assert.Same(context, result.Context);
    Assert.Same(effects, result.Effects);
    Assert.Equal(mutation, result.Effects.Mutation);
    Assert.Equal(errorCode, result.Error!.Code);
  }

  [Theory]
  [InlineData(NfcVerificationState.Matched)]
  [InlineData(NfcVerificationState.Mismatched)]
  [InlineData(NfcVerificationState.Unavailable)]
  public void VerificationAndCleanupFailuresDoNotEraseCompletedNativeMutations(NfcVerificationState state) {
    var verificationError = state == NfcVerificationState.Unavailable
      ? new NfcError(NfcErrorCode.TagLost, "ndef.verification.tagLost") : null;
    var verification = new NfcVerification(state, verificationError);
    var effects = new NfcOperationEffects(NfcMutationDisposition.Completed, verification);
    var write = NfcResult.Success(NfcOperationContext.Create(), effects);
    Assert.True(write.IsSuccess);
    Assert.Equal(NfcMutationDisposition.Completed, write.Effects.Mutation);
    Assert.Same(verification, write.Effects.Verification);
    Assert.Same(verificationError, write.Effects.Verification!.Error);
    var cleanup = new NfcError(NfcErrorCode.ResourceFailure, "connection.close.failed");
    var failed = NfcResult.Failure(write.Context, cleanup, effects with { CleanupError = cleanup });
    Assert.False(failed.IsSuccess);
    Assert.Equal(NfcMutationDisposition.Completed, failed.Effects.Mutation);
    Assert.Same(verification, failed.Effects.Verification);
    Assert.Same(cleanup, failed.Effects.CleanupError);
  }

  [Fact]
  public void WriteVerificationIsOptInAndReadOnlyCompletionIsExplicit() {
    Assert.False(new NfcNdefWriteOptions().VerifyAfterWrite);
    Assert.True(new NfcNdefWriteOptions(VerifyAfterWrite: true).VerifyAfterWrite);
    var readOnly = NfcResult.Success(NfcOperationContext.Create(), new(NfcMutationDisposition.Completed));
    Assert.Equal(NfcMutationDisposition.Completed, readOnly.Effects.Mutation);
    Assert.Null(readOnly.Effects.Verification);
  }
}
