using Android.Nfc;
using Android.Nfc.Tech;
using Nementis.Maui.NFC.AndroidExtensions;

namespace Nementis.Maui.NFC.Platforms.Android;

/// <summary>Maps every Classic typed and raw call to the same exact native Android binding.</summary>
/// <param name="tag">This discovery's retained native handle, never looked up again by identifier.</param>
internal sealed class AndroidMifareClassicTechnology(Tag tag)
  : AndroidRawTechnology.Transport<MifareClassic>(AndroidConnectionTransport<MifareClassic>.Create(tag),
    native => new AndroidMifareClassicMetadata((int)native.Type, native.Size, native.SectorCount, native.BlockCount,
      native.MaxTransceiveLength, native.Timeout),
    native => native.MaxTransceiveLength, (native, bytes) => native.Transceive(bytes),
    (native, milliseconds) => native.Timeout = milliseconds, native => native.Timeout),
    IAndroidMifareClassicTechnology {
  /// <inheritdoc />
  public int BlockToSector(int block) => NativeTechnology.BlockToSector(block);
  /// <inheritdoc />
  public int SectorToBlock(int sector) => NativeTechnology.SectorToBlock(sector);
  /// <inheritdoc />
  public int GetBlockCountInSector(int sector) => NativeTechnology.GetBlockCountInSector(sector);
  /// <inheritdoc />
  public bool Authenticate(int sector, AndroidMifareKeyType keyType, byte[] key) => keyType switch {
    AndroidMifareKeyType.A => NativeTechnology.AuthenticateSectorWithKeyA(sector, key),
    AndroidMifareKeyType.B => NativeTechnology.AuthenticateSectorWithKeyB(sector, key),
    _ => throw new ArgumentOutOfRangeException(nameof(keyType))
  };
  /// <inheritdoc />
  public byte[]? ReadBlock(int block) => NativeTechnology.ReadBlock(block);
  /// <inheritdoc />
  public void WriteBlock(int block, byte[] data) => NativeTechnology.WriteBlock(block, data);
  /// <inheritdoc />
  public void Increment(int block, int value) => NativeTechnology.Increment(block, value);
  /// <inheritdoc />
  public void Decrement(int block, int value) => NativeTechnology.Decrement(block, value);
  /// <inheritdoc />
  public void Restore(int block) => NativeTechnology.Restore(block);
  /// <inheritdoc />
  public void Transfer(int block) => NativeTechnology.Transfer(block);
}

/// <summary>Maps native Ultralight type and page calls without changing four-page wraparound or guessing capacity.</summary>
/// <param name="tag">This discovery's retained native handle.</param>
internal sealed class AndroidMifareUltralightTechnology(Tag tag)
  : AndroidRawTechnology.Transport<MifareUltralight>(AndroidConnectionTransport<MifareUltralight>.Create(tag),
    native => new AndroidMifareUltralightMetadata((int)native.Type, native.MaxTransceiveLength, native.Timeout),
    native => native.MaxTransceiveLength, (native, bytes) => native.Transceive(bytes),
    (native, milliseconds) => native.Timeout = milliseconds, native => native.Timeout),
    IAndroidMifareUltralightTechnology {
  /// <inheritdoc />
  public byte[]? ReadPages(int page) => NativeTechnology.ReadPages(page);
  /// <inheritdoc />
  public void WritePage(int page, byte[] data) => NativeTechnology.WritePage(page, data);
}
