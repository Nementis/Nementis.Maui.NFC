using System.Collections.Immutable;

namespace Nementis.Maui.NFC;

/// <summary>Identifies how NFC data or status was obtained, independently of NDEF support or record count.</summary>
public enum NfcDataProvenance {
  /// <summary>The provider did not perform the inspection needed to obtain the data.</summary>
  NotInspected,
  /// <summary>No data is available in the reported snapshot.</summary>
  NoData,
  /// <summary>The data came from a previously captured native or discovery cache.</summary>
  Cached,
  /// <summary>The data came from an explicit live operation, which may legitimately find no message.</summary>
  Live
}

/// <summary>Describes whether NDEF access is supported without inferring support from message contents.</summary>
public enum NfcNdefSupport {
  /// <summary>The provider cannot determine NDEF support from the available information.</summary>
  Unknown,
  /// <summary>NDEF inspection was deliberately skipped or has not been performed.</summary>
  NotInspected,
  /// <summary>The tag exposes supported NDEF access, even if it currently contains no records.</summary>
  Supported,
  /// <summary>The inspected tag does not expose supported NDEF access.</summary>
  Unsupported
}

/// <summary>Represents the three-bit NDEF type-name-format field without interpreting record payload bytes.</summary>
public enum NfcNdefTypeNameFormat : byte {
  /// <summary>An empty record with no type, identifier or payload.</summary>
  Empty,
  /// <summary>A type defined by an NFC Forum well-known record type definition.</summary>
  WellKnown,
  /// <summary>A type expressed as a MIME media type.</summary>
  Mime,
  /// <summary>A type expressed as an absolute URI.</summary>
  AbsoluteUri,
  /// <summary>A type expressed as an NFC Forum external type name.</summary>
  External,
  /// <summary>An uninterpreted payload without a specified type.</summary>
  Unknown,
  /// <summary>A continuation chunk that retains the preceding chunk's type.</summary>
  Unchanged,
  /// <summary>The reserved type-name-format value, retained for validation rather than treated as supported data.</summary>
  Reserved
}

/// <summary>
///   Stores copied NDEF type, identifier and payload bytes without assuming a text or URI encoding.
///   Wire serialization and type-name-format constraints are enforced by the NDEF codec, not this data carrier.
/// </summary>
public sealed class NfcNdefRecord {
  /// <summary>Gets the record's NDEF type-name-format field.</summary>
  public NfcNdefTypeNameFormat TypeNameFormat { get; }
  /// <summary>Gets the immutable raw type bytes, interpreted according to <see cref="TypeNameFormat"/>.</summary>
  public ImmutableArray<byte> Type { get; }
  /// <summary>Gets the immutable raw record identifier bytes, which may be empty.</summary>
  public ImmutableArray<byte> Identifier { get; }
  /// <summary>Gets the immutable raw payload bytes without automatic text or URI decoding.</summary>
  public ImmutableArray<byte> Payload { get; }

  /// <summary>Initializes a record by copying the supplied type, identifier and payload sequences.</summary>
  /// <param name="typeNameFormat">The raw NDEF type-name-format value to retain for codec validation.</param>
  /// <param name="type">The non-null type-byte sequence; use an empty sequence when no type is present.</param>
  /// <param name="identifier">The identifier-byte sequence, or null to represent an absent identifier.</param>
  /// <param name="payload">The non-null payload-byte sequence, including binary data or an empty payload.</param>
  /// <exception cref="ArgumentNullException">
  ///   The <paramref name="type"/> or <paramref name="payload"/> sequence is null.
  /// </exception>
  public NfcNdefRecord(NfcNdefTypeNameFormat typeNameFormat, IEnumerable<byte> type,
    IEnumerable<byte>? identifier, IEnumerable<byte> payload) {
    ArgumentNullException.ThrowIfNull(type);
    ArgumentNullException.ThrowIfNull(payload);
    TypeNameFormat = typeNameFormat;
    Type = type.ToImmutableArray();
    Identifier = identifier?.ToImmutableArray() ?? ImmutableArray<byte>.Empty;
    Payload = payload.ToImmutableArray();
  }
}

/// <summary>Stores an immutable, ordered collection of NDEF records without serializing or decoding them.</summary>
public sealed class NfcNdefMessage {
  /// <summary>Gets the immutable record sequence in its original message order.</summary>
  public ImmutableArray<NfcNdefRecord> Records { get; }

