using Microsoft.Extensions.Logging.Abstractions;

namespace Nementis.Maui.NFC.Tests;

/// <summary>Verifies immutable shared diagnostics, semantic comparison and tag ownership without native RF claims.</summary>
public sealed class CapabilityReportingTests {
  private static readonly string[] OrderedDiagnosticCodes = ["z.limit", "a.config", "z.limit"];
  private static readonly NfcBackend[] AndroidBackends = [NfcBackend.AndroidReaderMode, NfcBackend.AndroidForegroundDispatch];

  /// <summary>Copies inputs, normalizes ordering and coalesces equal diagnostics without losing distinct scopes.</summary>
  [Fact]
  public void SnapshotsCopyAndNormalizeAllCollections() {
    NfcFeatureCapability[] features = [
      new(NfcFeature.NdefRead, NfcImplementationSupport.Native, NfcAvailability.TagRequired, "tag.required"),
      new(NfcFeature.Discovery, NfcImplementationSupport.Native, NfcAvailability.Ready, "reader.ready")
    ];
    NfcCapabilityDiagnostic[] diagnostics = [
      new("z.limit", NfcCapabilityDiagnosticKind.Limitation),
      new("a.config", NfcCapabilityDiagnosticKind.ConfigurationRequired),
      new("z.limit", NfcCapabilityDiagnosticKind.Limitation),
      new("z.limit", NfcCapabilityDiagnosticKind.Limitation, NfcFeature.NdefRead)
    ];
    var report = new NfcCapabilitySnapshot(features, diagnostics, Behavior());
    features[0] = features[0] with { Support = NfcImplementationSupport.Adapted };
    diagnostics[0] = new("changed", NfcCapabilityDiagnosticKind.Limitation);
    Assert.Equal(NfcImplementationSupport.Native, report.Features[1].Support);
    Assert.Equal(NfcFeature.Discovery, report.Features[0].Feature);
    Assert.Equal(OrderedDiagnosticCodes, report.Diagnostics.Select(item => item.Code));
    Assert.Equal(AndroidBackends, report.Discovery!.Backends);
    Assert.DoesNotContain(report.Diagnostics, item => item.Code == "changed");
  }

  /// <summary>Rejects malformed diagnostics and duplicate features rather than silently dropping invalid report data.</summary>
  [Fact]
  public void InvalidReportsAreRejected() {
    var feature = new NfcFeatureCapability(NfcFeature.Discovery, NfcImplementationSupport.Native,
      NfcAvailability.Ready, "ready");
    Assert.Throws<ArgumentNullException>(() => new NfcCapabilitySnapshot(null!));
    Assert.Throws<ArgumentException>(() => new NfcCapabilitySnapshot([feature, feature]));
    Assert.Throws<ArgumentException>(() => new NfcCapabilitySnapshot([], [null!]));
    Assert.Throws<ArgumentException>(() => new NfcCapabilitySnapshot([], [new(" ", NfcCapabilityDiagnosticKind.Limitation)]));
  }

  /// <summary>Compares collection contents and every observable diagnostic/behavior dimension, not record-array identities.</summary>
  [Fact]
  public void SemanticEqualityIncludesDiagnosticsAndDiscoveryBehavior() {
    var first = new NfcCapabilitySnapshot([], [
      new("authorization", NfcCapabilityDiagnosticKind.RequiresValidation),
      new("limit", NfcCapabilityDiagnosticKind.Limitation)
    ], Behavior());
    var equal = new NfcCapabilitySnapshot([], first.Diagnostics.Reverse().Concat(first.Diagnostics), Behavior());
    Assert.True(first.SemanticallyEquals(equal));
    Assert.False(first.SemanticallyEquals(null));
    Assert.False(first.SemanticallyEquals(new([], first.Diagnostics)));
    Assert.False(first.SemanticallyEquals(new([], [new("authorization", NfcCapabilityDiagnosticKind.ConfigurationRequired)], Behavior())));
    foreach (var changed in new[] {
      Behavior() with { Backends = [NfcBackend.AndroidReaderMode] },
      Behavior() with { ActiveBackend = NfcBackend.AndroidReaderMode },
      Behavior() with { SystemUiRequired = true },
      Behavior() with { ProtocolFilterApplication = NfcFilterApplication.Native },
      Behavior() with { NdefDataProvenance = NfcDataProvenance.NotInspected },
      Behavior() with { NdefStatusProvenance = NfcDataProvenance.Live }
    }) Assert.False(first.SemanticallyEquals(new([], first.Diagnostics, changed)));
  }

  /// <summary>Overlays Busy and invalidation on native support while preserving old snapshots and unimplemented distinctions.</summary>
  [Fact]
  public void TagReportsFollowTheSameOwnershipGateAsOperations() {
    var owner = new NfcConnectionOwner(NullLogger.Instance);
    var services = new NfcTagContext(Guid.NewGuid(), owner, new(new NfcEventDispatcher(), []),
      () => { }, action => action(), () => null, (_, _) => { });
    var tag = new ReportedTag(services);
    var initial = tag.Capabilities;
    Assert.True(owner.TryBeginConfiguration());
    Assert.Equal(NfcAvailability.Busy, tag.Capabilities.Features[0].Availability);
    Assert.Equal(NfcAvailability.Ready, initial.Features[0].Availability);
    owner.EndConfiguration();
    Assert.True(initial.SemanticallyEquals(tag.Capabilities));
    tag.Invalidate(NfcInvalidationReason.TagLost);
    Assert.Equal(NfcAvailability.TagInvalidated, tag.Capabilities.Features[0].Availability);
    Assert.Equal(NfcImplementationSupport.Native, tag.Capabilities.Features[0].Support);
    Assert.Equal(NfcImplementationSupport.NotImplemented, tag.Capabilities.Features[1].Support);
    Assert.Equal(NfcAvailability.Unknown, tag.Capabilities.Features[1].Availability);
    Assert.Equal(initial.Diagnostics.ToArray(), tag.Capabilities.Diagnostics.ToArray());
  }

  /// <summary>Creates equal behavior reports with deliberately unsorted and duplicated backend inputs.</summary>
  /// <returns>A fresh immutable default behavior value for normalization and semantic-comparison checks.</returns>
  private static NfcDiscoveryCapability Behavior() => new(
    [NfcBackend.AndroidForegroundDispatch, NfcBackend.AndroidReaderMode, NfcBackend.AndroidReaderMode],
    NfcFilterApplication.Software, false, NfcDataProvenance.Cached, NfcDataProvenance.Cached);

  /// <summary>Exposes the actual production availability overlay without a fabricated native transport.</summary>
  /// <param name="services">The production session and ownership services used by this report.</param>
  private sealed class ReportedTag(NfcTagContext services) : NfcDiscoveredTag(services.SessionId,
    new(null, [], [], new(NfcNdefSupport.NotInspected, null, null, null, NfcDataProvenance.NotInspected),
      new(NfcDataProvenance.NotInspected, null))) {
    /// <summary>Stores implementation facts that must not change when the resource becomes unavailable.</summary>
    private readonly NfcCapabilitySnapshot _facts = new([
      new(NfcFeature.NdefRead, NfcImplementationSupport.Native, NfcAvailability.Ready, "ready"),
      new(NfcFeature.FeliCa, NfcImplementationSupport.NotImplemented, NfcAvailability.Unknown, "notImplemented")
    ], [new("limits.perTag", NfcCapabilityDiagnosticKind.Limitation)]);
    /// <inheritdoc />
    public override NfcCapabilitySnapshot Capabilities => ReportCapabilities(_facts, services);
  }
}
