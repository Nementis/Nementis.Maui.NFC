using System.Collections.Immutable;

namespace Nementis.Maui.NFC.AndroidExtensions;

/// <summary>Identifies the explicitly selected Classic authentication key slot; no credentials are supplied by the library.</summary>
public enum AndroidMifareKeyType {
  /// <summary>Authenticates using the sector's key A.</summary>
  A,
  /// <summary>Authenticates using the sector's key B.</summary>
  B
}

/// <summary>Preserves native Classic type and geometry without inferring authentication or access permissions.</summary>
/// <param name="NativeType">Android's type: -1 unknown-compatible, 0 Classic, 1 Plus, 2 Pro; future values are preserved.</param>
/// <param name="SizeBytes">The native memory size, including manufacturer and sector-trailer blocks.</param>
/// <param name="SectorCount">The actual native sector count.</param>
/// <param name="BlockCount">The actual native block count; each Classic block contains sixteen bytes.</param>
/// <param name="MaxTransceiveLength">The native raw request limit.</param>
/// <param name="NativeTimeoutMilliseconds">The current native timeout in milliseconds.</param>
public sealed record AndroidMifareClassicMetadata(int NativeType, int SizeBytes, int SectorCount, int BlockCount,
  int MaxTransceiveLength, int? NativeTimeoutMilliseconds)
  : AndroidMifareRawMetadata(AndroidNfcRawTechnology.MifareClassic, MaxTransceiveLength, NativeTimeoutMilliseconds);

/// <summary>Preserves the native Ultralight type hint without manufacturing tag capacity or writable/lock ranges.</summary>
/// <param name="NativeType">Android's hint: -1 unknown-compatible, 1 Ultralight, 2 Ultralight C; future values are preserved.</param>
/// <param name="MaxTransceiveLength">The native raw request limit.</param>
/// <param name="NativeTimeoutMilliseconds">The current native timeout in milliseconds.</param>
public sealed record AndroidMifareUltralightMetadata(int NativeType, int MaxTransceiveLength, int? NativeTimeoutMilliseconds)
  : AndroidMifareRawMetadata(AndroidNfcRawTechnology.MifareUltralight, MaxTransceiveLength, NativeTimeoutMilliseconds);

/// <summary>Copies metadata-only NFC Barcode discovery data without opening a connection or inventing write operations.</summary>
public sealed class AndroidNfcBarcodeMetadata {
  /// <summary>Gets the native barcode type: -1 unknown, 1 Kovio; future values are preserved.</summary>
  public int NativeType { get; }
  /// <summary>Gets copied native barcode bytes, including native framing/CRC, or null when absent.</summary>
  public ImmutableArray<byte>? Barcode { get; }

  /// <summary>Copies a native barcode snapshot; its existence does not establish current RF presence.</summary>
  /// <param name="nativeType">The unchanged native type value.</param>
  /// <param name="barcode">The native discovery bytes, or null for absence; mutable source memory is never retained.</param>
  public AndroidNfcBarcodeMetadata(int nativeType, byte[]? barcode) {
    NativeType = nativeType;
    Barcode = barcode?.ToImmutableArray();
  }
}

/// <summary>Owns a retained optional Android Classic connection for explicitly authenticated sequential commands.</summary>
/// <remarks>
///   Inherits raw exchanges, native timeouts, correlation, cancellation and deterministic release.
///   Key permissions and value-block format remain tag/application responsibilities. No command, authentication,
///   transfer or verification is inserted automatically. Do not log keys or use production credentials in samples.
/// </remarks>
public interface IAndroidMifareClassicConnection : IAndroidNfcRawConnection {
  /// <summary>Queries native Classic geometry and type without an RF read or authentication.</summary>
  /// <param name="timeout">An optional positive software deadline, independent of native timeout.</param>
  /// <param name="cancellationToken">Cancels through independent close.</param>
  /// <returns>Copied native metadata or a typed lifetime, cancellation, busy or native failure.</returns>
  /// <exception cref="ObjectDisposedException">The connection or owner was disposed.</exception>
  /// <exception cref="ArgumentOutOfRangeException">The deadline is invalid.</exception>
  Task<NfcResult<AndroidMifareClassicMetadata>> QueryClassicMetadataAsync(
    TimeSpan? timeout = null, CancellationToken cancellationToken = default);