  /// <summary>Initializes a message by copying the supplied record sequence and rejecting null records.</summary>
  /// <param name="records">The non-null ordered record sequence, which may be empty.</param>
  /// <exception cref="ArgumentNullException">The <paramref name="records"/> sequence is null.</exception>
  /// <exception cref="ArgumentException">The <paramref name="records"/> sequence contains a null record.</exception>
  public NfcNdefMessage(IEnumerable<NfcNdefRecord> records) {
    ArgumentNullException.ThrowIfNull(records);
    Records = records.ToImmutableArray();
    if (Records.Any(record => record is null)) {
      throw new ArgumentException("Records cannot contain null.", nameof(records));
    }
  }
}

/// <summary>Associates an available NDEF message, or its absence, with explicit data provenance.</summary>
/// <param name="Provenance">How the data was obtained; a live read never silently changes to cached provenance.</param>
/// <param name="Message">The immutable NDEF message, or null when no message was obtained.</param>
public sealed record NfcNdefData(NfcDataProvenance Provenance, NfcNdefMessage? Message);

/// <summary>Describes NDEF support and known tag limits independently of the number of stored records.</summary>
/// <param name="Support">Whether NDEF is supported, unsupported, unknown or not inspected.</param>
/// <param name="IsWritable">Whether NDEF writes are supported, or null when writability is unknown.</param>
/// <param name="CapacityBytes">The known maximum serialized NDEF size in bytes, or null when unknown.</param>
/// <param name="CanMakeReadOnly">Whether read-only conversion is available, or null when unknown.</param>
/// <param name="Provenance">Whether the reported status was cached, inspected live or not obtained.</param>
public sealed record NfcNdefStatus(
  NfcNdefSupport Support, bool? IsWritable, int? CapacityBytes, bool? CanMakeReadOnly,
  NfcDataProvenance Provenance);
/// <summary>Specifies optional read-back verification without enabling retries, formatting or tag locking.</summary>
/// <param name="VerifyAfterWrite">Whether to read back and compare after the native write completes; defaults to false.</param>
public sealed record NfcNdefWriteOptions(bool VerifyAfterWrite = false);

/// <summary>
///   Captures immutable discovery data without exposing a durable connection or inferring a manufacturer from a UID.
///   Later live operations do not change this snapshot.
/// </summary>
public sealed class NfcTagSnapshot {
  /// <summary>Gets the copied native tag identifier, or an empty array when no identifier was supplied.</summary>
  public ImmutableArray<byte> Identifier { get; }
  /// <summary>Gets the copied native technology names, retaining unknown names without inventing operations.</summary>
  public ImmutableArray<string> Technologies { get; }
  /// <summary>Gets the immutable set of known portable protocol families exposed by this discovery.</summary>
  public ImmutableHashSet<NfcProtocol> Protocols { get; }
  /// <summary>Gets the NDEF support, writability and capacity information captured for this snapshot.</summary>
  public NfcNdefStatus NdefStatus { get; }
  /// <summary>Gets the discovery-time NDEF data and its provenance, independently of NDEF support.</summary>
  public NfcNdefData NdefData { get; }

  /// <summary>Initializes a discovery snapshot by copying identifier, technology and protocol collections.</summary>
  /// <param name="identifier">The native identifier bytes, or null to represent an absent identifier.</param>
  /// <param name="technologies">The non-null native technology-name sequence, including any unknown names.</param>
  /// <param name="protocols">The non-null sequence of protocol families established by the provider.</param>
  /// <param name="ndefStatus">The non-null NDEF support and status snapshot.</param>
  /// <param name="ndefData">The non-null NDEF data and provenance snapshot; its message may be null.</param>
  /// <exception cref="ArgumentNullException">
  ///   The <paramref name="technologies"/>, <paramref name="protocols"/>,
  ///   <paramref name="ndefStatus"/> or <paramref name="ndefData"/> is null.
  /// </exception>
  public NfcTagSnapshot(IEnumerable<byte>? identifier, IEnumerable<string> technologies,
    IEnumerable<NfcProtocol> protocols, NfcNdefStatus ndefStatus, NfcNdefData ndefData) {
    ArgumentNullException.ThrowIfNull(technologies);
    ArgumentNullException.ThrowIfNull(protocols);
    ArgumentNullException.ThrowIfNull(ndefStatus);
    ArgumentNullException.ThrowIfNull(ndefData);
    Identifier = identifier?.ToImmutableArray() ?? ImmutableArray<byte>.Empty;
    Technologies = technologies.ToImmutableArray();
    Protocols = protocols.ToImmutableHashSet();
    NdefStatus = ndefStatus;
    NdefData = ndefData;
  }
}

