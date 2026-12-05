using System.Collections.Immutable;
using Nementis.Maui.NFC.AndroidExtensions;

namespace Nementis.Maui.NFC.Platforms.Android;

/// <summary>Selects portable views only from actual exact native technologies, independently of discovery mode or filters.</summary>
internal static class AndroidPortableProtocols {
  /// <summary>Identifies implemented portable protocol feature reports.</summary>
  /// <param name="feature">The feature being inspected.</param>
  /// <returns>True for the four selected portable protocol families.</returns>
  internal static bool IsFeature(NfcFeature feature) =>
    feature is NfcFeature.Iso7816 or NfcFeature.Iso15693 or NfcFeature.FeliCa or NfcFeature.Mifare;

  /// <summary>Reports native/adapted support separately from exact tag availability and experimental evidence.</summary>
  /// <param name="feature">The selected portable feature.</param>
  /// <param name="snapshot">The actual discovery's native technology names.</param>
  /// <returns>A truthful feature report; Classic-only tags do not advertise portable Ultralight.</returns>
  internal static NfcFeatureCapability Capability(NfcFeature feature, NfcTagSnapshot snapshot) {
    var technology = feature switch {
      NfcFeature.Iso7816 => "android.nfc.tech.IsoDep",
      NfcFeature.Iso15693 => "android.nfc.tech.NfcV",
      NfcFeature.FeliCa => "android.nfc.tech.NfcF",
      NfcFeature.Mifare => "android.nfc.tech.MifareUltralight",
      _ => throw new ArgumentOutOfRangeException(nameof(feature))
    };
    var present = snapshot.Technologies.Contains(technology);
    return new(feature, feature is NfcFeature.Iso15693 or NfcFeature.FeliCa
        ? NfcImplementationSupport.Adapted : NfcImplementationSupport.Native,
      present ? NfcAvailability.Ready : NfcAvailability.TagUnsupported,
      !present ? "protocol.technology.absent" : feature switch {
        NfcFeature.Iso7816 => "iso7816.structured.noReplay",
        NfcFeature.Mifare => "mifare.ultralight.only",
        _ => "protocol.experimental"
      },
      NfcCancellationSupport.SoftwareClose);
  }

  /// <summary>Creates only the requested portable view, retaining the production worker and exact native lookup seam.</summary>
  /// <typeparam name="TProtocol">The requested portable view; unrelated interfaces return null.</typeparam>
  /// <param name="tag">The actual discovery lifetime and immutable native technology list.</param>
  /// <param name="services">The shared coordinator's existing services.</param>
  /// <param name="factory">The exact technology factory; called only under reservation on a worker.</param>
  /// <param name="mapError">The native boundary failure classifier.</param>
  /// <returns>The supported view, or null without lookup/I/O when absent or outside this command set.</returns>
  internal static TProtocol? GetProtocol<TProtocol>(NfcDiscoveredTag tag, NfcTagContext services,
    Func<AndroidNfcRawTechnology, INfcConnectionTransport<IAndroidNfcRawTechnology>> factory,
    Func<Exception, NfcError?> mapError) where TProtocol : class, INfcTagProtocol {
    services.ThrowIfDisposed();
    var technologies = tag.Snapshot.Technologies;
    if (typeof(TProtocol) == typeof(INfcIso7816Tag) && technologies.Contains("android.nfc.tech.IsoDep")) {
      return new AndroidIso7816Tag(tag, services, () => factory(AndroidNfcRawTechnology.IsoDep), mapError) as TProtocol;
    }
    if (typeof(TProtocol) == typeof(INfcIso15693Tag) && technologies.Contains("android.nfc.tech.NfcV")) {
      return new AndroidIso15693Tag(tag, services, () => factory(AndroidNfcRawTechnology.NfcV), mapError) as TProtocol;
    }
    if (typeof(TProtocol) == typeof(INfcFeliCaTag) && technologies.Contains("android.nfc.tech.NfcF")) {
      return new AndroidFeliCaTag(tag, services, () => factory(AndroidNfcRawTechnology.NfcF), mapError) as TProtocol;
    }
    if (typeof(TProtocol) == typeof(INfcMifareUltralightTag) && technologies.Contains("android.nfc.tech.MifareUltralight")) {
      return new AndroidPortableUltralightTag(tag, services, () => factory(AndroidNfcRawTechnology.MifareUltralight), mapError)
        as TProtocol;
    }
    return null;
  }
}

