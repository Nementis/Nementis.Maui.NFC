using Microsoft.Extensions.Logging;
#if ANDROID
using System.Security.Cryptography;
using Nementis.Maui.NFC.AndroidExtensions;
#endif

namespace Nementis.Maui.NFC.SimpleApp;

/// <summary>Demonstrates explicit typed Android MIFARE workflows and metadata-only barcode discovery.</summary>
public partial class AndroidMifarePage : NfcScanPage {
  /// <summary>Initializes explicit family, credential and mutation choices without acquiring hardware.</summary>
  /// <param name="nfc">The same coordinator used by the other example pages.</param>
  /// <param name="logger">The page's cleanup diagnostic sink.</param>
  public AndroidMifarePage(INfcService nfc, ILogger<AndroidMifarePage> logger) : base(nfc, logger) {
    InitializeComponent();
#if ANDROID
    ClassicKeyPicker.ItemsSource = Enum.GetValues<AndroidMifareKeyType>();
#endif
    ClassicActionPicker.ItemsSource =
      new[] { "Write block", "Increment then transfer", "Decrement then transfer", "Restore then transfer" };
  }

  /// <inheritdoc />
  protected override void OnTagChanged() {
    ClassicKeyEntry.Text = "";
    TypedMetadataLabel.Text = "";
    TypedDataLabel.Text = "";
#if ANDROID
    BarcodeLabel.Text = CurrentTag is IAndroidNfcTag { Barcode: { } barcode }
      ? $"Barcode native type: {barcode.NativeType}\nBarcode discovery bytes: "
        + (barcode.Barcode is { } bytes ? Convert.ToHexString(bytes.AsSpan()) : "Not supplied")
        + "\nCached metadata only; no connection or write API is implied."
      : "No native barcode metadata supplied. Unknown technology names remain in the discovery snapshot.";
#endif
    if (!OperationRunning) {
      TypedResultLabel.Text = "Discover a supported tag and enter explicit inputs. No commands run on discovery.";
    }
  }

  /// <inheritdoc />
  protected override void UpdateOperationButtons() {
    var classic = false;
    var ultralight = false;
#if ANDROID
    if (CanOperate && CurrentTag is IAndroidNfcTag tag) {
      classic = tag.Snapshot.Technologies.Contains("android.nfc.tech.MifareClassic");
      ultralight = tag.Snapshot.Technologies.Contains("android.nfc.tech.MifareUltralight");
    }
#endif
    ClassicReadButton.IsEnabled = classic;
    ClassicMutateButton.IsEnabled = classic;
    UltralightReadButton.IsEnabled = ultralight;
    UltralightWriteButton.IsEnabled = ultralight;
    TypedCancelButton.IsEnabled = OperationRunning;
  }

  /// <summary>Maps and authenticates the selected native block before reading on the same retained lease.</summary>
  /// <param name="sender">The Classic read button.</param>
  /// <param name="e">The click notification.</param>
  private void OnClassicReadClicked(object? sender, EventArgs e) {
#if ANDROID
    RunHandler(() => RunClassicAsync(mutate: false));
#else
    TypedResultLabel.Text = "Typed Android MIFARE is not a portable iOS protocol API.";
#endif
  }

  /// <summary>Confirms a disposable-tag write or explicit temporary-register/transfer workflow before authentication.</summary>
  /// <param name="sender">The Classic mutation button.</param>
  /// <param name="e">The click notification.</param>
  private void OnClassicMutateClicked(object? sender, EventArgs e) {
#if ANDROID
    RunHandler(() => RunClassicAsync(mutate: true));
#else
    TypedResultLabel.Text = "Typed Android MIFARE is not a portable iOS protocol API.";
#endif
  }

  /// <summary>Reads one native four-page response without replacing it with single-page emulation.</summary>
  /// <param name="sender">The Ultralight read button.</param>
  /// <param name="e">The click notification.</param>
  private void OnUltralightReadClicked(object? sender, EventArgs e) {
#if ANDROID
    RunHandler(() => RunUltralightAsync(write: false));
#else
    TypedResultLabel.Text = "Typed Android MIFARE is not a portable iOS protocol API.";
#endif
  }

  /// <summary>Requires explicit disposable-tag consent for a known single-page native write.</summary>
  /// <param name="sender">The Ultralight write button.</param>
  /// <param name="e">The click notification.</param>
  private void OnUltralightWriteClicked(object? sender, EventArgs e) {
#if ANDROID
    RunHandler(() => RunUltralightAsync(write: true));
#else
    TypedResultLabel.Text = "Typed Android MIFARE is not a portable iOS protocol API.";
#endif
  }

