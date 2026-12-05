using System.Collections.Immutable;
using CoreFoundation;
using CoreNFC;
using Foundation;
using Nementis.Maui.NFC.IosExtensions;

// The reader receives options already resolved from the obsolete messages and NfcScanOptions.Prompt.
#pragma warning disable CS0618
namespace Nementis.Maui.NFC.Platforms.iOS;

/// <summary>Uses Core NFC availability and the host's actual Info.plist, never a guessed iPhone model list.</summary>
/// <param name="options">The host's explicit, non-certifying reader-format declarations.</param>
internal sealed class CoreNfcReaderApi(IosNfcIntegrationOptions options) : IIosNfcReaderApi {
  /// <inheritdoc />
  public bool NdefReadingAvailable => NFCNdefReaderSession.ReadingAvailable;
  /// <inheritdoc />
  public bool TagReadingAvailable => NFCReaderSession.ReadingAvailable;
  /// <inheritdoc />
  /// <remarks>A malformed protocol-identifier array is reported as an uninitialized array, which the host configuration
  ///   classifies as invalid instead of treating it as absent.</remarks>
  public IosNfcHostConfiguration Configuration => new(
    (NSBundle.MainBundle.ObjectForInfoDictionary("NFCReaderUsageDescription") as NSString)?.ToString(),
    options.ReaderSessionFormats ?? ImmutableHashSet<string>.Empty,
    TryReadStrings("com.apple.developer.nfc.readersession.iso7816.select-identifiers", out var identifiers)
      ? identifiers : default,
    TryReadStrings("com.apple.developer.nfc.readersession.felica.systemcodes", out var systemCodes) ? systemCodes : default);

  /// <inheritdoc />
  public IIosNfcReaderSession Create(NfcBackend backend, IosNfcScanOptions options, string alertMessage, Action active,
    Action<IIosNfcTag[]> detected, Action<NfcError> invalidated) =>
    new CoreNfcReaderSession(backend, options, alertMessage, active, detected, invalidated);

  /// <summary>Copies an optional Info.plist string array, distinguishing a malformed value from an absent one.</summary>
  /// <param name="key">The exact Apple protocol-configuration key.</param>
  /// <param name="values">An empty array when absent, otherwise the copied strings; uninitialized when malformed.</param>
  /// <returns>False when the value is not an array of strings.</returns>
  private static bool TryReadStrings(string key, out ImmutableArray<string> values) {
    values = default;
    var value = NSBundle.MainBundle.ObjectForInfoDictionary(key);
    if (value is null) {
      values = [];
      return true;
    }
    if (value is not NSArray array) return false;
    var builder = ImmutableArray.CreateBuilder<string>();
    for (nuint index = 0; index < array.Count; index++) {
      if (array.GetItem<NSObject>(index) is not NSString text) return false;
      builder.Add(text.ToString());
    }
    values = builder.ToImmutable();
    return true;
  }
}

/// <summary>Retains native delegates, pending completions and the system sheet until didInvalidate is observed.</summary>
internal sealed class CoreNfcReaderSession : IIosNfcReaderSession {
  /// <summary>Retains the actual NDEF or tag reader session.</summary>
  private readonly NFCReaderSession _session;
  /// <summary>Retains the weakly referenced native delegate strongly for the whole session.</summary>
  private readonly NSObject _delegate;
  /// <summary>Ends pending native operations when session invalidation makes their callbacks unusable.</summary>
  private readonly TaskCompletionSource<NfcError> _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
  /// <summary>Publishes actual native release to the provider after pending operations can settle.</summary>
  private readonly Action<NfcError> _invalidated;
  /// <summary>Retains a boundary limitation until actual native invalidation confirms session release.</summary>
  private NfcError? _failure;

