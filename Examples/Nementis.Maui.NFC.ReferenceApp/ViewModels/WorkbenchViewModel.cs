using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Nementis.Maui.NFC.ReferenceApp.Models;
using Nementis.Maui.NFC.ReferenceApp.Services;

namespace Nementis.Maui.NFC.ReferenceApp.ViewModels;

/// <summary>Owns one visible workbench's scanning, prepared operations, result consumption and asynchronous departure.</summary>
/// <remarks>
/// This UI-context view model never owns another NFC coordinator. It uses CommunityToolkit commands and observable
/// state; native dispatch and RF scheduling remain library responsibilities. Commands are the only operation entry.
/// </remarks>
public sealed class WorkbenchViewModel : ObservableObject {
  /// <summary>Provides the single library-owned reader and side-effect-free diagnostics.</summary>
  private readonly INfcService _nfc;
  /// <summary>Provides pre-presentation user consent.</summary>
  private readonly IUserInteraction _interaction;
  /// <summary>Observes original committed operation results without resubmitting.</summary>
  private readonly CompletionObserver _observer;
  /// <summary>Reports resource failures without command, UID or credential content.</summary>
  private readonly ILogger<WorkbenchViewModel> _logger;
  /// <summary>Tracks scan startup, session wait and disposal together.</summary>
  private readonly SampleWorkflow _scan = new();
  /// <summary>Tracks operation execution including every acquired lease's asynchronous disposal.</summary>
  private readonly SampleWorkflow _operation = new();
  /// <summary>Retains a single subscribed session only while the scan workflow owns it.</summary>
  private INfcScanSession? _session;
  /// <summary>Retains the exact latest discovery, never an identifier-based lookup.</summary>
  private INfcTag? _tag;
  /// <summary>Completes once when a prepared scan receives its first accepted discovery.</summary>
  private TaskCompletionSource<INfcTag>? _discovery;
  /// <summary>Retains native removal and other optional platform unsubscriptions until departure.</summary>
  private readonly List<Action> _subscriptions = [];
  /// <summary>Correlates observer notifications to this consumer's awaited outcomes, excluding other windows' work.</summary>
  private readonly Dictionary<Guid, NfcResult> _observed = [];
  /// <summary>Delivers opt-in Android entry only into an already subscribed dispatch session.</summary>
  private readonly Func<INfcScanSession, CancellationToken, Task<NfcResult<bool>>>? _deliverPending;
  /// <summary>Subscribes native adapter state only during this workbench's active presentation.</summary>
  private readonly Func<Action<string>, Action>? _subscribeNative;
  /// <summary>Removes the active native adapter-state subscription.</summary>
  private Action? _unsubscribeNative;
  /// <summary>Drains overlapping Shell/window departure requests once.</summary>
  private Task _departure = Task.CompletedTask;
  /// <summary>Rejects delayed consent/appearance continuations after departure.</summary>
  private int _generation;
  /// <summary>Indicates that this workbench is visible and subscribed.</summary>
  private bool _active;
  /// <summary>Prevents reacquisition after an unresolved native release.</summary>
  private bool _quarantined;
  /// <summary>Requires pre-presentation operations when iOS owns the NFC sheet.</summary>
  private readonly bool _systemSheet;
  /// <summary>Retains the selected workflow form.</summary>
  private OperationDefinition _selectedOperation;
  /// <summary>Chooses one prepared operation on discovery instead of later manual submission.</summary>
  private bool _runOnDiscovery;
  /// <summary>Keeps the admitted scan's one-shot/manual execution policy immutable despite edits to next-scan controls.</summary>
  private bool _preparedScan;
  /// <summary>Chooses the observer or task channel for outcome presentation, not execution.</summary>
  private bool _useCompletionEvents;
  /// <summary>Captures the consumption choice for the currently executing workflow.</summary>
  private bool _eventConsumption;
  /// <summary>Publishes the owned scan's activity through cleanup.</summary>
  private bool _isScanning;
  /// <summary>Publishes operation/consent admission independently of scan ownership.</summary>
  private bool _isOperating;
  /// <summary>Retains service-level implementation and availability diagnostics.</summary>
  private string _capabilities = "";
  /// <summary>Retains effective backend/policy and committed session state.</summary>
  private string _sessionDetails = "Idle. No scanner has been acquired.";
  /// <summary>Retains immutable discovery data after the operational handle expires.</summary>
  private string _tagDetails = "No discovery.";
  /// <summary>Retains the current tag's distinct capability report.</summary>
  private string _tagCapabilities = "No current operational tag.";
  /// <summary>Retains a bounded on-screen response history, never persisted or logged.</summary>
  private string _output = "";