/// <summary>
///   Represents one discovered tag lifetime with immutable data and capability-based operation views.
///   Rediscovery creates a new identity even when the native identifier is unchanged.
/// </summary>
public interface INfcTag {
  /// <summary>Gets the opaque identity of this discovery lifetime, not the tag's native UID.</summary>
  Guid Id { get; }
  /// <summary>Gets the identity of the scan session that owns this tag lifetime.</summary>
  Guid SessionId { get; }
  /// <summary>Gets whether the tag handle remains valid; true does not guarantee that the tag is still in radio range.</summary>
  bool IsValid { get; }
  /// <summary>Gets the immutable discovery snapshot, which is not refreshed by later live reads.</summary>
  NfcTagSnapshot Snapshot { get; }
  /// <summary>Gets the tag-specific capability report, including known operation limitations.</summary>
  NfcCapabilitySnapshot Capabilities { get; }
  /// <summary>Occurs when this tag lifetime ends and all associated protocol views become invalid.</summary>
  event EventHandler<NfcInvalidatedEventArgs>? Invalidated;
  /// <summary>
  ///   Obtains a supported operation view sharing this tag's lifetime and connection arbitration.
  ///   Discovery mode and filtering do not hide otherwise supported views.
  /// </summary>
  /// <typeparam name="TProtocol">The portable or platform-specific tag protocol interface to obtain.</typeparam>
  /// <returns>The supported view, or null when the provider cannot expose that view for this tag.</returns>
  TProtocol? GetProtocol<TProtocol>() where TProtocol : class, INfcTagProtocol;
}

/// <summary>Identifies an operation view as belonging to a particular discovered tag lifetime.</summary>
public interface INfcTagProtocol {
  /// <summary>Gets the parent tag lifetime identity used for invalidation and operation correlation.</summary>
  Guid TagId { get; }
}

/// <summary>
///   Exposes explicit NDEF status, live reads and writes on an owned tag lifetime.
///   Operations never fall back to cached data, format or lock the tag, replay commands or emit another discovery.
/// </summary>
public interface INfcNdefTag : INfcTagProtocol {
  /// <summary>
  ///   Queries NDEF support, writability and known limits while reporting the status provenance.
  ///   Android's native metadata getters remain cached even while connected; this is not a guaranteed live RF preflight.
  /// </summary>
  /// <param name="cancellationToken">Cancels the query using a typed cancelled outcome.</param>
  /// <returns>A status result with explicit provenance, or a typed availability, lifetime or I/O failure.</returns>
  /// <exception cref="ObjectDisposedException">The managed protocol view or its owner has been disposed.</exception>
  Task<NfcResult<NfcNdefStatus>> QueryStatusAsync(CancellationToken cancellationToken = default);
  /// <summary>Reads the tag's current NDEF message through live I/O rather than returning its discovery cache.</summary>
  /// <param name="cancellationToken">Cancels the read using the provider's reported cancellation mechanism.</param>
  /// <returns>
  ///   A result with live provenance and the current message, possibly null, or a typed failure without cache fallback.
  /// </returns>
  /// <exception cref="ObjectDisposedException">The managed protocol view or its owner has been disposed.</exception>
  Task<NfcResult<NfcNdefData>> ReadAsync(CancellationToken cancellationToken = default);
  /// <summary>
  ///   Writes the supplied NDEF message and optionally verifies it without automatic formatting, locking or retries.
  ///   Known write effects remain available even if cancellation, verification or cleanup fails.
  /// </summary>
  /// <param name="message">The non-null immutable NDEF message to validate and serialize.</param>
  /// <param name="options">The non-null verification policy for this write.</param>
  /// <param name="cancellationToken">Cancels the request without claiming that an in-flight write had no effect.</param>
  /// <returns>The committed write result with explicit mutation disposition and any verification or cleanup details.</returns>
  /// <exception cref="ArgumentNullException">The <paramref name="message"/> or <paramref name="options"/> is null.</exception>
  /// <exception cref="ArgumentException">
  ///   The message has no records, contains invalid TNF/field combinations or exceeds supported managed field lengths.
  ///   No native write is attempted; use an explicit Empty record rather than an empty list.
  /// </exception>
  /// <exception cref="ObjectDisposedException">The managed protocol view or its owner has been disposed.</exception>
  Task<NfcResult> WriteAsync(
    NfcNdefMessage message, NfcNdefWriteOptions options, CancellationToken cancellationToken = default);
}

