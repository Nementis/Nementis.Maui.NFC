using System.Collections.Immutable;

namespace Nementis.Maui.NFC.Tests;

/// <summary>
///   Verifies the portable contract once for every production provider. Each derived class supplies only a fixture;
///   assertions never branch on the platform, only on the capabilities the tag itself declares.
/// </summary>
/// <typeparam name="TFixture">The provider fixture creating a fresh production service per test.</typeparam>
public abstract partial class NfcProviderConformanceTests<TFixture> where TFixture : INfcConformanceFixture, new() {
  /// <summary>Stopping commits ordered transitions, ends the tag with the session and ignores a repeated stop.</summary>
  /// <returns>Completion of the transition and idempotency assertions.</returns>
  [Fact]
  public async Task StopCommitsOrderedTransitionsAndIsIdempotent() {
    await using var fixture = new TFixture();
    var session = await fixture.StartAsync();
    Assert.Equal(NfcSessionState.Active, session.State);
    var tag = await fixture.DiscoverAsync(session);
    var states = new List<NfcSessionState>();
    var sessionEnds = new List<NfcInvalidatedEventArgs>();
    var tagEnds = new List<NfcInvalidatedEventArgs>();
    session.StateChanged += (_, args) => {
      Assert.Equal(session.Id, args.SessionId);
      states.Add(args.Current);
    };
    session.Invalidated += (_, args) => sessionEnds.Add(args);
    tag.Invalidated += (_, args) => tagEnds.Add(args);

    var stopped = await session.StopAsync();
    await fixture.WhenIdleAsync();

    Assert.True(stopped.IsSuccess, stopped.Error?.ReasonCode);
    Assert.Equal([NfcSessionState.Stopping, NfcSessionState.Stopped], states);
    Assert.Equal(NfcSessionState.Stopped, session.State);
    var sessionEnd = Assert.Single(sessionEnds);
    Assert.Equal((session.Id, (Guid?)null, NfcInvalidationReason.Stopped), (sessionEnd.SessionId, sessionEnd.TagId, sessionEnd.Reason));
    Assert.Null(sessionEnd.Error);
    var tagEnd = Assert.Single(tagEnds);
    Assert.Equal((session.Id, (Guid?)tag.Id, NfcInvalidationReason.Stopped), (tagEnd.SessionId, tagEnd.TagId, tagEnd.Reason));
    Assert.False(tag.IsValid);

    var repeated = await session.StopAsync();
    await fixture.WhenIdleAsync();
    Assert.True(repeated.IsSuccess, repeated.Error?.ReasonCode);
    Assert.Equal(2, states.Count);
    Assert.Single(sessionEnds);
    Assert.Single(tagEnds);
  }

  /// <summary>An operating-system end invalidates the session and its tag once, with a typed failure.</summary>
  /// <returns>Completion of the invalidation assertions.</returns>
  [Fact]
  public async Task NativeEndInvalidatesSessionAndTagWithSystemReason() {
    await using var fixture = new TFixture();
    var session = await fixture.StartAsync();
    var tag = await fixture.DiscoverAsync(session);
    var states = new List<NfcSessionState>();
    var sessionEnds = new List<NfcInvalidatedEventArgs>();
    var tagEnds = new List<NfcInvalidatedEventArgs>();
    session.StateChanged += (_, args) => states.Add(args.Current);
    session.Invalidated += (_, args) => sessionEnds.Add(args);
    tag.Invalidated += (_, args) => tagEnds.Add(args);

    await fixture.EndNativeSessionAsync();

    Assert.Equal(NfcSessionState.Invalidated, session.State);
    Assert.Equal(NfcSessionState.Invalidated, states[^1]);
    Assert.DoesNotContain(NfcSessionState.Stopped, states);
    var sessionEnd = Assert.Single(sessionEnds);
    Assert.Equal(NfcInvalidationReason.SystemEnded, sessionEnd.Reason);
    Assert.NotNull(sessionEnd.Error);
    var tagEnd = Assert.Single(tagEnds);
    Assert.Equal(tag.Id, tagEnd.TagId);
    Assert.Equal(sessionEnd.Reason, tagEnd.Reason);
    Assert.False(tag.IsValid);
    Assert.All(tag.Capabilities.Features.Where(item => item.Feature is NfcFeature.NdefRead or NfcFeature.NdefWrite),
      item => Assert.Equal(NfcAvailability.TagInvalidated, item.Availability));
    var io = fixture.NativeIo;
    var read = await tag.GetProtocol<INfcNdefTag>()!.ReadAsync();
    Assert.False(read.IsSuccess);
    Assert.Equal(NfcMutationDisposition.NotAttempted, read.Effects.Mutation);
    Assert.Equal(io, fixture.NativeIo);
  }

