namespace Nementis.Maui.NFC.Tests.Coordinator;

public class NfcActivationIngressTests {
  [Fact]
  public async Task DiscoveryCallbacksPublishOnlyForTheCurrentGeneration() {
    var components = new CoordinatorComponents();
    var session = await components.BeginActiveAsync();
    var discovered = 0;
    session.TagDiscovered += (_, _) => discovered++;
    var original = Assert.Single(components.Provider.Activations);

    original.Discover!(CoordinatorComponents.Tag(NfcNdefSupport.Supported));
    await components.Pipeline.WhenIdleAsync();
    Assert.Equal(1, discovered);

    var replacement = components.State.CreateActivation(session, session.EffectiveOptions, original.Owner);
    await components.MutateAsync(() => components.State.ReplaceActivation(replacement));
    original.Discover!(CoordinatorComponents.Tag(NfcNdefSupport.Supported));
    original.DiscoverNative!(new(session.Id, CoordinatorComponents.Tag(NfcNdefSupport.Supported)));
    await components.Pipeline.WhenIdleAsync();
    Assert.Equal(1, discovered);

    replacement.DiscoverNative!(new(session.Id, CoordinatorComponents.Tag(NfcNdefSupport.Supported)));
    await components.Pipeline.WhenIdleAsync();
    Assert.Equal(2, discovered);
  }

  [Fact]
  public async Task NativeInvalidationEndsTheSessionOnlyForTheCurrentGeneration() {
    var components = new CoordinatorComponents();
    var session = await components.BeginActiveAsync();
    NfcInvalidatedEventArgs? invalidated = null;
    session.Invalidated += (_, args) => invalidated = args;
    var original = Assert.Single(components.Provider.Activations);
    var replacement = components.State.CreateActivation(session, session.EffectiveOptions, original.Owner);
    await components.MutateAsync(() => components.State.ReplaceActivation(replacement));

    original.Invalidate(NfcInvalidationReason.SystemEnded, null);
    await components.Pipeline.WhenIdleAsync();
    Assert.Same(session, components.State.Current);

    replacement.Invalidate(NfcInvalidationReason.SystemEnded, null);
    await components.Pipeline.WhenIdleAsync();
    Assert.Null(components.State.Current);
    Assert.Equal(NfcInvalidationReason.SystemEnded, invalidated!.Reason);
    Assert.Equal("session.native.ended", invalidated.Error!.ReasonCode);
  }

  [Fact]
  public async Task ConfirmationRequiredActivationStartsOnlyAfterTheActivatedCallback() {
    var components = new CoordinatorComponents();
    components.Provider.RequiresActivationConfirmation = true;
    components.ResumeOwner();
    var session = await components.BeginAsync();
    Assert.Equal(NfcSessionState.Starting, session.State);

    Assert.Single(components.Provider.Activations).Activated!();
    await components.Pipeline.WhenIdleAsync();

    Assert.Equal(NfcSessionState.Active, session.State);
    Assert.True((await session.Startup.Task).IsSuccess);
  }

  [Fact]
  public async Task TagLifetimeEndsWhenConnectionsAreSuspendedOrTheOwnerChanges() {
    var suspended = new CoordinatorComponents();
    await suspended.BeginActiveAsync();
    var activation = Assert.Single(suspended.Provider.Activations);
    Assert.Null(activation.TagContext!.LifetimeError());
    activation.SuspendConnections!();
    Assert.Equal("tag.activation.ended", activation.TagContext.LifetimeError()!.ReasonCode);

    var replaced = new CoordinatorComponents();
    await replaced.BeginActiveAsync();
    var context = Assert.Single(replaced.Provider.Activations).TagContext!;
    replaced.ResumeOwner();
    Assert.Equal(NfcErrorCode.InvalidTag, context.LifetimeError()!.Code);
  }

  [Fact]
  public async Task LoseTagInvalidatesOnlyATagOwnedByTheCurrentGeneration() {
    var components = new CoordinatorComponents();
    var session = await components.BeginActiveAsync();
    var activation = Assert.Single(components.Provider.Activations);
    var owned = new NfcDiscoveredTag(session.Id, CoordinatorComponents.Tag(NfcNdefSupport.Supported));
    var foreign = new NfcDiscoveredTag(session.Id, CoordinatorComponents.Tag(NfcNdefSupport.Supported));
    await components.MutateAsync(() => components.State.PublishDiscovery(session, owned));
    var reasons = new List<NfcInvalidationReason>();
    owned.Invalidated += (_, args) => reasons.Add(args.Reason);
    var lost = new NfcError(NfcErrorCode.TagLost, "tag.lost");

    activation.TagContext!.LoseTag(foreign, lost);
    activation.TagContext.LoseTag(owned, lost);
    await components.Pipeline.WhenIdleAsync();

    Assert.True(foreign.IsValid);
    Assert.Same(lost, owned.LifetimeError);
    Assert.Equal([NfcInvalidationReason.TagLost], reasons);
  }
}
