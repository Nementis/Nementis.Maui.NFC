using Microsoft.Extensions.Logging.Abstractions;

namespace Nementis.Maui.NFC.Tests.Coordinator;

/// <summary>Composes the coordinator's internal components directly, without the public façade or DI.</summary>
internal sealed class CoordinatorComponents {
  public CoordinatorComponents() {
    var operations = new NfcOperationExecutor(Dispatcher, []);
    Pipeline = new(Dispatcher, NullLogger.Instance, () => Commits++);
    State = new(this, Provider, Lifecycle, operations, Pipeline, NullLogger.Instance,
      (previous, current) => CurrentChanges.Add((previous, current)));
    Commands = new(State, Provider, operations, Pipeline);
  }

  public ComponentProvider Provider { get; } = new();
  public NfcLifecycle Lifecycle { get; } = new();
  public NfcEventDispatcher Dispatcher { get; } = new();
  public NfcMutationPipeline Pipeline { get; }
  public NfcSessionStateMachine State { get; }
  public NfcSessionCommands Commands { get; }
  public List<(NfcScanSession? Previous, NfcScanSession? Current)> CurrentChanges { get; } = [];
  public int Commits { get; private set; }

  public NfcOwner ResumeOwner() {
    var owner = new NfcOwner(new object());
    Lifecycle.Created(owner);
    Lifecycle.Resumed(owner);
    return owner;
  }

  /// <summary>Creates a prepared session and makes it current on the dispatcher, as the façade's start does.</summary>
  public async Task<NfcScanSession> BeginAsync(NfcScanOptions? options = null) {
    var context = new NfcOperationContext(Guid.NewGuid(), Guid.NewGuid());
    var session = new NfcScanSession(Commands, context, ComponentProvider.Effective(options ?? new()));
    await Pipeline.MutateAsync(() => State.Begin(session));
    return session;
  }

  /// <summary>Begins a session with a resumed owner and checks that it became active.</summary>
  public async Task<NfcScanSession> BeginActiveAsync(NfcScanOptions? options = null) {
    ResumeOwner();
    var session = await BeginAsync(options);
    Assert.Equal(NfcSessionState.Active, session.State);
    return session;
  }

  public Task MutateAsync(Action mutation) => Pipeline.MutateAsync(mutation);

  public static NfcTagSnapshot Tag(NfcNdefSupport ndef, params NfcProtocol[] protocols) => new(
    [1, 2, 3], [], protocols, new(ndef, null, null, null, NfcDataProvenance.Live),
    new(NfcDataProvenance.NotInspected, null));
}

/// <summary>Records every native boundary call and lets tests choose failures.</summary>
internal sealed class ComponentProvider : INfcPlatformProvider, INfcDiscoveryResumption {
  public NfcCapabilitySnapshot Capabilities { get; set; } = new([
    new(NfcFeature.Discovery, NfcImplementationSupport.Native, NfcAvailability.Ready, "test.ready")]);
  public bool RequiresOwner { get; set; } = true;
  public bool RequiresActivationConfirmation { get; set; }
  public bool IsConnectionBusy { get; set; }
  public NfcError? PreparationError { get; set; }
  public NfcError? ActivationError { get; set; }
  public NfcError? ReleaseError { get; set; }
  public NfcError? ReconfigurationError { get; set; }
  public List<NfcSessionActivation> Activations { get; } = [];
  public List<NfcSessionActivation> Releases { get; } = [];
  public List<NfcSessionActivation> Reconfigurations { get; } = [];
  public List<string> Prompts { get; } = [];
  public List<string?> Resumptions { get; } = [];

  public static NfcEffectiveScanOptions Effective(NfcScanOptions options) =>
    new(options, NfcBackend.AndroidReaderMode, NfcFilterApplication.Software, true, false, ["test.limitation"]);

  public NfcResult<NfcEffectiveScanOptions> Prepare(NfcScanOptions options, NfcOperationContext context) =>
    PreparationError is { } error ? NfcResult<NfcEffectiveScanOptions>.Failure(context, error)
      : NfcResult<NfcEffectiveScanOptions>.Success(context, Effective(options));

  public NfcError? Activate(NfcSessionActivation activation) {
    Activations.Add(activation);
    return ActivationError;
  }

  public NfcError? Deactivate(NfcSessionActivation activation, NfcInvalidationReason reason) {
    Releases.Add(activation);
    return ReleaseError;
  }

  public NfcError? Reconfigure(NfcSessionActivation previous, NfcSessionActivation replacement) {
    Reconfigurations.Add(replacement);
    return ReconfigurationError;
  }

  public NfcError? UpdatePrompt(NfcSessionActivation activation, string message) {
    Prompts.Add(message);
    return null;
  }

  public NfcError? ResumeDiscovery(NfcSessionActivation activation, string? message) {
    Resumptions.Add(message);
    return null;
  }
}
