using Android.Nfc.Tech;
using Nementis.Maui.NFC.AndroidExtensions;

namespace Nementis.Maui.NFC.Tests.Consumers;

/// <summary>
///   Demonstrates authenticated sequential Android commands on one exclusive native connection.
///   The host supplies credentials; no production keys or assumptions about universal MIFARE support are embedded.
/// </summary>
public static class AndroidConnectionWorkflow {
  /// <summary>
  ///   Acquires a MIFARE Classic lease, authenticates one sector using key A and reads its first block on the same connection.
  ///   The lease is asynchronously disposed on every exit path, retaining authentication between commands.
  /// </summary>
  /// <param name="tag">The Android tag view whose discovered lifetime owns the requested connection.</param>
  /// <param name="sector">The nonnegative sector index to authenticate; native tag-specific limits still apply.</param>
  /// <param name="key">The host-supplied, non-null six-byte key A; it is neither guessed nor logged.</param>
  /// <param name="cancellationToken">Cancels acquisition or either native operation using the connection's cancellation mechanism.</param>
  /// <returns>The first block's bytes, or a typed acquisition, authentication or native-operation failure.</returns>
  /// <exception cref="ArgumentNullException">The <paramref name="key"/> is null.</exception>
  /// <exception cref="ArgumentException">The supplied key does not contain exactly six bytes.</exception>
  /// <exception cref="ArgumentOutOfRangeException">The <paramref name="sector"/> is negative.</exception>
  /// <exception cref="InvalidOperationException">The native block read returns no data.</exception>
  /// <exception cref="IOException">Asynchronous connection disposal cannot confirm resource release.</exception>
  /// <remarks>This compile-only example does not establish device support or execute during contract verification.</remarks>
  public static async Task<NfcResult<byte[]>> AuthenticateAndReadAsync(
    IAndroidNfcTag tag, int sector, byte[] key, CancellationToken cancellationToken) {
    ArgumentNullException.ThrowIfNull(key);
    if (key.Length != 6) {
      throw new ArgumentException("A MIFARE Classic key must be six bytes.", nameof(key));
    }
    ArgumentOutOfRangeException.ThrowIfNegative(sector);
    var open = await tag.OpenConnectionAsync<MifareClassic>(cancellationToken: cancellationToken);
    if (!open.IsSuccess) {
      var openError = open.Error ?? throw new InvalidOperationException(
        "A failed connection result must contain an error.");
      return NfcResult<byte[]>.Failure(open.Context, openError, open.Effects);
    }
    await using var connection = open.Value;
    var authentication = await connection.ExecuteNativeAsync(
      native => native.AuthenticateSectorWithKeyA(sector, key), cancellationToken: cancellationToken);
    if (!authentication.IsSuccess) {
      var authenticationError = authentication.Error ?? throw new InvalidOperationException(
        "A failed authentication result must contain an error.");
      return NfcResult<byte[]>.Failure(authentication.Context, authenticationError, authentication.Effects);
    }
    if (!authentication.Value) {
      return NfcResult<byte[]>.Failure(authentication.Context,
        new(NfcErrorCode.AuthenticationFailed, "mifare.authentication.failed"));
    }
    // Same lease retains authentication between commands.
    return await connection.ExecuteNativeAsync(
      native => native.ReadBlock(native.SectorToBlock(sector))
        ?? throw new InvalidOperationException("The native read returned no block."),
      cancellationToken: cancellationToken);
  }
}