  /// <summary>Creates the exact native session with first-read invalidation explicitly disabled.</summary>
  /// <param name="backend">The prepared native reader type.</param>
  /// <param name="options">The polling families.</param>
  /// <param name="alertMessage">The resolved localized instruction displayed before detection.</param>
  /// <param name="active">Reports native didBecomeActive.</param>
  /// <param name="detected">Reports every candidate without arbitrary selection.</param>
  /// <param name="invalidated">Reports native didInvalidate with stable error classification.</param>
  internal CoreNfcReaderSession(NfcBackend backend, IosNfcScanOptions options, string alertMessage, Action active,
    Action<IIosNfcTag[]> detected, Action<NfcError> invalidated) {
    _invalidated = invalidated;
    if (backend == NfcBackend.IosNdefSession) {
      var callback = new NdefDelegate(this, active, detected);
      _delegate = callback;
      _session = new NFCNdefReaderSession(callback, DispatchQueue.MainQueue, invalidateAfterFirstRead: false);
    }
    else {
      var callback = new TagDelegate(this, active, detected);
      _delegate = callback;
      _session = new NFCTagReaderSession((NFCPollingOption)(ulong)options.Polling, callback, DispatchQueue.MainQueue);
    }
    _session.AlertMessage = alertMessage;
  }

  /// <inheritdoc />
  public void Begin() => _session.BeginSession();
  /// <inheritdoc />
  public void RestartPolling(string message) {
    _session.AlertMessage = message;
    if (_session is NFCNdefReaderSession ndef) ndef.RestartPolling();
    else ((NFCTagReaderSession)_session).RestartPolling();
  }
  /// <inheritdoc />
  public void SetAlertMessage(string message) => _session.AlertMessage = message;
  /// <inheritdoc />
  public void Invalidate() => _session.InvalidateSession();
  /// <inheritdoc />
  public void Invalidate(string errorMessage) => _session.InvalidateSession(errorMessage);
  /// <inheritdoc />
  public void Dispose() {
    _session.Dispose();
    _delegate.Dispose();
  }

  /// <summary>Reports actual invalidation before the owning provider releases native ownership.</summary>
  /// <param name="error">The native terminal NSError.</param>
  private void End(NSError error) {
    var mapped = _failure ?? IosNfcErrors.Map(error.Domain, (long)error.Code);
    if (_ended.TrySetResult(mapped)) _invalidated(mapped);
  }