  /// <summary>Creates an initially idle workbench with portable workflows and optional native extensions.</summary>
  /// <param name="nfc">The host's one shared service.</param>
  /// <param name="interaction">The consent UI boundary.</param>
  /// <param name="observer">The observer registered before the coordinator was resolved.</param>
  /// <param name="configuration">The platform's discovery option form.</param>
  /// <param name="logger">The sanitized diagnostic sink.</param>
  /// <param name="systemSheet">Whether operations must be prepared before system-owned presentation.</param>
  /// <param name="nativeOperations">Optional native operation factory receiving notification and unsubscribe storage.</param>
  /// <param name="deliverPending">Optional Android launch-intent drain using the current subscribed session.</param>
  /// <param name="subscribeNative">Optional native state subscription returning its matching removal action.</param>
  public WorkbenchViewModel(INfcService nfc, IUserInteraction interaction, CompletionObserver observer,
    ScanConfiguration configuration, ILogger<WorkbenchViewModel> logger, bool systemSheet = false,
    Func<Action<string>, ICollection<Action>, IEnumerable<OperationDefinition>>? nativeOperations = null,
    Func<INfcScanSession, CancellationToken, Task<NfcResult<bool>>>? deliverPending = null,
    Func<Action<string>, Action>? subscribeNative = null) {
    _nfc = nfc;
    _interaction = interaction;
    _observer = observer;
    _logger = logger;
    _systemSheet = systemSheet;
    _runOnDiscovery = systemSheet;
    _deliverPending = deliverPending;
    _subscribeNative = subscribeNative;
    Configuration = configuration;
    Operations = [.. PortableOperations.Create(), .. nativeOperations?.Invoke(Append, _subscriptions) ?? []];
    _selectedOperation = Operations.First(operation => operation.Id == "ndef.read");
    StartCommand = new AsyncRelayCommand(StartAsync, CanStart);
    StopCommand = new AsyncRelayCommand(StopAsync, () => IsScanning || IsOperating);
    RunCommand = new AsyncRelayCommand(RunAsync, CanRun);
    ReconfigureCommand = new AsyncRelayCommand(ReconfigureAsync,
      () => _active && !_quarantined && _session is not null && !IsOperating && !_preparedScan);
    DeliverPendingCommand = new AsyncRelayCommand(DeliverPendingAsync,
      () => _active && !_quarantined && _session is not null && !IsOperating && !_preparedScan && _deliverPending is not null);
    CancelOperationCommand = new RelayCommand(_operation.Cancel, () => _operation.IsRunning);
    ClearCommand = new RelayCommand(() => Output = "");
    RefreshCapabilities();
  }