  /// <summary>Uses the native mapping for a valid block, including Classic 4K's larger final sectors.</summary>
  /// <param name="blockIndex">The zero-based block index, less than the native block count.</param>
  /// <param name="timeout">The optional software deadline.</param>
  /// <param name="cancellationToken">Cancels through independent close.</param>
  /// <returns>The native containing sector, or a typed operation failure.</returns>
  /// <exception cref="ArgumentOutOfRangeException">The block index or deadline
  ///   is invalid; native upper bounds are checked on the worker.</exception>
  /// <exception cref="ObjectDisposedException">The connection or owner was disposed.</exception>
  Task<NfcResult<int>> BlockToSectorAsync(int blockIndex, TimeSpan? timeout = null, CancellationToken cancellationToken = default);

  /// <summary>Uses the native mapping for the first block of a valid sector.</summary>
  /// <param name="sectorIndex">The zero-based sector index, less than the native sector count.</param>
  /// <param name="timeout">The optional software deadline.</param>
  /// <param name="cancellationToken">Cancels through independent close.</param>
  /// <returns>The native first-block index, or a typed operation failure.</returns>
  /// <exception cref="ArgumentOutOfRangeException">The sector index or deadline
  ///   is invalid; native upper bounds are checked on the worker.</exception>
  /// <exception cref="ObjectDisposedException">The connection or owner was disposed.</exception>
  Task<NfcResult<int>> SectorToBlockAsync(int sectorIndex, TimeSpan? timeout = null, CancellationToken cancellationToken = default);

  /// <summary>Queries the native block count of one valid sector rather than assuming every sector has four blocks.</summary>
  /// <param name="sectorIndex">The zero-based sector index.</param>
  /// <param name="timeout">The optional software deadline.</param>
  /// <param name="cancellationToken">Cancels through independent close.</param>
  /// <returns>The native sector block count, or a typed operation failure.</returns>
  /// <exception cref="ArgumentOutOfRangeException">The sector index or deadline
  ///   is invalid; native upper bounds are checked on the worker.</exception>
  /// <exception cref="ObjectDisposedException">The connection or owner was disposed.</exception>
  Task<NfcResult<int>> GetBlockCountInSectorAsync(int sectorIndex,
    TimeSpan? timeout = null, CancellationToken cancellationToken = default);

  /// <summary>Authenticates once with the selected key slot and retains successful state on this lease.</summary>
  /// <param name="sectorIndex">The zero-based native sector index.</param>
  /// <param name="keyType">Explicitly selects key A or B.</param>
  /// <param name="key">Exactly six credential bytes, copied before scheduling and cleared after native use.</param>
  /// <param name="timeout">The optional software deadline.</param>
  /// <param name="cancellationToken">Cancels through independent close without clearing a buffer still borrowed by native work.</param>
  /// <returns>Success, AuthenticationFailed for native false, or a distinct transport/lifetime failure.</returns>
  /// <exception cref="ArgumentException">The key is not exactly six bytes.</exception>
  /// <exception cref="ArgumentOutOfRangeException">The key slot, sector or deadline
  ///   is invalid; native upper bounds are checked on the worker.</exception>
  /// <exception cref="ObjectDisposedException">The connection or owner was disposed.</exception>
  /// <remarks>A failed native authentication implicitly reconnects and loses
  ///   other sector authentication; this library invalidates the lease.</remarks>
  Task<NfcResult> AuthenticateSectorAsync(int sectorIndex, AndroidMifareKeyType keyType, ReadOnlyMemory<byte> key,
    TimeSpan? timeout = null, CancellationToken cancellationToken = default);

