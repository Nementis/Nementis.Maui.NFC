using Microsoft.Extensions.Logging;
using Nementis.Maui.NFC.Examples;

namespace Nementis.Maui.NFC.SimpleApp;

/// <summary>Shares scan presentation and ownership without mixing portable and Android operation examples.</summary>
public partial class NfcScanPage : ContentPage {
  /// <summary>Provides capability snapshots and owned sessions without a native service locator.</summary>
  private readonly INfcService _nfc;
  /// <summary>Reports resource-release failures without logging tag identifiers or command data.</summary>
  private readonly ILogger _logger;
  /// <summary>Retains scan startup, event subscriptions and asynchronous session disposal.</summary>
  private readonly SampleWorkflow _scan = new();
  /// <summary>Retains the selected operation and any connection cleanup until it actually finishes.</summary>
  private readonly SampleWorkflow _operation = new();
  /// <summary>Coalesces overlapping navigation and window-destruction cleanup requests.</summary>
  private Task? _departure;
  /// <summary>Prevents application work from starting after the page departs.</summary>
  private bool _visible;
  /// <summary>Rejects a delayed appearance continuation after another departure has already occurred.</summary>
  private int _visibilityGeneration;
  /// <summary>Prevents another acquisition after unresolved native cleanup.</summary>
  private bool _cleanupFailed;
  /// <summary>Retains only the current discovery lifetime, never a UID lookup.</summary>
  private INfcTag? _tag;

  /// <summary>Initializes common scan UI without resolving an activity or starting discovery.</summary>
  /// <param name="nfc">The host's shared coordinator.</param>
  /// <param name="logger">The page's cleanup diagnostic sink.</param>
  public NfcScanPage(INfcService nfc, ILogger logger) {
    InitializeComponent();
    _nfc = nfc;
    _logger = logger;
  }

  /// <summary>Gets or sets the focused example content below the shared scan controls.</summary>
  public View? Workflow {
    get => WorkflowHost.Content;
    set => WorkflowHost.Content = value;
  }

  /// <summary>Gets the currently selected operational tag, or null after invalidation or stop.</summary>
  protected INfcTag? CurrentTag => _tag;
  /// <summary>Gets whether this page can admit a new operation on its current tag.</summary>
  protected bool CanOperate => _visible && !_cleanupFailed && !_operation.IsRunning && _tag?.IsValid == true;
  /// <summary>Gets whether a requested operation or its asynchronous cleanup remains active.</summary>
  protected bool OperationRunning => _operation.IsRunning;
  /// <summary>Gets the immutable scan policy captured after any pre-presentation consent.</summary>
  protected virtual NfcScanOptions ScanOptions => new() { Mode = NfcDiscoveryMode.Tag };

  /// <summary>Prepares an operation before native presentation; no confirmation dialog should be opened underneath an iOS sheet.</summary>
  /// <returns>True to start the explicitly requested scan, or false when input/consent prevents presentation.</returns>
  protected virtual Task<bool> PrepareScanAsync() => Task.FromResult(true);

  /// <summary>Runs a preselected workflow from discovery without requiring app controls underneath a system sheet.</summary>
  /// <returns>Completion of the optional workflow; the selected tag remains owned until the workflow ends scanning.</returns>
  protected virtual Task OnTagReadyAsync() => Task.CompletedTask;

  /// <summary>Requests scan shutdown after a preselected workflow finishes; asynchronous disposal still confirms native release.</summary>
  protected void EndScan() => _scan.Cancel();

  /// <summary>Waits for any earlier departure before resubscribing and permitting another scan.</summary>
  protected override void OnAppearing() {
    base.OnAppearing();
    var generation = ++_visibilityGeneration;
    RunHandler(async () => {
      if (_departure is { } departure) await departure;
      if (generation != _visibilityGeneration) return;
      _departure = null;
      _visible = true;
      _nfc.CapabilitiesChanged += OnCapabilitiesChanged;
      ShowCapabilities();
      UpdateOperationButtons();
    });
  }

