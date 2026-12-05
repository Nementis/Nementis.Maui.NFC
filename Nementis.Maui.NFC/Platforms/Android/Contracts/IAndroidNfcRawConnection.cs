using System.Collections.Immutable;

namespace Nementis.Maui.NFC.AndroidExtensions;

/// <summary>Identifies an exact Android raw transport, not a polling family or a portable protocol.</summary>
public enum AndroidNfcRawTechnology {
  /// <summary>ISO-DEP transport; APDU construction and status interpretation remain the caller's responsibility.</summary>
  IsoDep,
  /// <summary>Native NFC-A frames, not ISO-DEP exchanges.</summary>
  NfcA,
  /// <summary>Native NFC-B frames; Android exposes no configurable native timeout.</summary>
  NfcB,
  /// <summary>Native NFC-F frames, not a portable FeliCa command adapter.</summary>
  NfcF,
  /// <summary>Native NFC-V frames, not a portable ISO 15693 command adapter.</summary>
  NfcV,
  /// <summary>Optional MIFARE Classic raw transport, requiring compatible device hardware and tag support.</summary>
  MifareClassic,
  /// <summary>Optional MIFARE Ultralight raw transport, without automatic authentication or page operations.</summary>
  MifareUltralight
}

/// <summary>Describes native transport limits without implying current RF presence.</summary>
/// <param name="Technology">The exact native technology whose metadata was queried.</param>
/// <param name="MaxTransceiveLength">The native maximum request length in bytes, without library fragmentation.</param>
/// <param name="NativeTimeoutMilliseconds">The native timeout, or null when Android exposes no timeout property.</param>
public abstract record AndroidNfcRawMetadata(
  AndroidNfcRawTechnology Technology, int MaxTransceiveLength, int? NativeTimeoutMilliseconds);

/// <summary>Preserves ISO-DEP activation metadata separately from raw frame responses and APDU semantics.</summary>
/// <param name="MaxTransceiveLength">The native maximum command length.</param>
/// <param name="NativeTimeoutMilliseconds">The current native timeout in milliseconds.</param>
/// <param name="IsExtendedLengthApduSupported">Whether the Android device supports extended-length APDUs; tag support is separate.</param>
/// <param name="HistoricalBytes">Copied NFC-A historical bytes, or null when absent.</param>
/// <param name="HighLayerResponse">Copied NFC-B higher-layer response, or null when absent.</param>
public sealed record AndroidIsoDepMetadata(int MaxTransceiveLength, int? NativeTimeoutMilliseconds,
  bool IsExtendedLengthApduSupported, ImmutableArray<byte>? HistoricalBytes, ImmutableArray<byte>? HighLayerResponse)
  : AndroidNfcRawMetadata(AndroidNfcRawTechnology.IsoDep, MaxTransceiveLength, NativeTimeoutMilliseconds);

/// <summary>Preserves NFC-A activation data without treating it as ISO-DEP metadata.</summary>
/// <param name="MaxTransceiveLength">The native maximum command length.</param>
/// <param name="NativeTimeoutMilliseconds">The current native timeout in milliseconds.</param>
/// <param name="Atqa">The copied ATQA bytes, or null when absent.</param>
/// <param name="Sak">The native SAK value.</param>
public sealed record AndroidNfcAMetadata(int MaxTransceiveLength, int? NativeTimeoutMilliseconds,
  ImmutableArray<byte>? Atqa, short Sak)
  : AndroidNfcRawMetadata(AndroidNfcRawTechnology.NfcA, MaxTransceiveLength, NativeTimeoutMilliseconds);

/// <summary>Preserves NFC-B activation data; no native timeout property is fabricated.</summary>
/// <param name="MaxTransceiveLength">The native maximum command length.</param>
/// <param name="ApplicationData">The copied application data, or null when absent.</param>
/// <param name="ProtocolInfo">The copied protocol information, or null when absent.</param>
public sealed record AndroidNfcBMetadata(int MaxTransceiveLength, ImmutableArray<byte>? ApplicationData,
  ImmutableArray<byte>? ProtocolInfo)
  : AndroidNfcRawMetadata(AndroidNfcRawTechnology.NfcB, MaxTransceiveLength, null);

/// <summary>Preserves NFC-F activation metadata without inventing portable FeliCa operations.</summary>
/// <param name="MaxTransceiveLength">The native maximum command length.</param>
/// <param name="NativeTimeoutMilliseconds">The current native timeout in milliseconds.</param>
/// <param name="Manufacturer">The copied native manufacturer bytes, or null when absent.</param>
/// <param name="SystemCode">The copied native system code, or null when absent.</param>
public sealed record AndroidNfcFMetadata(int MaxTransceiveLength, int? NativeTimeoutMilliseconds,
  ImmutableArray<byte>? Manufacturer, ImmutableArray<byte>? SystemCode)
  : AndroidNfcRawMetadata(AndroidNfcRawTechnology.NfcF, MaxTransceiveLength, NativeTimeoutMilliseconds);

/// <summary>Preserves NFC-V activation flags; no native timeout property is fabricated.</summary>
/// <param name="MaxTransceiveLength">The native maximum command length.</param>
/// <param name="DsfId">The native data-storage-format identifier.</param>
/// <param name="ResponseFlags">The native discovery response flags, not a later command's status.</param>
public sealed record AndroidNfcVMetadata(int MaxTransceiveLength, byte DsfId, byte ResponseFlags)
  : AndroidNfcRawMetadata(AndroidNfcRawTechnology.NfcV, MaxTransceiveLength, null);

