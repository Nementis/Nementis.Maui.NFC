using Microsoft.Extensions.Logging;

namespace Nementis.Maui.NFC.SimpleApp;

/// <summary>Demonstrates portable NDEF status, live reads and confirmed full-message writes without Android imports.</summary>
public partial class NdefPage : NfcScanPage {
  /// <summary>Observes the same committed read outcome without starting a second read.</summary>
  private readonly Nementis.Maui.NFC.Examples.CompletionObserver _completions;

  /// <summary>Initializes the portable example without starting a scan.</summary>
  /// <param name="nfc">The shared coordinator injected by the host.</param>
  /// <param name="logger">The page's cleanup diagnostic sink.</param>
  /// <param name="completions">The observer registered with the library's operation engine.</param>
  public NdefPage(INfcService nfc, ILogger<NdefPage> logger,
    Nementis.Maui.NFC.Examples.CompletionObserver completions) : base(nfc, logger) {
    _completions = completions;
    InitializeComponent();
  }

  /// <inheritdoc />
  protected override void OnTagChanged() {
    if (CurrentTag is { } tag) {
      RecordsLabel.Text = NfcDisplay.DescribeRecords(tag.Snapshot.NdefData);
      LiveStatusLabel.Text = "";
      LiveRecordsLabel.Text = "";
    }
    if (!OperationRunning) NdefResultLabel.Text = CurrentTag?.GetProtocol<INfcNdefTag>() is not null
      ? "Keep the tag in range and choose an NDEF operation."
      : "No valid NDEF tag. Start scanning and discover a tag; no formatting is attempted.";
  }

  /// <inheritdoc />
  protected override void UpdateOperationButtons() {
    var available = CanOperate && CurrentTag?.GetProtocol<INfcNdefTag>() is not null;
    NdefStatusButton.IsEnabled = available;
    NdefReadButton.IsEnabled = available;
    NdefWriteButton.IsEnabled = available;
    LaunchTagWriteButton.IsEnabled = available;
    NdefCancelButton.IsEnabled = OperationRunning;
  }

  /// <summary>Queries native NDEF metadata while retaining the actual provenance.</summary>
  /// <param name="sender">The status button.</param>
  /// <param name="e">The click notification.</param>
  private void OnNdefStatusClicked(object? sender, EventArgs e) =>
    RunHandler(() => RunNdefAsync(async (ndef, token) => {
      var result = await ndef.QueryStatusAsync(token);
      ShowResult(result);
      if (result.IsSuccess && result.Context.TagId == CurrentTag?.Id)
        LiveStatusLabel.Text = NfcDisplay.DescribeStatus(result.Value);
    }));

  /// <summary>Reads live NDEF separately from the immutable discovery snapshot.</summary>
  /// <param name="sender">The read button.</param>
  /// <param name="e">The click notification.</param>
  private void OnNdefReadClicked(object? sender, EventArgs e) =>
    RunHandler(() => RunNdefAsync(async (ndef, token) => {
      var useEvents = CompletionEventsCheckBox.IsChecked;
      EventHandler<NfcResult> onCompleted = (source, result) => {
        if (result is NfcResult<NfcNdefData> read && read.Context.TagId == ndef.TagId) ShowRead(read);
      };
      if (useEvents) _completions.Completed += onCompleted;
      try {
        // Await even in observer mode: the task still owns cancellation and resource cleanup.
        var result = await ndef.ReadAsync(token);
        if (!useEvents) ShowRead(result);
      }
      finally {
        if (useEvents) _completions.Completed -= onCompleted;
      }
    }));

  /// <summary>Displays a live read from either consumption style without duplicating its submission.</summary>
  /// <param name="result">The exact read result received from the task or completion observer.</param>
  private void ShowRead(NfcResult<NfcNdefData> result) {
    ShowResult(result);
    if (result.IsSuccess && result.Context.TagId == CurrentTag?.Id)
      LiveRecordsLabel.Text = $"Data provenance: {result.Value.Provenance}\n{NfcDisplay.DescribeRecords(result.Value)}";
  }

  /// <summary>Confirms replacement and revalidates the exact discovery after the confirmation dialog.</summary>
  /// <param name="sender">The write button.</param>
  /// <param name="e">The click notification.</param>
  private void OnNdefWriteClicked(object? sender, EventArgs e) => RunHandler(WriteTextAsync);