  /// <summary>Cancels and observes owned work when navigation removes the page.</summary>
  protected override void OnDisappearing() {
    base.OnDisappearing();
    RunHandler(StopScanningAsync);
  }

  /// <summary>Runs an event handler's work without <c>async void</c>, reporting any exception on this page.</summary>
  /// <param name="work">The handler's asynchronous work, started synchronously on the UI thread.</param>
  protected void RunHandler(Func<Task> work) => SampleEvents.Run(work, ReportUnexpectedError);

  /// <summary>Shows an exception that escaped an event handler instead of letting it terminate the app.</summary>
  /// <param name="error">The unexpected failure.</param>
  private void ReportUnexpectedError(Exception error) {
    _logger.LogError(error, "Unexpected exception in an NFC sample event handler.");
    ErrorLabel.Text = SampleEvents.Describe(error);
    UpdateScanButton();
    UpdateOperationButtons();
  }

  /// <summary>Ends page ownership before another page or window can acquire the reader.</summary>
  /// <returns>Completion of both session disposal and the admitted operation's connection cleanup.</returns>
  internal Task StopScanningAsync() {
    _visibilityGeneration++;
    if (_departure is not null) return _departure;
    _visible = false;
    _nfc.CapabilitiesChanged -= OnCapabilitiesChanged;
    _scan.Cancel();
    _operation.Cancel();
    SetTag(null);
    UpdateScanButton();
    _departure = Task.WhenAll(_scan.StopAsync(), _operation.StopAsync());
    return _departure;
  }

  /// <summary>Runs one focused operation while keeping cancellation and cleanup observable to navigation.</summary>
  /// <param name="operation">The action that owns and releases any acquired connection.</param>
  /// <returns>Completion of the admitted action, including deterministic asynchronous disposal.</returns>
  protected async Task RunOperationAsync(Func<CancellationToken, Task> operation) {
    if (!CanOperate) return;
    var completion = _operation.RunAsync(async token => {
      try { await operation(token); }
      catch (IOException error) { ReportCleanupFailure(error); }
    });
    ErrorLabel.Text = "";
    UpdateOperationButtons();
    UpdateScanButton();
    try { await completion; }
    finally {
      UpdateOperationButtons();
      UpdateScanButton();
    }
  }

  /// <summary>Requests independent-close cancellation without submitting another native operation.</summary>
  protected void CancelOperation() => _operation.Cancel();

  /// <summary>Refreshes the focused operation controls after admission, discovery or lifetime changes.</summary>
  protected virtual void UpdateOperationButtons() { }

  /// <summary>Updates the focused example after replacing or clearing the operational handle.</summary>
  protected virtual void OnTagChanged() { }

  /// <summary>Displays committed operation effects independently from transport success.</summary>
  /// <param name="result">The one committed result returned by the library.</param>
  protected void ObserveResult(NfcResult result) {
    if (result.Error is not null) ShowError(result.Error);
    if (result.Effects.CleanupError is not null || result.Error?.Code == NfcErrorCode.ResourceFailure) {
      _cleanupFailed = true;
      UpdateScanButton();
      UpdateOperationButtons();
    }
  }

  /// <summary>Starts or cancels this page's scan and waits for its deterministic release.</summary>
  /// <param name="sender">The scan button.</param>
  /// <param name="e">The click notification.</param>
  private void OnScanClicked(object? sender, EventArgs e) => RunHandler(async () => {
    if (_scan.IsRunning) {
      _operation.Cancel();
      await _scan.StopAsync();
    }
    else {
      if (!await PrepareScanAsync()) return;
      var completion = _scan.RunAsync(ScanAsync);
      UpdateScanButton();
      await completion;
    }
    UpdateScanButton();
  });