/// <summary>
///   Exposes optional, potentially irreversible NDEF read-only conversion as a separately requested capability.
///   The hosting application owns consent; ordinary writes never invoke this operation as a fallback.
/// </summary>
public interface INfcNdefReadOnlyTag : INfcTagProtocol {
  /// <summary>Explicitly requests read-only conversion when supported by the platform, device and tag.</summary>
  /// <param name="cancellationToken">Cancels the request while preserving any known or uncertain irreversible effects.</param>
  /// <returns>A typed outcome whose mutation disposition distinguishes unattempted, completed and uncertain conversion.</returns>
  /// <remarks>
  ///   Unsupported conversion returns an actionable failure without mutation. A false native conversion result is
  ///   not success and may leave unknown effects. Android ends the old tag handle after any attempted conversion;
  ///   remove and rediscover before inspecting its new status. iOS keeps the handle valid inside its system session:
  ///   after success the cached status reports a non-writable tag and this view is no longer provided.
  ///   Cancellation does not undo irreversible locking.
  /// </remarks>
  /// <exception cref="ObjectDisposedException">The managed protocol view or its owner has been disposed.</exception>
  Task<NfcResult> MakeReadOnlyAsync(CancellationToken cancellationToken = default);
}

/// <summary>
///   Exposes portable ISO 7816 APDU exchange rather than a universal raw NFC transport.
///   Application-protocol status bytes remain intact and are not automatically classified as transport failures.
/// </summary>
public interface INfcIso7816Commands : INfcProtocolView {
  /// <summary>Transmits one APDU without automatically replaying 61xx/6Cxx responses or fragmenting commands.</summary>
  /// <param name="command">The non-null structured APDU: initialized data of 0-65535 bytes and optional semantic Le of 1-65536.</param>
  /// <param name="cancellationToken">Cancels the exchange using the provider's supported cancellation mechanism.</param>
  /// <returns>The response data and SW1/SW2 status bytes on transport success, or a typed operation failure.</returns>
  /// <exception cref="ArgumentNullException">The <paramref name="command"/> is null.</exception>
  /// <exception cref="ArgumentException">The command contains invalid field lengths or values.</exception>
  /// <exception cref="ObjectDisposedException">The managed protocol view or its owner has been disposed.</exception>
  /// <remarks>
  /// Short encoding is used through Lc 255 and Le 256; larger lengths require device and tag extended-APDU support.
  /// Null Le omits the field. A potentially mutating command is Completed after a complete native response, not proof
  /// that its status word indicates application success. Missing/malformed responses preserve uncertain effects.
  /// </remarks>
  Task<NfcResult<NfcApduResponse>> SendAsync(
    NfcApduCommand command, CancellationToken cancellationToken = default);
}

/// <summary>Stores an ISO 7816 command's header, immutable data and semantic expected response length.</summary>
/// <param name="Class">The CLA byte identifying the command class and applicable channel or security bits.</param>
/// <param name="Instruction">The INS byte identifying the requested command.</param>
/// <param name="P1">The first instruction-specific parameter byte.</param>
/// <param name="P2">The second instruction-specific parameter byte.</param>
/// <param name="Data">The immutable command data, excluding APDU header and encoded length fields.</param>
/// <param name="ExpectedResponseLength">The semantic expected response length, or null when no response-length field is requested.</param>
/// <param name="MayMutate">Whether the application command may change tag state; defaults to true, without guessing from INS.</param>
public sealed record NfcApduCommand(
  byte Class, byte Instruction, byte P1, byte P2, ImmutableArray<byte> Data, int? ExpectedResponseLength = null,
  bool MayMutate = true);
/// <summary>Preserves APDU response data and both status bytes without interpreting them as transport errors.</summary>
/// <param name="Data">The immutable response data, excluding the final two status bytes.</param>
/// <param name="Sw1">The first ISO 7816 response status byte.</param>
/// <param name="Sw2">The second ISO 7816 response status byte.</param>
public sealed record NfcApduResponse(ImmutableArray<byte> Data, byte Sw1, byte Sw2);
