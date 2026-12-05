using Microsoft.Extensions.Logging;
#if ANDROID
using Android.Nfc.Tech;
using Nementis.Maui.NFC.AndroidExtensions;
#endif

namespace Nementis.Maui.NFC.SimpleApp;

/// <summary>Demonstrates Android's exact raw transports and lifecycle-bounded native escape hatch on a dedicated page.</summary>
public partial class AndroidRawPage : NfcScanPage {
  /// <summary>Initializes the advanced example without acquiring a technology or preselecting a command.</summary>
  /// <param name="nfc">The same coordinator used by the portable example.</param>
  /// <param name="logger">The page's cleanup diagnostic sink.</param>
  public AndroidRawPage(INfcService nfc, ILogger<AndroidRawPage> logger) : base(nfc, logger) {
    InitializeComponent();
#if ANDROID
    RawTechnologyPicker.ItemsSource = Enum.GetValues<AndroidNfcRawTechnology>();
#endif
  }

  /// <inheritdoc />
  protected override void OnTagChanged() {
    if (!OperationRunning) {
      RawMetadataLabel.Text = "";
      RawResponseLabel.Text = "";
      RawResultLabel.Text = CurrentTag is null
        ? "No valid tag. Start scanning and discover a tag before using a transport."
        : "Select an exact technology from the discovery list. Every action releases its lease.";
    }
  }

  /// <inheritdoc />
  protected override void UpdateOperationButtons() {
    var available = false;
#if ANDROID
    available = CanOperate && CurrentTag is IAndroidNfcTag;
#endif
    RawTechnologyPicker.IsEnabled = available;
    RawDeadlineEntry.IsEnabled = available;
    RawNativeTimeoutEntry.IsEnabled = available;
    RawCommandEntry.IsEnabled = available;
    RawMetadataButton.IsEnabled = available;
    RawSendButton.IsEnabled = available;
    NativeProbeButton.IsEnabled = available;
    RawCancelButton.IsEnabled = OperationRunning;
  }

  /// <summary>Reads native metadata without transmitting a protocol command.</summary>
  /// <param name="sender">The metadata button.</param>
  /// <param name="e">The click notification.</param>
  private void OnRawMetadataClicked(object? sender, EventArgs e) {
#if ANDROID
    RunHandler(() => RunRawAsync((tag, technology, token, deadline, nativeTimeout) =>
      ExchangeRawAsync(tag, technology, null, token, deadline, nativeTimeout)));
#endif
  }

  /// <summary>Confirms one caller-supplied frame and revalidates discovery and technology after the dialog.</summary>
  /// <param name="sender">The raw exchange button.</param>
  /// <param name="e">The click notification.</param>
  private void OnRawSendClicked(object? sender, EventArgs e) {
#if ANDROID
    RunHandler(SendRawAsync);
#endif
  }

#if ANDROID
  /// <summary>Validates, confirms and sends the raw frame once.</summary>
  /// <returns>Completion of consent, the exchange and native cleanup.</returns>
  private async Task SendRawAsync() {
    if (!CanOperate) return;
    byte[] command;
    try { command = AndroidRawDisplay.ParseCommand(RawCommandEntry.Text); }
    catch (FormatException error) {
      RawResultLabel.Text = $"Invalid command: {error.Message}";
      return;
    }
    var tag = CurrentTag;
    var technology = RawTechnologyPicker.SelectedItem;
    if (!await DisplayAlertAsync("Send native frame?",
      "Use a disposable tag and a command you understand. A raw frame can change data, authentication or lock state. "
      + "The library will not construct APDUs, interpret protocol errors, fragment or retry.",
      "Send once", "Cancel")) return;
    if (!CanOperate || !ReferenceEquals(tag, CurrentTag)
      || !Equals(technology, RawTechnologyPicker.SelectedItem)) {
      RawResultLabel.Text = "The selection changed. Discover/select the tag again before transmitting.";
      return;
    }
    await RunRawAsync((selected, exact, token, deadline, nativeTimeout) =>
      ExchangeRawAsync(selected, exact, command, token, deadline, nativeTimeout));
  }
#endif

  /// <summary>Borrows the exact selected binding only within a synchronous worker callback.</summary>
  /// <param name="sender">The native probe button.</param>
  /// <param name="e">The click notification.</param>
  private void OnNativeProbeClicked(object? sender, EventArgs e) {
#if ANDROID
    RunHandler(() => RunRawAsync((tag, technology, token, deadline, _) => technology switch {
      AndroidNfcRawTechnology.IsoDep => ProbeNativeAsync<IsoDep>(tag, token, deadline),
      AndroidNfcRawTechnology.NfcA => ProbeNativeAsync<NfcA>(tag, token, deadline),
      AndroidNfcRawTechnology.NfcB => ProbeNativeAsync<NfcB>(tag, token, deadline),
      AndroidNfcRawTechnology.NfcF => ProbeNativeAsync<NfcF>(tag, token, deadline),
      AndroidNfcRawTechnology.NfcV => ProbeNativeAsync<NfcV>(tag, token, deadline),
      AndroidNfcRawTechnology.MifareClassic => ProbeNativeAsync<MifareClassic>(tag, token, deadline),
      AndroidNfcRawTechnology.MifareUltralight => ProbeNativeAsync<MifareUltralight>(tag, token, deadline),
      _ => throw new ArgumentOutOfRangeException(nameof(technology))
    }));
#endif
  }

