using System.Collections.Immutable;
using System.Security.Cryptography;
using Nementis.Maui.NFC.AndroidExtensions;

namespace Nementis.Maui.NFC.Platforms.Android;

/// <summary>Defines the exact native Classic methods, retaining the raw transport and connection owner.</summary>
internal interface IAndroidMifareClassicTechnology : IAndroidNfcRawTechnology {
  /// <summary>Maps one validated native block to its containing sector.</summary>
  /// <param name="block">The native block index.</param>
  /// <returns>The containing sector index.</returns>
  int BlockToSector(int block);
  /// <summary>Maps one validated sector to its first block.</summary>
  /// <param name="sector">The native sector index.</param>
  /// <returns>The first block index.</returns>
  int SectorToBlock(int sector);
  /// <summary>Gets the native block count for a validated sector.</summary>
  /// <param name="sector">The native sector index.</param>
  /// <returns>The native block count.</returns>
  int GetBlockCountInSector(int sector);
  /// <summary>Authenticates once with exactly the selected key slot.</summary>
  /// <param name="sector">The validated native sector.</param>
  /// <param name="keyType">The explicit key A/B slot.</param>
  /// <param name="key">The borrowed six-byte credential, cleared after this call returns.</param>
  /// <returns>True for authenticated; false is distinct from a transport exception.</returns>
  bool Authenticate(int sector, AndroidMifareKeyType keyType, byte[] key);
  /// <summary>Reads one native block without inserting authentication.</summary>
  /// <param name="block">The validated native block.</param>
  /// <returns>The native response, including malformed/null data for explicit validation.</returns>
  byte[]? ReadBlock(int block);
  /// <summary>Writes exactly one native block.</summary>
  /// <param name="block">The validated native block.</param>
  /// <param name="data">The owned sixteen-byte payload.</param>
  void WriteBlock(int block, byte[] data);
  /// <summary>Increments into the temporary register without an implicit transfer.</summary>
  /// <param name="block">The validated source value block.</param>
  /// <param name="value">The nonnegative amount.</param>
  void Increment(int block, int value);
  /// <summary>Decrements into the temporary register without an implicit transfer.</summary>
  /// <param name="block">The validated source value block.</param>
  /// <param name="value">The nonnegative amount.</param>
  void Decrement(int block, int value);
  /// <summary>Restores a value block into the temporary register.</summary>
  /// <param name="block">The validated source block.</param>
  void Restore(int block);
  /// <summary>Transfers the temporary register to a persistent value block.</summary>
  /// <param name="block">The validated destination block.</param>
  void Transfer(int block);
}

/// <summary>Defines native Ultralight page calls separately from raw NFC-A framing.</summary>
internal interface IAndroidMifareUltralightTechnology : IAndroidNfcRawTechnology {
  /// <summary>Reads four pages in exactly the native order, including native wraparound.</summary>
  /// <param name="page">The validated native address.</param>
  /// <returns>The native sixteen-byte response, or malformed/null data for explicit validation.</returns>
  byte[]? ReadPages(int page);
  /// <summary>Writes exactly one native four-byte page.</summary>
  /// <param name="page">The validated native address, not a guarantee of writability.</param>
  /// <param name="data">The owned four-byte payload.</param>
  void WritePage(int page, byte[] data);
}

