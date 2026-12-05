using System.Collections.Immutable;
using Microsoft.Extensions.Logging;

namespace Nementis.Maui.NFC.SimpleApp;

/// <summary>Demonstrates only portable command interfaces, sharing the
///   sample's existing scan, cancellation and cleanup ownership.</summary>
public partial class ProtocolPage : NfcScanPage {
  /// <summary>Initializes semantic input controls without native types, scanning or default mutating commands.</summary>
  /// <param name="nfc">The host's single NFC coordinator.</param>
  /// <param name="logger">The page's cleanup diagnostic sink.</param>
  public ProtocolPage(INfcService nfc, ILogger<ProtocolPage> logger) : base(nfc, logger) => InitializeComponent();

  /// <inheritdoc />
  protected override void OnTagChanged() {
    if (OperationRunning) return;
    LimitsLabel.Text = "";
    ResultLabel.Text = CurrentTag is null ? "No valid tag. Start scanning and discover again."
      : "Inspect command limits. Only views actually exposed by this tag are enabled.";
  }

  /// <inheritdoc />
  protected override void UpdateOperationButtons() {
    var tag = CanOperate ? CurrentTag : null;
    ApduButton.IsEnabled = tag?.GetProtocol<INfcIso7816Tag>() is not null;
    VicinityReadButton.IsEnabled = VicinityWriteButton.IsEnabled = CustomButton.IsEnabled =
      tag?.GetProtocol<INfcIso15693Tag>() is not null;
    FelicaReadButton.IsEnabled = FelicaWriteButton.IsEnabled = tag?.GetProtocol<INfcFeliCaTag>() is not null;
    PageReadButton.IsEnabled = PageWriteButton.IsEnabled = tag?.GetProtocol<INfcMifareUltralightTag>() is not null;
    LimitsButton.IsEnabled = ApduButton.IsEnabled || VicinityReadButton.IsEnabled || FelicaReadButton.IsEnabled || PageReadButton.IsEnabled;
    CancelButton.IsEnabled = OperationRunning;
  }

  /// <summary>Queries actual native limits and command/evidence restrictions without issuing an RF command.</summary>
  /// <param name="sender">The limits button.</param>
  /// <param name="e">The click notification.</param>
  private void OnLimitsClicked(object? sender, EventArgs e) => RunHandler(() => RunAsync(async (tag, token) => {
    INfcProtocolView?[] views = [tag.GetProtocol<INfcIso7816Tag>(), tag.GetProtocol<INfcIso15693Tag>(),
      tag.GetProtocol<INfcFeliCaTag>(), tag.GetProtocol<INfcMifareUltralightTag>()];
    LimitsLabel.Text = "";
    foreach (var view in views.OfType<INfcProtocolView>()) {
      var result = await view.QueryCapabilitiesAsync(token);
      ShowResult(result);
      if (!result.IsSuccess) return;
      LimitsLabel.Text += ProtocolDisplay.Describe(result.Value) + "\n\n";
    }
  }));

  /// <summary>Sends one or two explicitly supplied APDUs through the same retained selection/authentication connection.</summary>
  /// <param name="sender">The APDU sequence button.</param>
  /// <param name="e">The click notification.</param>
  private void OnApduClicked(object? sender, EventArgs e) => RunHandler(async () => {
    try {
      var first = ProtocolDisplay.ParseApdu(ApduHeaderEntry.Text, ApduDataEntry.Text, ApduLeEntry.Text);
      var next = string.IsNullOrWhiteSpace(NextHeaderEntry.Text) ? null : ProtocolDisplay.ParseApdu(NextHeaderEntry.Text, null, null);
      await RunAsync(async (tag, token) => {
        var view = tag.GetProtocol<INfcIso7816Tag>()!;
        var opened = await view.OpenConnectionAsync(token);
        ShowResult(opened);
        if (!opened.IsSuccess) return;
        await using var connection = opened.Value;
        var result = await connection.SendAsync(first, token);
        ShowResult(result);
        if (result.IsSuccess) ResultLabel.Text += "\n" + ProtocolDisplay.Describe(result.Value);
        if (result.IsSuccess && next is not null) {
          var second = await connection.SendAsync(next, token);
          ShowResult(second);
          if (second.IsSuccess) ResultLabel.Text += "\n" + ProtocolDisplay.Describe(second.Value);
        }
      }, "APDUs may change application selection, data or credentials. Send exactly the supplied sequence once?");
    }
    catch (FormatException error) { ResultLabel.Text = error.Message; }
  });