/// <summary>Shares existing exact native transports and one-shot lease orchestration without exposing a universal raw API.</summary>
/// <param name="tag">The exact immutable discovery lifetime.</param>
/// <param name="services">The coordinator's existing operation, notification and resource services.</param>
/// <param name="factory">Creates only this protocol's exact native transport on the worker.</param>
/// <param name="mapError">Classifies native failures, leaving programming exceptions observable.</param>
/// <param name="protocol">The semantic protocol whose command set and limits are reported.</param>
internal abstract class AndroidProtocolTag(NfcDiscoveredTag tag, NfcTagContext services,
  Func<INfcConnectionTransport<IAndroidNfcRawTechnology>> factory, Func<Exception, NfcError?> mapError,
  NfcProtocol protocol) : INfcProtocolView {
  /// <inheritdoc />
  public Guid TagId => tag.Id;
  /// <summary>Gets the copied discovery identifier for protocol-specific addressed framing.</summary>
  protected ImmutableArray<byte> Identifier => tag.Snapshot.Identifier;

  /// <inheritdoc />
  public Task<NfcResult<NfcProtocolCapabilities>> QueryCapabilitiesAsync(CancellationToken cancellationToken = default) =>
    ExecuteAsync((native, _) => Capabilities(protocol, native), cancellationToken);

  /// <summary>Runs one command and cleanup under one observed operation with the existing cross-surface resource gate.</summary>
  /// <typeparam name="T">The copied command response.</typeparam>
  /// <param name="operation">The synchronous protocol-specific worker callback.</param>
  /// <param name="token">Cancels acquisition or native I/O by independent close.</param>
  /// <returns>The final result, preserving effects and cleanup failures without a second completion notification.</returns>
  protected Task<NfcResult<T>> ExecuteAsync<T>(Func<IAndroidNfcRawTechnology, NfcOperationProgress, T> operation,
    CancellationToken token) where T : notnull {
    services.ThrowIfDisposed();
    return services.Operations.ExecuteAsync((context, cancellation) =>
      NfcTagOperation.RunAsync(tag, services, factory, mapError, context, operation, cancellation),
      tag.SessionId, TagId, token);
  }

  /// <summary>Executes one no-value command with a single public no-value completion and the same deterministic cleanup.</summary>
  /// <param name="operation">The synchronous native action with precise mutation milestones.</param>
  /// <param name="token">Cancels acquisition or native work.</param>
  /// <returns>The committed no-value result, preserving mutation and cleanup effects.</returns>
  protected Task<NfcResult> ExecuteCommandAsync(Action<IAndroidNfcRawTechnology, NfcOperationProgress> operation,
    CancellationToken token) {
    services.ThrowIfDisposed();
    return services.Operations.ExecuteAsync(async (context, cancellation) => {
      var result = await NfcTagOperation.RunAsync(tag, services, factory, mapError, context, (native, progress) => {
        operation(native, progress);
        return true;
      }, cancellation).ConfigureAwait(false);
      return result.IsSuccess ? NfcResult.Success(context, result.Effects)
        : NfcResult.Failure(context, result.Error!, result.Effects);
    }, tag.SessionId, TagId, token);
  }

  /// <summary>Acquires a retained APDU lease without starting another operation for its facade.</summary>
  /// <param name="cancellationToken">Cancels acquisition through independent native close.</param>
  /// <returns>The owned APDU connection or the existing engine's committed acquisition failure.</returns>
  protected Task<NfcResult<INfcIso7816Connection>> OpenIso7816Async(CancellationToken cancellationToken) {
    services.ThrowIfDisposed();
    return services.Operations.ExecuteAsync<INfcIso7816Connection>(async (context, token) => {
      AndroidIso7816Connection? connection = null;
      var opened = await services.Connections.OpenAsync(factory, mapError, context,
        new(() => tag.LifetimeError ?? services.LifetimeError(),
        (reason, error) => services.NotifyConnection(() => connection?.RaiseInvalidated(reason, error)),
        error => services.LoseTag(tag, error)), null, token).ConfigureAwait(false);
      if (!opened.IsSuccess) return NfcResult<INfcIso7816Connection>.Failure(context, opened.Error!, opened.Effects);
      connection = new(opened.Value, services);
      return NfcResult<INfcIso7816Connection>.Success(context, connection);
    }, tag.SessionId, TagId, cancellationToken);
  }

  /// <summary>Reports exact command sets and native limits; no RF command is issued.</summary>
  /// <param name="protocol">The selected semantic protocol, not the first native tag technology.</param>
  /// <param name="native">The already acquired exact native boundary.</param>
  /// <returns>The command-specific immutable report, including experimental and platform configuration boundaries.</returns>
  internal static NfcProtocolCapabilities Capabilities(NfcProtocol protocol, IAndroidNfcRawTechnology native) =>
    new(protocol is NfcProtocol.Iso15693 or NfcProtocol.FeliCa
        ? NfcImplementationSupport.Adapted : NfcImplementationSupport.Native,
      protocol switch {
        NfcProtocol.Iso7816 => ["iso7816.send"],
        NfcProtocol.Iso15693 => ["iso15693.readSingleBlock", "iso15693.writeSingleBlock", "iso15693.custom"],
        NfcProtocol.FeliCa => ["felica.readWithoutEncryption", "felica.writeWithoutEncryption"],
        NfcProtocol.Mifare => ["mifare.ultralight.readFourPages", "mifare.ultralight.writePage"],
        _ => throw new ArgumentOutOfRangeException(nameof(protocol))
      }, native.MaxTransceiveLength,
      protocol == NfcProtocol.Iso7816
        ? (native.QueryMetadata() as AndroidIsoDepMetadata)?.IsExtendedLengthApduSupported : null,
      protocol is NfcProtocol.Iso15693 or NfcProtocol.FeliCa,
      protocol switch {
        NfcProtocol.Iso7816 => ["protocol.noReplay", "iso7816.application.protocolRequired", "iso7816.extended.tagDependent"],
        NfcProtocol.Iso15693 => ["protocol.experimental", "iso15693.addressed.legacyBlocks", "iso15693.option.unsupported"],
        NfcProtocol.FeliCa => ["protocol.experimental", "felica.unencrypted.accessModeZero", "felica.services.tagDependent"],
        _ => ["mifare.ultralight.only", "mifare.memoryMap.tagDependent"]
      });

  /// <summary>Performs one native exchange after exact request-capacity validation; response parsing remains protocol-specific.</summary>
  /// <param name="native">The already selected exact native transport.</param>
  /// <param name="frame">The complete protocol-specific frame.</param>
  /// <param name="progress">The existing worker's interruption and mutation tracker.</param>
  /// <param name="mayMutate">Whether to begin conservative effect tracking before transmission.</param>
  /// <returns>The native response; the caller must validate it before committing completed mutation.</returns>
  /// <exception cref="NfcConnectionException">The request exceeds native capacity or the response is absent.</exception>
  internal static byte[] Exchange(IAndroidNfcRawTechnology native, byte[] frame, NfcOperationProgress progress, bool mayMutate) {
    if (frame.Length > native.MaxTransceiveLength)
      throw new NfcConnectionException(new(NfcErrorCode.CapacityExceeded, "protocol.command.capacity"));
    progress.ThrowIfInterrupted();
    if (mayMutate) progress.BeginMutation();
    return native.Transceive(frame)
      ?? throw new NfcConnectionException(new(NfcErrorCode.InvalidData, "protocol.response.missing"));
  }

  /// <summary>Checks extended APDU device support and preserves response status without replay or manual fragmentation.</summary>
  /// <param name="native">The exact ISO-DEP boundary.</param>
  /// <param name="frame">The validated, encoded APDU.</param>
  /// <param name="command">The original immutable semantic APDU.</param>
  /// <param name="progress">The existing operation's precise mutation tracker.</param>
  /// <returns>The copied APDU data and complete status word.</returns>
  /// <exception cref="NfcConnectionException">Extended APDUs are unsupported,
  ///   capacity is exceeded or the response is malformed.</exception>
  internal static NfcApduResponse SendApdu(IAndroidNfcRawTechnology native, byte[] frame, NfcApduCommand command,
    NfcOperationProgress progress) {
    if (Iso7816Codec.IsExtended(command)
      && (native.QueryMetadata() is not AndroidIsoDepMetadata metadata || !metadata.IsExtendedLengthApduSupported))
      throw new NfcConnectionException(new(NfcErrorCode.Unsupported, "iso7816.extended.unsupported"));
    var response = Iso7816Codec.Decode(Exchange(native, frame, progress, command.MayMutate));
    if (command.MayMutate) progress.CompleteMutation();
    return response;
  }
}