/// <summary>Implements retained typed Classic workflows on the existing raw/native lease.</summary>
/// <param name="lease">The exact Classic transport lease.</param>
/// <param name="services">The owning session's operation and resource services.</param>
internal sealed class AndroidMifareClassicConnection(NfcConnectionLease<IAndroidNfcRawTechnology> lease, NfcTagContext services)
  : AndroidNfcRawConnection(lease, services, AndroidNfcRawTechnology.MifareClassic), IAndroidMifareClassicConnection {
  /// <inheritdoc />
  public Task<NfcResult<AndroidMifareClassicMetadata>> QueryClassicMetadataAsync(
    TimeSpan? timeout = null, CancellationToken cancellationToken = default) =>
    ExecuteTypedAsync((native, _) => Metadata(native), timeout, cancellationToken);

  /// <inheritdoc />
  public Task<NfcResult<int>> BlockToSectorAsync(int blockIndex, TimeSpan? timeout = null, CancellationToken cancellationToken = default) {
    ValidateIndex(blockIndex, timeout);
    return ExecuteTypedAsync((native, _) => Classic(native, blockIndex).BlockToSector(blockIndex), timeout, cancellationToken);
  }

  /// <inheritdoc />
  public Task<NfcResult<int>> SectorToBlockAsync(int sectorIndex, TimeSpan? timeout = null, CancellationToken cancellationToken = default) {
    ValidateIndex(sectorIndex, timeout);
    return ExecuteTypedAsync((native, _) => Classic(native, sectorIndex, sector: true).SectorToBlock(sectorIndex),
      timeout, cancellationToken);
  }

  /// <inheritdoc />
  public Task<NfcResult<int>> GetBlockCountInSectorAsync(int sectorIndex,
    TimeSpan? timeout = null, CancellationToken cancellationToken = default) {
    ValidateIndex(sectorIndex, timeout);
    return ExecuteTypedAsync((native, _) => Classic(native, sectorIndex, sector: true).GetBlockCountInSector(sectorIndex),
      timeout, cancellationToken);
  }

  /// <inheritdoc />
  public Task<NfcResult> AuthenticateSectorAsync(int sectorIndex, AndroidMifareKeyType keyType, ReadOnlyMemory<byte> key,
    TimeSpan? timeout = null, CancellationToken cancellationToken = default) {
    ValidateIndex(sectorIndex, timeout);
    if (!Enum.IsDefined(keyType)) throw new ArgumentOutOfRangeException(nameof(keyType));
    if (key.Length != 6) throw new ArgumentException("A Classic key must contain exactly six bytes.", nameof(key));
    return AuthenticateAsync(sectorIndex, keyType, new AndroidMifareKeyBuffer(key), timeout, cancellationToken);
  }

  /// <summary>Releases an unborrowed credential promptly, but leaves an in-flight native borrow to its worker's finally block.</summary>
  /// <param name="sector">The nonnegative requested sector.</param>
  /// <param name="keyType">The validated key A/B slot.</param>
  /// <param name="key">The scoped copied credential.</param>
  /// <param name="timeout">The optional software deadline.</param>
  /// <param name="token">Cancels by independent close.</param>
  /// <returns>The same committed authentication result returned to completion observers.</returns>
  private async Task<NfcResult> AuthenticateAsync(int sector, AndroidMifareKeyType keyType, AndroidMifareKeyBuffer key,
    TimeSpan? timeout, CancellationToken token) {
    using (key) {
      return await ExecuteCommandAsync((native, progress) => {
        var classic = Classic(native, sector, sector: true);
        progress.ThrowIfInterrupted();
        var credential = key.Take();
        try {
          if (!classic.Authenticate(sector, keyType, credential))
            throw new NfcConnectionException(new(NfcErrorCode.AuthenticationFailed, "android.mifare.authentication.failed"));
        }
        finally { CryptographicOperations.ZeroMemory(credential); }
      }, timeout, token).ConfigureAwait(false);
    }
  }

  /// <inheritdoc />
  public Task<NfcResult<ImmutableArray<byte>>> ReadBlockAsync(int blockIndex,
    TimeSpan? timeout = null, CancellationToken cancellationToken = default) {
    ValidateIndex(blockIndex, timeout);
    return ExecuteTypedAsync((native, progress) => {
      var classic = Classic(native, blockIndex);
      progress.ThrowIfInterrupted();
      return AndroidMifareData.CopyRead(classic.ReadBlock(blockIndex));
    }, timeout, cancellationToken);
  }

  /// <inheritdoc />
  public Task<NfcResult> WriteBlockAsync(int blockIndex, ReadOnlyMemory<byte> data,
    TimeSpan? timeout = null, CancellationToken cancellationToken = default) {
    ValidateIndex(blockIndex, timeout);
    var copy = AndroidMifareData.CopyWrite(data, 16);
    return Mutate(blockIndex, native => native.WriteBlock(blockIndex, copy), timeout, cancellationToken);
  }

  /// <inheritdoc />
  public Task<NfcResult> IncrementAsync(int blockIndex, int value, TimeSpan? timeout = null,
    CancellationToken cancellationToken = default) {
    ValidateIndex(blockIndex, timeout);
    ArgumentOutOfRangeException.ThrowIfNegative(value);
    return Mutate(blockIndex, native => native.Increment(blockIndex, value), timeout, cancellationToken);
  }

  /// <inheritdoc />
  public Task<NfcResult> DecrementAsync(int blockIndex, int value, TimeSpan? timeout = null,
    CancellationToken cancellationToken = default) {
    ValidateIndex(blockIndex, timeout);
    ArgumentOutOfRangeException.ThrowIfNegative(value);
    return Mutate(blockIndex, native => native.Decrement(blockIndex, value), timeout, cancellationToken);
  }

  /// <inheritdoc />
  public Task<NfcResult> RestoreAsync(int blockIndex, TimeSpan? timeout = null, CancellationToken cancellationToken = default) {
    ValidateIndex(blockIndex, timeout);
    return Mutate(blockIndex, native => native.Restore(blockIndex), timeout, cancellationToken);
  }

  /// <inheritdoc />
  public Task<NfcResult> TransferAsync(int blockIndex, TimeSpan? timeout = null, CancellationToken cancellationToken = default) {
    ValidateIndex(blockIndex, timeout);
    return Mutate(blockIndex, native => native.Transfer(blockIndex), timeout, cancellationToken);
  }

  /// <summary>Marks effects around only the actual native value/block mutation, never metadata preflight.</summary>
  /// <param name="block">The nonnegative block to check against native geometry.</param>
  /// <param name="operation">Exactly one native mutating call.</param>
  /// <param name="timeout">The optional software deadline.</param>
  /// <param name="token">Cancels through independent close.</param>
  /// <returns>The native mutation's committed disposition.</returns>
  private Task<NfcResult> Mutate(int block, Action<IAndroidMifareClassicTechnology> operation,
    TimeSpan? timeout, CancellationToken token) =>
    ExecuteCommandAsync((native, progress) => {
      var classic = Classic(native, block);
      progress.BeginMutation();
      operation(classic);
      progress.CompleteMutation();
    }, timeout, token);

  /// <summary>Checks managed lifetime and nonnegative arguments before admitting worker work.</summary>
  /// <param name="index">The requested block or sector.</param>
  /// <param name="timeout">The optional software deadline.</param>
  private void ValidateIndex(int index, TimeSpan? timeout) {
    Validate(timeout);
    ArgumentOutOfRangeException.ThrowIfNegative(index);
  }

  /// <summary>Validates supported native type and geometry without issuing an RF command.</summary>
  /// <param name="native">The retained raw boundary.</param>
  /// <returns>Native Classic metadata with actual tag limits.</returns>
  /// <exception cref="NfcConnectionException">The metadata, type or technology is unsupported or invalid.</exception>
  private static AndroidMifareClassicMetadata Metadata(IAndroidNfcRawTechnology native) {
    if (native is not IAndroidMifareClassicTechnology || native.QueryMetadata() is not AndroidMifareClassicMetadata metadata)
      throw new NfcConnectionException(new(NfcErrorCode.Unsupported, "android.mifare.classic.unsupported"));
    if (metadata.NativeType is < -1 or > 2)
      throw new NfcConnectionException(new(NfcErrorCode.Unsupported, "android.mifare.classic.type.unsupported"));
    if (metadata.SectorCount is <= 0 or > 40 || metadata.BlockCount is <= 0 or > 256
      || metadata.SizeBytes != metadata.BlockCount * 16)
      throw new NfcConnectionException(new(NfcErrorCode.InvalidData, "android.mifare.classic.geometry.invalid"));
    return metadata;
  }

  /// <summary>Validates an index against actual native geometry before obtaining the typed native command surface.</summary>
  /// <param name="native">The retained raw boundary.</param>
  /// <param name="index">The requested block or sector index.</param>
  /// <param name="sector">Whether the index addresses sectors rather than blocks.</param>
  /// <returns>The exact Classic boundary, never another technology.</returns>
  /// <exception cref="ArgumentOutOfRangeException">The requested index is outside the native geometry.</exception>
  private static IAndroidMifareClassicTechnology Classic(IAndroidNfcRawTechnology native, int index, bool sector = false) {
    var metadata = Metadata(native);
    if (index >= (sector ? metadata.SectorCount : metadata.BlockCount))
      throw new ArgumentOutOfRangeException(sector ? "sectorIndex" : "blockIndex");
    return (IAndroidMifareClassicTechnology)native;
  }
}