  /// <summary>Requests independent-close cancellation rather than submitting a competing native callback.</summary>
  /// <param name="sender">The cancel button.</param>
  /// <param name="e">The click notification.</param>
  private void OnRawCancelClicked(object? sender, EventArgs e) => CancelOperation();

#if ANDROID
  /// <summary>Owns one exact transport workflow and validates timeout input before acquiring a native lease.</summary>
  /// <param name="operation">The explicit action for the selected tag, technology, token and timeouts.</param>
  /// <returns>Completion of the action and any asynchronous native cleanup.</returns>
  private Task RunRawAsync(Func<IAndroidNfcTag, AndroidNfcRawTechnology, CancellationToken, TimeSpan?, int?, Task> operation) {
    if (!CanOperate || CurrentTag is not IAndroidNfcTag tag) return Task.CompletedTask;
    if (RawTechnologyPicker.SelectedItem is not AndroidNfcRawTechnology technology) {
      RawResultLabel.Text = "Select the exact native technology; no first-technology fallback is used.";
      return Task.CompletedTask;
    }
    TimeSpan? deadline;
    int? nativeTimeout;
    try {
      var milliseconds = AndroidRawDisplay.ParseMilliseconds(RawDeadlineEntry.Text);
      deadline = milliseconds is { } duration ? TimeSpan.FromMilliseconds(duration) : null;
      nativeTimeout = AndroidRawDisplay.ParseMilliseconds(RawNativeTimeoutEntry.Text);
    }
    catch (FormatException error) {
      RawResultLabel.Text = error.Message;
      return Task.CompletedTask;
    }
    RawMetadataLabel.Text = "";
    RawResponseLabel.Text = "";
    RawResultLabel.Text = "Native workflow in progress. Keep the tag in range.";
    return RunOperationAsync(token => operation(tag, technology, token, deadline, nativeTimeout));
  }

  /// <summary>Retains the same lease across optional timeout configuration, metadata and one confirmed raw exchange.</summary>
  /// <param name="tag">The exact discovered Android lifetime.</param>
  /// <param name="technology">The selected native technology, never substituted.</param>
  /// <param name="command">The confirmed command, or null for metadata only.</param>
  /// <param name="token">Cancels acquisition and native requests.</param>
  /// <param name="deadline">The optional per-request software deadline.</param>
  /// <param name="nativeTimeout">The optional independent native timeout; NFC-B/V report Unsupported.</param>
  /// <returns>Completion of the requested workflow and deterministic non-cancellable disposal.</returns>
  private async Task ExchangeRawAsync(IAndroidNfcTag tag, AndroidNfcRawTechnology technology, byte[]? command,
    CancellationToken token, TimeSpan? deadline, int? nativeTimeout) {
    var opened = await tag.OpenRawConnectionAsync(technology, deadline, cancellationToken: token);
    ShowResult(opened);
    if (!opened.IsSuccess) return;
    await using var connection = opened.Value;
    if (nativeTimeout is { } milliseconds) {
      var configured = await connection.SetNativeTimeoutAsync(milliseconds, deadline, token);
      ShowResult(configured);
      if (!configured.IsSuccess) return;
    }
    var metadata = await connection.QueryMetadataAsync(deadline, token);
    ShowResult(metadata);
    if (!metadata.IsSuccess) return;
    if (CurrentTag?.Id == tag.Id) RawMetadataLabel.Text = AndroidRawDisplay.DescribeMetadata(metadata.Value);
    if (command is not null) {
      var result = await connection.TransceiveAsync(command, mayMutate: true, cancellationToken: token, timeout: deadline);
      ShowResult(result);
      if (result.IsSuccess && CurrentTag?.Id == tag.Id) RawResponseLabel.Text =
        $"Uninterpreted native response: {Convert.ToHexString(result.Value.AsSpan())}"
        + "\nProtocol error/status bytes are preserved; transport completion is not protocol success.";
    }
    ShowResult(await connection.CloseAsync());
  }

  /// <summary>Demonstrates scoped synchronous native borrowing under the same gate as raw and NDEF operations.</summary>
  /// <typeparam name="TTechnology">The exact native binding selected by the user.</typeparam>
  /// <param name="tag">The current discovery lifetime.</param>
  /// <param name="token">Cancels acquisition or callback execution.</param>
  /// <param name="deadline">The optional per-request software deadline.</param>
  /// <returns>Completion of the non-RF probe and deterministic release.</returns>
  private async Task ProbeNativeAsync<TTechnology>(IAndroidNfcTag tag, CancellationToken token, TimeSpan? deadline)
    where TTechnology : Java.Lang.Object, ITagTechnology {
    var opened = await tag.OpenConnectionAsync<TTechnology>(deadline, cancellationToken: token);
    ShowResult(opened);
    if (!opened.IsSuccess) return;
    await using var connection = opened.Value;
    var result = await connection.ExecuteNativeAsync(native => native.IsConnected,
      cancellationToken: token, timeout: deadline);
    ShowResult(result);
    if (result.IsSuccess && CurrentTag?.Id == tag.Id) RawMetadataLabel.Text =
      $"Exact native technology: {typeof(TTechnology).Name}\nNative IsConnected: {result.Value}"
      + "\nBorrowed only inside the synchronous callback; RF presence is not guaranteed.";
    ShowResult(await connection.CloseAsync());
  }

  /// <summary>Preserves earlier mutation and protocol outcomes when a later close succeeds.</summary>
  /// <param name="result">The committed acquisition, metadata, exchange or cleanup result.</param>
  private void ShowResult(NfcResult result) {
    RawResultLabel.Text += $"\nOperation {result.Context.OperationId}:\n{NfcDisplay.DescribeResult(result)}";
    ObserveResult(result);
  }
#endif
}