  /// <summary>Discovery is published only after the snapshot and the tag's capabilities are committed.</summary>
  /// <returns>Completion of the publication-order assertions.</returns>
  [Fact]
  public async Task DiscoveryIsPublishedAfterSnapshotCommit() {
    await using var fixture = new TFixture();
    var session = await fixture.StartAsync();
    NfcTagDiscoveredEventArgs? published = null;
    NfcTagSnapshot? observed = null;
    var validWhenPublished = false;
    NfcFeatureCapability? readWhenPublished = null;
    session.TagDiscovered += (_, args) => {
      published = args;
      observed = args.Tag.Snapshot;
      validWhenPublished = args.Tag.IsValid;
      readWhenPublished = args.Tag.Capabilities.Features.SingleOrDefault(item => item.Feature == NfcFeature.NdefRead);
    };

    var tag = await fixture.DiscoverAsync(session);

    Assert.NotNull(published);
    Assert.Same(tag, published.Tag);
    Assert.Equal(NfcDiscoveryMode.Tag, published.Mode);
    Assert.Equal(session.Id, tag.SessionId);
    Assert.True(validWhenPublished);
    Assert.NotNull(observed);
    Assert.Same(observed, tag.Snapshot);
    Assert.Equal(NfcNdefSupport.Supported, observed.NdefStatus.Support);
    Assert.Contains(NfcProtocol.Ndef, observed.Protocols);
    Assert.Contains(NfcProtocol.Iso7816, observed.Protocols);
    Assert.True(NfcConformance.IsUsable(readWhenPublished));
  }

  /// <summary>Every exposed view is declared usable, every usable declaration is exposed, and views report the same support.</summary>
  /// <returns>Completion of the agreement assertions.</returns>
  [Fact]
  public async Task CapabilitiesAgreeWithExposedViews() {
    await using var fixture = new TFixture();
    var session = await fixture.StartAsync();
    var tag = await fixture.DiscoverAsync(session);

    NfcConformance.AssertViewsMatchCapabilities(tag);
    foreach (var feature in new[] { NfcFeature.NdefRead, NfcFeature.NdefWrite, NfcFeature.Iso7816 }) {
      var capability = NfcConformance.Feature(tag, feature);
      Assert.True(NfcConformance.IsUsable(capability), $"{feature} must be usable for the fixture tag.");
      Assert.NotEqual(NfcCancellationSupport.Unknown, capability.Cancellation);
      Assert.False(string.IsNullOrWhiteSpace(capability.ReasonCode));
    }
    foreach (var declaration in NfcConformance.Views) {
      if (declaration.Get(tag) is not INfcProtocolView view) continue;
      var reported = await view.QueryCapabilitiesAsync().WaitAsync(NfcConformance.Timeout);
      Assert.True(reported.IsSuccess, reported.Error?.ReasonCode);
      Assert.Contains(declaration.Features, feature => NfcConformance.Feature(tag, feature).Support == reported.Value.Support);
      Assert.NotEmpty(reported.Value.Commands);
    }
  }

  /// <summary>NDEF reads are live, and a verified write is completed, matched and visible to the next live read.</summary>
  /// <returns>Completion of the NDEF assertions.</returns>
  [Fact]
  public async Task NdefReadIsLiveAndVerifiedWriteRoundTrips() {
    await using var fixture = new TFixture();
    var session = await fixture.StartAsync();
    var tag = await fixture.DiscoverAsync(session);
    var ndef = Assert.IsType<INfcNdefTag>(tag.GetProtocol<INfcNdefTag>(), exactMatch: false);
    Assert.Equal(tag.Id, ndef.TagId);
    var snapshot = tag.Snapshot;

    var io = fixture.NativeIo;
    var read = await ndef.ReadAsync().WaitAsync(NfcConformance.Timeout);
    Assert.True(read.IsSuccess, read.Error?.ReasonCode);
    Assert.Equal(NfcDataProvenance.Live, read.Value.Provenance);
    Assert.Equal(NfcConformance.InitialText, NfcConformance.Text(read.Value.Message));
    Assert.Equal(NfcMutationDisposition.NotAttempted, read.Effects.Mutation);
    Assert.True(fixture.NativeIo > io, "A live read must reach the native backend.");
    Assert.Equal((Guid?)tag.Id, read.Context.TagId);
    Assert.Equal((Guid?)session.Id, read.Context.SessionId);

    var write = await ndef.WriteAsync(NfcConformance.Message("Conformance"), new(true)).WaitAsync(NfcConformance.Timeout);
    Assert.True(write.IsSuccess, write.Error?.ReasonCode);
    Assert.Equal(NfcMutationDisposition.Completed, write.Effects.Mutation);
    Assert.Equal(NfcVerificationState.Matched, write.Effects.Verification?.State);
    Assert.Null(write.Effects.CleanupError);

    var reread = await ndef.ReadAsync().WaitAsync(NfcConformance.Timeout);
    Assert.True(reread.IsSuccess, reread.Error?.ReasonCode);
    Assert.Equal("Conformance", NfcConformance.Text(reread.Value.Message));
    Assert.Same(snapshot, tag.Snapshot);
    Assert.True(tag.IsValid);
    Assert.Equal(NfcSessionState.Active, session.State);
  }

