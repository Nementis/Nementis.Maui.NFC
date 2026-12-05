using System.Collections.Immutable;
using Nementis.Maui.NFC.AndroidExtensions;

namespace Nementis.Maui.NFC.Tests.Consumers;

/// <summary>Compile-checks independent typed Android consumers without using the sample or default credentials.</summary>
public static class AndroidMifareWorkflow {
  /// <summary>Maps, authenticates and reads twice on one exact Classic connection without losing native state.</summary>
  /// <param name="tag">The current Android discovery lifetime.</param>
  /// <param name="block">The application-selected native block.</param>
  /// <param name="keyType">The application's explicitly selected key slot.</param>
  /// <param name="key">The application's six-byte credential; no key guessing or production default is used.</param>
  /// <param name="token">Cancels acquisition or commands through independent close.</param>
  /// <returns>The final read outcome, or a correlated acquisition/authentication/metadata failure.</returns>
  public static async Task<NfcResult<ImmutableArray<byte>>> ReadClassicAsync(IAndroidNfcTag tag, int block,
    AndroidMifareKeyType keyType, ReadOnlyMemory<byte> key, CancellationToken token) {
    var opened = await tag.OpenMifareClassicConnectionAsync(cancellationToken: token);
    if (!opened.IsSuccess) return NfcResult<ImmutableArray<byte>>.Failure(opened.Context, opened.Error!, opened.Effects);
    await using var connection = opened.Value;
    var metadata = await connection.QueryClassicMetadataAsync(cancellationToken: token);
    if (!metadata.IsSuccess) return NfcResult<ImmutableArray<byte>>.Failure(metadata.Context, metadata.Error!, metadata.Effects);
    var mapped = await connection.BlockToSectorAsync(block, cancellationToken: token);
    if (!mapped.IsSuccess) return NfcResult<ImmutableArray<byte>>.Failure(mapped.Context, mapped.Error!, mapped.Effects);
    var authenticated = await connection.AuthenticateSectorAsync(mapped.Value, keyType, key, cancellationToken: token);
    if (!authenticated.IsSuccess)
      return NfcResult<ImmutableArray<byte>>.Failure(authenticated.Context, authenticated.Error!, authenticated.Effects);
    var first = await connection.ReadBlockAsync(block, cancellationToken: token);
    return first.IsSuccess ? await connection.ReadBlockAsync(block, cancellationToken: token) : first;
  }

  /// <summary>Reads one native four-page response without inferring capacity from the Ultralight type hint.</summary>
  /// <param name="tag">The current Android discovery.</param>
  /// <param name="page">The explicit native starting address.</param>
  /// <param name="token">Cancels acquisition or native I/O.</param>
  /// <returns>The native four-page bytes or correlated failure, without a single-page approximation.</returns>
  public static async Task<NfcResult<ImmutableArray<byte>>> ReadUltralightAsync(IAndroidNfcTag tag, int page, CancellationToken token) {
    var opened = await tag.OpenMifareUltralightConnectionAsync(cancellationToken: token);
    if (!opened.IsSuccess) return NfcResult<ImmutableArray<byte>>.Failure(opened.Context, opened.Error!, opened.Effects);
    await using var connection = opened.Value;
    return await connection.ReadPagesAsync(page, cancellationToken: token);
  }
}