  /// <summary>Converts native completion to an awaitable value and ends it promptly on actual session invalidation.</summary>
  /// <typeparam name="T">The copied managed response; a nullable type may represent a missing native reply.</typeparam>
  /// <param name="submit">Registers exactly one native completion callback.</param>
  /// <returns>The native result without blocking the session callback queue.</returns>
  /// <exception cref="NfcConnectionException">Native completion or native session invalidation reports an expected failure.</exception>
  internal async Task<T> CompleteAsync<T>(Action<Action<Func<T>, NSError?>> submit) {
    if (_ended.Task.IsCompleted)
      throw new NfcConnectionException(await _ended.Task.ConfigureAwait(false));
    var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
    submit((copyValue, error) => {
      if (_ended.Task.IsCompleted || completion.Task.IsCompleted) return;
      if (error is not null) completion.TrySetException(new NfcConnectionException(
        IosNfcErrors.Map(error.Domain, (long)error.Code)));
      else {
        try { completion.TrySetResult(copyValue()); }
        catch (Exception exception) {
          // Callback faults belong to the awaiting operation, not the native callback queue.
          completion.TrySetException(exception);
        }
      }
    });
    var winner = await Task.WhenAny(completion.Task, _ended.Task).ConfigureAwait(false);
    if (winner == completion.Task) return await completion.Task.ConfigureAwait(false);
    // Observe a late failure without allowing it to recommit an operation or become an unobserved exception.
    _ = completion.Task.ContinueWith(task => { _ = task.Exception; }, CancellationToken.None,
      TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    throw new NfcConnectionException(await _ended.Task.ConfigureAwait(false));
  }

  /// <summary>Connects exactly the original native object, keeping the selected connection alive for subsequent calls.</summary>
  /// <param name="ndef">The native NDEF view of the original candidate.</param>
  /// <param name="tag">The original tag-session candidate, or null for an NDEF reader session.</param>
  /// <returns>Native connection completion.</returns>
  internal Task<bool> ConnectAsync(INFCNdefTag ndef, INFCTag? tag) => CompleteAsync<bool>(callback => {
    if (_session is NFCNdefReaderSession reader) reader.ConnectToTag(ndef, error => callback(() => true, error));
    else ((NFCTagReaderSession)_session).ConnectTo(tag!, error => callback(() => true, error));
  });

  /// <summary>Ends a native boundary that cannot supply an operational handle, without fabricating discovery or early release.</summary>
  /// <param name="error">The actionable unsupported/malformed-native condition.</param>
  private void Fail(NfcError error) {
    _failure = error;
    _session.InvalidateSession();
  }

  /// <summary>Routes NDEF reader callbacks through the same operational discovery pipeline as native tag sessions.</summary>
  /// <param name="owner">The retained native reader lifetime.</param>
  /// <param name="active">The native activation ingress.</param>
  /// <param name="detected">The complete candidate-list ingress.</param>
  private sealed class NdefDelegate(CoreNfcReaderSession owner, Action active, Action<IIosNfcTag[]> detected)
    : NFCNdefReaderSessionDelegate {
    /// <inheritdoc />
    public override void DidBecomeActive(NFCNdefReaderSession session) => active();
    /// <inheritdoc />
    public override void DidInvalidate(NFCNdefReaderSession session, NSError error) => owner.End(error);
    /// <inheritdoc />
    public override void DidDetectTags(NFCNdefReaderSession session, INFCNdefTag[] tags) =>
      detected(tags.Select(tag => (IIosNfcTag)new CoreNfcTag(owner, tag, null)).ToArray());
    /// <inheritdoc />
    public override void DidDetect(NFCNdefReaderSession session, NFCNdefMessage[] messages) {
      // The iOS 13+ tag delegate above supplies operational handles; message-only callbacks cannot do that.
      owner.Fail(new(NfcErrorCode.Unsupported, "ios.ndef.messageOnlyCallback.noOperationalTag"));
    }
  }

  /// <summary>Maps native tag families exactly, without an Android raw-frame abstraction or Classic emulation.</summary>
  /// <param name="owner">The retained native reader lifetime.</param>
  /// <param name="active">The native activation ingress.</param>
  /// <param name="detected">The complete candidate-list ingress.</param>
  private sealed class TagDelegate(CoreNfcReaderSession owner, Action active, Action<IIosNfcTag[]> detected)
    : NFCTagReaderSessionDelegate {
    /// <inheritdoc />
    public override void DidBecomeActive(NFCTagReaderSession session) => active();
    /// <inheritdoc />
    public override void DidInvalidate(NFCTagReaderSession session, NSError error) => owner.End(error);
    /// <inheritdoc />
    public override void DidDetectTags(NFCTagReaderSession session, INFCTag[] tags) {
      var candidates = new List<IIosNfcTag>();
      foreach (var tag in tags) {
        if (NdefTag(tag) is not { } ndef) {
          owner.Fail(new(NfcErrorCode.Unsupported, "ios.native.tagFamily.unsupported"));
          return;
        }
        candidates.Add(new CoreNfcTag(owner, ndef, tag));
      }
      detected(candidates.ToArray());
    }

    /// <summary>Obtains the exact native protocol's NDEF view, rather than inferring support from a UID.</summary>
    /// <param name="tag">The original native candidate.</param>
    /// <returns>The native family-specific NDEF view, or null for an unknown family; support is queried separately.</returns>
    private static INFCNdefTag? NdefTag(INFCTag tag) => tag.Type switch {
      NFCTagType.Iso7816Compatible => tag.AsNFCIso7816Tag!,
      NFCTagType.Iso15693 => tag.AsNFCIso15693Tag!,
      NFCTagType.FeliCa => tag.AsNFCFeliCaTag!,
      NFCTagType.MiFare => tag.AsNFCMiFareTag!,
      _ => null
    };
  }
}

/// <summary>Adapts native NDEF, ISO 7816, ISO 15693 and FeliCa completions,
///   retaining the original selection until its system session ends.</summary>
/// <param name="session">The native session owning all command completions.</param>
/// <param name="ndef">The exact native NDEF boundary; status is queried before publication.</param>
/// <param name="tag">The native tag candidate, or null for NDEF-only sessions.</param>
internal sealed class CoreNfcTag(CoreNfcReaderSession session, INFCNdefTag ndef, INFCTag? tag) : IIosNfcTag {
  /// <summary>Records successful native connection without repeatedly reconnecting between logical operations.</summary>
  private bool _connected;
  /// <inheritdoc />
  public bool SupportsIso7816 => tag?.Type == NFCTagType.Iso7816Compatible;
  /// <inheritdoc />
  public bool SupportsIso15693 => tag?.Type == NFCTagType.Iso15693;
  /// <inheritdoc />
  public byte? Iso15693ManufacturerCode => SupportsIso15693 && tag!.AsNFCIso15693Tag is { } iso
    && iso.IcManufacturerCode <= byte.MaxValue ? (byte)iso.IcManufacturerCode : null;
  /// <inheritdoc />
  public NfcTagSnapshot Snapshot { get; } = CreateSnapshot(tag);
  /// <inheritdoc />
  public async Task ConnectAsync() {
    if (_connected) return;
    await session.ConnectAsync(ndef, tag).ConfigureAwait(false);
    _connected = true;
  }
  /// <inheritdoc />
  public Task<NfcNdefStatus> QueryStatusAsync() => session.CompleteAsync<NfcNdefStatus>(callback =>
    ndef.QueryNdefStatus((status, capacity, error) => callback(() => ToPortableStatus(status, capacity), error)));