  /// <summary>Read-only conversion is available exactly when declared and either ends the old handle or withdraws the lock view.</summary>
  /// <returns>Completion of the declared-path assertions.</returns>
  [Fact]
  public async Task ReadOnlyConversionFollowsDeclaration() {
    await using var fixture = new TFixture();
    var session = await fixture.StartAsync();
    var tag = await fixture.DiscoverAsync(session);
    var declared = tag.Capabilities.Features.SingleOrDefault(item => item.Feature == NfcFeature.NdefMakeReadOnly);
    var io = fixture.NativeIo;
    var view = tag.GetProtocol<INfcNdefReadOnlyTag>();
    if (!NfcConformance.IsUsable(declared)) {
      Assert.Null(view);
      Assert.Equal(io, fixture.NativeIo);
      return;
    }

    Assert.NotNull(view);
    var writableBefore = tag.Snapshot.NdefStatus.IsWritable;
    var ended = new TaskCompletionSource<NfcInvalidatedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
    tag.Invalidated += (_, args) => ended.TrySetResult(args);
    var result = await view.MakeReadOnlyAsync().WaitAsync(NfcConformance.Timeout);
    Assert.True(result.IsSuccess, result.Error?.ReasonCode);
    Assert.Equal(NfcMutationDisposition.Completed, result.Effects.Mutation);
    if (writableBefore != false && tag.Snapshot.NdefStatus.IsWritable == false) {
      // A provider may keep the handle valid if it commits the new read-only state; the lock feature is then unusable,
      // and a still-exposed lock view must reject a second lock as already read-only without native I/O.
      Assert.True(tag.IsValid);
      Assert.False(ended.Task.IsCompleted);
      var lockFeature = tag.Capabilities.Features.Single(item => item.Feature == NfcFeature.NdefMakeReadOnly);
      Assert.False(NfcConformance.IsUsable(lockFeature));
      if (tag.GetProtocol<INfcNdefReadOnlyTag>() is { } remaining) {
        Assert.Equal("ndef.readOnly.alreadyReadOnly", lockFeature.ReasonCode);
        var second = await remaining.MakeReadOnlyAsync().WaitAsync(NfcConformance.Timeout);
        Assert.Equal((NfcErrorCode.ReadOnly, "ndef.readOnly.alreadyReadOnly", NfcMutationDisposition.NotAttempted),
          (second.Error?.Code, second.Error?.ReasonCode, second.Effects.Mutation));
      }
    }
    else {
      var end = await ended.Task.WaitAsync(NfcConformance.Timeout);
      Assert.Equal(NfcInvalidationReason.Reconfigured, end.Reason);
      Assert.False(tag.IsValid);
    }
    Assert.Equal(NfcSessionState.Active, session.State);
  }

  /// <summary>An ISO 7816 exchange reaches the native backend and preserves the response status word.</summary>
  /// <returns>Completion of the APDU assertions.</returns>
  [Fact]
  public async Task Iso7816ExchangePreservesStatusWord() {
    await using var fixture = new TFixture();
    var session = await fixture.StartAsync();
    var tag = await fixture.DiscoverAsync(session);
    var iso = Assert.IsType<INfcIso7816Tag>(tag.GetProtocol<INfcIso7816Tag>(), exactMatch: false);

    var io = fixture.NativeIo;
    var response = await iso.SendAsync(GetData).WaitAsync(NfcConformance.Timeout);

    Assert.True(response.IsSuccess, response.Error?.ReasonCode);
    Assert.Equal((0x90, 0x00), (response.Value.Sw1, response.Value.Sw2));
    Assert.Empty(response.Value.Data);
    Assert.Equal(NfcMutationDisposition.NotAttempted, response.Effects.Mutation);
    Assert.True(fixture.NativeIo > io, "An APDU must reach the native backend.");
    Assert.True(tag.IsValid);
  }