  /// <summary>Reads exactly one sixteen-byte native block without authenticating or replaying automatically.</summary>
  /// <param name="blockIndex">The zero-based native block index.</param>
  /// <param name="timeout">The optional software deadline.</param>
  /// <param name="cancellationToken">Cancels through independent close.</param>
  /// <returns>Copied immutable block bytes, or a typed failure; null/incorrect native lengths are InvalidData.</returns>
  /// <exception cref="ArgumentOutOfRangeException">The block or deadline is
  ///   invalid; native upper bounds are checked on the worker.</exception>
  /// <exception cref="ObjectDisposedException">The connection or owner was disposed.</exception>
  Task<NfcResult<ImmutableArray<byte>>> ReadBlockAsync(int blockIndex,
    TimeSpan? timeout = null, CancellationToken cancellationToken = default);

  /// <summary>Writes exactly one block; manufacturer/trailer permissions and consent belong to the caller.</summary>
  /// <param name="blockIndex">The zero-based native block index.</param>
  /// <param name="data">Exactly sixteen bytes, copied before worker admission.</param>
  /// <param name="timeout">The optional software deadline.</param>
  /// <param name="cancellationToken">Cancels through independent close, preserving uncertain mutation effects.</param>
  /// <returns>The native write disposition or typed failure; no verification or retry is inserted.</returns>
  /// <exception cref="ArgumentException">The data length is not sixteen.</exception>
  /// <exception cref="ArgumentOutOfRangeException">The block or deadline is
  ///   invalid; native upper bounds are checked on the worker.</exception>
  /// <exception cref="ObjectDisposedException">The connection or owner was disposed.</exception>
  Task<NfcResult> WriteBlockAsync(int blockIndex, ReadOnlyMemory<byte> data,
    TimeSpan? timeout = null, CancellationToken cancellationToken = default);

  /// <summary>Increments a native value block into the tag's temporary register; does not automatically transfer it.</summary>
  /// <param name="blockIndex">The source value block index.</param>
  /// <param name="value">The nonnegative amount, including zero.</param>
  /// <param name="timeout">The optional software deadline.</param>
  /// <param name="cancellationToken">Cancels through independent close.</param>
  /// <returns>The temporary-state mutation disposition or a typed failure, not a claim of persistent storage.</returns>
  /// <exception cref="ArgumentOutOfRangeException">The block, value or deadline
  ///   is invalid; native upper bounds are checked on the worker.</exception>
  /// <exception cref="ObjectDisposedException">The connection or owner was disposed.</exception>
  Task<NfcResult> IncrementAsync(int blockIndex, int value, TimeSpan? timeout = null, CancellationToken cancellationToken = default);

  /// <summary>Decrements a native value block into the tag's temporary register without an implicit transfer.</summary>
  /// <param name="blockIndex">The source value block index.</param>
  /// <param name="value">The nonnegative amount, including zero.</param>
  /// <param name="timeout">The optional software deadline.</param>
  /// <param name="cancellationToken">Cancels through independent close.</param>
  /// <returns>The temporary-state mutation disposition or a typed failure.</returns>
  /// <exception cref="ArgumentOutOfRangeException">The block, value or deadline
  ///   is invalid; native upper bounds are checked on the worker.</exception>
  /// <exception cref="ObjectDisposedException">The connection or owner was disposed.</exception>
  Task<NfcResult> DecrementAsync(int blockIndex, int value, TimeSpan? timeout = null, CancellationToken cancellationToken = default);

  /// <summary>Copies a native value block into the temporary register without transferring it to persistent storage.</summary>
  /// <param name="blockIndex">The source value block index.</param>
  /// <param name="timeout">The optional software deadline.</param>
  /// <param name="cancellationToken">Cancels through independent close.</param>
  /// <returns>The temporary-state mutation disposition or a typed failure.</returns>
  /// <exception cref="ArgumentOutOfRangeException">The block or deadline is
  ///   invalid; native upper bounds are checked on the worker.</exception>
  /// <exception cref="ObjectDisposedException">The connection or owner was disposed.</exception>
  Task<NfcResult> RestoreAsync(int blockIndex, TimeSpan? timeout = null, CancellationToken cancellationToken = default);