  /// <summary>Requests the library's independent-close cancellation while navigation continues to track cleanup.</summary>
  /// <param name="sender">The typed cancellation button.</param>
  /// <param name="e">The click notification.</param>
  private void OnTypedCancelClicked(object? sender, EventArgs e) => CancelOperation();

#if ANDROID
  /// <summary>Owns one authenticated multi-command Classic lease and clears the sample's credential buffer after use.</summary>
  /// <param name="mutate">Whether to confirm and execute the explicitly selected mutation rather than a read.</param>
  /// <returns>Completion of mapping, authentication, commands and deterministic native disposal.</returns>
  private async Task RunClassicAsync(bool mutate) {
    if (!CanOperate || CurrentTag is not IAndroidNfcTag tag) return;
    int block;
    int action = ClassicActionPicker.SelectedIndex;
    int amount = 0;
    byte[]? data = null;
    if (ClassicKeyPicker.SelectedItem is not AndroidMifareKeyType keyType) {
      TypedResultLabel.Text = "Select key A or B explicitly; no default key slot is chosen.";
      return;
    }
    try {
      block = MifareSampleInput.ParseNumber(ClassicBlockEntry.Text, 255);
      if (mutate) {
        if (action < 0) throw new FormatException("Select the exact mutation to perform.");
        if (action == 0) data = MifareSampleInput.ParseBytes(ClassicDataEntry.Text, 16);
        if (action is 1 or 2) amount = MifareSampleInput.ParseNumber(ClassicValueEntry.Text);
      }
    }
    catch (FormatException error) { TypedResultLabel.Text = error.Message; return; }
    if (mutate && !await DisplayAlertAsync("Mutate a disposable Classic tag?",
      "Use only a block and credential you control. Value workflows stage a temporary result and explicitly transfer it "
      + "to the same block. No initialization, verification or retry is performed. Cancellation can leave unknown effects.",
      "Perform once", "Cancel")) return;
    if (!CanOperate || !ReferenceEquals(tag, CurrentTag)) {
      TypedResultLabel.Text = "The selected tag ended. Discover a tag again before authenticating.";
      return;
    }
    byte[] key;
    try { key = MifareSampleInput.ParseBytes(ClassicKeyEntry.Text, 6); }
    catch (FormatException error) { ClassicKeyEntry.Text = ""; TypedResultLabel.Text = error.Message; return; }
    ClassicKeyEntry.Text = "";
    TypedResultLabel.Text = "Classic workflow in progress. Keep the tag in range.";
    try {
      await RunOperationAsync(async token => {
        var opened = await tag.OpenMifareClassicConnectionAsync(cancellationToken: token);
        ShowResult(opened);
        if (!opened.IsSuccess) return;
        await using var connection = opened.Value;
        var metadata = await connection.QueryClassicMetadataAsync(cancellationToken: token);
        ShowResult(metadata);
        if (!metadata.IsSuccess) return;
        if (CurrentTag?.Id == tag.Id) TypedMetadataLabel.Text = AndroidRawDisplay.DescribeMetadata(metadata.Value);
        if (block >= metadata.Value.BlockCount) {
          TypedResultLabel.Text +=
            "\nThe selected block exceeds this tag's actual native block count. No authentication or mutation attempted.";
          return;
        }
        var sector = await connection.BlockToSectorAsync(block, cancellationToken: token);
        ShowResult(sector);
        if (!sector.IsSuccess) return;
        var first = await connection.SectorToBlockAsync(sector.Value, cancellationToken: token);
        ShowResult(first);
        if (!first.IsSuccess) return;
        var count = await connection.GetBlockCountInSectorAsync(sector.Value, cancellationToken: token);
        ShowResult(count);
        if (!count.IsSuccess) return;
        if (CurrentTag?.Id == tag.Id)
          TypedMetadataLabel.Text += $"\nBlock {block}: sector {sector.Value}, first block {first.Value}, {count.Value} blocks";
        if (mutate && (block == 0 || block == first.Value + count.Value - 1)) {
          TypedResultLabel.Text += "\nThis sample refuses manufacturer block 0 and sector-trailer mutations.";
          return;
        }
        var authenticated = await connection.AuthenticateSectorAsync(sector.Value, keyType, key, cancellationToken: token);
        ShowResult(authenticated);
        if (!authenticated.IsSuccess) return;
        if (mutate) await MutateClassicAsync(connection, block, action, amount, data, token);
        else {
          var read = await connection.ReadBlockAsync(block, cancellationToken: token);
          ShowResult(read);
          if (read.IsSuccess && CurrentTag?.Id == tag.Id) TypedDataLabel.Text = $"Block bytes: {Convert.ToHexString(read.Value.AsSpan())}";
        }
        ShowResult(await connection.CloseAsync());
      });
    }
    finally { CryptographicOperations.ZeroMemory(key); }
  }