  /// <summary>Copies a native NDEF status query into a live portable status.</summary>
  /// <param name="status">The native NDEF support and writability.</param>
  /// <param name="capacity">The native NDEF capacity in bytes.</param>
  /// <returns>The portable status; a capacity beyond <see cref="int.MaxValue" /> is reported as unknown.</returns>
  /// <exception cref="NfcConnectionException">The native status value is not defined.</exception>
  private static NfcNdefStatus ToPortableStatus(NFCNdefStatus status, nuint capacity) {
    if (status is not (NFCNdefStatus.NotSupported or NFCNdefStatus.ReadOnly or NFCNdefStatus.ReadWrite))
      throw new NfcConnectionException(new(NfcErrorCode.InvalidData, "ios.ndef.nativeStatus.invalid"));
    int? bytes = capacity <= int.MaxValue ? (int)capacity : null;
    if (status == NFCNdefStatus.NotSupported)
      return new(NfcNdefSupport.Unsupported, null, bytes, null, NfcDataProvenance.Live);
    return new(NfcNdefSupport.Supported, status == NFCNdefStatus.ReadWrite, bytes, null, NfcDataProvenance.Live);
  }
  /// <inheritdoc />
  /// <remarks>A zero-length message completion is a live absence of data, matching the portable contract and Android.</remarks>
  public Task<NfcNdefData> ReadAsync() => session.CompleteAsync<NfcNdefData>(callback =>
    ndef.ReadNdef((message, error) => callback(() => new(NfcDataProvenance.Live,
      CoreNfcNdefConversion.ToPortable(message)),
      error is not null && IosNfcErrors.IsEmptyNdefMessage(error.Domain, (long)error.Code) ? null : error)));
  /// <inheritdoc />
  public int GetWriteLength(NfcNdefMessage message) {
    using var prepared = Prepare(message);
    return checked((int)prepared.Length);
  }
  /// <inheritdoc />
  public async Task WriteAsync(NfcNdefMessage message) {
    using var prepared = Prepare(message);
    await session.CompleteAsync<bool>(callback => ndef.WriteNdef(prepared, error => callback(() => true, error)))
      .ConfigureAwait(false);
  }
  /// <inheritdoc />
  public Task MakeReadOnlyAsync() =>
    session.CompleteAsync<bool>(callback => ndef.WriteLock(error => callback(() => true, error)));
  /// <inheritdoc />
  public async Task<NfcApduResponse> SendAsync(NfcApduCommand command) {
    var iso = tag?.AsNFCIso7816Tag
      ?? throw new NfcConnectionException(new(NfcErrorCode.Unsupported, "ios.iso7816.nativeTagRequired"));
    using var data = NSData.FromArray(command.Data.ToArray());
    using var apdu = new NFCIso7816Apdu(command.Class, command.Instruction, command.P1, command.P2,
      data, command.ExpectedResponseLength ?? -1);
    return await session.CompleteAsync<NfcApduResponse>(callback => iso.SendCommand(apdu,
      (response, sw1, sw2, error) => callback(() => new(
        response is not null ? response.ToArray().ToImmutableArray()
          : throw new NfcConnectionException(new(NfcErrorCode.InvalidData, "iso7816.response.missing")),
        sw1, sw2), error)))
      .ConfigureAwait(false);
  }
  /// <inheritdoc />
  public Task<NfcIso15693Response> ReadSingleBlockAsync(byte requestFlags, byte blockNumber) {
    var iso = Iso15693Tag();
    return session.CompleteAsync<NfcIso15693Response>(callback => iso.ReadSingleBlock(
      (NFCIso15693RequestFlag)requestFlags, blockNumber, (data, error) => CompleteIso15693(callback, error,
        () => IosIso15693.Success(data is not null ? data.ToArray().ToImmutableArray()
          : throw new NfcConnectionException(new(NfcErrorCode.InvalidData, "protocol.response.missing"))))));
  }
  /// <inheritdoc />
  public async Task<NfcIso15693Response> WriteSingleBlockAsync(byte requestFlags, byte blockNumber, ImmutableArray<byte> data) {
    var iso = Iso15693Tag();
    using var block = NSData.FromArray(data.ToArray());
    return await session.CompleteAsync<NfcIso15693Response>(callback => iso.WriteSingleBlock(
      (NFCIso15693RequestFlag)requestFlags, blockNumber, block,
      error => CompleteIso15693(callback, error, () => IosIso15693.Success([])))).ConfigureAwait(false);
  }
  /// <inheritdoc />
  public async Task<NfcIso15693Response> CustomCommandAsync(byte requestFlags, byte commandCode,
    ImmutableArray<byte> parameters) {
    var iso = Iso15693Tag();
    using var request = NSData.FromArray(parameters.ToArray());
    return await session.CompleteAsync<NfcIso15693Response>(callback => iso.CustomCommand(
      (NFCIso15693RequestFlag)requestFlags, commandCode, request, (data, error) => CompleteIso15693(callback, error,
        () => IosIso15693.Success(data is not null ? data.ToArray().ToImmutableArray() : [])))).ConfigureAwait(false);
  }