  /// <summary>Explicitly copies the native temporary register into the chosen persistent value block.</summary>
  /// <param name="blockIndex">The destination value block index.</param>
  /// <param name="timeout">The optional software deadline.</param>
  /// <param name="cancellationToken">Cancels through independent close, preserving uncertain effects.</param>
  /// <returns>The persistent mutation disposition or typed failure, without retry or verification.</returns>
  /// <exception cref="ArgumentOutOfRangeException">The block or deadline is
  ///   invalid; native upper bounds are checked on the worker.</exception>
  /// <exception cref="ObjectDisposedException">The connection or owner was disposed.</exception>
  Task<NfcResult> TransferAsync(int blockIndex, TimeSpan? timeout = null, CancellationToken cancellationToken = default);
}

/// <summary>Owns an optional Android Ultralight connection with native four-page reads and single-page writes.</summary>
/// <remarks>
///   Inherits raw transport, native timeout and exclusive lifetime semantics. Android's type hint cannot establish
///   exact capacity, authentication, writable ranges or lock/configuration pages; consult the actual tag specification.
/// </remarks>
public interface IAndroidMifareUltralightConnection : IAndroidNfcRawConnection {
  /// <summary>Queries the native type hint without an RF read or invented page count.</summary>
  /// <param name="timeout">The optional positive software deadline.</param>
  /// <param name="cancellationToken">Cancels through independent close.</param>
  /// <returns>The native type/transport metadata or a typed failure.</returns>
  /// <exception cref="ArgumentOutOfRangeException">The deadline is invalid.</exception>
  /// <exception cref="ObjectDisposedException">The connection or owner was disposed.</exception>
  Task<NfcResult<AndroidMifareUltralightMetadata>> QueryUltralightMetadataAsync(
    TimeSpan? timeout = null, CancellationToken cancellationToken = default);

  /// <summary>Performs exactly one native sixteen-byte read, preserving tag-defined four-page wraparound.</summary>
  /// <param name="pageOffset">The native address in 0..255; actual readable ranges remain tag-dependent.</param>
  /// <param name="timeout">The optional software deadline.</param>
  /// <param name="cancellationToken">Cancels through independent close.</param>
  /// <returns>Four pages as immutable bytes in native order, or a typed failure; no single-page emulation is used.</returns>
  /// <exception cref="ArgumentOutOfRangeException">The address or deadline is invalid.</exception>
  /// <exception cref="ObjectDisposedException">The connection or owner was disposed.</exception>
  Task<NfcResult<ImmutableArray<byte>>> ReadPagesAsync(int pageOffset,
    TimeSpan? timeout = null, CancellationToken cancellationToken = default);

  /// <summary>Writes exactly one four-byte native page; never formats, authenticates or verifies automatically.</summary>
  /// <param name="pageOffset">The native address in 0..255; the caller must know its writable/lock/configuration meaning.</param>
  /// <param name="data">Exactly four bytes, copied before worker admission.</param>
  /// <param name="timeout">The optional software deadline.</param>
  /// <param name="cancellationToken">Cancels through independent close and preserves uncertain effects.</param>
  /// <returns>The native write disposition or typed failure, without retry.</returns>
  /// <exception cref="ArgumentException">The data is not exactly four bytes.</exception>
  /// <exception cref="ArgumentOutOfRangeException">The address or deadline is invalid.</exception>
  /// <exception cref="ObjectDisposedException">The connection or owner was disposed.</exception>
  Task<NfcResult> WritePageAsync(int pageOffset, ReadOnlyMemory<byte> data,
    TimeSpan? timeout = null, CancellationToken cancellationToken = default);
}
