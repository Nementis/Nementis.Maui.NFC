using System.Collections.Immutable;
using Nementis.Maui.NFC.IosExtensions;

namespace Nementis.Maui.NFC.Platforms.iOS;

/// <summary>Provides NDEF, ISO 7816, ISO 15693, FeliCa and MIFARE Ultralight views on
///   one retained Core NFC selection, sharing the coordinator's resource gate.</summary>
/// <param name="services">The owning session's correlation, disposal and connection services.</param>
/// <param name="native">The exact original native candidate, never looked up by identifier.</param>
/// <param name="provider">The owner responsible for actual native invalidation.</param>
/// <param name="reader">The exact native session lifetime and deadline policy.</param>
/// <param name="configuration">The copied host protocol configuration, not signed authorization evidence.</param>
internal sealed class IosNfcTag(NfcTagContext services, IIosNfcTag native, IosNfcProvider provider,
  IosNfcProvider.ReaderLifetime reader, IosNfcHostConfiguration configuration)
  : NfcDiscoveredTag(services.SessionId, native.Snapshot) {
  /// <summary>Reports that cancelling a protocol command invalidates the whole native reader session.</summary>
  private const string InvalidatesSessionDiagnostic = "ios.cancellation.invalidatesSession";
  /// <summary>Stores the completed discovery snapshot before publishing the handle; live reads never update it.</summary>
  private volatile NfcTagSnapshot _snapshot = native.Snapshot;
  /// <summary>Gets services for the nested portable operation views.</summary>
  private NfcTagContext Services => services;
  /// <summary>Gets the exact native tag for the nested transport.</summary>
  private IIosNfcTag Native => native;
  /// <summary>Gets the native session owner for interruption and retained selection release.</summary>
  private IosNfcProvider Provider => provider;
  /// <summary>Gets the original system-session lifetime and command deadline.</summary>
  private IosNfcProvider.ReaderLifetime Reader => reader;
  /// <inheritdoc />
  public override NfcTagSnapshot Snapshot => _snapshot;
  /// <inheritdoc />
  public override NfcCapabilitySnapshot Capabilities => GetCapabilities();

  /// <inheritdoc />
  public override TProtocol? GetProtocol<TProtocol>() where TProtocol : class {
    services.ThrowIfDisposed();
    return CreateView(typeof(TProtocol)) as TProtocol;
  }

  /// <summary>Reports the provider's tag-scoped features, classified against this exact native candidate.</summary>
  /// <returns>The tag capabilities without session-only features, plus the reserved-terminator limitation when it applies.</returns>
  private NfcCapabilitySnapshot GetCapabilities() {
    var report = provider.Capabilities;
    var features = report.Features.Where(feature => !IsSessionFeature(feature.Feature)).Select(TagFeatureCapability);
    var diagnostics = ReservesTerminator ? report.Diagnostics.Add(new("ios.ndef.capacity.terminatorReserved",
      NfcCapabilityDiagnosticKind.Limitation, NfcFeature.NdefWrite)) : report.Diagnostics;
    return ReportCapabilities(new(features, diagnostics), services);
  }

  /// <summary>Gets whether a feature belongs to the provider or session rather than to one discovered tag.</summary>
  /// <param name="feature">The shared feature to inspect.</param>
  /// <returns>True for discovery, Android-only and launch-entry features.</returns>
  private static bool IsSessionFeature(NfcFeature feature) => feature is NfcFeature.Discovery or NfcFeature.AndroidReaderMode
    or NfcFeature.AndroidForegroundDispatch or NfcFeature.AndroidIntentEntry or NfcFeature.AndroidAdapterManagement
    or NfcFeature.LaunchEntry;

  /// <summary>Classifies one provider feature against the candidate's native protocols and cached NDEF status.</summary>
  /// <param name="feature">The provider-wide feature report.</param>
  /// <returns>The unchanged report for non-tag operations or missing configuration, otherwise the tag-specific report.</returns>
  private NfcFeatureCapability TagFeatureCapability(NfcFeatureCapability feature) {
    var operation = feature.Feature;
    if (operation is not (NfcFeature.NdefRead or NfcFeature.NdefWrite or NfcFeature.NdefMakeReadOnly
      or NfcFeature.Iso7816 or NfcFeature.Iso15693 or NfcFeature.FeliCa or NfcFeature.Mifare)) return feature;
    if (feature.Availability == NfcAvailability.ConfigurationMissing) return feature;
    var status = Snapshot.NdefStatus;
    if (!IsProtocolPresent(operation, status))
      return feature with { Availability = NfcAvailability.TagUnsupported, ReasonCode = "ios.tag.protocol.absent" };
    if (operation == NfcFeature.NdefWrite && status.IsWritable == false)
      return feature with { Availability = NfcAvailability.TagUnsupported, ReasonCode = "ndef.write.readOnly" };
    if (operation == NfcFeature.NdefMakeReadOnly && status.IsWritable != true)
      return feature with { Availability = NfcAvailability.TagUnsupported, ReasonCode = "ndef.readOnly.alreadyReadOnly" };
    return feature with {
      Availability = NfcAvailability.Ready,
      ReasonCode = operation is NfcFeature.Iso15693 or NfcFeature.FeliCa ? "protocol.experimental" : "ios.tag.nativeCompletion"
    };
  }

  /// <summary>Gets whether the candidate natively exposes the protocol a tag operation needs.</summary>
  /// <param name="operation">An NDEF, ISO 7816, ISO 15693, FeliCa or MIFARE operation.</param>
  /// <param name="status">The cached discovery NDEF status.</param>
  /// <returns>True when the native family, or NDEF support for NDEF operations, is present.</returns>
  private bool IsProtocolPresent(NfcFeature operation, NfcNdefStatus status) => operation switch {
    NfcFeature.Iso7816 => native.SupportsIso7816,
    NfcFeature.Iso15693 => native.SupportsIso15693,
    NfcFeature.FeliCa => FeliCaExposed,
    NfcFeature.Mifare => native.SupportsMifareUltralight,
    _ => status.Support == NfcNdefSupport.Supported
  };

  /// <summary>Creates the requested protocol view when the candidate and host configuration support it.</summary>
  /// <param name="protocol">The requested portable protocol interface.</param>
  /// <returns>A new view on this exact tag, or null when the protocol is unknown or unavailable.</returns>
  private INfcTagProtocol? CreateView(Type protocol) {
    if (protocol == typeof(INfcNdefTag) && NdefSupported) return new NdefView(this);
    if (protocol == typeof(INfcNdefReadOnlyTag) && NdefSupported) return new ReadOnlyView(this);
    if (protocol == typeof(INfcIso7816Tag) && native.SupportsIso7816 && !configuration.ApplicationIdentifiers.IsEmpty)
      return new Iso7816View(this);
    if (protocol == typeof(INfcIso15693Tag) && native.SupportsIso15693) return new Iso15693View(this);
    if (protocol == typeof(INfcFeliCaTag) && FeliCaExposed) return new FeliCaView(this);
    if (protocol == typeof(INfcMifareUltralightTag) && native.SupportsMifareUltralight) return new UltralightView(this);
    return null;
  }

  /// <summary>Gets whether the current snapshot reports native NDEF support.</summary>
  private bool NdefSupported => Snapshot.NdefStatus.Support == NfcNdefSupport.Supported;

  /// <summary>Gets whether the native type is FeliCa and the session was polled with ISO 18092 and configured system codes.</summary>
  private bool FeliCaExposed => native.SupportsFeliCa && reader.Options.Polling.HasFlag(IosNfcPollingOptions.Iso18092)
    && !configuration.SystemCodes.IsDefaultOrEmpty;

  /// <inheritdoc />
  internal override bool Invalidate(NfcInvalidationReason reason, NfcError? error = null) {
    if (!base.Invalidate(reason, error)) return false;
    services.Connections.Invalidate(Id, reason, LifetimeError!);
    return true;
  }

  /// <summary>Queries native status before discovery under the same gate as all subsequent tag operations.</summary>
  /// <returns>The native status or the classified connection, lifetime or cleanup failure.</returns>
  internal Task<NfcResult<NfcNdefStatus>> InspectAsync() =>
    NfcTagOperation.RunCompletionAsync(this, services, () => new Transport(this, false),
      NfcOperationContext.Create(SessionId, Id), (boundary, _) => QueryWritableStatusAsync(boundary),
      CancellationToken.None, reader.Options.OperationTimeout);

  /// <summary>Gets whether Core NFC reports a capacity that omits the Terminator TLV byte its own write needs.</summary>
  /// <remarks>
  ///   On NFC Forum Type 2 tags (Core NFC MIFARE Ultralight family, including NTAG21x) <c>queryNDEFStatus</c> reports the
  ///   NDEF TLV value space, but <c>writeNDEF</c> also stores a one-byte Terminator TLV: a message of exactly the
  ///   reported size fails natively after transmission. Other tag families keep the native value until
  ///   device evidence shows the same behaviour.
  /// </remarks>
  private bool ReservesTerminator => native.SupportsMifareUltralight;

  /// <summary>Queries native status and reports the NDEF capacity that a native write can actually store.</summary>
  /// <param name="boundary">The selected native tag.</param>
  /// <returns>The native status with the writable capacity used by every caller and by write preflight.</returns>
  private async Task<NfcNdefStatus> QueryWritableStatusAsync(IIosNfcTag boundary) {
    var status = await boundary.QueryStatusAsync().ConfigureAwait(false);
    return ReservesTerminator && status.CapacityBytes is { } capacity
      ? status with { CapacityBytes = Math.Max(0, capacity - 1) } : status;
  }

  /// <summary>Commits copied discovery status before publication without reading or fabricating a cached NDEF message.</summary>
  /// <param name="status">The completed native status query.</param>
  internal void SetDiscoveryStatus(NfcNdefStatus status) {
    var snapshot = native.Snapshot;
    _snapshot = new(snapshot.Identifier, snapshot.Technologies,
      status.Support == NfcNdefSupport.Supported ? snapshot.Protocols.Add(NfcProtocol.Ndef) : snapshot.Protocols,
      status with { Provenance = NfcDataProvenance.Cached }, new(NfcDataProvenance.NotInspected, null));
  }

  /// <summary>Records the confirmed native lock so later views and capabilities no longer claim a writable tag.</summary>
  private void MarkReadOnly() {
    var snapshot = _snapshot;
    _snapshot = new(snapshot.Identifier, snapshot.Technologies, snapshot.Protocols,
      snapshot.NdefStatus with { IsWritable = false }, snapshot.NdefData);
  }

  /// <summary>Runs one observed native completion without blocking callback queues or releasing the selected tag.</summary>
  /// <typeparam name="T">The copied response type.</typeparam>
  /// <param name="operation">The awaited native command and effect milestones.</param>
  /// <param name="token">Cancellation invalidates the entire native reader session.</param>
  /// <returns>The shared engine's single committed outcome and effects.</returns>
  private Task<NfcResult<T>> ExecuteAsync<T>(Func<IIosNfcTag, NfcOperationProgress, Task<T>> operation,
    CancellationToken token) where T : notnull {
    services.ThrowIfDisposed();
    return services.Operations.ExecuteAsync((context, cancellation) =>
      NfcTagOperation.RunCompletionAsync(this, services, () => new Transport(this, false), context,
        operation, cancellation, reader.Options.OperationTimeout), SessionId, Id, token);
  }

  /// <summary>Performs one APDU while retaining status bytes and rejecting unconfigured application selection.</summary>
  /// <param name="boundary">The selected native tag.</param>
  /// <param name="command">The validated immutable semantic APDU.</param>
  /// <param name="progress">The shared operation's mutation and interruption tracker.</param>
  /// <returns>The exact native data and SW1/SW2 with no replay.</returns>
  /// <exception cref="NfcConnectionException">A SELECT names an AID absent from the host configuration.</exception>
  private async Task<NfcApduResponse> SendAsync(IIosNfcTag boundary, NfcApduCommand command, NfcOperationProgress progress) {
    if (command.Instruction == 0xA4 && command.P1 == 4 && !configuration.ApplicationIdentifiers.Contains(
      Convert.ToHexString(command.Data.AsSpan()), StringComparer.OrdinalIgnoreCase))
      throw new NfcConnectionException(new(NfcErrorCode.Configuration, "ios.iso7816.selectAid.notConfigured"));
    progress.ThrowIfInterrupted();
    if (command.MayMutate) progress.BeginMutation();
    var response = await boundary.SendAsync(command).ConfigureAwait(false);
    if (response.Data.IsDefault || response.Data.Length > 65536)
      throw new NfcConnectionException(new(NfcErrorCode.InvalidData, "iso7816.response.invalid"));
    if (command.MayMutate) progress.CompleteMutation();
    return response;
  }

  /// <summary>Reports the implemented APDU set, not arbitrary native frames or universally permitted AIDs.</summary>
  /// <returns>The exact command set and native/tag-dependent restrictions.</returns>
  private static NfcProtocolCapabilities ProtocolCapabilities() => new(NfcImplementationSupport.Native,
    ["iso7816.send"], null, null, false,
    ["protocol.noReplay", "ios.iso7816.configuredAidsOnly", "ios.iso7816.nativeRestrictions",
      "iso7816.extended.tagDependent", "ios.iso7816.nativeLimits.notReported", InvalidatesSessionDiagnostic,
      "ios.iso7816.retainedClose.invalidatesSession"]);

  /// <summary>Reports the high-level Core NFC ISO 15693 command set; no native limit is fabricated.</summary>
  /// <returns>The same command set as Android, classified Native, experimental until physical evidence exists.</returns>
  internal static NfcProtocolCapabilities Iso15693Capabilities() => new(NfcImplementationSupport.Native,
    ["iso15693.readSingleBlock", "iso15693.writeSingleBlock", "iso15693.custom"], null, null, true,
    ["protocol.experimental", "iso15693.addressed.legacyBlocks", "iso15693.option.unsupported",
      "ios.iso15693.responseFlags.synthesized", "ios.iso15693.nativeLimits.notReported",
      InvalidatesSessionDiagnostic]);

  /// <summary>Reports the high-level Core NFC FeliCa command set; no native limit is fabricated.</summary>
  /// <returns>The same commands as Android, classified Native, experimental until physical-device evidence exists.</returns>
  internal static NfcProtocolCapabilities FeliCaCapabilities() => new(NfcImplementationSupport.Native,
    ["felica.readWithoutEncryption", "felica.writeWithoutEncryption"], null, null, true,
    ["protocol.experimental", "felica.unencrypted.accessModeZero", "felica.services.tagDependent",
      "ios.felica.nativeLimits.notReported", InvalidatesSessionDiagnostic]);

  /// <summary>Reports the page commands built by the library over Core NFC's raw MIFARE transport; no native limit is fabricated.</summary>
  /// <returns>The same commands as Android, classified Adapted; ACK/NAK handling is confirmed by physical-device evidence.</returns>
  internal static NfcProtocolCapabilities MifareUltralightCapabilities() => new(NfcImplementationSupport.Adapted,
    ["mifare.ultralight.readFourPages", "mifare.ultralight.writePage"], null, null, false,
    ["mifare.ultralight.only", "mifare.memoryMap.tagDependent", "mifare.ultralight.lockPages.irreversible",
      "ios.mifare.nativeLimits.notReported", InvalidatesSessionDiagnostic]);

  /// <summary>Bridges logical operation leases to a native selection whose lifetime belongs to the system sheet.</summary>
  /// <param name="tag">The original operational tag.</param>
  /// <param name="endSessionOnClose">Whether closing a retained APDU selection must also clear native session state.</param>
  private sealed class Transport(IosNfcTag tag, bool endSessionOnClose) : INfcAsyncConnectionTransport<IIosNfcTag> {
    /// <inheritdoc />
    public IIosNfcTag Native => tag.Native;
    /// <inheritdoc />
    public Task ConnectAsync() => tag.Native.ConnectAsync();
    /// <inheritdoc />
    public async Task CloseAsync() {
      if (endSessionOnClose) tag.Provider.RequestInvalidation(tag.Reader);
      if (tag.Reader.Ending) await tag.Reader.Released.Task.ConfigureAwait(false);
    }
    /// <inheritdoc />
    public void Interrupt(NfcError error) => tag.Provider.RequestInvalidation(tag.Reader);
    /// <inheritdoc />
    public void Dispose() { }
  }

  /// <summary>Uses live native NDEF completion APIs while preserving shared mutation and verification semantics.</summary>
  /// <param name="tag">The owning exact discovery lifetime.</param>
  private sealed class NdefView(IosNfcTag tag) : INfcNdefTag {
    /// <inheritdoc />
    public Guid TagId => tag.Id;
    /// <inheritdoc />
    public Task<NfcResult<NfcNdefStatus>> QueryStatusAsync(CancellationToken cancellationToken = default) =>
      tag.ExecuteAsync((boundary, _) => tag.QueryWritableStatusAsync(boundary), cancellationToken);
    /// <inheritdoc />
    public Task<NfcResult<NfcNdefData>> ReadAsync(CancellationToken cancellationToken = default) =>
      tag.ExecuteAsync((boundary, _) => ReadLiveAsync(boundary), cancellationToken);

    /// <inheritdoc />
    public Task<NfcResult> WriteAsync(NfcNdefMessage message, NfcNdefWriteOptions options,
      CancellationToken cancellationToken = default) {
      ArgumentNullException.ThrowIfNull(message);
      ArgumentNullException.ThrowIfNull(options);
      tag.Services.ThrowIfDisposed();
      var expected = NfcNdefSerializer.Serialize(message);
      return tag.Services.Operations.ExecuteAsync(async (context, token) => {
        var result = await NfcTagOperation.RunCompletionAsync(tag, tag.Services,
          () => new Transport(tag, false), context,
          (boundary, progress) => WriteMessageAsync(boundary, progress, message, options, expected),
          token, tag.Reader.Options.OperationTimeout).ConfigureAwait(false);
        return result.IsSuccess ? NfcResult.Success(context, result.Effects)
          : NfcResult.Failure(context, result.Error!, result.Effects);
      }, tag.SessionId, TagId, cancellationToken);
    }

    /// <summary>Checks native status and capacity, writes the message once and optionally verifies it by a live read.</summary>
    /// <param name="boundary">The selected native tag.</param>
    /// <param name="progress">The shared operation's mutation, verification and interruption tracker.</param>
    /// <param name="message">The validated message to write.</param>
    /// <param name="options">The write policy; verification reads the message back after the write.</param>
    /// <param name="expected">The serialized message that a verification read must match.</param>
    /// <returns>True after the write and any requested verification succeeded.</returns>
    /// <exception cref="NfcConnectionException">The tag cannot store the message, or verification failed.</exception>
    private async Task<bool> WriteMessageAsync(IIosNfcTag boundary, NfcOperationProgress progress,
      NfcNdefMessage message, NfcNdefWriteOptions options, byte[] expected) {
      if (options.VerifyAfterWrite) progress.SetVerification(new(NfcVerificationState.Unavailable));
      var length = boundary.GetWriteLength(message);
      var status = await tag.QueryWritableStatusAsync(boundary).ConfigureAwait(false);
      if (status.Support != NfcNdefSupport.Supported)
        throw new NfcConnectionException(new(NfcErrorCode.Unsupported, "ios.ndef.notSupported"));
      if (status.IsWritable == false)
        throw new NfcConnectionException(new(NfcErrorCode.ReadOnly, "ndef.write.readOnly"));
      if (status.CapacityBytes is { } capacity && length > capacity)
        throw new NfcConnectionException(new(NfcErrorCode.CapacityExceeded, "ndef.write.capacity"));
      progress.BeginMutation();
      await boundary.WriteAsync(message).ConfigureAwait(false);
      progress.CompleteMutation();
      if (options.VerifyAfterWrite) await VerifyAsync(boundary, progress, expected).ConfigureAwait(false);
      return true;
    }

    /// <summary>Reads the written message back live and records whether it matches the serialized request.</summary>
    /// <param name="boundary">The selected native tag.</param>
    /// <param name="progress">The shared operation's verification and interruption tracker.</param>
    /// <param name="expected">The serialized message that the live read must match.</param>
    /// <exception cref="NfcConnectionException">The read-back failed or returned a different message.</exception>
    private static async Task VerifyAsync(IIosNfcTag boundary, NfcOperationProgress progress, byte[] expected) {
      progress.ThrowIfInterrupted();
      NfcNdefData actual;
      try { actual = await ReadLiveAsync(boundary).ConfigureAwait(false); }
      catch (NfcConnectionException error) {
        progress.SetVerification(new(NfcVerificationState.Unavailable, error.Error));
        throw;
      }
      var matches = actual.Message is not null
        && NfcNdefSerializer.Serialize(actual.Message).AsSpan().SequenceEqual(expected);
      var mismatch = matches ? null : new NfcError(NfcErrorCode.InvalidData, "ndef.verify.mismatch");
      progress.SetVerification(new(matches ? NfcVerificationState.Matched : NfcVerificationState.Mismatched, mismatch));
      if (mismatch is not null) throw new NfcConnectionException(mismatch);
    }

    /// <summary>Checks native live data without converting malformed records to cached or empty success.</summary>
    /// <param name="boundary">The selected native tag.</param>
    /// <returns>The validated native message with Live provenance.</returns>
    /// <exception cref="NfcConnectionException">Native records cannot form a valid complete NDEF message.</exception>
    private static async Task<NfcNdefData> ReadLiveAsync(IIosNfcTag boundary) {
      var data = await boundary.ReadAsync().ConfigureAwait(false);
      if (data.Message is not null) {
        try { NfcNdefSerializer.GetSerializedLength(data.Message); }
        catch (ArgumentException) {
          throw new NfcConnectionException(new(NfcErrorCode.InvalidData, "ndef.read.invalid"));
        }
      }
      return data with { Provenance = NfcDataProvenance.Live };
    }
  }

  /// <summary>Requests one irreversible native writeLock on the retained selection, with no retry or fallback.</summary>
  /// <param name="tag">The owning exact discovery lifetime.</param>
  private sealed class ReadOnlyView(IosNfcTag tag) : INfcNdefReadOnlyTag {
    /// <inheritdoc />
    public Guid TagId => tag.Id;

    /// <inheritdoc />
    public Task<NfcResult> MakeReadOnlyAsync(CancellationToken cancellationToken = default) {
      tag.Services.ThrowIfDisposed();
      return tag.Services.Operations.ExecuteAsync(async (context, token) => {
        var result = await NfcTagOperation.RunCompletionAsync(tag, tag.Services,
          () => new Transport(tag, false), context, async (boundary, progress) => {
            var status = await boundary.QueryStatusAsync().ConfigureAwait(false);
            if (status.Support != NfcNdefSupport.Supported)
              throw new NfcConnectionException(new(NfcErrorCode.Unsupported, "ios.ndef.notSupported"));
            if (status.IsWritable != true)
              throw new NfcConnectionException(new(NfcErrorCode.ReadOnly, "ndef.readOnly.alreadyReadOnly"));
            progress.BeginMutation();
            await boundary.MakeReadOnlyAsync().ConfigureAwait(false);
            progress.CompleteMutation();
            tag.MarkReadOnly();
            return true;
          }, token, tag.Reader.Options.OperationTimeout).ConfigureAwait(false);
        return result.IsSuccess ? NfcResult.Success(context, result.Effects)
          : NfcResult.Failure(context, result.Error!, result.Effects);
      }, tag.SessionId, TagId, cancellationToken);
    }
  }

  /// <summary>Exposes one-shot and explicitly retained ISO 7816 operations on the original native selection.</summary>
  /// <param name="tag">The owning discovery lifetime.</param>
  private sealed class Iso7816View(IosNfcTag tag) : INfcIso7816Tag {
    /// <inheritdoc />
    public Guid TagId => tag.Id;
    /// <inheritdoc />
    public Task<NfcResult<NfcProtocolCapabilities>> QueryCapabilitiesAsync(CancellationToken cancellationToken = default) =>
      tag.ExecuteAsync((_, _) => Task.FromResult(ProtocolCapabilities()), cancellationToken);
    /// <inheritdoc />
    public Task<NfcResult<NfcApduResponse>> SendAsync(NfcApduCommand command, CancellationToken cancellationToken = default) {
      Iso7816Codec.Encode(command);
      return tag.ExecuteAsync((boundary, progress) => tag.SendAsync(boundary, command, progress), cancellationToken);
    }
    /// <inheritdoc />
    public Task<NfcResult<INfcIso7816Connection>> OpenConnectionAsync(CancellationToken cancellationToken = default) {
      tag.Services.ThrowIfDisposed();
      return tag.Services.Operations.ExecuteAsync<INfcIso7816Connection>(async (context, token) => {
        Iso7816Connection? connection = null;
        var opened = await tag.Services.Connections.OpenAsync<IIosNfcTag>(() => new Transport(tag, true), _ => null,
          context, new(() => tag.LifetimeError ?? tag.Services.LifetimeError(),
          (reason, error) => tag.Services.NotifyConnection(() => connection?.RaiseInvalidated(reason, error)),
          error => tag.Services.LoseTag(tag, error)), tag.Reader.Options.OperationTimeout, token).ConfigureAwait(false);
        if (!opened.IsSuccess) return NfcResult<INfcIso7816Connection>.Failure(context, opened.Error!, opened.Effects);
        connection = new(tag, opened.Value);
        return NfcResult<INfcIso7816Connection>.Success(context, connection);
      }, tag.SessionId, TagId, cancellationToken);
    }
  }

  /// <summary>Exposes experimental addressed ISO 15693 commands through Core NFC's high-level native tag API.</summary>
  /// <param name="tag">The owning discovery lifetime, created only for a native ISO 15693 candidate.</param>
  private sealed class Iso15693View(IosNfcTag tag) : INfcIso15693Tag {
    /// <inheritdoc />
    public Guid TagId => tag.Id;
    /// <inheritdoc />
    public Task<NfcResult<NfcProtocolCapabilities>> QueryCapabilitiesAsync(CancellationToken cancellationToken = default) =>
      tag.ExecuteAsync((_, _) => Task.FromResult(Iso15693Capabilities()), cancellationToken);
    /// <inheritdoc />
    public Task<NfcResult<NfcIso15693Response>> ReadSingleBlockAsync(byte blockNumber,
      NfcIso15693RequestOptions flags = NfcIso15693RequestOptions.HighDataRate, CancellationToken cancellationToken = default) {
      var requestFlags = IosIso15693.RequestFlags(flags);
      return tag.ExecuteAsync((boundary, progress) => SendIso15693Async(boundary, IosIso15693.ReadSingleBlockCommand,
        false, progress, native => native.ReadSingleBlockAsync(requestFlags, blockNumber)), cancellationToken);
    }
    /// <inheritdoc />
    public Task<NfcResult<NfcIso15693Response>> WriteSingleBlockAsync(byte blockNumber, ReadOnlyMemory<byte> data,
      NfcIso15693RequestOptions flags = NfcIso15693RequestOptions.HighDataRate, CancellationToken cancellationToken = default) {
      if (data.Length is < 1 or > 32) throw new ArgumentException("A legacy block contains 1-32 bytes.", nameof(data));
      var requestFlags = IosIso15693.RequestFlags(flags);
      var block = data.ToArray().ToImmutableArray();
      return tag.ExecuteAsync((boundary, progress) => SendIso15693Async(boundary, IosIso15693.WriteSingleBlockCommand,
        true, progress, native => native.WriteSingleBlockAsync(requestFlags, blockNumber, block)), cancellationToken);
    }
    /// <inheritdoc />
    public Task<NfcResult<NfcIso15693Response>> CustomCommandAsync(byte commandCode, byte manufacturerCode,
      ReadOnlyMemory<byte> parameters, bool mayMutate,
      NfcIso15693RequestOptions flags = NfcIso15693RequestOptions.HighDataRate, CancellationToken cancellationToken = default) {
      if (commandCode is < 0xA0 or > 0xDF) throw new ArgumentOutOfRangeException(nameof(commandCode));
      if (manufacturerCode == 0) throw new ArgumentOutOfRangeException(nameof(manufacturerCode));
      var requestFlags = IosIso15693.RequestFlags(flags);
      var copied = parameters.ToArray().ToImmutableArray();
      return tag.ExecuteAsync((boundary, progress) => SendIso15693Async(boundary, commandCode, mayMutate, progress,
        native => native.CustomCommandAsync(requestFlags, commandCode, copied), manufacturerCode), cancellationToken);
    }

    /// <summary>Sends one addressed ISO 15693 command and commits mutation only after a valid error-free reply.</summary>
    /// <param name="boundary">The selected native tag.</param>
    /// <param name="command">The standard or manufacturer command, used to validate the reply shape.</param>
    /// <param name="mayMutate">Whether to record uncertain mutation immediately before transmission.</param>
    /// <param name="progress">The shared operation's mutation and interruption tracker.</param>
    /// <param name="send">Submits exactly one native command.</param>
    /// <param name="manufacturer">The requested manufacturer for custom commands, verified before transmission.</param>
    /// <returns>The protocol response, including a tag rejection as data.</returns>
    /// <exception cref="NfcConnectionException">The manufacturer does not match or the reply is invalid.</exception>
    private static async Task<NfcIso15693Response> SendIso15693Async(IIosNfcTag boundary, byte command, bool mayMutate,
      NfcOperationProgress progress, Func<IIosNfcTag, Task<NfcIso15693Response>> send, byte? manufacturer = null) {
      if (manufacturer is { } code && boundary.Iso15693ManufacturerCode != code)
        throw new NfcConnectionException(new(NfcErrorCode.Unsupported, "iso15693.manufacturer.mismatch"));
      progress.ThrowIfInterrupted();
      if (mayMutate) progress.BeginMutation();
      var response = IosIso15693.Validate(await send(boundary).ConfigureAwait(false), command);
      if (mayMutate && response.ErrorCode is null) progress.CompleteMutation();
      return response;
    }
  }

  /// <summary>Exposes experimental FeliCa read/write without encryption through Core NFC's high-level native tag API.</summary>
  /// <param name="tag">The owning discovery lifetime, created only for a native FeliCa candidate with configured system codes.</param>
  private sealed class FeliCaView(IosNfcTag tag) : INfcFeliCaTag {
    /// <inheritdoc />
    public Guid TagId => tag.Id;
    /// <inheritdoc />
    public Task<NfcResult<NfcProtocolCapabilities>> QueryCapabilitiesAsync(CancellationToken cancellationToken = default) =>
      tag.ExecuteAsync((_, _) => Task.FromResult(FeliCaCapabilities()), cancellationToken);
    /// <inheritdoc />
    public Task<NfcResult<NfcFeliCaResponse>> ReadWithoutEncryptionAsync(ImmutableArray<ushort> serviceCodes,
      ImmutableArray<NfcFeliCaBlock> blocks, CancellationToken cancellationToken = default) {
      FeliCaCodec.Validate(serviceCodes, blocks);
      return tag.ExecuteAsync((boundary, progress) => SendFeliCaAsync(boundary, serviceCodes, blocks, null, progress),
        cancellationToken);
    }
    /// <inheritdoc />
    public Task<NfcResult<NfcFeliCaResponse>> WriteWithoutEncryptionAsync(ImmutableArray<ushort> serviceCodes,
      ImmutableArray<NfcFeliCaBlock> blocks, ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default) {
      FeliCaCodec.Validate(serviceCodes, blocks);
      FeliCaCodec.ValidateWriteData(blocks.Length, data);
      var content = data.ToArray().ToImmutableArray();
      return tag.ExecuteAsync((boundary, progress) => SendFeliCaAsync(boundary, serviceCodes, blocks, content, progress),
        cancellationToken);
    }

    /// <summary>Sends one FeliCa read or write and commits mutation only after a positive native response.</summary>
    /// <param name="boundary">The selected native tag.</param>
    /// <param name="services">The validated semantic service codes.</param>
    /// <param name="blocks">The validated block descriptors.</param>
    /// <param name="data">The write data, or null for a read.</param>
    /// <param name="progress">The shared operation's mutation and interruption tracker.</param>
    /// <returns>Both status flags and the ordered blocks; a non-zero tag status is returned as data.</returns>
    /// <exception cref="NfcConnectionException">The command exceeds the FeliCa frame limit or the reply is invalid.</exception>
    private static async Task<NfcFeliCaResponse> SendFeliCaAsync(IIosNfcTag boundary, ImmutableArray<ushort> services,
      ImmutableArray<NfcFeliCaBlock> blocks, ImmutableArray<byte>? data, NfcOperationProgress progress) {
      FeliCaCodec.EnsureCapacity(services, blocks, data?.Length ?? 0);
      var serviceCodes = FeliCaCodec.EncodeServiceCodes(services);
      var blockList = FeliCaCodec.EncodeBlockList(blocks);
      progress.ThrowIfInterrupted();
      if (data is not null) progress.BeginMutation();
      var response = data is { } payload
        ? await boundary.WriteWithoutEncryptionAsync(serviceCodes, blockList, payload).ConfigureAwait(false)
        : await boundary.ReadWithoutEncryptionAsync(serviceCodes, blockList).ConfigureAwait(false);
      response = FeliCaCodec.ValidateResponse(response, blocks.Length, data is not null);
      if (data is not null && response is { StatusFlag1: 0, StatusFlag2: 0 }) progress.CompleteMutation();
      return response;
    }
  }

  /// <summary>Exposes experimental MIFARE Ultralight page reads and writes over Core NFC's raw MIFARE command transport.</summary>
  /// <param name="tag">The owning discovery lifetime, created only for a native MIFARE candidate of the Ultralight family.</param>
  private sealed class UltralightView(IosNfcTag tag) : INfcMifareUltralightTag {
    /// <inheritdoc />
    public Guid TagId => tag.Id;
    /// <inheritdoc />
    public Task<NfcResult<NfcProtocolCapabilities>> QueryCapabilitiesAsync(CancellationToken cancellationToken = default) =>
      tag.ExecuteAsync((_, _) => Task.FromResult(MifareUltralightCapabilities()), cancellationToken);
    /// <inheritdoc />
    public Task<NfcResult<ImmutableArray<byte>>> ReadFourPagesAsync(byte startPage, CancellationToken cancellationToken = default) =>
      tag.ExecuteAsync((boundary, progress) => ReadPagesAsync(boundary, startPage, progress), cancellationToken);
    /// <inheritdoc />
    public Task<NfcResult> WritePageAsync(byte page, ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default) {
      if (data.Length != 4) throw new ArgumentException("A page contains exactly four bytes.", nameof(data));
      var frame = IosMifareUltralight.WriteFrame(page, data.Span);
      tag.Services.ThrowIfDisposed();
      return tag.Services.Operations.ExecuteAsync(async (context, token) => {
        var result = await NfcTagOperation.RunCompletionAsync(tag, tag.Services, () => new Transport(tag, false),
          context, (boundary, progress) => WritePageFrameAsync(boundary, frame, progress), token,
          tag.Reader.Options.OperationTimeout).ConfigureAwait(false);
        return result.IsSuccess ? NfcResult.Success(context, result.Effects)
          : NfcResult.Failure(context, result.Error!, result.Effects);
      }, tag.SessionId, TagId, cancellationToken);
    }

    /// <summary>Sends one READ and requires exactly sixteen bytes.</summary>
    /// <param name="boundary">The selected native tag.</param>
    /// <param name="page">The first page address.</param>
    /// <param name="progress">The shared operation's interruption tracker.</param>
    /// <returns>The copied sixteen bytes.</returns>
    /// <exception cref="NfcConnectionException">The reply is missing or has another length.</exception>
    private static async Task<ImmutableArray<byte>> ReadPagesAsync(IIosNfcTag boundary, byte page,
      NfcOperationProgress progress) {
      progress.ThrowIfInterrupted();
      return IosMifareUltralight.ValidateRead(await boundary.SendMifareCommandAsync(IosMifareUltralight.ReadFrame(page))
        .ConfigureAwait(false));
    }

    /// <summary>Sends one WRITE and commits mutation only after an ACK; a NAK means no mutation, anything else stays uncertain.</summary>
    /// <param name="boundary">The selected native tag.</param>
    /// <param name="frame">The validated six-byte command.</param>
    /// <param name="progress">The shared operation's mutation and interruption tracker.</param>
    /// <returns>True after an acknowledged write.</returns>
    /// <exception cref="NfcConnectionException">The tag refused the write or the reply is missing or unrecognized.</exception>
    private static async Task<bool> WritePageFrameAsync(IIosNfcTag boundary, ImmutableArray<byte> frame,
      NfcOperationProgress progress) {
      progress.ThrowIfInterrupted();
      progress.BeginMutation();
      switch (IosMifareUltralight.ClassifyWrite(await boundary.SendMifareCommandAsync(frame).ConfigureAwait(false))) {
        case IosMifareUltralight.WriteReply.Acknowledged:
          progress.CompleteMutation();
          return true;
        case IosMifareUltralight.WriteReply.Refused:
          progress.RejectMutation();
          throw new NfcConnectionException(new(NfcErrorCode.IoFailure, "mifare.ultralight.write.nak"));
        default:
          throw new NfcConnectionException(new(NfcErrorCode.InvalidData, "mifare.ultralight.response.unrecognized"));
      }
    }
  }

  /// <summary>Keeps native application selection across sequential APDUs; closing invalidates the Core NFC sheet.</summary>
  /// <param name="tag">The exact discovery and session services.</param>
  /// <param name="lease">The exclusive shared connection reservation.</param>
  private sealed class Iso7816Connection(IosNfcTag tag, NfcConnectionLease<IIosNfcTag> lease) : INfcIso7816Connection {
    /// <summary>Coalesces concurrent deterministic disposal requests.</summary>
    private readonly NfcAsyncDisposal _disposal = new();
    /// <summary>Distinguishes managed disposal from native lifetime invalidation.</summary>
    private int _disposed;
    /// <inheritdoc />
    public Guid Id => lease.Id;
    /// <inheritdoc />
    public Guid TagId => tag.Id;
    /// <inheritdoc />
    public bool IsValid => Volatile.Read(ref _disposed) == 0 && lease.IsValid;
    /// <inheritdoc />
    public event EventHandler<NfcInvalidatedEventArgs>? Invalidated;
    /// <inheritdoc />
    public Task<NfcResult<NfcProtocolCapabilities>> QueryCapabilitiesAsync(CancellationToken cancellationToken = default) =>
      ExecuteAsync((_, _) => Task.FromResult(ProtocolCapabilities()), cancellationToken);
    /// <inheritdoc />
    public Task<NfcResult<NfcApduResponse>> SendAsync(NfcApduCommand command, CancellationToken cancellationToken = default) {
      Iso7816Codec.Encode(command);
      return ExecuteAsync((boundary, progress) => tag.SendAsync(boundary, command, progress), cancellationToken);
    }
    /// <inheritdoc />
    public ValueTask DisposeAsync() => _disposal.Run(async () => {
      Interlocked.Exchange(ref _disposed, 1);
      lease.Invalidate(NfcInvalidationReason.Disposed, new(NfcErrorCode.InvalidTag, "connection.disposed"));
      if (await lease.WaitForCleanupAsync().ConfigureAwait(false) is { } error)
        throw new IOException($"NFC resource release failed: {error.ReasonCode}");
    });

    /// <summary>Submits one completion-based command through the retained reservation.</summary>
    /// <typeparam name="T">The copied result type.</typeparam>
    /// <param name="operation">The awaited native command.</param>
    /// <param name="token">Cancellation invalidates the native reader session.</param>
    /// <returns>The one committed result and precise effects.</returns>
    /// <exception cref="ObjectDisposedException">The retained connection or managed owner was disposed.</exception>
    private Task<NfcResult<T>> ExecuteAsync<T>(Func<IIosNfcTag, NfcOperationProgress, Task<T>> operation,
      CancellationToken token) where T : notnull {
      ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
      tag.Services.ThrowIfDisposed();
      return tag.Services.Operations.ExecuteAsync((context, cancellation) =>
        lease.ExecuteCompletionAsync(context, operation, cancellation, tag.Reader.Options.OperationTimeout),
        tag.SessionId, TagId, token);
    }

    /// <summary>Publishes an already committed retained-connection invalidation on the owning dispatcher.</summary>
    /// <param name="reason">The native, cancellation or disposal condition.</param>
    /// <param name="error">The classified lifetime failure.</param>
    internal void RaiseInvalidated(NfcInvalidationReason reason, NfcError? error) =>
      Invalidated?.Invoke(this, new(tag.SessionId, TagId, reason, error));
  }
}