/// <summary>Describes optional MIFARE raw transport without exposing typed authentication, block or page commands.</summary>
/// <param name="Technology">MIFARE Classic or Ultralight, according to the exact acquired native binding.</param>
/// <param name="MaxTransceiveLength">The native maximum command length.</param>
/// <param name="NativeTimeoutMilliseconds">The current native timeout in milliseconds.</param>
public record AndroidMifareRawMetadata(AndroidNfcRawTechnology Technology, int MaxTransceiveLength,
  int? NativeTimeoutMilliseconds)
  : AndroidNfcRawMetadata(Technology, MaxTransceiveLength, NativeTimeoutMilliseconds);

/// <summary>Owns one retained raw Android transport under the same gate as NDEF and advanced native access.</summary>
/// <remarks>
///   Commands are never replayed, fragmented, wrapped as APDUs or interpreted as portable protocol commands.
///   Native framing/CRC rules belong to the selected Android technology. Await sequential commands explicitly.
///   Cancellation or a failed command can invalidate the lease; close and reopen explicitly to switch technology.
///   Disposal is idempotent, non-cancellable, and throws IOException when native release cannot be confirmed.
/// </remarks>
public interface IAndroidNfcRawConnection : IAsyncDisposable {
  /// <summary>Gets the opaque identity of this exclusive connection lease.</summary>
  Guid Id { get; }
  /// <summary>Gets the owning scan session identity.</summary>
  Guid SessionId { get; }
  /// <summary>Gets this discovery's lifetime identity, not its native UID.</summary>
  Guid TagId { get; }
  /// <summary>Gets the exact requested raw technology; another technology is never substituted.</summary>
  AndroidNfcRawTechnology Technology { get; }
  /// <summary>Gets lease validity, not guaranteed continued RF presence.</summary>
  bool IsValid { get; }
  /// <summary>Occurs after lifetime invalidation commits, on the owning event dispatcher.</summary>
  event EventHandler<NfcInvalidatedEventArgs>? Invalidated;

  /// <summary>Queries copied, technology-specific native metadata without issuing a protocol command.</summary>
  /// <param name="timeout">An optional positive software deadline, independent of native timeout.</param>
  /// <param name="cancellationToken">Cancels by independent native close.</param>
  /// <returns>Immutable native metadata, or a typed lifetime, busy, cancellation or native failure.</returns>
  /// <exception cref="ObjectDisposedException">The lease or managed owner was disposed.</exception>
  /// <exception cref="ArgumentOutOfRangeException">The deadline is outside the supported positive timer range.</exception>
  Task<NfcResult<AndroidNfcRawMetadata>> QueryMetadataAsync(
    TimeSpan? timeout = null, CancellationToken cancellationToken = default);

  /// <summary>Copies and sends exactly one native frame, preserving all response and protocol status bytes.</summary>
  /// <param name="command">The nonempty native command; native framing rules apply and the maximum length is enforced.</param>
  /// <param name="mayMutate">Whether transmission may change tag state/data;
  ///   defaults to true for conservative interruption reporting.</param>
  /// <param name="timeout">An optional positive software deadline; this does not configure a native timeout.</param>
  /// <param name="cancellationToken">Cancels by independent native close without admitting a conflicting connection.</param>
  /// <returns>The copied complete native response, or a typed failure with known mutation and cleanup effects.</returns>
  /// <exception cref="ArgumentException">The command is empty.</exception>
  /// <exception cref="ArgumentOutOfRangeException">The deadline is outside the supported positive timer range.</exception>
  /// <exception cref="ObjectDisposedException">The lease or managed owner was disposed.</exception>
  Task<NfcResult<ImmutableArray<byte>>> TransceiveAsync(ReadOnlyMemory<byte> command, bool mayMutate = true,
    TimeSpan? timeout = null, CancellationToken cancellationToken = default);

  /// <summary>Configures the selected technology's native timeout, independently of per-operation software deadlines.</summary>
  /// <param name="milliseconds">A strictly positive native timeout in milliseconds.</param>
  /// <param name="timeout">An optional positive software deadline for this request.</param>
  /// <param name="cancellationToken">Cancels the request by independent native close.</param>
  /// <returns>The actual native timeout after configuration, or Unsupported for NFC-B/V, which expose no native setter.</returns>
  /// <exception cref="ArgumentOutOfRangeException">The native timeout or software deadline is not valid.</exception>
  /// <exception cref="ObjectDisposedException">The lease or managed owner was disposed.</exception>
  Task<NfcResult<int>> SetNativeTimeoutAsync(int milliseconds,
    TimeSpan? timeout = null, CancellationToken cancellationToken = default);

  /// <summary>Idempotently releases the native connection; failed cleanup keeps the ownership gate quarantined.</summary>
  /// <param name="cancellationToken">Cancels the close request without certifying release.</param>
  /// <returns>The committed release result, including any cleanup failure.</returns>
  /// <exception cref="ObjectDisposedException">The lease or managed owner was disposed.</exception>
  Task<NfcResult> CloseAsync(CancellationToken cancellationToken = default);
}