/// <summary>Implements structured one-shot and retained APDUs on the existing ISO-DEP lease engine.</summary>
/// <param name="tag">The exact discovery lifetime.</param>
/// <param name="services">The shared coordinator services.</param>
/// <param name="factory">The worker-only exact ISO-DEP factory.</param>
/// <param name="mapError">The native failure classifier.</param>
internal sealed class AndroidIso7816Tag(NfcDiscoveredTag tag, NfcTagContext services,
  Func<INfcConnectionTransport<IAndroidNfcRawTechnology>> factory, Func<Exception, NfcError?> mapError)
  : AndroidProtocolTag(tag, services, factory, mapError, NfcProtocol.Iso7816), INfcIso7816Tag {
  /// <inheritdoc />
  public Task<NfcResult<NfcApduResponse>> SendAsync(NfcApduCommand command, CancellationToken cancellationToken = default) {
    var frame = Iso7816Codec.Encode(command);
    return ExecuteAsync((native, progress) => SendApdu(native, frame, command, progress), cancellationToken);
  }

  /// <inheritdoc />
  public Task<NfcResult<INfcIso7816Connection>> OpenConnectionAsync(CancellationToken cancellationToken = default) =>
    OpenIso7816Async(cancellationToken);
}

/// <summary>Retains the exact ISO-DEP transport while sharing the existing raw lease's disposal and notification rules.</summary>
/// <param name="lease">The exclusively owned ISO-DEP lease.</param>
/// <param name="services">The shared coordinator services.</param>
internal sealed class AndroidIso7816Connection(NfcConnectionLease<IAndroidNfcRawTechnology> lease, NfcTagContext services)
  : AndroidNfcRawConnection(lease, services, AndroidNfcRawTechnology.IsoDep), INfcIso7816Connection {
  /// <inheritdoc />
  public Task<NfcResult<NfcProtocolCapabilities>> QueryCapabilitiesAsync(CancellationToken cancellationToken = default) =>
    ExecuteTypedAsync((native, _) => AndroidProtocolTag.Capabilities(NfcProtocol.Iso7816, native), null, cancellationToken);

  /// <inheritdoc />
  public Task<NfcResult<NfcApduResponse>> SendAsync(NfcApduCommand command, CancellationToken cancellationToken = default) {
    Validate(null);
    var frame = Iso7816Codec.Encode(command);
    return ExecuteTypedAsync((native, progress) => AndroidProtocolTag.SendApdu(native, frame, command, progress),
      null, cancellationToken);
  }
}