  /// <inheritdoc />
  public bool SupportsFeliCa => tag?.Type == NFCTagType.FeliCa;
  /// <inheritdoc />
  public async Task<NfcFeliCaResponse> ReadWithoutEncryptionAsync(ImmutableArray<ImmutableArray<byte>> serviceCodeList,
    ImmutableArray<ImmutableArray<byte>> blockList) {
    var felica = FeliCaTag();
    var services = ToNative(serviceCodeList);
    var blocks = ToNative(blockList);
    try {
      return await session.CompleteAsync<NfcFeliCaResponse>(callback => felica.ReadWithoutEncryption(services, blocks,
        (flag1, flag2, data, error) => callback(() => ToFeliCaResponse(flag1, flag2, data, blockList.Length, false), error)))
        .ConfigureAwait(false);
    }
    finally {
      foreach (var item in services.Concat(blocks)) item.Dispose();
    }
  }
  /// <inheritdoc />
  public async Task<NfcFeliCaResponse> WriteWithoutEncryptionAsync(ImmutableArray<ImmutableArray<byte>> serviceCodeList,
    ImmutableArray<ImmutableArray<byte>> blockList, ImmutableArray<byte> data) {
    var felica = FeliCaTag();
    var services = ToNative(serviceCodeList);
    var blocks = ToNative(blockList);
    var content = ToNative([.. Enumerable.Range(0, blockList.Length)
      .Select(index => data.Slice(index * FeliCaCodec.BlockLength, FeliCaCodec.BlockLength))]);
    try {
      return await session.CompleteAsync<NfcFeliCaResponse>(callback => felica.WriteWithoutEncryption(services, blocks,
        content, (flag1, flag2, error) => callback(() => ToFeliCaResponse(flag1, flag2, null, blockList.Length, true), error)))
        .ConfigureAwait(false);
    }
    finally {
      foreach (var item in services.Concat(blocks).Concat(content)) item.Dispose();
    }
  }

