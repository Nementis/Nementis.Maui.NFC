using Microsoft.Extensions.Logging;
#if ANDROID
using Nementis.Maui.NFC.AndroidExtensions;
#endif

namespace Nementis.Maui.NFC.SimpleApp;

/// <summary>Demonstrates explicit consent, exact feature gating and truthful adapter/native-removal limitations.</summary>
public partial class AndroidManagementPage : NfcScanPage {
#if ANDROID
  /// <summary>Uses the same host registration as discovery without obtaining a raw native adapter.</summary>
  private readonly IAndroidNfcAdapterManagement _management;
  /// <summary>Retains the ignored view after its tag handle ends so native removal can still be observed.</summary>
  private IAndroidNfcIgnoreTag? _ignored;
#endif
  /// <summary>Prevents overlapping metadata/settings requests.</summary>
  private bool _adapterBusy;

  /// <summary>Initializes explicit operations without scanning or changing NFC radio/controller state.</summary>
  /// <param name="nfc">The host's shared coordinator.</param>
  /// <param name="services">The host's platform-specific service aliases.</param>
  /// <param name="logger">The page's cleanup diagnostic sink.</param>
  public AndroidManagementPage(INfcService nfc, IServiceProvider services, ILogger<AndroidManagementPage> logger) : base(nfc, logger) {
    InitializeComponent();
#if ANDROID
    _management = services.GetRequiredService<IAndroidNfcAdapterManagement>();
#else
    AdapterInfoButton.IsEnabled = SettingsButton.IsEnabled = IntentSettingsButton.IsEnabled = false;
#endif
  }

  /// <summary>Observes state only while the page is visible; no query or scan is started automatically.</summary>
  protected override void OnAppearing() {
    base.OnAppearing();
#if ANDROID
    _management.StateChanged += OnAdapterStateChanged;
#endif
  }

  /// <summary>Unsubscribes callbacks before base-owned scan and operation cleanup.</summary>
  protected override void OnDisappearing() {
#if ANDROID
    _management.StateChanged -= OnAdapterStateChanged;
    if (_ignored is not null) _ignored.NativeRemoved -= OnNativeRemoved;
    _ignored = null;
#endif
    base.OnDisappearing();
  }

  /// <inheritdoc />
  protected override void OnTagChanged() {
    if (!OperationRunning)
      ManagementResultLabel.Text = "Choose an explicit supported operation. Use disposable tags; locking cannot be undone.";
  }

  /// <inheritdoc />
  protected override void UpdateOperationButtons() {
    var tag = CurrentTag;
    var ready = CanOperate && tag is not null;
    LockButton.IsEnabled = ready && Ready(NfcFeature.NdefMakeReadOnly);
    FormatButton.IsEnabled = FormatReadOnlyButton.IsEnabled = ready && Ready(NfcFeature.NdefFormat);
    IgnoreButton.IsEnabled = ready && Ready(NfcFeature.AndroidIgnore);
    ManagementCancelButton.IsEnabled = OperationRunning;
  }

  /// <summary>Checks the exact tag-specific feature instead of using NDEF record count as capability evidence.</summary>
  /// <param name="feature">The requested extension.</param>
  /// <returns>True only when the current discovery advertises the exact ready implementation.</returns>
  private bool Ready(NfcFeature feature) {
#if ANDROID
    return CurrentTag is { } tag && AndroidManagementDisplay.IsReady(tag.Capabilities, feature);
#else
    return false;
#endif
  }

  /// <summary>Reads copied guarded metadata without opening a tag connection.</summary>
  /// <param name="sender">The metadata button.</param>
  /// <param name="e">The click notification.</param>
  private void OnInfoClicked(object? sender, EventArgs e) {
#if ANDROID
    RunHandler(() => RunAdapterAsync(async () => {
      var result = await _management.GetInfoAsync();
      AdapterInfoLabel.Text = result.IsSuccess ? AndroidManagementDisplay.Describe(result.Value) : NfcDisplay.DescribeResult(result);
    }));
#endif
  }

