using Android.Nfc;
using Android.Nfc.Tech;

namespace Nementis.Maui.NFC.Platforms.Android;

/// <summary>Owns the exact NdefFormatable binding without substituting Ndef or sending probe mutations.</summary>
/// <param name="native">The owned native formatting technology.</param>
internal sealed class AndroidNdefFormatableTechnology(NdefFormatable native)
  : IAndroidNdefFormatableTechnology, INfcConnectionTransport<IAndroidNdefFormatableTechnology> {
  /// <inheritdoc />
  public IAndroidNdefFormatableTechnology Native => this;
  /// <inheritdoc />
  public void Connect() => native.Connect();
  /// <inheritdoc />
  public void Close() => AndroidTagTechnologyRelease.Close(native);
  /// <inheritdoc />
  public void Dispose() => native.Dispose();
  /// <inheritdoc />
  public INfcNdefWriteMessage PrepareFormat(byte[] canonicalMessage, bool readOnly) =>
    new AndroidNdefTechnology.WriteMessage(readOnly ? native.FormatReadOnly : native.Format, new(canonicalMessage));

  /// <summary>Looks up only NdefFormatable; absent support is an actionable unsupported result.</summary>
  /// <param name="tag">The original native discovery.</param>
  /// <returns>An owned transport, not yet connected.</returns>
  /// <exception cref="NfcConnectionException">The native technology is absent on this tag/controller.</exception>
  internal static INfcConnectionTransport<IAndroidNdefFormatableTechnology> Create(Tag tag) =>
    NdefFormatable.Get(tag) is { } native ? new AndroidNdefFormatableTechnology(native)
      : throw new NfcConnectionException(new(NfcErrorCode.Unsupported, "android.ndef.format.unavailable"));
}