  /// <summary>Reads one explicitly addressed ISO 15693 block.</summary>
  /// <param name="sender">The vicinity read button.</param>
  /// <param name="e">The click notification.</param>
  private void OnVicinityReadClicked(object? sender, EventArgs e) => RunHandler(() => RunVicinityAsync(false));

  /// <summary>Confirms and writes one complete ISO 15693 block without option/EOF fallback.</summary>
  /// <param name="sender">The vicinity write button.</param>
  /// <param name="e">The click notification.</param>
  private void OnVicinityWriteClicked(object? sender, EventArgs e) => RunHandler(() => RunVicinityAsync(true));

  /// <summary>Validates semantic block input before confirming and retaining an immutable requested operation.</summary>
  /// <param name="write">Whether to request a potentially destructive write rather than read.</param>
  /// <returns>Completion of the selected operation and deterministic native cleanup.</returns>
  private async Task RunVicinityAsync(bool write) {
    try {
      var block = (byte)ProtocolDisplay.ParseNumber(VicinityBlockEntry.Text, 255);
      var data = ProtocolDisplay.ParseBytes(VicinityDataEntry.Text);
      if (write && data.Length is < 1 or > 32) throw new FormatException("A block write requires 1-32 bytes.");
      await RunAsync(async (tag, token) => {
        var view = tag.GetProtocol<INfcIso15693Tag>()!;
        var result = write ? await view.WriteSingleBlockAsync(block, data, cancellationToken: token)
          : await view.ReadSingleBlockAsync(block, cancellationToken: token);
        ShowResult(result);
        if (result.IsSuccess) ResultLabel.Text += "\n" + ProtocolDisplay.Describe(result.Value);
      }, write ? "Write this complete block once? Know the tag's block size and writable memory map." : null);
    }
    catch (FormatException error) { ResultLabel.Text = error.Message; }
  }

  /// <summary>Confirms one constrained manufacturer command rather than passing arbitrary Android raw flags or framing.</summary>
  /// <param name="sender">The custom-command button.</param>
  /// <param name="e">The click notification.</param>
  private void OnCustomClicked(object? sender, EventArgs e) => RunHandler(async () => {
    try {
      var command = ProtocolDisplay.ParseBytes(CustomCodeEntry.Text, 1)[0];
      var manufacturer = ProtocolDisplay.ParseBytes(ManufacturerEntry.Text, 1)[0];
      var parameters = ProtocolDisplay.ParseBytes(VicinityDataEntry.Text);
      if (command is < 0xA0 or > 0xDF || manufacturer == 0)
        throw new FormatException("Custom commands require code A0-DF and a nonzero assigned manufacturer.");
      await RunAsync(async (tag, token) => {
        var result = await tag.GetProtocol<INfcIso15693Tag>()!.CustomCommandAsync(command, manufacturer, parameters,
          mayMutate: true, cancellationToken: token);
        ShowResult(result);
        if (result.IsSuccess) ResultLabel.Text += "\n" + ProtocolDisplay.Describe(result.Value);
      }, "Manufacturer commands can change data, credentials or lock state. Send this known command once?");
    }
    catch (FormatException error) { ResultLabel.Text = error.Message; }
  });

  /// <summary>Reads one unencrypted access-mode-zero FeliCa block.</summary>
  /// <param name="sender">The FeliCa read button.</param>
  /// <param name="e">The click notification.</param>
  private void OnFelicaReadClicked(object? sender, EventArgs e) => RunHandler(() => RunFeliCaAsync(false));

  /// <summary>Confirms and writes one complete unencrypted FeliCa block.</summary>
  /// <param name="sender">The FeliCa write button.</param>
  /// <param name="e">The click notification.</param>
  private void OnFelicaWriteClicked(object? sender, EventArgs e) => RunHandler(() => RunFeliCaAsync(true));

