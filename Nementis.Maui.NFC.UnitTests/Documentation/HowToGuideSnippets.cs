using System.Collections.Immutable;
using Microsoft.Maui.Hosting;
using Nementis.Maui.NFC.Configuration;
using Nementis.Maui.NFC.IosExtensions;

namespace Nementis.Maui.NFC.Tests.Documentation;

// Compiled C# samples of the how-to guides in Documentation/how-to. DocumentationReadabilityTests fails
// when a "#region snippet:" block differs from the guide that quotes it. These methods are compile-only: they are never
// executed.
internal static class HowToGuideSnippets {
  internal static async Task<NfcResult<bool>> WriteWithVerification(INfcService nfc, CancellationToken cancellationToken) {
    #region snippet: write-ndef-with-verification
    var message = new NfcNdefMessage([NfcNdefRtd.CreateTextRecord("Hello NFC", "en")]);

    async Task<NfcResult<bool>> WriteAsync(INfcTag tag, CancellationToken token) {
      if (tag.GetProtocol<INfcNdefTag>() is not { } ndef) {
        return NfcResult<bool>.Failure(NfcOperationContext.Create(tag.SessionId, tag.Id),
          new(NfcErrorCode.Unsupported, "app.ndef.missing"));
      }
      var write = await ndef.WriteAsync(message, new NfcNdefWriteOptions(VerifyAfterWrite: true), token);
      return write.IsSuccess
        ? NfcResult<bool>.Success(write.Context, true, write.Effects)
        : NfcResult<bool>.Failure(write.Context, write.Error!, write.Effects);
    }

    var result = await nfc.ScanOnceAsync(new NfcScanOptions(), WriteAsync, TimeSpan.FromSeconds(30), cancellationToken);
    #endregion
    return result;
  }

  internal static async Task<NfcResult<NfcApduResponse>?> SendOneApdu(INfcTag tag, ImmutableArray<byte> applicationId,
    CancellationToken cancellationToken) {
    #region snippet: iso7816-send-one
    if (tag.GetProtocol<INfcIso7816Tag>() is not { } apdu) {
      return null; // The tag has no ISO 7816 interface.
    }
    var select = new NfcApduCommand(0x00, 0xA4, 0x04, 0x00, [.. applicationId], ExpectedResponseLength: 256);
    var response = await apdu.SendAsync(select, cancellationToken);
    #endregion
    return response;
  }

  internal static async Task<NfcResult<NfcApduResponse>?> SendSequence(INfcIso7816Tag apdu, NfcApduCommand select,
    NfcApduCommand applicationCommand, Action<NfcError> showError, CancellationToken cancellationToken) {
    void ShowError(NfcError error) => showError(error);
    #region snippet: iso7816-sequence
    var opened = await apdu.OpenConnectionAsync(cancellationToken);
    if (!opened.IsSuccess) { ShowError(opened.Error!); return null; }
    await using var connection = opened.Value;
    var selected = await connection.SendAsync(select, cancellationToken);
    if (!selected.IsSuccess) { ShowError(selected.Error!); return null; }
    var answer = await connection.SendAsync(applicationCommand, cancellationToken);
    #endregion
    return answer;
  }

  internal static MauiAppBuilder DeclareIosReaderSessionFormats(MauiAppBuilder builder) =>
  #region snippet: ios-reader-session-formats
    builder.UseNfc(new IosNfcIntegrationOptions { ReaderSessionFormats = ["TAG"] });
  #endregion
}