/// <summary>Adapts portable addressed ISO 15693 commands to exact NfcV frames, never arbitrary NFC-A or raw frames.</summary>
/// <param name="tag">The discovery containing the on-air UID.</param>
/// <param name="services">The shared coordinator services.</param>
/// <param name="factory">The worker-only exact NfcV transport factory.</param>
/// <param name="mapError">The expected native error classifier.</param>
internal sealed class AndroidIso15693Tag(NfcDiscoveredTag tag, NfcTagContext services,
  Func<INfcConnectionTransport<IAndroidNfcRawTechnology>> factory, Func<Exception, NfcError?> mapError)
  : AndroidProtocolTag(tag, services, factory, mapError, NfcProtocol.Iso15693), INfcIso15693Tag {
  /// <inheritdoc />
  public Task<NfcResult<NfcIso15693Response>> ReadSingleBlockAsync(byte blockNumber,
    NfcIso15693RequestOptions flags = NfcIso15693RequestOptions.HighDataRate, CancellationToken cancellationToken = default) =>
    SendAsync(0x20, [blockNumber], false, flags, cancellationToken);

  /// <inheritdoc />
  public Task<NfcResult<NfcIso15693Response>> WriteSingleBlockAsync(byte blockNumber, ReadOnlyMemory<byte> data,
    NfcIso15693RequestOptions flags = NfcIso15693RequestOptions.HighDataRate, CancellationToken cancellationToken = default) {
    if (data.Length is < 1 or > 32) throw new ArgumentException("A legacy block contains 1-32 bytes.", nameof(data));
    return SendAsync(0x21, new byte[] { blockNumber }.Concat(data.ToArray()).ToArray(), true, flags, cancellationToken);
  }

  /// <inheritdoc />
  public Task<NfcResult<NfcIso15693Response>> CustomCommandAsync(byte commandCode, byte manufacturerCode,
    ReadOnlyMemory<byte> parameters, bool mayMutate,
    NfcIso15693RequestOptions flags = NfcIso15693RequestOptions.HighDataRate, CancellationToken cancellationToken = default) {
    if (commandCode is < 0xA0 or > 0xDF) throw new ArgumentOutOfRangeException(nameof(commandCode));
    if (manufacturerCode == 0) throw new ArgumentOutOfRangeException(nameof(manufacturerCode));
    return SendAsync(commandCode, parameters.ToArray(), mayMutate, flags, cancellationToken, manufacturerCode);
  }

  /// <summary>Frames exactly one addressed command and commits mutation only after a valid error-free reply.</summary>
  /// <param name="command">The validated standard or manufacturer command.</param>
  /// <param name="parameters">Owned command parameters.</param>
  /// <param name="mayMutate">The explicit conservative mutation declaration.</param>
  /// <param name="flags">The supported data-rate selection.</param>
  /// <param name="token">Cancels acquisition and I/O.</param>
  /// <param name="manufacturer">The assigned manufacturer for custom commands only.</param>
  /// <returns>The exact protocol response, or a typed failure retaining unknown effects after interrupted/malformed replies.</returns>
  private Task<NfcResult<NfcIso15693Response>> SendAsync(byte command, byte[] parameters, bool mayMutate,
    NfcIso15693RequestOptions flags, CancellationToken token, byte? manufacturer = null) {
    Iso15693Codec.ValidateFlags(flags);
    return ExecuteAsync((native, progress) => {
      var frame = Iso15693Codec.Encode(Identifier, command, flags, parameters, manufacturer);
      var response = Iso15693Codec.Decode(Exchange(native, frame, progress, mayMutate), command);
      if (mayMutate && response.ErrorCode is null) progress.CompleteMutation();
      return response;
    }, token);
  }
}

