using Microsoft.Extensions.Logging;

namespace Nementis.Maui.NFC.SimpleApp;

/// <summary>Demonstrates iOS NDEF/tag sessions with input and confirmation completed before native presentation.</summary>
public partial class IosSessionPage : NfcScanPage {
  /// <summary>Retains only the immutable, explicitly prepared operation for the next native discovery.</summary>
  private IosSessionRequest? _request;

  /// <summary>Creates an initially idle example using the host's one shared coordinator.</summary>
  /// <param name="nfc">The host's shared NFC service.</param>
  /// <param name="logger">The sanitized cleanup diagnostic sink.</param>
  public IosSessionPage(INfcService nfc, ILogger<IosSessionPage> logger) : base(nfc, logger) => InitializeComponent();

  /// <inheritdoc />
  protected override NfcScanOptions ScanOptions {
    get {
      var request = _request ?? throw new InvalidOperationException("Prepare the operation before scanning.");
#if IOS
      return new IosExtensions.IosNfcScanOptions {
        Mode = request.Mode,
        Protocols = request.Operation == IosSampleOperation.SendApdu ? [NfcProtocol.Iso7816] : [],
        Prompt = new(
          Scanning: "Hold one tag near the top of your iPhone. The selected operation will run automatically.",
          MultipleTags: "Multiple tags detected. Remove all but the tag you want to use.",
          Connected: "Connected. Completing your selected operation; keep the tag in place."),
        OperationTimeout = TimeSpan.FromSeconds(20)
      };
#else
      return new() { Mode = request.Mode };
#endif
    }
  }

  /// <inheritdoc />
  protected override async Task<bool> PrepareScanAsync() {
    _request = null;
    DetailsLabel.Text = "";
    IosSessionRequest request;
    try {
      request = IosSessionRequest.Prepare((IosSampleOperation)OperationPicker.SelectedIndex,
        WriteText.Text, ApduHeader.Text, ApduData.Text, ApduLength.Text);
    }
    catch (FormatException error) {
      ResultLabel.Text = error.Message;
      return false;
    }
    if (request.RequiresConsent && !await DisplayAlertAsync("Run a potentially mutating operation?",
      request.Operation switch {
        IosSampleOperation.WriteNdef =>
          "This replaces ALL NDEF records and verifies once. Use a disposable tag. No formatting, locking or retry occurs.",
        IosSampleOperation.MakeReadOnly =>
          "This PERMANENTLY and IRREVERSIBLY locks the tag's NDEF data against all future writes. Use a disposable tag. "
          + "If the result is uncertain the tag may already be locked; no automatic retry occurs.",
        _ => "Only send a command you understand to a permitted configured application. It may change the tag. No automatic replay occurs."
      },
      "Run once", "Cancel")) return false;
    _request = request;
    ResultLabel.Text = "Prepared. The selected operation will run after native discovery.";
    return true;
  }

  /// <inheritdoc />
  protected override async Task OnTagReadyAsync() {
    var request = _request;
    var tag = CurrentTag;
    if (request is null || tag is null || !CanOperate) return;
    _request = null;
    await RunOperationAsync(async token => {
      try {
        if (request.Operation == IosSampleOperation.SendApdu) {
          var iso = tag.GetProtocol<INfcIso7816Tag>();
          if (iso is null) {
            ResultLabel.Text = "This tag/configuration does not expose ISO 7816.";
            return;
          }
          var opened = await iso.OpenConnectionAsync(token);
          ShowResult(opened);
          if (!opened.IsSuccess) return;
          await using var connection = opened.Value;
          var result = await connection.SendAsync(request.Command!, token);
          ShowResult(result);
          if (result.IsSuccess) DetailsLabel.Text = ProtocolDisplay.Describe(result.Value);
          return;
        }
        if (request.Operation == IosSampleOperation.MakeReadOnly) {
          var lockView = tag.GetProtocol<INfcNdefReadOnlyTag>();
          if (lockView is null) {
            ResultLabel.Text = "The selected tag is not a supported NDEF tag; nothing was locked.";
            return;
          }
          ShowResult(await lockView.MakeReadOnlyAsync(token));
          return;
        }
        var ndef = tag.GetProtocol<INfcNdefTag>();
        if (ndef is null) {
          ResultLabel.Text = "The selected tag has no usable NDEF view; no formatting was attempted.";
          return;
        }
        switch (request.Operation) {
          case IosSampleOperation.QueryStatus:
            var status = await ndef.QueryStatusAsync(token);
            ShowResult(status);
            if (status.IsSuccess) DetailsLabel.Text = NfcDisplay.DescribeStatus(status.Value);
            break;
          case IosSampleOperation.WriteNdef:
            ShowResult(await ndef.WriteAsync(request.Message!, new(true), token));
            break;
          default:
            var read = await ndef.ReadAsync(token);
            ShowResult(read);
            if (read.IsSuccess) DetailsLabel.Text = $"Provenance: {read.Value.Provenance}\n{NfcDisplay.DescribeRecords(read.Value)}";
            break;
        }
      }
      finally { EndScan(); }
    });
  }

  /// <summary>Displays the committed result without erasing uncertain/completed mutation or independent verification effects.</summary>
  /// <param name="result">The exact result returned by the shared operation engine.</param>
  private void ShowResult(NfcResult result) {
    ResultLabel.Text = NfcDisplay.DescribeResult(result);
    ObserveResult(result);
  }
}