  /// <inheritdoc />
  public bool SupportsMifareUltralight => tag?.Type == NFCTagType.MiFare
    && tag.AsNFCMiFareTag is { } mifare && mifare.MifareFamily == NFCMiFareFamily.Ultralight;
  /// <inheritdoc />
  public async Task<ImmutableArray<byte>?> SendMifareCommandAsync(ImmutableArray<byte> command) {
    var mifare = SupportsMifareUltralight ? tag!.AsNFCMiFareTag : null;
    if (mifare is null) throw new NfcConnectionException(new(NfcErrorCode.Unsupported, "ios.mifare.nativeTagRequired"));
    using var packet = NSData.FromArray(command.ToArray());
    return await session.CompleteAsync<ImmutableArray<byte>?>(callback => mifare.SendMiFareCommand(packet,
      (response, error) => callback(() => response is null ? null : response.ToArray().ToImmutableArray(), error)))
      .ConfigureAwait(false);
  }

  /// <summary>Gets the native FeliCa view of the original candidate, never an IDm-based lookup.</summary>
  /// <returns>The native FeliCa tag.</returns>
  /// <exception cref="NfcConnectionException">The candidate's native type is not FeliCa.</exception>
  private INFCFeliCaTag FeliCaTag() => SupportsFeliCa && tag!.AsNFCFeliCaTag is { } felica ? felica
    : throw new NfcConnectionException(new(NfcErrorCode.Unsupported, "ios.felica.nativeTagRequired"));

  /// <summary>Copies native status flags and ordered blocks into a portable response after checking its shape.</summary>
  /// <param name="statusFlag1">The first native tag status flag.</param>
  /// <param name="statusFlag2">The second native tag status flag.</param>
  /// <param name="blocks">The native read blocks, or null for a write or a tag status error.</param>
  /// <param name="blockCount">The requested number of blocks.</param>
  /// <param name="write">Whether the request was a write.</param>
  /// <returns>The validated portable response.</returns>
  private static NfcFeliCaResponse ToFeliCaResponse(nint statusFlag1, nint statusFlag2, NSData[]? blocks, int blockCount,
    bool write) {
    if (statusFlag1 is < 0 or > byte.MaxValue || statusFlag2 is < 0 or > byte.MaxValue)
      throw new NfcConnectionException(new(NfcErrorCode.InvalidData, "felica.response.invalid"));
    var data = blocks is null ? [] : blocks.SelectMany(block => block.ToArray()).ToImmutableArray();
    return FeliCaCodec.ValidateResponse(new((byte)statusFlag1, (byte)statusFlag2, data), blockCount, write);
  }