  /// <summary>Gets the editable next-start/reconfiguration discovery policy.</summary>
  public ScanConfiguration Configuration { get; }
  /// <summary>Gets all implemented portable and current-platform workflows.</summary>
  public IReadOnlyList<OperationDefinition> Operations { get; }
  /// <summary>Gets or sets the selected operation without submitting it or changing an already prepared workflow.</summary>
  public OperationDefinition SelectedOperation {
    get => _selectedOperation;
    set {
      if (SetProperty(ref _selectedOperation, value)) {
        OnPropertyChanged(nameof(Inputs));
        RefreshCommands();
      }
    }
  }
  /// <summary>Gets the selected operation's empty-by-default command argument form.</summary>
  public OperationInput[] Inputs => SelectedOperation.Inputs;
  /// <summary>Gets or sets whether one operation should run on the next discovery.</summary>
  public bool RunOnDiscovery {
    get => _runOnDiscovery;
    set { if (SetProperty(ref _runOnDiscovery, value)) RefreshCommands(); }
  }
  /// <summary>Gets or sets observer-based outcome presentation; tasks are still awaited for ownership and faults.</summary>
  public bool UseCompletionEvents { get => _useCompletionEvents; set => SetProperty(ref _useCompletionEvents, value); }
  /// <summary>Gets whether scan startup, scanning or asynchronous session release is in progress.</summary>
  public bool IsScanning { get => _isScanning; private set { SetProperty(ref _isScanning, value); RefreshCommands(); } }
  /// <summary>Gets whether consent, operation I/O or lease release is in progress.</summary>
  public bool IsOperating { get => _isOperating; private set { SetProperty(ref _isOperating, value); RefreshCommands(); } }
  /// <summary>Gets the shared provider report without acquiring hardware.</summary>
  public string Capabilities { get => _capabilities; private set => SetProperty(ref _capabilities, value); }
  /// <summary>Gets the actual accepted policy and session state, distinct from edited next-request options.</summary>
  public string SessionDetails { get => _sessionDetails; private set => SetProperty(ref _sessionDetails, value); }
  /// <summary>Gets immutable discovery records, UID and metadata; this text is not an operational handle.</summary>
  public string TagDetails { get => _tagDetails; private set => SetProperty(ref _tagDetails, value); }
  /// <summary>Gets current-tag implementation/availability, separate from service-level diagnostics.</summary>
  public string TagCapabilities { get => _tagCapabilities; private set => SetProperty(ref _tagCapabilities, value); }
  /// <summary>Gets the bounded, nonpersistent on-screen outcomes and protocol response data.</summary>
  public string Output { get => _output; private set => SetProperty(ref _output, value); }
  /// <summary>Gets the user-initiated session command, optionally preparing one next-discovery operation.</summary>
  public IAsyncRelayCommand StartCommand { get; }
  /// <summary>Gets the command that cancels and drains both operation and session release.</summary>
  public IAsyncRelayCommand StopCommand { get; }
  /// <summary>Gets the explicit current-tag or idle adapter operation command.</summary>
  public IAsyncRelayCommand RunCommand { get; }
  /// <summary>Gets the explicit transactional scan reconfiguration command.</summary>
  public IAsyncRelayCommand ReconfigureCommand { get; }
  /// <summary>Gets explicit once-only delivery of Android initial entry after dispatch subscriptions are attached.</summary>
  public IAsyncRelayCommand DeliverPendingCommand { get; }
  /// <summary>Gets the command requesting independent cancellation without claiming cleanup has finished.</summary>
  public IRelayCommand CancelOperationCommand { get; }
  /// <summary>Gets the command clearing only the on-screen response history.</summary>
  public IRelayCommand ClearCommand { get; }

  /// <summary>Waits for prior departure before enabling work and subscribing once on the owning UI context.</summary>
  /// <returns>Completion of any previous cleanup and side-effect-free diagnostics refresh.</returns>
  public async Task ActivateAsync() {
    var generation = ++_generation;
    await _departure;
    if (generation != _generation || _active) return;
    _active = true;
    _nfc.CapabilitiesChanged += OnCapabilitiesChanged;
    _observer.Completed += OnCompleted;
    if (_nfc is INfcSessionCoordinator coordinator) coordinator.CurrentSessionChanged += OnCurrentSessionChanged;
    _unsubscribeNative = _subscribeNative?.Invoke(Append);
    RefreshCapabilities();
    RefreshCommands();
  }

  /// <summary>Ends ownership immediately, then awaits operations and session disposal before Shell can reuse this view.</summary>
  /// <returns>The coalesced departure task, including non-cancellable native resource release.</returns>
  public Task DeactivateAsync() {
    ++_generation;
    _active = false;
    _nfc.CapabilitiesChanged -= OnCapabilitiesChanged;
    _observer.Completed -= OnCompleted;
    if (_nfc is INfcSessionCoordinator coordinator) coordinator.CurrentSessionChanged -= OnCurrentSessionChanged;
    _unsubscribeNative?.Invoke();
    _unsubscribeNative = null;
    _scan.Cancel();
    _operation.Cancel();
    SetTag(null);
    RefreshCommands();
    _departure = DrainAsync();
    return _departure;
  }

  /// <summary>Determines scan admission without resolving activity state or treating capabilities as tag presence.</summary>
  /// <returns>True only while visible, idle and outside cleanup quarantine.</returns>
  private bool CanStart() => _active && !IsScanning && !IsOperating && !_quarantined;