  /// <summary>Opens ordinary NFC settings without reporting that the radio was enabled.</summary>
  /// <param name="sender">The settings button.</param>
  /// <param name="e">The click notification.</param>
  private void OnSettingsClicked(object? sender, EventArgs e) {
#if ANDROID
    RunHandler(() => OpenSettingsAsync(AndroidNfcSettingsPage.Nfc));
#endif
  }

  /// <summary>Demonstrates explicit unavailable results below API 36 or on unsupported devices.</summary>
  /// <param name="sender">The per-app preference button.</param>
  /// <param name="e">The click notification.</param>
  private void OnIntentSettingsClicked(object? sender, EventArgs e) {
#if ANDROID
    RunHandler(() => OpenSettingsAsync(AndroidNfcSettingsPage.TagIntentPreference));
#endif
  }

  /// <summary>Confirms the separately named irreversible NDEF operation.</summary>
  /// <param name="sender">The read-only button.</param>
  /// <param name="e">The click notification.</param>
  private void OnLockClicked(object? sender, EventArgs e) => RunHandler(() => ConfirmTagOperationAsync("lock"));
  /// <summary>Confirms formatting with the entered complete initial message.</summary>
  /// <param name="sender">The formatting button.</param>
  /// <param name="e">The click notification.</param>
  private void OnFormatClicked(object? sender, EventArgs e) => RunHandler(() => ConfirmTagOperationAsync("format"));
  /// <summary>Separately confirms formatting plus irreversible locking.</summary>
  /// <param name="sender">The format-and-lock button.</param>
  /// <param name="e">The click notification.</param>
  private void OnFormatReadOnlyClicked(object? sender, EventArgs e) => RunHandler(() => ConfirmTagOperationAsync("formatReadOnly"));
  /// <summary>Confirms native ignore using an explicit validated debounce interval.</summary>
  /// <param name="sender">The ignore button.</param>
  /// <param name="e">The click notification.</param>
  private void OnIgnoreClicked(object? sender, EventArgs e) => RunHandler(() => ConfirmTagOperationAsync("ignore"));
  /// <summary>Requests cancellation without claiming that native destructive effects or submitted ignore were undone.</summary>
  /// <param name="sender">The cancellation button.</param>
  /// <param name="e">The click notification.</param>
  private void OnCancelClicked(object? sender, EventArgs e) => CancelOperation();