  /// <summary>Keeps a Tag-mode session alive for the focused example until stop or native invalidation.</summary>
  /// <param name="token">Cancels startup or the session wait, not asynchronous disposal.</param>
  /// <returns>Completion of subscriptions, session disposal and explicit cleanup-failure presentation.</returns>
  private async Task ScanAsync(CancellationToken token) {
    ErrorLabel.Text = "";
    SessionLabel.Text = "";
    StatusLabel.Text = "Starting scan...";
    try {
      var result = await _nfc.StartSessionAsync(ScanOptions, token);
      if (!result.IsSuccess) {
        StatusLabel.Text = "Scan did not start.";
        ObserveResult(result);
        return;
      }
      await using var session = result.Value;
      session.TagDiscovered += OnTagDiscovered;
      session.StateChanged += OnSessionStateChanged;
      session.Invalidated += OnSessionInvalidated;
      try {
        var options = session.EffectiveOptions;
        SessionLabel.Text = $"Backend: {options.Backend}\nFiltering: {options.FilterApplication}"
          + $"\nNDEF inspected: {options.NdefInspected}\nSystem UI required: {options.SystemUiRequired}"
          + $"\nLimitations: {string.Join(", ", options.Limitations)}";
        ShowSessionState(session.State);
        if (session.State is NfcSessionState.Stopped or NfcSessionState.Invalidated) return;
        await Task.Delay(Timeout.Infinite, token);
      }
      catch (OperationCanceledException) when (token.IsCancellationRequested) {
        if (session.State is not (NfcSessionState.Invalidated or NfcSessionState.Stopped))
          StatusLabel.Text = "Scanning stopped.";
      }
      finally {
        session.TagDiscovered -= OnTagDiscovered;
        session.StateChanged -= OnSessionStateChanged;
        session.Invalidated -= OnSessionInvalidated;
      }
    }
    catch (IOException error) { ReportCleanupFailure(error); }
    finally {
      SetTag(null);
      ShowCapabilities();
    }
  }

  /// <summary>Displays discovery metadata while preserving the exact operational lifetime.</summary>
  /// <param name="sender">The owning session.</param>
  /// <param name="e">The accepted discovery and immutable snapshot.</param>
  private void OnTagDiscovered(object? sender, NfcTagDiscoveredEventArgs e) {
    if (!_visible) return;
    SetTag(e.Tag);
    TagLabel.Text = NfcDisplay.DescribeTag(e.Tag.Snapshot);
    StatusLabel.Text = "Tag discovered. Choose an explicit operation below.";
    RunHandler(OnTagReadyAsync);
  }

  /// <summary>Unsubscribes the old lifetime before exposing a replacement to the focused example.</summary>
  /// <param name="tag">The current valid discovery, or null when ownership ends.</param>
  private void SetTag(INfcTag? tag) {
    if (_tag is not null) _tag.Invalidated -= OnTagInvalidated;
    _tag = tag;
    if (_tag is not null) _tag.Invalidated += OnTagInvalidated;
    ShowTagCapabilities();
    OnTagChanged();
    UpdateOperationButtons();
  }

  /// <summary>Disables expired handles instead of reviving them by UID.</summary>
  /// <param name="sender">The invalidated tag.</param>
  /// <param name="e">The lifetime identity and ending reason.</param>
  private void OnTagInvalidated(object? sender, NfcInvalidatedEventArgs e) {
    if (_tag?.Id == e.TagId) SetTag(null);
  }

  /// <summary>Projects committed session states onto the common status label.</summary>
  /// <param name="sender">The publishing session.</param>
  /// <param name="e">The committed state transition.</param>
  private void OnSessionStateChanged(object? sender, NfcSessionStateChangedEventArgs e) =>
    ShowSessionState(e.Current);

  /// <summary>Explains active and suspended discovery without implying persistent tag presence.</summary>
  /// <param name="state">The session's current committed state.</param>
  private void ShowSessionState(NfcSessionState state) => StatusLabel.Text = state switch {
    NfcSessionState.Active => "Scanning. Hold a tag near the device.",
    NfcSessionState.Suspended => "Scan suspended. Return to the app to resume.",
    _ => $"Session: {state}"
  };