/// <summary>Adapts portable FeliCa unencrypted service/block commands to NfcF with verified IDm and status framing.</summary>
/// <param name="tag">The discovery containing the eight-byte IDm.</param>
/// <param name="services">The shared coordinator services.</param>
/// <param name="factory">The worker-only exact NfcF transport factory.</param>
/// <param name="mapError">The expected native failure classifier.</param>
internal sealed class AndroidFeliCaTag(NfcDiscoveredTag tag, NfcTagContext services,
  Func<INfcConnectionTransport<IAndroidNfcRawTechnology>> factory, Func<Exception, NfcError?> mapError)
  : AndroidProtocolTag(tag, services, factory, mapError, NfcProtocol.FeliCa), INfcFeliCaTag {
  /// <inheritdoc />
  public Task<NfcResult<NfcFeliCaResponse>> ReadWithoutEncryptionAsync(ImmutableArray<ushort> serviceCodes,
    ImmutableArray<NfcFeliCaBlock> blocks, CancellationToken cancellationToken = default) =>
    SendAsync(serviceCodes, blocks, null, cancellationToken);

  /// <inheritdoc />
  public Task<NfcResult<NfcFeliCaResponse>> WriteWithoutEncryptionAsync(ImmutableArray<ushort> serviceCodes,
    ImmutableArray<NfcFeliCaBlock> blocks, ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default) {
    FeliCaCodec.Validate(serviceCodes, blocks);
    FeliCaCodec.ValidateWriteData(blocks.Length, data);
    return SendAsync(serviceCodes, blocks, data.ToArray(), cancellationToken);
  }

  /// <summary>Frames one unencrypted command and preserves protocol rejection separately from transport and mutation state.</summary>
  /// <param name="serviceCodes">The semantic service-code list.</param>
  /// <param name="blocks">The ordered access-mode-zero block descriptors.</param>
  /// <param name="data">Owned write data, or null for a read.</param>
  /// <param name="token">Cancels acquisition or I/O.</param>
  /// <returns>Both unmodified status flags and copied read data, or a typed transport/framing/cleanup failure.</returns>
  private Task<NfcResult<NfcFeliCaResponse>> SendAsync(ImmutableArray<ushort> serviceCodes,
    ImmutableArray<NfcFeliCaBlock> blocks, byte[]? data, CancellationToken token) {
    FeliCaCodec.Validate(serviceCodes, blocks);
    return ExecuteAsync((native, progress) => {
      var frame = FeliCaCodec.Encode(Identifier, serviceCodes, blocks, data);
      var response = FeliCaCodec.Decode(Exchange(native, frame, progress, data is not null), Identifier, blocks.Length, data is not null);
      if (data is not null && response.StatusFlag1 == 0 && response.StatusFlag2 == 0) progress.CompleteMutation();
      return response;
    }, token);
  }
}

