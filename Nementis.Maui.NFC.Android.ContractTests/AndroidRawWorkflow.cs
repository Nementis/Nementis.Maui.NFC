using Nementis.Maui.NFC.AndroidExtensions;

namespace Nementis.Maui.NFC.Tests.Consumers;

/// <summary>Compile-checks an independent raw consumer without using sample code or advertising portable APDU support.</summary>
public static class AndroidRawWorkflow {
  /// <summary>Queries exact ISO-DEP metadata and exchanges one caller-supplied frame under a retained exclusive lease.</summary>
  /// <param name="tag">The active Android discovery lifetime.</param>
  /// <param name="command">A complete, tag-appropriate native ISO-DEP command supplied by the application.</param>
  /// <param name="cancellationToken">Cancels acquisition or native work through independent close.</param>
  /// <returns>The complete response as hexadecimal, or a stable typed failure reason.</returns>
  /// <exception cref="InvalidOperationException">The provider returned metadata for a different technology.</exception>
  public static async Task<string> ExchangeAsync(IAndroidNfcTag tag, ReadOnlyMemory<byte> command,
    CancellationToken cancellationToken) {
    var opened = await tag.OpenRawConnectionAsync(AndroidNfcRawTechnology.IsoDep, cancellationToken: cancellationToken);
    if (!opened.IsSuccess) return opened.Error!.ReasonCode;
    await using var connection = opened.Value;
    var metadata = await connection.QueryMetadataAsync(cancellationToken: cancellationToken);
    if (!metadata.IsSuccess) return metadata.Error!.ReasonCode;
    if (metadata.Value is not AndroidIsoDepMetadata) throw new InvalidOperationException("Incorrect native technology.");
    var result = await connection.TransceiveAsync(command, cancellationToken: cancellationToken);
    return result.IsSuccess ? Convert.ToHexString(result.Value.AsSpan()) : result.Error!.ReasonCode;
  }
}