/// <summary>Implements native multi-page Ultralight reads and explicit single-page writes over the same raw lease.</summary>
/// <param name="lease">The exact Ultralight transport lease.</param>
/// <param name="services">The owning session's operation and resource services.</param>
internal sealed class AndroidMifareUltralightConnection(NfcConnectionLease<IAndroidNfcRawTechnology> lease, NfcTagContext services)
  : AndroidNfcRawConnection(lease, services, AndroidNfcRawTechnology.MifareUltralight), IAndroidMifareUltralightConnection {
  /// <inheritdoc />
  public Task<NfcResult<AndroidMifareUltralightMetadata>> QueryUltralightMetadataAsync(
    TimeSpan? timeout = null, CancellationToken cancellationToken = default) =>
    ExecuteTypedAsync((native, _) => Metadata(native), timeout, cancellationToken);

  /// <inheritdoc />
  public Task<NfcResult<ImmutableArray<byte>>> ReadPagesAsync(int pageOffset,
    TimeSpan? timeout = null, CancellationToken cancellationToken = default) {
    ValidatePage(pageOffset, timeout);
    return ExecuteTypedAsync((native, progress) => {
      Metadata(native);
      progress.ThrowIfInterrupted();
      return AndroidMifareData.CopyRead(((IAndroidMifareUltralightTechnology)native).ReadPages(pageOffset));
    }, timeout, cancellationToken);
  }

  /// <inheritdoc />
  public Task<NfcResult> WritePageAsync(int pageOffset, ReadOnlyMemory<byte> data,
    TimeSpan? timeout = null, CancellationToken cancellationToken = default) {
    ValidatePage(pageOffset, timeout);
    var copy = AndroidMifareData.CopyWrite(data, 4);
    return ExecuteCommandAsync((native, progress) => {
      Metadata(native);
      progress.BeginMutation();
      ((IAndroidMifareUltralightTechnology)native).WritePage(pageOffset, copy);
      progress.CompleteMutation();
    }, timeout, cancellationToken);
  }

  /// <summary>Validates the native eight-bit address, not a guessed physical memory or writable range.</summary>
  /// <param name="page">The requested native address.</param>
  /// <param name="timeout">The optional software deadline.</param>
  private void ValidatePage(int page, TimeSpan? timeout) {
    Validate(timeout);
    if (page is < 0 or > 255) throw new ArgumentOutOfRangeException(nameof(page));
  }

  /// <summary>Checks the exact native family and supported type hints without inferring capacity from the hint.</summary>
  /// <param name="native">The retained raw boundary.</param>
  /// <returns>The native type/transport metadata.</returns>
  /// <exception cref="NfcConnectionException">The native technology/type is unsupported.</exception>
  private static AndroidMifareUltralightMetadata Metadata(IAndroidNfcRawTechnology native) {
    if (native is not IAndroidMifareUltralightTechnology || native.QueryMetadata() is not AndroidMifareUltralightMetadata metadata)
      throw new NfcConnectionException(new(NfcErrorCode.Unsupported, "android.mifare.ultralight.unsupported"));
    if (metadata.NativeType is not (-1 or 1 or 2))
      throw new NfcConnectionException(new(NfcErrorCode.Unsupported, "android.mifare.ultralight.type.unsupported"));
    return metadata;
  }
}