  /// <summary>Converts semantic service/block input without asking the application to construct native NFC-F frames.</summary>
  /// <param name="write">Whether to write one sixteen-byte block.</param>
  /// <returns>Completion of the command and cleanup, with both tag status flags visible.</returns>
  private async Task RunFeliCaAsync(bool write) {
    try {
      var code = ProtocolDisplay.ParseBytes(ServiceEntry.Text, 2);
      ImmutableArray<ushort> services = [(ushort)((code[0] << 8) | code[1])];
      ImmutableArray<NfcFeliCaBlock> blocks = [new(0, (ushort)ProtocolDisplay.ParseNumber(FelicaBlockEntry.Text, 65535))];
      var data = write ? ProtocolDisplay.ParseBytes(FelicaDataEntry.Text, 16) : [];
      await RunAsync(async (tag, token) => {
        var view = tag.GetProtocol<INfcFeliCaTag>()!;
        var result = write ? await view.WriteWithoutEncryptionAsync(services, blocks, data, token)
          : await view.ReadWithoutEncryptionAsync(services, blocks, token);
        ShowResult(result);
        if (result.IsSuccess) ResultLabel.Text += "\n" + ProtocolDisplay.Describe(result.Value);
      }, write ? "Write this sixteen-byte block once to the explicitly selected unencrypted service?" : null);
    }
    catch (FormatException error) { ResultLabel.Text = error.Message; }
  }

  /// <summary>Reads four native Ultralight pages without claiming portable Classic or automatic authentication.</summary>
  /// <param name="sender">The four-page read button.</param>
  /// <param name="e">The click notification.</param>
  private void OnPageReadClicked(object? sender, EventArgs e) => RunHandler(() => RunPageAsync(false));

  /// <summary>Confirms a one-page write with explicit irreversible lock/configuration warnings.</summary>
  /// <param name="sender">The one-page write button.</param>
  /// <param name="e">The click notification.</param>
  private void OnPageWriteClicked(object? sender, EventArgs e) => RunHandler(() => RunPageAsync(true));

  /// <summary>Validates one-byte page addressing and exact write payload before obtaining the portable page view.</summary>
  /// <param name="write">Whether to write one page rather than read four pages.</param>
  /// <returns>Completion of the command, effect display and native cleanup.</returns>
  private async Task RunPageAsync(bool write) {
    try {
      var page = (byte)ProtocolDisplay.ParseNumber(PageEntry.Text, 255);
      var data = write ? ProtocolDisplay.ParseBytes(PageDataEntry.Text, 4) : [];
      await RunAsync(async (tag, token) => {
        var view = tag.GetProtocol<INfcMifareUltralightTag>()!;
        if (write) ShowResult(await view.WritePageAsync(page, data, token));
        else {
          var result = await view.ReadFourPagesAsync(page, token);
          ShowResult(result);
          if (result.IsSuccess) ResultLabel.Text += $"\nFour pages: {Convert.ToHexString(result.Value.AsSpan())}";
        }
      }, write ? "Write this page once? Lock/configuration addresses may permanently alter the tag. Use a known disposable tag." : null);
    }
    catch (FormatException error) { ResultLabel.Text = error.Message; }
  }

  /// <summary>Revalidates exact discovery identity after consent and uses the existing navigation-safe operation owner.</summary>
  /// <param name="operation">The semantic action with already parsed, copied input.</param>
  /// <param name="confirmation">The explicit mutation warning, or null for a read/metadata query.</param>
  /// <returns>Completion of consent, operation and cleanup; no command starts if discovery changed during the dialog.</returns>
  private async Task RunAsync(Func<INfcTag, CancellationToken, Task> operation, string? confirmation = null) {
    if (!CanOperate || CurrentTag is not { } tag) return;
    if (confirmation is not null && !await DisplayAlertAsync("Send portable command?", confirmation, "Send once", "Cancel")) return;
    if (!CanOperate || !ReferenceEquals(tag, CurrentTag)) {
      ResultLabel.Text = "The tag changed. Discover again before submitting a command.";
      return;
    }
    ResultLabel.Text = "Protocol workflow in progress. Keep the tag in range.";
    await RunOperationAsync(token => operation(tag, token));
  }

  /// <summary>Requests independent-close cancellation rather than submitting a competing native operation.</summary>
  /// <param name="sender">The cancel button.</param>
  /// <param name="e">The click notification.</param>
  private void OnCancelClicked(object? sender, EventArgs e) => CancelOperation();

  /// <summary>Appends committed effects so later cleanup or transport success cannot erase a prior mutation or tag rejection.</summary>
  /// <param name="result">The exact public operation outcome.</param>
  private void ShowResult(NfcResult result) {
    ResultLabel.Text += $"\nOperation {result.Context.OperationId}:\n{NfcDisplay.DescribeResult(result)}";
    ObserveResult(result);
  }
}
