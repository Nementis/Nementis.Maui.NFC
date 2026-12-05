using Android.Nfc;
using Android.Nfc.Tech;
using Nementis.Maui.NFC.AndroidExtensions;
using static Nementis.Maui.NFC.Platforms.Android.AndroidNfcRawConnection;

namespace Nementis.Maui.NFC.Platforms.Android;

/// <summary>Maps each exact Android raw technology to its own verified binding, metadata, timeout and frame API.</summary>
internal static class AndroidRawTechnology {
  /// <summary>Creates a worker-owned exact transport; absence never falls back to another tag technology.</summary>
  /// <param name="tag">The native handle retained from this discovery only.</param>
  /// <param name="technology">The requested raw technology.</param>
  /// <returns>The exact native transport, owned until confirmed close and worker exit.</returns>
  /// <exception cref="NfcConnectionException">The requested technology is absent on the actual tag/device.</exception>
  /// <exception cref="ArgumentOutOfRangeException">The technology is not a defined raw transport.</exception>
  internal static INfcConnectionTransport<IAndroidNfcRawTechnology> Create(Tag tag, AndroidNfcRawTechnology technology) =>
    technology switch {
      AndroidNfcRawTechnology.IsoDep => Create<IsoDep>(tag,
        n => new AndroidIsoDepMetadata(n.MaxTransceiveLength, n.Timeout, n.IsExtendedLengthApduSupported,
          CopyMetadata(n.GetHistoricalBytes()), CopyMetadata(n.GetHiLayerResponse())),
        n => n.MaxTransceiveLength, (n, frame) => n.Transceive(frame), (n, value) => n.Timeout = value, n => n.Timeout),
      AndroidNfcRawTechnology.NfcA => Create<NfcA>(tag,
        n => new AndroidNfcAMetadata(n.MaxTransceiveLength, n.Timeout, CopyMetadata(n.GetAtqa()), n.Sak),
        n => n.MaxTransceiveLength, (n, frame) => n.Transceive(frame), (n, value) => n.Timeout = value, n => n.Timeout),
      AndroidNfcRawTechnology.NfcB => Create<NfcB>(tag,
        n => new AndroidNfcBMetadata(n.MaxTransceiveLength, CopyMetadata(n.GetApplicationData()), CopyMetadata(n.GetProtocolInfo())),
        n => n.MaxTransceiveLength, (n, frame) => n.Transceive(frame)),
      AndroidNfcRawTechnology.NfcF => Create<NfcF>(tag,
        n => new AndroidNfcFMetadata(n.MaxTransceiveLength, n.Timeout, CopyMetadata(n.GetManufacturer()), CopyMetadata(n.GetSystemCode())),
        n => n.MaxTransceiveLength, (n, frame) => n.Transceive(frame), (n, value) => n.Timeout = value, n => n.Timeout),
      AndroidNfcRawTechnology.NfcV => Create<NfcV>(tag,
        n => new AndroidNfcVMetadata(n.MaxTransceiveLength, unchecked((byte)n.DsfId), unchecked((byte)n.ResponseFlags)),
        n => n.MaxTransceiveLength, (n, frame) => n.Transceive(frame)),
      AndroidNfcRawTechnology.MifareClassic => new AndroidMifareClassicTechnology(tag),
      AndroidNfcRawTechnology.MifareUltralight => new AndroidMifareUltralightTechnology(tag),
      _ => throw new ArgumentOutOfRangeException(nameof(technology))
    };

  /// <summary>Shares verified exact lookup and native ownership with the existing advanced connection path.</summary>
  /// <typeparam name="T">The exact native binding type.</typeparam>
  /// <param name="tag">This discovery's retained native handle.</param>
  /// <param name="metadata">The technology-specific metadata reader.</param>
  /// <param name="maximum">The native command-size getter.</param>
  /// <param name="transceive">The exact native raw frame call.</param>
  /// <param name="setTimeout">The actual native timeout setter, or null if none exists.</param>
  /// <param name="getTimeout">The actual native timeout getter, or null if none exists.</param>
  /// <returns>An exclusive raw boundary that owns the exact native transport.</returns>
  private static Transport<T> Create<T>(Tag tag,
    Func<T, AndroidNfcRawMetadata> metadata, Func<T, int> maximum, Func<T, byte[], byte[]?> transceive,
    Action<T, int>? setTimeout = null, Func<T, int>? getTimeout = null)
    where T : Java.Lang.Object, ITagTechnology =>
    new Transport<T>(AndroidConnectionTransport<T>.Create(tag), metadata, maximum, transceive, setTimeout, getTimeout);

  /// <summary>Retains the native object only inside worker callbacks and the independent close boundary.</summary>
  /// <typeparam name="T">The exact native technology; never substituted by an interface or first-tech guess.</typeparam>
  /// <param name="transport">The worker-owned native connection.</param>
  /// <param name="metadata">The technology-specific metadata reader.</param>
  /// <param name="maximum">The native command-size getter.</param>
  /// <param name="transceive">The exact native raw exchange.</param>
  /// <param name="setTimeout">The optional verified native timeout setter.</param>
  /// <param name="getTimeout">The optional verified native timeout getter.</param>
  internal class Transport<T>(INfcConnectionTransport<T> transport, Func<T, AndroidNfcRawMetadata> metadata,
    Func<T, int> maximum, Func<T, byte[], byte[]?> transceive, Action<T, int>? setTimeout, Func<T, int>? getTimeout)
    : INfcConnectionTransport<IAndroidNfcRawTechnology>, IAndroidNfcRawTechnology
    where T : Java.Lang.Object, ITagTechnology {
    /// <summary>Gets the exact retained binding for typed worker calls, never a second connection.</summary>
    protected T NativeTechnology => transport.Native;
    /// <inheritdoc />
    public IAndroidNfcRawTechnology Native => this;
    /// <inheritdoc />
    public int MaxTransceiveLength => maximum(transport.Native);
    /// <inheritdoc />
    public void Connect() => transport.Connect();
    /// <inheritdoc />
    public void Close() => transport.Close();
    /// <inheritdoc />
    public void Dispose() {
      Dispose(true);
      GC.SuppressFinalize(this);
    }
    /// <summary>Releases the owned native transport only after native close and worker exit are both confirmed.</summary>
    /// <param name="disposing">True when called from <see cref="Dispose()"/>; this type has no finalizer.</param>
    protected virtual void Dispose(bool disposing) {
      if (disposing) transport.Dispose();
    }
    /// <inheritdoc />
    public AndroidNfcRawMetadata QueryMetadata() => metadata(transport.Native);
    /// <inheritdoc />
    public byte[]? Transceive(byte[] command) => transceive(transport.Native, command);
    /// <inheritdoc />
    public int? SetTimeout(int milliseconds) {
      if (setTimeout is null || getTimeout is null) return null;
      try { setTimeout(transport.Native, milliseconds); }
      catch (Java.Lang.IllegalArgumentException error) {
        throw new NfcConnectionException(new(NfcErrorCode.Configuration, "android.raw.timeout.rejected",
          error.GetType().FullName));
      }
      return getTimeout(transport.Native);
    }
  }
}