  /// <summary>Requests for unusable or unknown views return null without any native lookup or I/O.</summary>
  /// <returns>Completion of the no-I/O assertions.</returns>
  [Fact]
  public async Task UnsupportedViewsReturnNullWithoutNativeIo() {
    await using var fixture = new TFixture();
    var session = await fixture.StartAsync();
    var tag = await fixture.DiscoverAsync(session);
    var features = tag.Capabilities.Features;
    var io = fixture.NativeIo;

    var unusable = NfcConformance.Views.Where(declaration => !declaration.Features.Any(feature =>
      NfcConformance.IsUsable(features.FirstOrDefault(item => item.Feature == feature)))).ToArray();
    Assert.NotEmpty(unusable);
    Assert.All(unusable, declaration => Assert.Null(declaration.Get(tag)));
    Assert.Null(tag.GetProtocol<IUnknownConformanceView>());
    await fixture.WhenIdleAsync();

    Assert.Equal(io, fixture.NativeIo);
    Assert.True(tag.IsValid);
  }

  /// <summary>Operations whose token is already cancelled return a typed cancellation without native I/O.</summary>
  /// <returns>Completion of the pre-cancellation assertions.</returns>
  [Fact]
  public async Task PreCancelledOperationsReturnCancelledWithoutNativeIo() {
    await using var fixture = new TFixture();
    var session = await fixture.StartAsync();
    var tag = await fixture.DiscoverAsync(session);
    var ndef = tag.GetProtocol<INfcNdefTag>()!;
    var iso = tag.GetProtocol<INfcIso7816Tag>()!;
    using var cancellation = new CancellationTokenSource();
    await cancellation.CancelAsync();
    var io = fixture.NativeIo;

    NfcResult[] results = [
      await ndef.ReadAsync(cancellation.Token).WaitAsync(NfcConformance.Timeout),
      await ndef.WriteAsync(NfcConformance.Message("Never"), new(true), cancellation.Token).WaitAsync(NfcConformance.Timeout),
      await iso.SendAsync(GetData, cancellation.Token).WaitAsync(NfcConformance.Timeout)
    ];
    await fixture.WhenIdleAsync();

    Assert.All(results, result => {
      Assert.Equal(NfcErrorCode.Cancelled, result.Error?.Code);
      Assert.Equal(NfcMutationDisposition.NotAttempted, result.Effects.Mutation);
    });
    Assert.Equal(io, fixture.NativeIo);
    Assert.True(tag.IsValid);
    Assert.Equal(NfcSessionState.Active, session.State);
  }

  /// <summary>Cancelling an in-flight write reports an uncertain mutation and has the lifetime effect its mechanism declares.</summary>
  /// <returns>Completion of the mechanism-specific assertions.</returns>
  [Fact]
  public async Task InFlightCancellationFollowsDeclaredMechanism() {
    await using var fixture = new TFixture();
    var session = await fixture.StartAsync();
    var tag = await fixture.DiscoverAsync(session);
    var mechanism = NfcConformance.Feature(tag, NfcFeature.NdefWrite).Cancellation;
    var ndef = tag.GetProtocol<INfcNdefTag>()!;
    using var cancellation = new CancellationTokenSource();

    var entered = fixture.BlockNextWrite();
    var pending = ndef.WriteAsync(NfcConformance.Message("Interrupted"), new(), cancellation.Token);
    await entered.WaitAsync(NfcConformance.Timeout);
    await cancellation.CancelAsync();
    var result = await pending.WaitAsync(NfcConformance.Timeout);
    await fixture.WhenIdleAsync();

    Assert.Equal(NfcErrorCode.Cancelled, result.Error?.Code);
    Assert.Equal(NfcMutationDisposition.OutcomeUnknown, result.Effects.Mutation);
    switch (mechanism) {
      case NfcCancellationSupport.SessionInvalidation:
        Assert.Equal(NfcSessionState.Invalidated, session.State);
        Assert.False(tag.IsValid);
        break;
      case NfcCancellationSupport.SoftwareClose:
        Assert.Equal(NfcSessionState.Active, session.State);
        Assert.True(tag.IsValid);
        var read = await ndef.ReadAsync().WaitAsync(NfcConformance.Timeout);
        Assert.True(read.IsSuccess, read.Error?.ReasonCode);
        break;
      default:
        Assert.Fail($"NdefWrite declares {mechanism}, which the conformance suite cannot verify.");
        break;
    }
  }

  /// <summary>Gets a non-mutating GET DATA APDU that fits every fixture's transceive limit.</summary>
  private static NfcApduCommand GetData { get; } = new(0x00, 0xCA, 0x00, 0x00, ImmutableArray<byte>.Empty, null, false);
}
