namespace Nementis.Maui.NFC.Tests.Coordinator;

public class NfcCapabilityAggregatorTests {
  private static readonly NfcCapabilitySnapshot Native = new([
    new(NfcFeature.Discovery, NfcImplementationSupport.Native, NfcAvailability.Ready, "native.ready"),
    new(NfcFeature.Iso7816, NfcImplementationSupport.Native, NfcAvailability.TagRequired, "native.tag"),
    new(NfcFeature.AndroidAdapterManagement, NfcImplementationSupport.Native, NfcAvailability.Ready, "native.adapter"),
    new(NfcFeature.Mifare, NfcImplementationSupport.NotImplemented, NfcAvailability.Unknown, "native.none")
  ], [], new([NfcBackend.AndroidReaderMode], NfcFilterApplication.Native, false,
    NfcDataProvenance.Live, NfcDataProvenance.Live));

  private static readonly NfcError Failure = new(NfcErrorCode.ResourceFailure, "cleanup.failed");

  [Fact]
  public void AvailabilityGivesCleanupFailuresPrecedenceOverSessionAndBusyState() {
    Assert.Equal(NfcAvailability.Restricted,
      NfcCapabilityAggregator.GetAvailability(new(Failure, null, false, false, NfcSessionState.Active, null)));
    Assert.Equal(NfcAvailability.Restricted,
      NfcCapabilityAggregator.GetAvailability(new(null, Failure, true, false, null, null)));
    Assert.Equal(NfcAvailability.Suspended,
      NfcCapabilityAggregator.GetAvailability(new(null, null, false, false, NfcSessionState.Suspended, null)));
    Assert.Equal(NfcAvailability.Busy,
      NfcCapabilityAggregator.GetAvailability(new(null, null, false, false, NfcSessionState.Starting, null)));
    Assert.Equal(NfcAvailability.Busy, NfcCapabilityAggregator.GetAvailability(
      new(null, new(NfcErrorCode.Busy, "connection.busy"), true, false, null, null)));
    Assert.Equal(NfcAvailability.Busy,
      NfcCapabilityAggregator.GetAvailability(new(null, null, false, true, null, null)));
    Assert.Null(NfcCapabilityAggregator.GetAvailability(default));
  }

  [Fact]
  public void BusySessionRestrictsOnlyDiscoveryUntilAConnectionIsOutstanding() {
    var session = NfcCapabilityAggregator.Compose(Native, new(null, null, false, false, NfcSessionState.Starting, null));
    Assert.Equal((NfcAvailability.Busy, "session.busy"), Feature(session, NfcFeature.Discovery));
    Assert.Equal((NfcAvailability.TagRequired, "native.tag"), Feature(session, NfcFeature.Iso7816));
    Assert.Equal((NfcAvailability.Ready, "native.adapter"), Feature(session, NfcFeature.AndroidAdapterManagement));
    Assert.Equal((NfcAvailability.Unknown, "native.none"), Feature(session, NfcFeature.Mifare));

    var connected = NfcCapabilityAggregator.Compose(Native, new(null, null, true, false, null, null));
    Assert.Equal((NfcAvailability.Busy, "session.busy"), Feature(connected, NfcFeature.Iso7816));
  }

  [Fact]
  public void RestrictionReportsTheRetainedCleanupReason() {
    var restricted = NfcCapabilityAggregator.Compose(Native, new(Failure, null, false, false, null, null));
    Assert.Equal((NfcAvailability.Restricted, "cleanup.failed"), Feature(restricted, NfcFeature.Discovery));
    Assert.Equal((NfcAvailability.Restricted, "cleanup.failed"), Feature(restricted, NfcFeature.Iso7816));
    var suspended = NfcCapabilityAggregator.Compose(Native, new(null, null, false, false, NfcSessionState.Suspended, null));
    Assert.Equal((NfcAvailability.Suspended, "session.suspended"), Feature(suspended, NfcFeature.Discovery));
  }

  [Fact]
  public void CurrentSessionDisclosesItsEffectiveDiscoveryPolicy() {
    var effective = new NfcEffectiveScanOptions(new(), NfcBackend.AndroidForegroundDispatch,
      NfcFilterApplication.Software, false, true, ["session.limit"]);

    var starting = NfcCapabilityAggregator.Compose(Native, new(null, null, false, false, NfcSessionState.Starting, effective));
    var active = NfcCapabilityAggregator.Compose(Native, new(null, null, false, false, NfcSessionState.Active, effective));

    Assert.Null(starting.Discovery!.ActiveBackend);
    Assert.Equal(NfcBackend.AndroidForegroundDispatch, active.Discovery!.ActiveBackend);
    Assert.Equal(NfcFilterApplication.Software, active.Discovery.ProtocolFilterApplication);
    Assert.True(active.Discovery.SystemUiRequired);
    Assert.Equal(NfcDataProvenance.NotInspected, active.Discovery.NdefDataProvenance);
    Assert.Equal(NfcDataProvenance.NotInspected, active.Discovery.NdefStatusProvenance);
    Assert.Equal(new NfcCapabilityDiagnostic("session.limit", NfcCapabilityDiagnosticKind.Limitation, NfcFeature.Discovery),
      Assert.Single(active.Diagnostics));
  }

  [Fact]
  public void TryUpdatePublishesOnlySemanticChanges() {
    var aggregator = new NfcCapabilityAggregator(Native);

    Assert.False(aggregator.TryUpdate(new(Native.Features, Native.Diagnostics, Native.Discovery), default, out var previous));
    Assert.Same(Native, previous);
    Assert.Same(Native, aggregator.Current);

    Assert.True(aggregator.TryUpdate(Native, new(null, null, false, true, null, null), out previous));
    Assert.Same(Native, previous);
    Assert.Equal(NfcAvailability.Busy, aggregator.Current.Features[0].Availability);
  }

  private static (NfcAvailability, string) Feature(NfcCapabilitySnapshot snapshot, NfcFeature feature) {
    var capability = snapshot.Features.Single(item => item.Feature == feature);
    return (capability.Availability, capability.ReasonCode);
  }
}