  /// <summary>Determines manual operation admission for the exact discovery or an idle adapter-only workflow.</summary>
  /// <returns>True when the selected operation can be explicitly submitted.</returns>
  private bool CanRun() => _active && !IsOperating && !_quarantined
    && (!SelectedOperation.RequiresTag ? !IsScanning : !_systemSheet && _tag?.IsValid == true && !_preparedScan);

  /// <summary>Snapshots configuration, arguments and consent before opening any native sheet or reader.</summary>
  /// <returns>Completion of the entire scan, optional operation and deterministic release.</returns>
  private async Task StartAsync() {
    var generation = _generation;
    PreparedOperation? prepared = null;
    IsOperating = true;
    try {
      if (_systemSheet && !RunOnDiscovery)
        throw new FormatException("On iOS select 'Run once on discovery' before opening the system sheet.");
      if (RunOnDiscovery && !SelectedOperation.RequiresTag)
        throw new FormatException("Adapter-only operations use 'Run selected operation' without a scan.");
      var options = Configuration.Build();
      if (RunOnDiscovery) {
        prepared = Prepare();
        if (!await ConfirmAsync(prepared) || !_active || generation != _generation) return;
      }
      _eventConsumption = UseCompletionEvents;
      _preparedScan = prepared is not null;
      SessionDetails = "Starting. Waiting for native activation; Stop cancels pending startup.";
      IsScanning = true;
      IsOperating = false;
      await _scan.RunAsync(token => ScanAsync(options, prepared, token));
    }
    catch (FormatException error) { Append("Input: " + error.Message); }
    catch (ArgumentException error) { Append("Invalid configuration: " + error.Message); }
    finally {
      prepared?.Dispose();
      IsOperating = false;
      _preparedScan = false;
      IsScanning = false;
      _observed.Clear();
    }
  }

  /// <summary>Keeps subscriptions and the exact session alive until cancellation or a prepared operation ends.</summary>
  /// <param name="options">The immutable validated discovery request.</param>
  /// <param name="prepared">The already confirmed next-discovery workflow, or null for manual Android exploration.</param>
  /// <param name="token">Cancels activation, discovery waits and operation admission.</param>
  /// <returns>Completion only after session disposal and subscription removal.</returns>
  private async Task ScanAsync(NfcScanOptions options, PreparedOperation? prepared, CancellationToken token) {
    _discovery = new(TaskCreationOptions.RunContinuationsAsynchronously);
    try {
      Task<NfcResult<INfcScanSession>> startup;
      if (_eventConsumption && _nfc is INfcOperationSubmitter submitter) {
        var submission = submitter.SubmitStartSession(options, token);
        Append($"Submitted start: {submission.Context.OperationId}; allocated session: {submission.Context.SessionId}");
        startup = submission.Completion;
      }
      else startup = _nfc.StartSessionAsync(options, token);
      var started = await startup;
      Report(started, null);
      if (!started.IsSuccess) return;
      await using var session = started.Value;
      _session = session;
      session.TagDiscovered += OnTagDiscovered;
      session.StateChanged += OnStateChanged;
      session.Invalidated += OnSessionInvalidated;
      try {
        ShowEffective(session);
        RefreshCommands();
        if (session.State is NfcSessionState.Stopped or NfcSessionState.Invalidated || token.IsCancellationRequested) return;
        if (prepared is not null) {
          var tag = await _discovery.Task.WaitAsync(token);
          if (tag.IsValid && ReferenceEquals(tag, _tag) && !token.IsCancellationRequested)
            await ExecuteAsync(prepared, tag);
        }
        else await Task.Delay(Timeout.Infinite, token);
      }
      catch (OperationCanceledException) when (token.IsCancellationRequested) { }
      finally {
        session.TagDiscovered -= OnTagDiscovered;
        session.StateChanged -= OnStateChanged;
        session.Invalidated -= OnSessionInvalidated;
      }
    }
    catch (IOException error) { Quarantine(error); }
    finally {
      if (_session is { } ended) {
        ShowEffective(ended);
        SessionDetails += "\nConsumer ownership ended; unresolved cleanup is reported below.";
      }
      else SessionDetails = "No active session. Inspect the committed startup outcome below.";
      _session = null;
      _discovery = null;
      SetTag(null);
      ClearSubscriptions();
      RefreshCapabilities();
      RefreshCommands();
    }
  }

