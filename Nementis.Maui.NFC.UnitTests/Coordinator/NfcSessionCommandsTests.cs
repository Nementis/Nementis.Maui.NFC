namespace Nementis.Maui.NFC.Tests.Coordinator;

public class NfcSessionCommandsTests {
  [Fact]
  public async Task UpdatePromptRequiresTheCurrentActiveSession() {
    var components = new CoordinatorComponents();
    components.Provider.RequiresActivationConfirmation = true;
    var session = await components.BeginAsync();
    var prompts = new List<string>();
    session.PromptUpdated += (_, args) => prompts.Add(args.Message);

    Assert.Equal("session.ended", (await session.UpdatePromptAsync("Early")).Error!.ReasonCode);
    components.ResumeOwner();
    await components.MutateAsync(components.State.Reconcile);
    Assert.Equal("session.notActive", (await session.UpdatePromptAsync("Early")).Error!.ReasonCode);
    Assert.Single(components.Provider.Activations).Activated!();
    await components.Pipeline.WhenIdleAsync();
    Assert.True((await session.UpdatePromptAsync("Hold")).IsSuccess);
    await session.StopAsync();
    Assert.Equal("session.ended", (await session.UpdatePromptAsync("Late")).Error!.ReasonCode);

    Assert.Equal(["Hold"], components.Provider.Prompts);
    Assert.Equal(["Hold"], prompts);
  }

  [Fact]
  public async Task StopEndsTheSessionAndConfirmsResourceRelease() {
    var components = new CoordinatorComponents();
    var session = await components.BeginActiveAsync();

    var result = await session.StopAsync();

    Assert.True(result.IsSuccess);
    Assert.Equal(NfcSessionState.Stopped, session.State);
    Assert.Null(components.State.Current);
    Assert.Single(components.Provider.Releases);
  }

  [Fact]
  public async Task CompletePresentsTheFinalMessageBeforeEndingTheSession() {
    var components = new CoordinatorComponents();
    var session = await components.BeginActiveAsync();
    var events = new List<string>();
    session.PromptUpdated += (_, args) => events.Add($"prompt:{args.Message}");
    session.StateChanged += (_, args) => events.Add($"state:{args.Current}");

    Assert.True((await session.CompleteAsync(NfcSessionOutcome.Success, "Done")).IsSuccess);

    Assert.Equal(["prompt:Done", "state:Stopping", "state:Stopped"], events);
    Assert.Equal(["Done"], components.Provider.Prompts);
  }

  [Fact]
  public async Task ReconfigureReplacesTheActivationAndInvalidatesDiscoveredTags() {
    var components = new CoordinatorComponents();
    var session = await components.BeginActiveAsync();
    var tag = new NfcDiscoveredTag(session.Id, CoordinatorComponents.Tag(NfcNdefSupport.Supported));
    await components.MutateAsync(() => components.State.PublishDiscovery(session, tag));
    var options = new NfcScanOptions { NonNdefPolicy = NfcNonNdefPolicy.NotifyIncompatible };

    var result = await session.ReconfigureAsync(options);

    Assert.Same(options, result.Value.Requested);
    Assert.Same(options, session.EffectiveOptions.Requested);
    Assert.Same(Assert.Single(components.Provider.Reconfigurations), components.State.Activation);
    Assert.False(tag.IsValid);
    Assert.Empty(session.Tags);
    Assert.Throws<ArgumentException>(() => { _ = session.ReconfigureAsync(new() { Mode = (NfcDiscoveryMode)99 }); });

    components.Provider.IsConnectionBusy = true;
    Assert.Equal("connection.busy", (await session.ReconfigureAsync(new())).Error!.ReasonCode);
  }

  [Fact]
  public async Task ReconfigureResourceFailureQuarantinesTheSession() {
    var components = new CoordinatorComponents();
    var session = await components.BeginActiveAsync();
    var failure = new NfcError(NfcErrorCode.ResourceFailure, "native.stuck");
    components.Provider.ReconfigurationError = failure;

    var result = await session.ReconfigureAsync(new());

    Assert.Same(failure, result.Error);
    Assert.Same(failure, result.Effects!.CleanupError);
    Assert.Equal(NfcSessionState.Invalidated, session.State);
    Assert.Same(failure, components.State.GetStartBlocker());
  }

  [Fact]
  public async Task ResumeDiscoveryInvalidatesTagsAndKeepsTheActivation() {
    var components = new CoordinatorComponents();
    var session = await components.BeginActiveAsync();
    var tag = new NfcDiscoveredTag(session.Id, CoordinatorComponents.Tag(NfcNdefSupport.Supported));
    await components.MutateAsync(() => components.State.PublishDiscovery(session, tag));
    var prompts = new List<string>();
    session.PromptUpdated += (_, args) => prompts.Add(args.Message);

    Assert.True((await session.ResumeDiscoveryAsync("Next")).IsSuccess);
    Assert.True((await session.ResumeDiscoveryAsync(null)).IsSuccess);

    Assert.False(tag.IsValid);
    Assert.Equal(["Next", null], components.Provider.Resumptions);
    Assert.Equal(["Next"], prompts);
    Assert.Same(Assert.Single(components.Provider.Activations), components.State.Activation);
  }

  [Fact]
  public async Task DisposeEndsTheSessionAndRejectsLaterOperations() {
    var components = new CoordinatorComponents();
    var session = await components.BeginActiveAsync();

    await session.DisposeAsync();

    Assert.Equal(NfcSessionState.Stopped, session.State);
    Assert.Null(components.State.Current);
    Assert.Throws<ObjectDisposedException>(() => { _ = session.StopAsync(); });
  }
}