/// <summary>Exposes only the portable Ultralight page baseline using the existing exact native family boundary.</summary>
/// <param name="tag">The actual Ultralight discovery, never an NFC-A or Classic fallback.</param>
/// <param name="services">The shared coordinator services.</param>
/// <param name="factory">The worker-only native Ultralight factory.</param>
/// <param name="mapError">The expected native failure classifier.</param>
internal sealed class AndroidPortableUltralightTag(NfcDiscoveredTag tag, NfcTagContext services,
  Func<INfcConnectionTransport<IAndroidNfcRawTechnology>> factory, Func<Exception, NfcError?> mapError)
  : AndroidProtocolTag(tag, services, factory, mapError, NfcProtocol.Mifare), INfcMifareUltralightTag {
  /// <inheritdoc />
  public Task<NfcResult<ImmutableArray<byte>>> ReadFourPagesAsync(byte startPage, CancellationToken cancellationToken = default) =>
    ExecuteAsync((native, _) => {
      var data = Ultralight(native).ReadPages(startPage);
      if (data?.Length != 16)
        throw new NfcConnectionException(new(NfcErrorCode.InvalidData, "mifare.ultralight.response.invalid"));
      return data.ToImmutableArray();
    }, cancellationToken);

  /// <inheritdoc />
  public Task<NfcResult> WritePageAsync(byte page, ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default) {
    if (data.Length != 4) throw new ArgumentException("A page contains exactly four bytes.", nameof(data));
    var copy = data.ToArray();
    return ExecuteCommandAsync((native, progress) => {
      var ultralight = Ultralight(native);
      progress.BeginMutation();
      ultralight.WritePage(page, copy);
      progress.CompleteMutation();
    }, cancellationToken);
  }

  /// <summary>Requires exact native family support instead of treating any NFC-A tag as Ultralight.</summary>
  /// <param name="native">The acquired exact native boundary.</param>
  /// <returns>The typed page boundary.</returns>
  /// <exception cref="NfcConnectionException">The native family does not support Ultralight page operations.</exception>
  private static IAndroidMifareUltralightTechnology Ultralight(IAndroidNfcRawTechnology native) =>
    native as IAndroidMifareUltralightTechnology
      ?? throw new NfcConnectionException(new(NfcErrorCode.Unsupported, "mifare.ultralight.unsupported"));
}