  /// <summary>Prepares one manual operation and rechecks the exact lifetime after potentially delayed consent.</summary>
  /// <returns>Completion of the admitted operation and all acquired leases.</returns>
  private async Task RunAsync() {
    var generation = _generation;
    var tag = _tag;
    var requiresTag = SelectedOperation.RequiresTag;
    IsOperating = true;
    try {
      using var prepared = Prepare();
      if (!await ConfirmAsync(prepared) || !_active || generation != _generation) return;
      if (requiresTag && (tag?.IsValid != true || !ReferenceEquals(tag, _tag))) {
        Append("The selected discovery ended during consent. Rediscover before executing.");
        return;
      }
      _eventConsumption = UseCompletionEvents;
      await ExecuteAsync(prepared, tag);
    }
    catch (FormatException error) { Append("Input: " + error.Message); }
    catch (ArgumentException error) { Append("Invalid input: " + error.Message); }
    finally { IsOperating = false; }
  }

  /// <summary>Captures validated request arguments and immediately clears masked input fields.</summary>
  /// <returns>A single disposable request, never a tag or native object.</returns>
  private PreparedOperation Prepare() {
    try { return SelectedOperation.Prepare(Inputs.ToDictionary(input => input.Name, input => input.Value)); }
    finally { foreach (var input in Inputs.Where(input => input.IsSecret)) input.Value = ""; }
  }

  /// <summary>Asks for consent only for the already captured request, before any native presentation.</summary>
  /// <param name="prepared">The immutable command/effect policy.</param>
  /// <returns>True for a read-only request or explicitly accepted warning.</returns>
  private Task<bool> ConfirmAsync(PreparedOperation prepared) => prepared.Warning is null
    ? Task.FromResult(true) : _interaction.ConfirmAsync(prepared.Warning);

  /// <summary>Executes a request once and observes its cleanup without suppressing programming faults.</summary>
  /// <param name="prepared">The validated and confirmed request.</param>
  /// <param name="tag">The exact discovery lifetime, or null for adapter-only operations.</param>
  /// <returns>The complete operation workflow.</returns>
  private async Task ExecuteAsync(PreparedOperation prepared, INfcTag? tag) {
    IsOperating = true;
    var work = _operation.RunAsync(async token => {
      try { await prepared.Execute(tag, Report, token); }
      catch (NotSupportedException error) { Append(error.Message); }
      catch (ArgumentException error) { Append("Input is invalid for this tag: " + error.Message); }
      catch (ObjectDisposedException) when (token.IsCancellationRequested) {
        Append("The owning session ended while cancellation was releasing this operation. No retry was submitted.");
      }
      catch (IOException error) { Quarantine(error); }
    });
    RefreshCommands();
    try { await work; }
    finally { IsOperating = false; }
  }

  /// <summary>Applies an explicit replacement policy through the session API, never underneath an application-owned lease.</summary>
  /// <returns>The transactional outcome and new effective configuration on success.</returns>
  private async Task ReconfigureAsync() {
    var session = _session;
    if (session is null) return;
    IsOperating = true;
    try {
      var options = Configuration.Build();
      _eventConsumption = UseCompletionEvents;
      await _operation.RunAsync(async token => {
        var result = await session.ReconfigureAsync(options, token);
        Report(result, null);
        if (result.IsSuccess) { SetTag(null); ShowEffective(session); }
      });
    }
    catch (FormatException error) { Append("Input: " + error.Message); }
    catch (ArgumentException error) { Append("Invalid configuration: " + error.Message); }
    catch (IOException error) { Quarantine(error); }
    finally { IsOperating = false; }
  }

  /// <summary>Drains one buffered entry only after a dispatch session has subscribed to the common discovery pipeline.</summary>
  /// <returns>The original delivery result, including false when no entry was pending.</returns>
  private async Task DeliverPendingAsync() {
    if (_session is not { } session || _deliverPending is null) return;
    IsOperating = true;
    _eventConsumption = UseCompletionEvents;
    try {
      await _operation.RunAsync(async token => {
        var result = await _deliverPending(session, token);
        Report(result, result.IsSuccess ? $"Buffered entry consumed: {result.Value}" : null);
      });
    }
    finally { IsOperating = false; }
  }

