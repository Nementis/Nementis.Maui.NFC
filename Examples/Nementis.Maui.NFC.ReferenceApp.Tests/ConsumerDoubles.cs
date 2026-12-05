using Nementis.Maui.NFC.ReferenceApp.Services;

namespace Nementis.Maui.NFC.ReferenceApp.Tests;

/// <summary>Provides explicit scripted outcomes for consumer ownership tests; this is never a runtime NFC provider.</summary>
internal sealed class ConsumerService : INfcService {
  /// <summary>Gets the one scripted session admitted by this test.</summary>
  internal ConsumerSession Session { get; } = new();
  /// <summary>Gets the number of submitted session requests.</summary>
  internal int Starts { get; private set; }
  /// <summary>Gets or sets the explicit start script when activation timing must be controlled.</summary>
  internal Func<CancellationToken, Task<NfcResult<INfcScanSession>>>? Start { get; set; }
  /// <summary>Retains the capability notification subscription for leak assertions.</summary>
  private EventHandler<NfcCapabilitiesChangedEventArgs>? _changed;
  /// <summary>Gets the current count of capability subscribers.</summary>
  internal int Subscribers => _changed?.GetInvocationList().Length ?? 0;
  /// <inheritdoc />
  public NfcCapabilitySnapshot Capabilities { get; } = new([
    new(NfcFeature.Discovery, NfcImplementationSupport.Native, NfcAvailability.Ready, "test.scripted")]);
  /// <inheritdoc />
  public event EventHandler<NfcCapabilitiesChangedEventArgs>? CapabilitiesChanged {
    add => _changed += value;
    remove => _changed -= value;
  }
  /// <inheritdoc />
  public Task<NfcResult<INfcScanSession>> StartSessionAsync(NfcScanOptions options, CancellationToken cancellationToken = default) {
    Starts++;
    return Start?.Invoke(cancellationToken) ?? Task.FromResult(
      NfcResult<INfcScanSession>.Success(NfcOperationContext.Create(Session.Id), Session));
  }
}

