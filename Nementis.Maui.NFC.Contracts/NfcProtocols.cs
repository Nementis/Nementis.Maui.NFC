using System.Collections.Immutable;

namespace Nementis.Maui.NFC;

/// <summary>Reports a selected protocol command set, not arbitrary raw-frame or universal tag support.</summary>
/// <param name="Support">Whether commands are native or semantically adapted.</param>
/// <param name="Commands">The immutable, stable command names implemented by this view.</param>
/// <param name="MaxCommandBytes">The native maximum complete request size,
///   including framing, or null when the platform cannot report it.</param>
/// <param name="ExtendedLengthApduSupported">Device extended APDU support, or null
///   when unknown or for a different protocol; tag support is separate.</param>
/// <param name="IsExperimental">Whether this command set is explicitly experimental
///   pending platform/device evidence; false is not a device-validation guarantee.</param>
/// <param name="Limitations">Stable host-localizable configuration and command restriction codes.</param>
public sealed record NfcProtocolCapabilities(NfcImplementationSupport Support, ImmutableArray<string> Commands,
  int? MaxCommandBytes, bool? ExtendedLengthApduSupported, bool IsExperimental, ImmutableArray<string> Limitations);

/// <summary>Exposes command-specific support and limits on the same discovered tag and exclusive connection gate.</summary>
public interface INfcProtocolView : INfcTagProtocol {
  /// <summary>Queries native limits without transmitting a protocol command; connection acquisition may still be required.</summary>
  /// <param name="cancellationToken">Cancels using the provider's documented interruption mechanism.</param>
  /// <returns>Command support and configuration limits, or a typed lifetime, busy, native or cleanup failure.</returns>
  /// <exception cref="ObjectDisposedException">The managed owner or retained connection was disposed.</exception>
  Task<NfcResult<NfcProtocolCapabilities>> QueryCapabilitiesAsync(CancellationToken cancellationToken = default);
}

/// <summary>Exposes one-shot APDUs and explicitly retained selection/authentication workflows.</summary>
/// <remarks>SendAsync opens and closes one connection. Use OpenConnectionAsync for a sequence; no commands are replayed.</remarks>
public interface INfcIso7816Tag : INfcIso7816Commands {
  /// <summary>Acquires a retained ISO 7816 connection under the same gate as NDEF, other protocols and native access.</summary>
  /// <param name="cancellationToken">Cancels acquisition by the reported native mechanism.</param>
  /// <returns>An owned connection, or a typed unsupported, busy, lifetime, cancellation or cleanup failure.</returns>
  /// <exception cref="ObjectDisposedException">The managed owner was disposed.</exception>
  Task<NfcResult<INfcIso7816Connection>> OpenConnectionAsync(CancellationToken cancellationToken = default);
}

/// <summary>Retains ISO 7816 selection and authentication across explicitly awaited sequential APDUs.</summary>
/// <remarks>
/// Dispose asynchronously to release selection/authentication. Disposal is idempotent, non-cancellable and throws
/// IOException if release cannot be confirmed. Concurrent commands return Busy; cancellation can end this connection.
/// </remarks>
public interface INfcIso7816Connection : INfcIso7816Commands, IAsyncDisposable {
  /// <summary>Gets the opaque exclusive connection identity.</summary>
  Guid Id { get; }
  /// <summary>Gets lease validity, not a guarantee of continued RF presence.</summary>
  bool IsValid { get; }
  /// <summary>Occurs after the connection lifetime ends, on the owning event dispatcher.</summary>
  event EventHandler<NfcInvalidatedEventArgs>? Invalidated;
}

/// <summary>Defines the supported ISO 15693 request options; addressed mode is supplied by the provider.</summary>
[Flags]
public enum NfcIso15693RequestOptions : byte {
  /// <summary>Uses low data rate and a single subcarrier.</summary>
  None = 0,
  /// <summary>Uses high data rate and a single subcarrier.</summary>
  HighDataRate = 2
}

/// <summary>Preserves ISO 15693 response flags, tag error code and uninterpreted response data.</summary>
/// <param name="Flags">The actual response flags, including the protocol-error bit.</param>
/// <param name="ErrorCode">The tag error byte when bit zero is set, otherwise null.</param>
/// <param name="Data">All data following the flags and optional error byte; no CRC is included.</param>
public sealed record NfcIso15693Response(byte Flags, byte? ErrorCode, ImmutableArray<byte> Data);