  /// <summary>Cancels operation and scan independently, then waits for both complete release paths.</summary>
  /// <returns>Completion of the same admitted workflows, not merely cancellation delivery.</returns>
  private async Task StopAsync() {
    ++_generation;
    _operation.Cancel();
    _scan.Cancel();
    await DrainAsync();
  }

  /// <summary>Drains admitted ownership and removes optional native notification handlers.</summary>
  /// <returns>Completion of asynchronous operation and scan cleanup.</returns>
  private async Task DrainAsync() {
    await Task.WhenAll(_scan.StopAsync(), _operation.StopAsync());
    ClearSubscriptions();
  }

  /// <summary>Removes every optional platform subscription without retaining invalidated native tag views.</summary>
  private void ClearSubscriptions() {
    foreach (var unsubscribe in _subscriptions) unsubscribe();
    _subscriptions.Clear();
  }

  /// <summary>Replaces discovery ownership without reviving stale handles by UID.</summary>
  /// <param name="tag">The new accepted lifetime, or null after invalidation/departure.</param>
  private void SetTag(INfcTag? tag) {
    if (_tag is not null) _tag.Invalidated -= OnTagInvalidated;
    _tag = tag;
    if (_tag is not null) _tag.Invalidated += OnTagInvalidated;
    TagCapabilities = tag is null ? "No current operational tag." : NfcDisplay.DescribeCapabilities(tag.Capabilities);
    RefreshCommands();
  }

  /// <summary>Publishes discovery snapshots once while completing an optional prepared wait asynchronously.</summary>
  /// <param name="sender">The currently subscribed session.</param>
  /// <param name="args">The accepted discovery and matched criteria.</param>
  private void OnTagDiscovered(object? sender, NfcTagDiscoveredEventArgs args) {
    if (!_active || !ReferenceEquals(sender, _session)) return;
    SetTag(args.Tag);
    TagDetails = NfcDisplay.DescribeTag(args.Tag.Snapshot) + "\n"
      + PortableOperations.DescribeNdef(args.Tag.Snapshot.NdefData)
      + $"\nDiscovery intent: {args.Mode}; matched: {string.Join(", ", args.MatchedProtocols)}";
    _discovery?.TrySetResult(args.Tag);
  }

  /// <summary>Clears the exact expired lifetime without cancelling the command that may intentionally have invalidated it.</summary>
  /// <param name="sender">The expired discovery.</param>
  /// <param name="args">The lifetime identity and reason.</param>
  private void OnTagInvalidated(object? sender, NfcInvalidatedEventArgs args) {
    if (_tag?.Id == args.TagId) SetTag(null);
  }

  /// <summary>Shows committed native/session state without treating suspension as a new discovery.</summary>
  /// <param name="sender">The publishing session.</param>
  /// <param name="args">The committed state transition.</param>
  private void OnStateChanged(object? sender, NfcSessionStateChangedEventArgs args) {
    if (_session is { } session && args.SessionId == session.Id) ShowEffective(session);
  }

  /// <summary>Ends the owned wait after system dismissal, native timeout or other terminal invalidation.</summary>
  /// <param name="sender">The ending session.</param>
  /// <param name="args">The terminal reason and optional typed error.</param>
  private void OnSessionInvalidated(object? sender, NfcInvalidatedEventArgs args) {
    var reason = args.Error is { } error ? NfcDisplay.DescribeReason(error.PortableReasonCode, error.ReasonCode) : null;
    Append($"Session ended: {args.Reason}; {reason}");
    _scan.Cancel();
  }

  /// <summary>Refreshes provider and tag reports after a semantic capability change.</summary>
  /// <param name="sender">The single library service.</param>
  /// <param name="args">The committed report transition.</param>
  private void OnCapabilitiesChanged(object? sender, NfcCapabilitiesChangedEventArgs args) => RefreshCapabilities();

  /// <summary>Exposes pending activation before Start completes, without requiring the caller to poll for an activity.</summary>
  /// <param name="sender">The host's same-coordinator status alias.</param>
  /// <param name="args">The committed current-session ownership change.</param>
  private void OnCurrentSessionChanged(object? sender, NfcCurrentSessionChangedEventArgs args) {
    if (IsScanning && args.Current is { } session) ShowEffective(session);
  }