  /// <summary>Creates native copies of encoded service-code or block-list elements.</summary>
  /// <param name="elements">The encoded elements.</param>
  /// <returns>Owned native data objects that the caller disposes after the call has been issued.</returns>
  private static NSData[] ToNative(ImmutableArray<ImmutableArray<byte>> elements) =>
    [.. elements.Select(element => NSData.FromArray(element.ToArray()))];

  /// <summary>Gets the native ISO 15693 view of the original candidate, never a UID-based lookup.</summary>
  /// <returns>The native ISO 15693 tag.</returns>
  /// <exception cref="NfcConnectionException">The candidate's native type is not ISO 15693.</exception>
  private INFCIso15693Tag Iso15693Tag() => SupportsIso15693 && tag!.AsNFCIso15693Tag is { } iso ? iso
    : throw new NfcConnectionException(new(NfcErrorCode.Unsupported, "ios.iso15693.nativeTagRequired"));

  /// <summary>Returns tag rejections as protocol data and leaves other native failures to the shared error mapping.</summary>
  /// <param name="callback">The single native completion of the pending operation.</param>
  /// <param name="error">The native completion error, if any.</param>
  /// <param name="success">Copies an error-free native reply.</param>
  private static void CompleteIso15693(Action<Func<NfcIso15693Response>, NSError?> callback, NSError? error,
    Func<NfcIso15693Response> success) {
    // The binding places this still-current Core NFC userInfo key on the deprecated ISO 15693 reader session class.
#pragma warning disable CA1422
    var tagError = error?.UserInfo?[NFCIso15693ReaderSession.TagResponseErrorKey] as NSNumber;
#pragma warning restore CA1422
    if (tagError is null) callback(success, error);
    else callback(() => IosIso15693.Rejection(tagError.Int64Value)!, null);
  }

  /// <summary>Creates a native complete message without mutating the tag or approximating native serialized length.</summary>
  /// <param name="message">The validated portable message.</param>
  /// <returns>The owned native message.</returns>
  /// <exception cref="NfcConnectionException">Core NFC cannot represent the supplied complete NDEF message.</exception>
  private static NFCNdefMessage Prepare(NfcNdefMessage message) {
    using var data = NSData.FromArray(NfcNdefSerializer.Serialize(message));
    return NFCNdefMessage.Create(data)
      ?? throw new NfcConnectionException(new(NfcErrorCode.InvalidData, "ios.ndef.nativeMessage.invalid"));
  }

  /// <summary>Copies native identifier and protocol identity without guessing command support or cached NDEF data.</summary>
  /// <param name="tag">The actual native family, or null for an NDEF-only reader.</param>
  /// <returns>The immutable pre-inspection discovery data.</returns>
  private static NfcTagSnapshot CreateSnapshot(INFCTag? tag) {
    var identifier = tag?.Type switch {
      NFCTagType.Iso7816Compatible => tag.AsNFCIso7816Tag!.Identifier.ToArray(),
      NFCTagType.Iso15693 => tag.AsNFCIso15693Tag!.Identifier.ToArray(),
      NFCTagType.FeliCa => tag.AsNFCFeliCaTag!.CurrentIdm.ToArray(),
      NFCTagType.MiFare => tag.AsNFCMiFareTag!.Identifier.ToArray(),
      _ => []
    };
    NfcProtocol[] protocols = tag?.Type switch {
      NFCTagType.Iso7816Compatible => [NfcProtocol.Iso7816],
      NFCTagType.Iso15693 => [NfcProtocol.Iso15693],
      NFCTagType.FeliCa => [NfcProtocol.FeliCa],
      NFCTagType.MiFare => [NfcProtocol.Mifare],
      _ => []
    };
    return new(identifier, [tag is null ? "CoreNFC.NFCNDEFTag" : $"CoreNFC.{tag.Type}"], protocols,
      new(NfcNdefSupport.NotInspected, null, null, null, NfcDataProvenance.NotInspected),
      new(NfcDataProvenance.NotInspected, null));
  }
}