/// <summary>
/// Exposes experimental, addressed ISO 15693 single-block and manufacturer custom commands.
/// Extended blocks, inventory, selected/broadcast mode, option/EOF handshakes and raw Android frames are not supported.
/// </summary>
public interface INfcIso15693Tag : INfcProtocolView {
  /// <summary>Reads one legacy-addressed block, preserving flags and tag errors without retries.</summary>
  /// <param name="blockNumber">The zero-based one-byte block address.</param>
  /// <param name="flags">Only None or HighDataRate; the provider adds addressed mode and the discovered UID.</param>
  /// <param name="cancellationToken">Cancels acquisition or I/O.</param>
  /// <returns>The exact protocol status and block data, or a typed transport, data or cleanup failure.</returns>
  /// <exception cref="ArgumentOutOfRangeException">Flags contain an unsupported bit.</exception>
  /// <exception cref="ObjectDisposedException">The managed owner was disposed.</exception>
  Task<NfcResult<NfcIso15693Response>> ReadSingleBlockAsync(byte blockNumber,
    NfcIso15693RequestOptions flags = NfcIso15693RequestOptions.HighDataRate, CancellationToken cancellationToken = default);

  /// <summary>Writes one block without an implicit option/EOF handshake, lock, format or retry.</summary>
  /// <param name="blockNumber">The zero-based one-byte block address.</param>
  /// <param name="data">One complete block of 1-32 bytes; actual block size and writable addresses are tag-dependent.</param>
  /// <param name="flags">Only None or HighDataRate; option-bit writes are outside this baseline.</param>
  /// <param name="cancellationToken">Cancels while retaining uncertain mutation effects.</param>
  /// <returns>Protocol status, including a tag rejection as data; a confirmed error-free reply marks mutation completed.</returns>
  /// <exception cref="ArgumentException">Data does not contain 1-32 bytes.</exception>
  /// <exception cref="ArgumentOutOfRangeException">Flags contain an unsupported bit.</exception>
  /// <exception cref="ObjectDisposedException">The managed owner was disposed.</exception>
  Task<NfcResult<NfcIso15693Response>> WriteSingleBlockAsync(byte blockNumber, ReadOnlyMemory<byte> data,
    NfcIso15693RequestOptions flags = NfcIso15693RequestOptions.HighDataRate, CancellationToken cancellationToken = default);

  /// <summary>Sends one manufacturer custom command, not an arbitrary NFC-V frame.</summary>
  /// <param name="commandCode">A manufacturer command in the inclusive range A0-DF.</param>
  /// <param name="manufacturerCode">The nonzero assigned manufacturer code; the provider verifies it against the discovered UID.</param>
  /// <param name="parameters">Command parameters only, excluding flags, command, manufacturer, UID and CRC.</param>
  /// <param name="mayMutate">The application's explicit effect declaration; no semantics are inferred for custom commands.</param>
  /// <param name="flags">Only None or HighDataRate.</param>
  /// <param name="cancellationToken">Cancels while preserving any known effects.</param>
  /// <returns>The complete protocol status and custom data, or a typed failure without replay.</returns>
  /// <exception cref="ArgumentOutOfRangeException">The command, manufacturer or flags are outside the supported range.</exception>
  /// <exception cref="ObjectDisposedException">The managed owner was disposed.</exception>
  Task<NfcResult<NfcIso15693Response>> CustomCommandAsync(byte commandCode, byte manufacturerCode,
    ReadOnlyMemory<byte> parameters, bool mayMutate,
    NfcIso15693RequestOptions flags = NfcIso15693RequestOptions.HighDataRate, CancellationToken cancellationToken = default);
}

/// <summary>Identifies a FeliCa block using access mode zero and an index into the command's service-code list.</summary>
/// <param name="ServiceIndex">A zero-based service-list index in the range 0-15.</param>
/// <param name="BlockNumber">The block address; values above 255 use a three-byte block-list element.</param>
public sealed record NfcFeliCaBlock(byte ServiceIndex, ushort BlockNumber);