  /// <summary>Consumes original outcome notifications only when event presentation was explicitly selected.</summary>
  /// <param name="sender">The host's observer.</param>
  /// <param name="result">The original result from the library's one execution engine.</param>
  private void OnCompleted(object? sender, NfcResult result) {
    if (!_eventConsumption || (!IsScanning && !IsOperating)) return;
    if (_observed.Count >= 256) _observed.Clear();
    _observed[result.Context.OperationId] = result;
  }

  /// <summary>Always checks effects while selecting only one channel for outcome presentation.</summary>
  /// <param name="result">The exact task outcome, never a resubmitted observer operation.</param>
  /// <param name="details">Optional response data or native metadata, displayed only on screen.</param>
  private void Report(NfcResult result, string? details) {
    if (_eventConsumption && _observed.Remove(result.Context.OperationId, out var observed)) {
      if (!ReferenceEquals(observed, result))
        throw new InvalidOperationException("The observer did not retain the committed result identity.");
      PresentResult(observed, "Completion event");
    }
    else PresentResult(result, "Awaited task");
    if (details is not null) Append(details);
  }

  /// <summary>Displays correlation and independent mutation/verification/cleanup without claiming optimistic write success.</summary>
  /// <param name="result">The committed original result.</param>
  /// <param name="channel">The chosen consumption channel.</param>
  private void PresentResult(NfcResult result, string channel) {
    CheckCleanup(result);
    Append($"{channel}: operation {result.Context.OperationId}; session {result.Context.SessionId}; tag {result.Context.TagId}\n"
      + NfcDisplay.DescribeResult(result));
  }

  /// <summary>Blocks new acquisition if any outcome reports unresolved release.</summary>
  /// <param name="result">The committed operation effects.</param>
  private void CheckCleanup(NfcResult result) {
    if (_quarantined || (result.Error?.Code != NfcErrorCode.ResourceFailure && result.Effects.CleanupError is null)) return;
    _quarantined = true;
    Append("Native cleanup unresolved. Restart this application before acquiring NFC again.");
    RefreshCommands();
  }

  /// <summary>Surfaces disposal failure and preserves acquisition quarantine instead of pretending resources were released.</summary>
  /// <param name="error">The deterministic release exception.</param>
  private void Quarantine(IOException error) {
    _quarantined = true;
    Append("NFC resource release failed. Restart the application before acquiring NFC again.");
    _logger.LogError(error, "NFC reference application resource release failed.");
    RefreshCommands();
  }

  /// <summary>Shows actual accepted discovery policy rather than the editable next-request form.</summary>
  /// <param name="session">The owned session.</param>
  private void ShowEffective(INfcScanSession session) {
    var effective = session.EffectiveOptions;
    SessionDetails = $"State: {session.State}\nBackend: {effective.Backend}; filtering: {effective.FilterApplication}"
      + $"\nNDEF inspected: {effective.NdefInspected}; system UI: {effective.SystemUiRequired}"
      + $"\nLimitations: {string.Join(", ", effective.Limitations)}";
  }

  /// <summary>Refreshes side-effect-free provider and current-tag reports.</summary>
  private void RefreshCapabilities() {
    Capabilities = NfcDisplay.DescribeCapabilities(_nfc.Capabilities);
    if (_tag is { } tag) TagCapabilities = NfcDisplay.DescribeCapabilities(tag.Capabilities);
  }

  /// <summary>Notifies command admission after ownership, configuration selection or lifetime changes.</summary>
  private void RefreshCommands() {
    StartCommand?.NotifyCanExecuteChanged();
    StopCommand?.NotifyCanExecuteChanged();
    RunCommand?.NotifyCanExecuteChanged();
    ReconfigureCommand?.NotifyCanExecuteChanged();
    DeliverPendingCommand?.NotifyCanExecuteChanged();
    CancelOperationCommand?.NotifyCanExecuteChanged();
  }

  /// <summary>Appends bounded on-screen text without writing responses, credentials or UIDs into diagnostic logs.</summary>
  /// <param name="text">The outcome or copied response to display.</param>
  private void Append(string text) {
    const int maximumCharacters = 24000;
    var next = Output.Length == 0 ? text : Output + "\n\n" + text;
    Output = next.Length <= maximumCharacters ? next : next[^maximumCharacters..];
  }
}
