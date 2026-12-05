using Nementis.Maui.NFC.AndroidExtensions;

namespace Nementis.Maui.NFC.Platforms.Android;

/// <summary>Separates nonmutating native message preparation from explicit format transmission.</summary>
internal interface IAndroidNdefFormatableTechnology {
  /// <summary>Prepares exactly one native formatting request without sending it.</summary>
  /// <param name="canonicalMessage">The complete validated initial message bytes.</param>
  /// <param name="readOnly">True only for the separately requested irreversible format-and-lock operation.</param>
  /// <returns>The owned native message and its single mutation boundary.</returns>
  INfcNdefWriteMessage PrepareFormat(byte[] canonicalMessage, bool readOnly);
}

/// <summary>Runs explicit formatting under the same gate as raw, NDEF and native connections.</summary>
/// <param name="tag">The exact discovered lifetime.</param>
/// <param name="services">The owning session and observation services.</param>
/// <param name="factory">Creates only the native NdefFormatable transport.</param>
/// <param name="mapError">Classifies native failures without hiding programming exceptions.</param>
internal sealed class AndroidNdefFormatableTag(NfcDiscoveredTag tag, NfcTagContext services,
  Func<INfcConnectionTransport<IAndroidNdefFormatableTechnology>> factory, Func<Exception, NfcError?> mapError)
  : IAndroidNdefFormatableTag {
  /// <inheritdoc />
  public Guid TagId => tag.Id;
  /// <inheritdoc />
  public Task<NfcResult> FormatAsync(NfcNdefMessage initialMessage, CancellationToken cancellationToken = default) =>
    FormatCoreAsync(initialMessage, false, cancellationToken);
  /// <inheritdoc />
  public Task<NfcResult> FormatReadOnlyAsync(NfcNdefMessage initialMessage, CancellationToken cancellationToken = default) =>
    FormatCoreAsync(initialMessage, true, cancellationToken);

  /// <summary>Validates before acquisition, then performs one deliberate format without fallback or retry.</summary>
  /// <param name="message">The required initial message, including type and identifier fields.</param>
  /// <param name="readOnly">Whether the host explicitly requested irreversible formatting.</param>
  /// <param name="cancellationToken">Cancels acquisition or independently closes native I/O.</param>
  /// <returns>The observed outcome, retaining uncertain effects and invalidating potentially changed metadata.</returns>
  private Task<NfcResult> FormatCoreAsync(NfcNdefMessage message, bool readOnly, CancellationToken cancellationToken) {
    ArgumentNullException.ThrowIfNull(message);
    services.ThrowIfDisposed();
    var bytes = NfcNdefSerializer.Serialize(message);
    return services.Operations.ExecuteAsync(async (context, token) => {
      var result = await NfcTagOperation.RunAsync(tag, services, factory, mapError, context, (native, progress) => {
        using var prepared = native.PrepareFormat(bytes, readOnly);
        progress.BeginMutation();
        prepared.Write();
        progress.CompleteMutation();
        return true;
      }, token).ConfigureAwait(false);
      if (result.Effects.Mutation != NfcMutationDisposition.NotAttempted)
        NfcTagOperation.EndTag(tag, services, NfcInvalidationReason.Reconfigured);
      return result.IsSuccess ? NfcResult.Success(context, result.Effects)
        : NfcResult.Failure(context, result.Error!, result.Effects);
    }, tag.SessionId, TagId, cancellationToken);
  }
}