/// <summary>Owns copied credentials until either a native worker claims them or a nonadmitted/cancelled request releases them.</summary>
/// <param name="key">The validated credential copied before scheduling.</param>
internal sealed class AndroidMifareKeyBuffer(ReadOnlyMemory<byte> key) : IDisposable {
  /// <summary>Transfers ownership atomically so cancellation never clears a buffer still borrowed by native work.</summary>
  private byte[]? _bytes = key.ToArray();
  /// <summary>Claims the credential exactly once for a worker, which must clear it in its finally block.</summary>
  /// <returns>The exclusive copied credential.</returns>
  /// <exception cref="NfcConnectionException">Cancellation already released the unborrowed credential.</exception>
  internal byte[] Take() => Interlocked.Exchange(ref _bytes, null)
    ?? throw new NfcConnectionException(new(NfcErrorCode.Cancelled, "android.mifare.authentication.cancelled"));
  /// <summary>Clears only unborrowed credentials; in-flight native credentials remain the worker's cleanup obligation.</summary>
  public void Dispose() {
    if (Interlocked.Exchange(ref _bytes, null) is { } bytes) CryptographicOperations.ZeroMemory(bytes);
  }
}

/// <summary>Centralizes exact native page/block byte lengths without introducing protocol framing or retries.</summary>
internal static class AndroidMifareData {
  /// <summary>Copies an exact native sixteen-byte block or four-page response, rejecting invalid data.</summary>
  /// <param name="response">The native response, including possible null/malformed lengths.</param>
  /// <returns>An immutable copy in unchanged native order.</returns>
  /// <exception cref="NfcConnectionException">The native read did not supply exactly sixteen bytes.</exception>
  internal static ImmutableArray<byte> CopyRead(byte[]? response) =>
    response?.Length == 16 ? response.ToImmutableArray()
      : throw new NfcConnectionException(new(NfcErrorCode.InvalidData, "android.mifare.read.length"));

  /// <summary>Copies one exact caller-supplied write payload before native work can begin.</summary>
  /// <param name="data">The caller's mutable payload.</param>
  /// <param name="length">The required native payload size.</param>
  /// <returns>An owned copy with no added framing or padding.</returns>
  /// <exception cref="ArgumentException">The payload length is not exactly the native block/page size.</exception>
  internal static byte[] CopyWrite(ReadOnlyMemory<byte> data, int length) =>
    data.Length == length ? data.ToArray() : throw new ArgumentException($"Data must contain exactly {length} bytes.", nameof(data));
}