/// <summary>Preserves both FeliCa status flags separately from transport success.</summary>
/// <param name="StatusFlag1">The first tag status flag; zero together with StatusFlag2 indicates protocol success.</param>
/// <param name="StatusFlag2">The second tag status flag, including the tag's error detail.</param>
/// <param name="Data">Read blocks concatenated in requested order, sixteen bytes each; empty on write or tag error.</param>
public sealed record NfcFeliCaResponse(byte StatusFlag1, byte StatusFlag2, ImmutableArray<byte> Data);

/// <summary>
/// Exposes experimental FeliCa read/write without encryption, not arbitrary NFC-F frames or authenticated services.
/// The provider adds/verifies IDm and native length framing; service codes and block numbers are little-endian.
/// </summary>
public interface INfcFeliCaTag : INfcProtocolView {
  /// <summary>Reads 1-15 blocks once with access mode zero and no encryption.</summary>
  /// <param name="serviceCodes">An initialized immutable list of 1-16 semantic service codes, not pre-encoded byte arrays.</param>
  /// <param name="blocks">An initialized list of 1-15 non-null descriptors referencing the service-code list.</param>
  /// <param name="cancellationToken">Cancels acquisition or native I/O.</param>
  /// <returns>Both status flags and ordered block data, or a typed framing, capacity, native or cleanup failure.</returns>
  /// <exception cref="ArgumentException">A list or descriptor is invalid.</exception>
  /// <exception cref="ObjectDisposedException">The managed owner was disposed.</exception>
  Task<NfcResult<NfcFeliCaResponse>> ReadWithoutEncryptionAsync(ImmutableArray<ushort> serviceCodes,
    ImmutableArray<NfcFeliCaBlock> blocks, CancellationToken cancellationToken = default);

  /// <summary>Writes supplied sixteen-byte blocks once without encryption, batching, format or retry.</summary>
  /// <param name="serviceCodes">An initialized immutable list of 1-16 semantic service codes.</param>
  /// <param name="blocks">An initialized list of 1-15 non-null descriptors;
  ///   complete frames must also fit 255 bytes and native limits.</param>
  /// <param name="data">Exactly sixteen bytes for each block, concatenated in descriptor order.</param>
  /// <param name="cancellationToken">Cancels while retaining uncertain write effects.</param>
  /// <returns>Both tag status flags; tag rejection is not a transport failure or confirmed completed mutation.</returns>
  /// <exception cref="ArgumentException">A list, descriptor or data length is invalid.</exception>
  /// <exception cref="ObjectDisposedException">The managed owner was disposed.</exception>
  Task<NfcResult<NfcFeliCaResponse>> WriteWithoutEncryptionAsync(ImmutableArray<ushort> serviceCodes,
    ImmutableArray<NfcFeliCaBlock> blocks, ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default);
}

/// <summary>
/// Exposes the experimental Ultralight-family page baseline, not Classic sectors, DESFire APDUs, keys or authentication.
/// Native family support and memory layout remain tag-dependent. Writes to lock/configuration pages can be irreversible.
/// </summary>
public interface INfcMifareUltralightTag : INfcProtocolView {
  /// <summary>Reads exactly four four-byte pages, preserving native order and tag-defined wraparound.</summary>
  /// <param name="startPage">The one-byte page address; not a guarantee that all addresses exist on this tag.</param>
  /// <param name="cancellationToken">Cancels acquisition or native I/O.</param>
  /// <returns>Exactly sixteen copied bytes, or a typed unsupported, native, malformed-data or cleanup failure.</returns>
  /// <exception cref="ObjectDisposedException">The managed owner was disposed.</exception>
  Task<NfcResult<ImmutableArray<byte>>> ReadFourPagesAsync(byte startPage, CancellationToken cancellationToken = default);

  /// <summary>Writes one four-byte page without authentication, guessing keys, locking, formatting or replay.</summary>
  /// <param name="page">The one-byte page address; the application must know the tag's writable memory map.</param>
  /// <param name="data">Exactly four bytes, copied before operation admission.</param>
  /// <param name="cancellationToken">Cancels while preserving known or uncertain effects.</param>
  /// <returns>The write outcome, with mutation and cleanup effects independent of transport success.</returns>
  /// <exception cref="ArgumentException">The data length is not four.</exception>
  /// <exception cref="ObjectDisposedException">The managed owner was disposed.</exception>
  Task<NfcResult> WritePageAsync(byte page, ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default);
}