/// <summary>Records subscriptions, reconfiguration and delayed release at the public scan-session boundary.</summary>
internal sealed class ConsumerSession : INfcScanSession {
  /// <summary>Retains the consumer's discovery handler for explicit test delivery.</summary>
  private EventHandler<NfcTagDiscoveredEventArgs>? _discovered;
  /// <summary>Retains state subscribers for deterministic unsubscription assertions.</summary>
  private EventHandler<NfcSessionStateChangedEventArgs>? _stateChanged;
  /// <summary>Retains invalidation subscribers for deterministic unsubscription assertions.</summary>
  private EventHandler<NfcInvalidatedEventArgs>? _invalidated;
  /// <summary>Gets a signal after the consumer subscribes, without polling or sleeps.</summary>
  internal TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
  /// <summary>Gets a signal when disposal begins.</summary>
  internal TaskCompletionSource Disposing { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
  /// <summary>Gets or sets an explicit asynchronous resource-release delay.</summary>
  internal Task Release { get; set; } = Task.CompletedTask;
  /// <summary>Gets or sets whether release throws an unresolved-resource exception.</summary>
  internal bool FailDisposal { get; set; }
  /// <summary>Gets whether native release has completed.</summary>
  internal bool Disposed { get; private set; }
  /// <summary>Gets the number of transactional reconfiguration submissions.</summary>
  internal int Reconfigurations { get; private set; }
  /// <summary>Gets all still-retained session subscribers.</summary>
  internal int Subscribers => (_discovered?.GetInvocationList().Length ?? 0)
    + (_stateChanged?.GetInvocationList().Length ?? 0) + (_invalidated?.GetInvocationList().Length ?? 0);
  /// <inheritdoc />
  public Guid Id { get; } = Guid.NewGuid();
  /// <inheritdoc />
  public NfcSessionState State { get; private set; } = NfcSessionState.Active;
  /// <inheritdoc />
  public NfcEffectiveScanOptions EffectiveOptions { get; private set; } = new(new(), NfcBackend.AndroidReaderMode,
    NfcFilterApplication.Software, true, false, []);
  /// <inheritdoc />
  public event EventHandler<NfcTagDiscoveredEventArgs>? TagDiscovered {
    add { _discovered += value; Ready.TrySetResult(); }
    remove => _discovered -= value;
  }
  /// <inheritdoc />
  public event EventHandler<NfcSessionStateChangedEventArgs>? StateChanged {
    add => _stateChanged += value; remove => _stateChanged -= value;
  }
  /// <inheritdoc />
  public event EventHandler<NfcInvalidatedEventArgs>? Invalidated {
    add => _invalidated += value; remove => _invalidated -= value;
  }
  /// <summary>Delivers one explicit test discovery through the consumer's actual event subscription.</summary>
  /// <param name="tag">The scripted discovery lifetime.</param>
  internal void Discover(INfcTag tag) => _discovered?.Invoke(this, new(tag, NfcDiscoveryMode.Tag, []));
  /// <summary>Ends the session as a native sheet dismissal would, without delivering another tag.</summary>
  internal void Invalidate() {
    State = NfcSessionState.Invalidated;
    _invalidated?.Invoke(this, new(Id, null, NfcInvalidationReason.SystemEnded));
  }
  /// <inheritdoc />
  public Task<NfcResult> StopAsync(CancellationToken cancellationToken = default) {
    State = NfcSessionState.Stopped;
    return Task.FromResult(NfcResult.Success(NfcOperationContext.Create(Id)));
  }
  /// <inheritdoc />
  public Task<NfcResult<NfcEffectiveScanOptions>> ReconfigureAsync(NfcScanOptions options, CancellationToken cancellationToken = default) {
    Reconfigurations++;
    EffectiveOptions = EffectiveOptions with { Requested = options };
    return Task.FromResult(NfcResult<NfcEffectiveScanOptions>.Success(NfcOperationContext.Create(Id), EffectiveOptions));
  }
  /// <inheritdoc />
  public async ValueTask DisposeAsync() {
    Disposing.TrySetResult();
    await Release;
    if (FailDisposal) throw new IOException("Scripted native cleanup failure.");
    Disposed = true;
    State = NfcSessionState.Stopped;
  }
}

/// <summary>Supplies exact portable views without guessing from a UID, technology list or discovery mode.</summary>
internal sealed class ConsumerTag : INfcTag {
  /// <summary>Retains only explicitly registered protocol views.</summary>
  internal Dictionary<Type, INfcTagProtocol> Views { get; } = [];
  /// <summary>Retains lifetime handlers for leak assertions.</summary>
  private EventHandler<NfcInvalidatedEventArgs>? _invalidated;
  /// <summary>Gets the count of still-retained tag invalidation handlers.</summary>
  internal int Subscribers => _invalidated?.GetInvocationList().Length ?? 0;
  /// <inheritdoc />
  public Guid Id { get; } = Guid.NewGuid();
  /// <inheritdoc />
  public Guid SessionId { get; init; }
  /// <inheritdoc />
  public bool IsValid { get; private set; } = true;
  /// <inheritdoc />
  public NfcTagSnapshot Snapshot { get; } = new(null, [], [NfcProtocol.Ndef],
    new(NfcNdefSupport.Supported, true, 1024, true, NfcDataProvenance.Cached), new(NfcDataProvenance.Cached, null));
  /// <inheritdoc />
  public NfcCapabilitySnapshot Capabilities { get; } = new([]);
  /// <inheritdoc />
  public event EventHandler<NfcInvalidatedEventArgs>? Invalidated {
    add => _invalidated += value; remove => _invalidated -= value;
  }
  /// <inheritdoc />
  public T? GetProtocol<T>() where T : class, INfcTagProtocol => Views.GetValueOrDefault(typeof(T)) as T;
  /// <summary>Ends this discovery, even when a replacement has the same empty native identifier.</summary>
  internal void Invalidate() {
    IsValid = false;
    _invalidated?.Invoke(this, new(SessionId, Id, NfcInvalidationReason.Replaced));
  }
}

/// <summary>Records the actual portable consumer's NDEF calls and exposes a caller-selected committed result.</summary>
internal sealed class ConsumerNdef : INfcNdefTag {
  /// <summary>Gets or sets the committed read outcome.</summary>
  internal NfcResult<NfcNdefData> ReadResult { get; set; } =
    NfcResult<NfcNdefData>.Success(NfcOperationContext.Create(), new(NfcDataProvenance.Live, null));
  /// <summary>Gets or sets the observer receiving that same outcome before task completion.</summary>
  internal CompletionObserver? Observer { get; set; }
  /// <summary>Gets the number of submitted live reads.</summary>
  internal int Reads { get; private set; }
  /// <summary>Gets the full message passed to the last explicit write.</summary>
  internal NfcNdefMessage? Written { get; private set; }
  /// <summary>Gets the exact verification policy passed to the last explicit write.</summary>
  internal NfcNdefWriteOptions? WriteOptions { get; private set; }
  /// <summary>Gets or sets the capacity reported by the status query.</summary>
  internal int? Capacity { get; set; } = 1024;
  /// <inheritdoc />
  public Guid TagId { get; init; }
  /// <inheritdoc />
  public Task<NfcResult<NfcNdefStatus>> QueryStatusAsync(CancellationToken cancellationToken = default) =>
    Task.FromResult(NfcResult<NfcNdefStatus>.Success(NfcOperationContext.Create(), new(
      NfcNdefSupport.Supported, true, Capacity, true, NfcDataProvenance.Cached)));
  /// <inheritdoc />
  public Task<NfcResult<NfcNdefData>> ReadAsync(CancellationToken cancellationToken = default) {
    Reads++;
    Observer?.OnCompleted(ReadResult);
    return Task.FromResult(ReadResult);
  }
  /// <inheritdoc />
  public Task<NfcResult> WriteAsync(NfcNdefMessage message, NfcNdefWriteOptions options, CancellationToken cancellationToken = default) {
    Written = message;
    WriteOptions = options;
    return Task.FromResult(NfcResult.Success(NfcOperationContext.Create()));
  }
}

/// <summary>Controls consent timing independently of NFC acquisition and native system presentation.</summary>
internal sealed class ConsumerInteraction : IUserInteraction {
  /// <summary>Gets or sets the script used for an explicit mutation warning.</summary>
  internal Func<Task<bool>> Confirm { get; set; } = () => Task.FromResult(true);
  /// <summary>Gets a signal when the consumer asks for consent.</summary>
  internal TaskCompletionSource Asked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
  /// <inheritdoc />
  public Task<bool> ConfirmAsync(string warning) { Asked.TrySetResult(); return Confirm(); }
}
