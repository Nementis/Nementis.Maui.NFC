namespace Nementis.Maui.NFC.Tests.Coordinator;

public class NfcSessionStateMachineTests {
  [Fact]
  public async Task BeginWaitsForAnOwnerThenActivatesOnceAndConfirmsStartup() {
    var components = new CoordinatorComponents();
    var session = await components.BeginAsync();

    Assert.Equal(NfcSessionState.Starting, session.State);
    Assert.Empty(components.Provider.Activations);
    Assert.Same(session, components.State.Current);
    Assert.Equal((null, session), Assert.Single(components.CurrentChanges));
    Assert.Equal("session.busy", components.State.GetStartBlocker()!.ReasonCode);

    var owner = components.ResumeOwner();
    await components.MutateAsync(components.State.Reconcile);
    await components.MutateAsync(components.State.Reconcile);

    Assert.Equal(NfcSessionState.Active, session.State);
    Assert.Same(owner, Assert.Single(components.Provider.Activations).Owner);
    Assert.True((await session.Startup.Task).IsSuccess);
  }

  [Fact]
  public async Task EndReleasesOwnershipPublishesInvalidationAndAllowsANewStart() {
    var components = new CoordinatorComponents();
    var session = await components.BeginActiveAsync();
    var reasons = new List<NfcInvalidationReason>();
    session.Invalidated += (_, args) => reasons.Add(args.Reason);

    NfcError? cleanup = new(NfcErrorCode.Busy, "unset");
    await components.MutateAsync(() => cleanup = components.State.End(session, NfcInvalidationReason.Stopped));
    await components.MutateAsync(() => components.State.End(session, NfcInvalidationReason.Disposed));

    Assert.Null(cleanup);
    Assert.Equal(NfcSessionState.Stopped, session.State);
    Assert.Null(components.State.Current);
    Assert.Equal((session, null), components.CurrentChanges[^1]);
    Assert.Single(components.Provider.Releases);
    Assert.Equal([NfcInvalidationReason.Stopped], reasons);
    Assert.Null(components.State.GetStartBlocker());
  }

  [Fact]
  public async Task FailedReleaseQuarantinesTheSessionAndBlocksNewStarts() {
    var components = new CoordinatorComponents();
    var session = await components.BeginActiveAsync();
    components.Provider.ReleaseError = new(NfcErrorCode.Busy, "native.release", "domain", "7");

    NfcError? cleanup = null;
    await components.MutateAsync(() => cleanup = components.State.End(session, NfcInvalidationReason.Stopped));

    Assert.Equal(NfcErrorCode.ResourceFailure, cleanup!.Code);
    Assert.Equal(("native.release", "domain", "7"), (cleanup.ReasonCode, cleanup.NativeDomain!, cleanup.NativeCode!));
    Assert.Equal(NfcSessionState.Invalidated, session.State);
    Assert.Same(session, components.State.Current);
    Assert.Same(cleanup, components.State.GetStartBlocker());
    Assert.Same(cleanup, components.State.Status.Quarantine);
  }

  [Fact]
  public async Task OwnerChangeSuspendsReleasesAndReactivatesForTheNewOwner() {
    var components = new CoordinatorComponents();
    var session = await components.BeginActiveAsync();
    var states = new List<NfcSessionState>();
    session.StateChanged += (_, args) => states.Add(args.Current);

    var next = components.ResumeOwner();
    await components.MutateAsync(components.State.Reconcile);

    Assert.Equal([NfcSessionState.Suspended, NfcSessionState.Active], states);
    Assert.Same(components.Provider.Activations[0], Assert.Single(components.Provider.Releases));
    Assert.Same(next, components.Provider.Activations[1].Owner);
    Assert.True(components.Provider.Activations[1].Generation > components.Provider.Activations[0].Generation);
  }

  [Fact]
  public async Task ActivationFailureEndsStartupWithTheProviderError() {
    var components = new CoordinatorComponents();
    components.Provider.ActivationError = new(NfcErrorCode.NotAvailable, "adapter.off");
    components.ResumeOwner();

    var session = await components.BeginAsync();
    var startup = await session.Startup.Task;

    Assert.Equal("adapter.off", startup.Error!.ReasonCode);
    Assert.Equal(NfcSessionState.Invalidated, session.State);
    Assert.Null(components.State.Current);
    Assert.Null(components.State.Activation);
  }

  [Fact]
  public async Task RevalidateEndsTheSessionWhenTheBackendBecameUnavailable() {
    var components = new CoordinatorComponents();
    var session = await components.BeginActiveAsync();
    components.Provider.PreparationError = new(NfcErrorCode.Busy, "transient");
    await components.MutateAsync(components.State.Revalidate);
    Assert.Same(session, components.State.Current);

    components.Provider.PreparationError = new(NfcErrorCode.NotAvailable, "adapter.off");
    await components.MutateAsync(components.State.Revalidate);

    Assert.Null(components.State.Current);
    Assert.Equal(NfcSessionState.Invalidated, session.State);
  }

  [Fact]
  public async Task PublishDiscoveryAppliesFiltersAndReplacesPreviousTags() {
    var components = new CoordinatorComponents();
    var session = await components.BeginActiveAsync();
    var discovered = new List<INfcTag>();
    session.TagDiscovered += (_, args) => discovered.Add(args.Tag);
    var first = new NfcDiscoveredTag(session.Id, CoordinatorComponents.Tag(NfcNdefSupport.Supported));
    var ignored = new NfcDiscoveredTag(session.Id, CoordinatorComponents.Tag(NfcNdefSupport.Unsupported));
    var second = new NfcDiscoveredTag(session.Id, CoordinatorComponents.Tag(NfcNdefSupport.Supported));

    foreach (var tag in new[] { first, ignored, second }) {
      await components.MutateAsync(() => components.State.PublishDiscovery(session, tag));
    }

    Assert.Equal([first, second], discovered);
    Assert.False(first.IsValid);
    Assert.True(ignored.IsValid);
    Assert.Same(second, Assert.Single(session.Tags));
  }

  [Fact]
  public async Task StatusReflectsTheCurrentSessionForCapabilityAggregation() {
    var components = new CoordinatorComponents();
    Assert.Equal(default, components.State.Status);

    var session = await components.BeginActiveAsync();
    var status = components.State.Status;

    Assert.Equal(NfcSessionState.Active, status.SessionState);
    Assert.Same(session.EffectiveOptions, status.SessionOptions);
    Assert.True(components.Commits > 0);
  }
}
