using Android.Nfc;
using Android.Nfc.Tech;

namespace Nementis.Maui.NFC.Platforms.Android;

/// <summary>Owns exactly one Android Ndef binding and never substitutes NdefFormatable or another technology.</summary>
/// <param name="native">The native NDEF binding retained for this connection only.</param>
internal sealed class AndroidNdefTechnology(Ndef native)
  : INfcNdefTechnology, INfcConnectionTransport<INfcNdefTechnology> {
  /// <inheritdoc />
  public INfcNdefTechnology Native => this;
  /// <inheritdoc />
  public void Connect() => native.Connect();
  /// <inheritdoc />
  public void Close() => AndroidTagTechnologyRelease.Close(native);
  /// <inheritdoc />
  public void Dispose() => native.Dispose();
  /// <inheritdoc />
  public NfcNdefStatus QueryStatus() => new(NfcNdefSupport.Supported, native.IsWritable, native.MaxSize,
    native.CanMakeReadOnly(), NfcDataProvenance.Cached);
  /// <inheritdoc />
  public NfcNdefMessage? Read() {
    using var message = native.NdefMessage;
    return message is null ? null : AndroidReaderCallback.CopyMessage(message);
  }
  /// <inheritdoc />
  public INfcNdefWriteMessage PrepareWrite(byte[] canonicalMessage) =>
    new WriteMessage(native.WriteNdefMessage, new(canonicalMessage));
  /// <inheritdoc />
  public bool MakeReadOnly() => native.MakeReadOnly();
  /// <inheritdoc />
  /// <remarks>
  ///   After <c>writeNdefMessage</c> on a tag whose NDEF area was empty at discovery, the Android 16 NXP stack answers
  ///   <c>getNdefMessage</c> from the NDEF length cached at discovery (0) without tag I/O; closing and reconnecting the
  ///   <c>Ndef</c> technology does not refresh it (logcat <c>nativeNfcTag_doRead: create empty buffer</c>).
  ///   For NFC Forum Type 2 tags the NDEF TLV is therefore read directly with MIFARE Ultralight READ (0x30) on the same
  ///   discovered tag, without a new discovery or a second write. The raw technology is always closed here; the
  ///   <c>Ndef</c> technology stays closed and the lease's own close remains harmless.
  /// </remarks>
  public bool TryReadAfterWrite(Action throwIfInterrupted, out NfcNdefMessage? message) {
    message = null;
    if (native.Type != Ndef.NfcForumType2 || native.Tag is not { } tag) return false;
    using var raw = MifareUltralight.Get(tag);
    if (raw is null) return false;
    native.Close();
    throwIfInterrupted();
    raw.Connect();
    try {
      var bytes = NfcType2NdefTlv.ReadMessage(page => {
        throwIfInterrupted();
        return raw.ReadPages(page) ?? [];
      }, native.MaxSize + NfcType2NdefTlv.HeaderAllowance);
      if (bytes is not null) {
        var decoded = NfcNdefSerializer.Deserialize(bytes);
        message = decoded.IsSuccess ? decoded.Value
          : throw new NfcConnectionException(new(NfcErrorCode.InvalidData, "ndef.read.invalid"));
      }
    }
    finally {
      AndroidTagTechnologyRelease.Close(raw);
    }
    return true;
  }

  /// <summary>Creates a transport from the exact native discovery on the acquisition worker.</summary>
  /// <param name="tag">The native discovery owned by the portable tag handle.</param>
  /// <returns>The NDEF-only transport, without connecting or formatting a tag.</returns>
  /// <exception cref="NfcConnectionException">Android does not expose NDEF on this tag.</exception>
  internal static INfcConnectionTransport<INfcNdefTechnology> Create(Tag tag) =>
    Ndef.Get(tag) is { } ndef ? new AndroidNdefTechnology(ndef)
      : throw new NfcConnectionException(new(NfcErrorCode.Unsupported, "android.ndef.unsupported"));

  /// <summary>Retains one native message through native capacity preflight and transmission.</summary>
  /// <param name="write">The synchronous native write boundary using the already-owned technology.</param>
  /// <param name="message">The complete native message, including all record fields.</param>
  internal sealed class WriteMessage(Action<NdefMessage> write, NdefMessage message) : INfcNdefWriteMessage {
    /// <inheritdoc />
    public int Length => message.ByteArrayLength;
    /// <inheritdoc />
    public void Write() => write(message);
    /// <inheritdoc />
    public void Dispose() => message.Dispose();
  }
}