  /// <summary>Captures consent and inputs, then revalidates the exact discovery before submitting one operation.</summary>
  /// <param name="operation">The deliberate lock, format, formatReadOnly or ignore choice.</param>
  /// <returns>Completion of the one requested operation and its base-owned cleanup.</returns>
  private async Task ConfirmTagOperationAsync(string operation) {
#if ANDROID
    if (!CanOperate || CurrentTag is not { } tag) return;
    var debounce = 0;
    if (operation == "ignore" && !AndroidManagementDisplay.TryParseDebounce(DebounceEntry.Text, out debounce)) {
      ManagementResultLabel.Text = "Enter a nonnegative whole-number debounce interval in milliseconds.";
      return;
    }
    var initial = new NfcNdefMessage([NfcNdefRtd.CreateTextRecord(InitialTextEditor.Text ?? "", "en")]);
    var warning = operation switch {
      "lock" => "Permanently make this disposable tag read-only? This cannot be undone.",
      "format" => "Format this disposable tag and replace its contents with the entered initial Text message?",
      "formatReadOnly" => "Format this disposable tag with the entered Text message AND permanently lock it? This cannot be undone.",
      _ => $"Ask Android to ignore this tag with {debounce} ms removal debounce? "
        + "This ends its current handle and cannot be undone by cancellation."
    };
    if (!await DisplayAlertAsync("Explicit NFC operation", warning, "Proceed", "Cancel")) return;
    if (!CanOperate || !ReferenceEquals(tag, CurrentTag)) {
      ManagementResultLabel.Text = "The selected tag changed while confirming. Discover and confirm again.";
      return;
    }
    await RunOperationAsync(async token => {
      Task<NfcResult>? pending = null;
      if (operation == "lock" && tag.GetProtocol<INfcNdefReadOnlyTag>() is { } locking)
        pending = locking.MakeReadOnlyAsync(token);
      else if (operation is "format" or "formatReadOnly" && tag.GetProtocol<IAndroidNdefFormatableTag>() is { } formatting)
        pending = operation == "format" ? formatting.FormatAsync(initial, token) : formatting.FormatReadOnlyAsync(initial, token);
      else if (operation == "ignore" && tag.GetProtocol<IAndroidNfcIgnoreTag>() is { } ignoring) {
        if (_ignored is not null) _ignored.NativeRemoved -= OnNativeRemoved;
        _ignored = ignoring;
        ignoring.NativeRemoved += OnNativeRemoved;
        RemovalLabel.Text = "Native removal is not guaranteed; waiting only for Android's callback.";
        pending = ignoring.IgnoreAsync(debounce, token);
      }
      if (pending is null) {
        ManagementResultLabel.Text = "The exact requested operation is unavailable for this discovery. No fallback was attempted.";
        return;
      }
      var result = await pending;
      ManagementResultLabel.Text = NfcDisplay.DescribeResult(result);
      if (operation == "ignore" && !result.IsSuccess) {
        RemovalLabel.Text = "Ignore was not confirmed; no native removal notification is promised.";
        if (_ignored is not null) _ignored.NativeRemoved -= OnNativeRemoved;
        _ignored = null;
      }
      ObserveResult(result);
    });
#else
    ManagementResultLabel.Text = "These Android extensions are unavailable on this platform.";
    await Task.CompletedTask;
#endif
  }

#if ANDROID
  /// <summary>Shows native removal without inferring ongoing tag presence or reviving an ignored handle.</summary>
  /// <param name="sender">The retained ignored protocol view.</param>
  /// <param name="e">The native removal notification.</param>
  private void OnNativeRemoved(object? sender, EventArgs e) =>
    RemovalLabel.Text = "Android reported removal after debounce. This is not universal presence detection.";

  /// <summary>Displays committed state transitions delivered on the shared dispatcher.</summary>
  /// <param name="sender">The host's adapter-management service.</param>
  /// <param name="e">The previous/current native state.</param>
  private void OnAdapterStateChanged(object? sender, AndroidNfcAdapterStateChangedEventArgs e) =>
    AdapterStateLabel.Text = $"Adapter state: {e.Previous} -> {e.Current}";

  /// <summary>Reports settings navigation separately from actual radio state.</summary>
  /// <param name="page">The requested native settings screen.</param>
  /// <returns>Completion of navigation only, or an explicit unsupported outcome.</returns>
  private Task OpenSettingsAsync(AndroidNfcSettingsPage page) => RunAdapterAsync(async () => {
    var result = await _management.OpenSettingsAsync(page);
    AdapterInfoLabel.Text = result.IsSuccess
      ? "Settings opened. No radio state change is implied. Return and query adapter information."
      : NfcDisplay.DescribeResult(result);
  });
#endif

  /// <summary>Serializes short non-RF adapter requests separately from tag connection ownership.</summary>
  /// <param name="operation">The requested metadata query or settings navigation.</param>
  /// <returns>Completion of the short dispatcher operation and control refresh.</returns>
  private async Task RunAdapterAsync(Func<Task> operation) {
    if (_adapterBusy) return;
    _adapterBusy = true;
    AdapterInfoButton.IsEnabled = SettingsButton.IsEnabled = IntentSettingsButton.IsEnabled = false;
    try { await operation(); }
    finally {
      _adapterBusy = false;
#if ANDROID
      AdapterInfoButton.IsEnabled = SettingsButton.IsEnabled = IntentSettingsButton.IsEnabled = true;
#endif
    }
  }
}