  /// <summary>Shows temporary and persistent mutation outcomes separately and never transfers after failed staging.</summary>
  /// <param name="connection">The still-authenticated Classic lease.</param>
  /// <param name="block">The validated application block, also the transfer destination.</param>
  /// <param name="action">The explicitly selected write/increment/decrement/restore action.</param>
  /// <param name="amount">The validated nonnegative value amount.</param>
  /// <param name="data">The exact write payload, supplied only for a block write.</param>
  /// <param name="token">Cancels native commands through independent close.</param>
  /// <returns>Completion of the requested native calls without implicit verification or retries.</returns>
  private async Task MutateClassicAsync(IAndroidMifareClassicConnection connection, int block, int action, int amount,
    byte[]? data, CancellationToken token) {
    if (action == 0) {
      ShowResult(await connection.WriteBlockAsync(block, data!, cancellationToken: token));
      return;
    }
    var staged = action switch {
      1 => await connection.IncrementAsync(block, amount, cancellationToken: token),
      2 => await connection.DecrementAsync(block, amount, cancellationToken: token),
      3 => await connection.RestoreAsync(block, cancellationToken: token),
      _ => throw new ArgumentOutOfRangeException(nameof(action))
    };
    ShowResult(staged);
    if (staged.IsSuccess) ShowResult(await connection.TransferAsync(block, cancellationToken: token));
  }

  /// <summary>Owns one Ultralight lease, preserving the native read shape and requiring consent for page writes.</summary>
  /// <param name="write">Whether to write exactly one page rather than read four native pages.</param>
  /// <returns>Completion of the typed action and deterministic native disposal.</returns>
  private async Task RunUltralightAsync(bool write) {
    if (!CanOperate || CurrentTag is not IAndroidNfcTag tag) return;
    int page;
    byte[]? data = null;
    try {
      page = MifareSampleInput.ParseNumber(UltralightPageEntry.Text, 255);
      if (write) {
        if (page < 4) throw new FormatException("This sample refuses writes to manufacturer/OTP/lock pages 0..3.");
        data = MifareSampleInput.ParseBytes(UltralightDataEntry.Text, 4);
      }
    }
    catch (FormatException error) { TypedResultLabel.Text = error.Message; return; }
    if (write && !await DisplayAlertAsync("Write a known disposable data page?",
      "Confirm this address is a writable data page for YOUR tag. The native type hint does not prove capacity or "
      + "writability. Configuration/lock writes can be irreversible. No authentication, verification or retry is inserted.",
      "Write once", "Cancel")) return;
    if (!CanOperate || !ReferenceEquals(tag, CurrentTag)) {
      TypedResultLabel.Text = "The selected tag ended. Discover a tag again before using its pages.";
      return;
    }
    TypedResultLabel.Text = "Ultralight workflow in progress. Keep the tag in range.";
    await RunOperationAsync(async token => {
      var opened = await tag.OpenMifareUltralightConnectionAsync(cancellationToken: token);
      ShowResult(opened);
      if (!opened.IsSuccess) return;
      await using var connection = opened.Value;
      var metadata = await connection.QueryUltralightMetadataAsync(cancellationToken: token);
      ShowResult(metadata);
      if (!metadata.IsSuccess) return;
      if (CurrentTag?.Id == tag.Id) TypedMetadataLabel.Text = AndroidRawDisplay.DescribeMetadata(metadata.Value);
      if (write) ShowResult(await connection.WritePageAsync(page, data!, cancellationToken: token));
      else {
        var read = await connection.ReadPagesAsync(page, cancellationToken: token);
        ShowResult(read);
        if (read.IsSuccess && CurrentTag?.Id == tag.Id) TypedDataLabel.Text =
          $"Four pages in native order (may wrap): {Convert.ToHexString(read.Value.AsSpan())}";
      }
      ShowResult(await connection.CloseAsync());
    });
  }

  /// <summary>Appends every committed outcome so successful close cannot hide failed authentication or partial mutation.</summary>
  /// <param name="result">The acquisition, metadata, command or close outcome.</param>
  private void ShowResult(NfcResult result) {
    TypedResultLabel.Text += $"\nOperation {result.Context.OperationId}"
      + (CurrentTag?.Id == result.Context.TagId ? ":\n" : " (previous tag):\n")
      + NfcDisplay.DescribeResult(result);
    ObserveResult(result);
  }
#endif
}