  /// <summary>Confirms replacement of all records with one Text record, then writes it to the same discovery.</summary>
  /// <returns>Completion of consent, the write and its cleanup.</returns>
  private async Task WriteTextAsync() {
    if (!CanOperate) return;
    var tag = CurrentTag;
    var message = new NfcNdefMessage([NfcNdefRtd.CreateTextRecord(WriteTextEditor.Text ?? "", "en")]);
    var options = new NfcNdefWriteOptions(VerifyWriteCheckBox.IsChecked);
    if (!await DisplayAlertAsync("Replace NDEF message?",
      "Use a disposable tag. This replaces ALL existing records. It does not format or lock the tag.",
      "Replace message", "Cancel")) return;
    if (!CanOperate || !ReferenceEquals(tag, CurrentTag)) {
      NdefResultLabel.Text = "The selected tag ended. Discover a tag again before writing.";
      return;
    }
    await RunNdefAsync(async (ndef, token) => ShowResult(await ndef.WriteAsync(message, options, token)));
  }

  /// <summary>Writes the portable launch layout, usable from Android or iOS, after capacity and confirmation checks.</summary>
  /// <param name="sender">The launch-tag write button.</param>
  /// <param name="e">The click notification.</param>
  private void OnLaunchTagWriteClicked(object? sender, EventArgs e) => RunHandler(WriteLaunchTagAsync);

  /// <summary>Builds the launch message, checks capacity and confirms replacement before writing it.</summary>
  /// <returns>Completion of the status query, consent, the write and its cleanup.</returns>
  private async Task WriteLaunchTagAsync() {
    if (!CanOperate) return;
    var tag = CurrentTag;
    NfcLaunchTagMessage launch;
    try {
      var package = string.IsNullOrWhiteSpace(LaunchPackageEntry.Text) ? null : LaunchPackageEntry.Text.Trim();
      launch = NfcLaunchTag.CreateMessage(LaunchLinkEntry.Text?.Trim() ?? "", null, package);
    }
    catch (ArgumentException exception) {
      NdefResultLabel.Text = $"Invalid launch tag: {exception.Message}";
      return;
    }
    if (tag?.GetProtocol<INfcNdefTag>() is not { } ndef) return;
    var status = await ndef.QueryStatusAsync(CancellationToken.None);
    if (status.IsSuccess && status.Value.CapacityBytes is { } capacity && launch.SerializedLength > capacity) {
      NdefResultLabel.Text = $"The launch message needs {launch.SerializedLength} bytes; the tag holds {capacity}.";
      return;
    }
    if (!await DisplayAlertAsync("Replace NDEF message?",
      $"Use a disposable tag. This replaces ALL existing records with a {launch.SerializedLength}-byte launch message.",
      "Replace message", "Cancel")) return;
    if (!CanOperate || !ReferenceEquals(tag, CurrentTag)) {
      NdefResultLabel.Text = "The selected tag ended. Discover a tag again before writing.";
      return;
    }
    var options = new NfcNdefWriteOptions(VerifyWriteCheckBox.IsChecked);
    await RunNdefAsync(async (ndefTag, token) => ShowResult(await ndefTag.WriteAsync(launch.Message, options, token)));
  }

  /// <summary>Requests independent-close cancellation of the current NDEF operation.</summary>
  /// <param name="sender">The cancel button.</param>
  /// <param name="e">The click notification.</param>
  private void OnNdefCancelClicked(object? sender, EventArgs e) => CancelOperation();

  /// <summary>Acquires the portable view for this exact discovery and owns one requested operation.</summary>
  /// <param name="operation">The NDEF action to await once.</param>
  /// <returns>Completion of the action and its cleanup before page ownership ends.</returns>
  private Task RunNdefAsync(Func<INfcNdefTag, CancellationToken, Task> operation) {
    if (!CanOperate || CurrentTag?.GetProtocol<INfcNdefTag>() is not { } ndef) return Task.CompletedTask;
    NdefResultLabel.Text = "NDEF operation in progress. Keep the tag in range.";
    return RunOperationAsync(token => operation(ndef, token));
  }

  /// <summary>Shows mutation, verification and cleanup without equating native completion with verified data.</summary>
  /// <param name="result">The committed operation result.</param>
  private void ShowResult(NfcResult result) {
    NdefResultLabel.Text = (CurrentTag?.Id == result.Context.TagId ? "" : "Previous tag operation:\n")
      + NfcDisplay.DescribeResult(result);
    ObserveResult(result);
  }
}