  /// <summary>Ends the owned wait after native session invalidation.</summary>
  /// <param name="sender">The invalidated session.</param>
  /// <param name="e">The terminal reason and optional failure.</param>
  private void OnSessionInvalidated(object? sender, NfcInvalidatedEventArgs e) {
    StatusLabel.Text = $"Session ended: {e.Reason}";
    if (e.Error is not null) ShowError(e.Error);
    _scan.Cancel();
  }

  /// <summary>Displays stable failure codes rather than interpreting native exception messages.</summary>
  /// <param name="error">The committed typed failure.</param>
  private void ShowError(NfcError error) => ErrorLabel.Text = NfcDisplay.DescribeError(error);

  /// <summary>Reports unresolved release and disables further acquisition on this page.</summary>
  /// <param name="error">The deterministic disposal failure.</param>
  private void ReportCleanupFailure(IOException error) {
    _cleanupFailed = true;
    StatusLabel.Text = "NFC cleanup failed. Restart the app before scanning again.";
    ErrorLabel.Text = error.Message;
    _logger.LogError(error, "NFC sample resource cleanup failed.");
    UpdateScanButton();
  }

  /// <summary>Refreshes side-effect-free capabilities after a semantic change.</summary>
  /// <param name="sender">The shared coordinator.</param>
  /// <param name="e">The immutable capability transition.</param>
  private void OnCapabilitiesChanged(object? sender, NfcCapabilitiesChangedEventArgs e) {
    ShowCapabilities();
    ShowTagCapabilities();
  }

  /// <summary>Shows shared implementation, availability, cancellation and configuration diagnostics on both platforms.</summary>
  private void ShowCapabilities() {
    CapabilitiesLabel.Text = NfcDisplay.DescribeCapabilities(_nfc.Capabilities);
    var discovery = _nfc.Capabilities.Features.Single(feature => feature.Feature == NfcFeature.Discovery);
    AvailabilityLabel.Text = discovery.Support switch {
      NfcImplementationSupport.NotImplemented => "Tag discovery is not implemented by this library backend yet.",
      NfcImplementationSupport.UnsupportedByPlatform => "Tag discovery is not supported on this platform.",
      _ => discovery.Availability switch {
        NfcAvailability.HardwareMissing => "This device has no NFC reader.",
        NfcAvailability.Disabled => "Enable NFC in device settings, then return to this app.",
        NfcAvailability.ConfigurationMissing => "The app's NFC host configuration is incomplete.",
        NfcAvailability.Restricted => "NFC access is restricted.",
        _ => ""
      }
    };
    UpdateScanButton();
  }

  /// <summary>Separates actual tag availability from the provider-wide feature inventory and preserves lifetime warnings.</summary>
  private void ShowTagCapabilities() => TagCapabilitiesLabel.Text = _tag is { } tag
    ? NfcDisplay.DescribeCapabilities(tag.Capabilities) : "No current tag. Discover a new tag to inspect its operation availability.";

  /// <summary>Allows cancellable startup and explicit configuration retries without acquisition during cleanup or page departure.</summary>
  private void UpdateScanButton() {
    var discovery = _nfc.Capabilities.Features.Single(feature => feature.Feature == NfcFeature.Discovery);
    var retry = discovery.Availability is NfcAvailability.Disabled or NfcAvailability.ConfigurationMissing;
    var canRequest = NfcDisplay.CanRequestSession(discovery);
    ScanButton.Text = _scan.IsRunning ? "Stop scanning" : retry ? "Retry scanning after correcting configuration" : "Start scanning";
    ScanButton.IsEnabled = _visible && (_scan.IsRunning || (!_cleanupFailed && canRequest && !_operation.IsRunning));
  }
}
