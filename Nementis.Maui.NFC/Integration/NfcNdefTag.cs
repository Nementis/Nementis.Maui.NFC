namespace Nementis.Maui.NFC;

/// <summary>Defines the native NDEF boundary without inventing live status queries unsupported by the platform.</summary>
internal interface INfcNdefTechnology {
  /// <summary>Reads native support and limit metadata with its actual freshness.</summary>
  /// <returns>The native status snapshot, which may remain cached even while connected.</returns>
  NfcNdefStatus QueryStatus();
  /// <summary>Reads current NDEF through native I/O without consulting discovery cache.</summary>
  /// <returns>A copied current message, or null when the native live getter returns no message.</returns>
  NfcNdefMessage? Read();
  /// <summary>Constructs a native message before transmission so native serialization determines capacity.</summary>
  /// <param name="canonicalMessage">The validated complete portable wire message.</param>
  /// <returns>An owned, prepared message; preparation performs no write.</returns>
  INfcNdefWriteMessage PrepareWrite(byte[] canonicalMessage);
  /// <summary>Requests native irreversible locking once; false must never be reported as success.</summary>
  /// <returns>True only when native locking completed; false leaves the effect unconfirmed.</returns>
  bool MakeReadOnly();
  /// <summary>
  ///   Reads the NDEF message again after a write, bypassing NDEF state the native stack cached at discovery. Used only by
  ///   write verification when the ordinary read-back returns no message; never by live reads, and never writes.
  /// </summary>
  /// <param name="throwIfInterrupted">Rejects further native I/O once the operation has ended.</param>
  /// <param name="message">The freshly read message, or null when the tag holds none.</param>
  /// <returns>True when a fresh read was performed; false when the technology has no such mechanism.</returns>
  bool TryReadAfterWrite(Action throwIfInterrupted, out NfcNdefMessage? message) {
    message = null;
    return false;
  }
}

/// <summary>Owns a validated native message and its exact serialized size until one explicit write finishes.</summary>
internal interface INfcNdefWriteMessage : IDisposable {
  /// <summary>Gets the native serialized size including all record headers, type and identifier bytes.</summary>
  int Length { get; }
  /// <summary>Invokes exactly one native write without retrying, formatting or locking.</summary>
  void Write();
}

/// <summary>Implements NDEF reads/writes and separately requested irreversible locking over the shared connection engine.</summary>
/// <param name="tag">The exact discovered lifetime; never replaced through a UID lookup.</param>
/// <param name="services">The owning session's operation, disposal and resource services.</param>
/// <param name="factory">Creates only the tag's native NDEF transport on a worker.</param>
/// <param name="mapError">Classifies expected native boundary errors, leaving programming faults observable.</param>
internal sealed class NfcNdefTag(NfcDiscoveredTag tag, NfcTagContext services,
  Func<INfcConnectionTransport<INfcNdefTechnology>> factory, Func<Exception, NfcError?> mapError)
  : INfcNdefTag, INfcNdefReadOnlyTag {
  /// <inheritdoc />
  public Guid TagId => tag.Id;

  /// <inheritdoc />
  public Task<NfcResult<NfcNdefStatus>> QueryStatusAsync(CancellationToken cancellationToken = default) {
    services.ThrowIfDisposed();
    return services.Operations.ExecuteAsync((context, token) =>
      WithConnectionAsync(context, (native, _) => native.QueryStatus(), token),
      tag.SessionId, TagId, cancellationToken);
  }

  /// <inheritdoc />
  public Task<NfcResult<NfcNdefData>> ReadAsync(CancellationToken cancellationToken = default) {
    services.ThrowIfDisposed();
    return services.Operations.ExecuteAsync((context, token) =>
      WithConnectionAsync(context, (native, _) => new NfcNdefData(NfcDataProvenance.Live, ReadLive(native)), token),
      tag.SessionId, TagId, cancellationToken);
  }

  /// <inheritdoc />
  public Task<NfcResult> MakeReadOnlyAsync(CancellationToken cancellationToken = default) {
    services.ThrowIfDisposed();
    return services.Operations.ExecuteAsync(async (context, token) => {
      var result = await WithConnectionAsync(context, (native, progress) => {
        var status = native.QueryStatus();
        if (status.CanMakeReadOnly != true) {
          throw new NfcConnectionException(new(NfcErrorCode.Unsupported, "ndef.readOnly.notSupported"));
        }
        if (status.IsWritable == false) {
          throw new NfcConnectionException(new(NfcErrorCode.ReadOnly, "ndef.readOnly.alreadyReadOnly"));
        }
        progress.BeginMutation();
        if (!native.MakeReadOnly()) {
          throw new NfcConnectionException(new(NfcErrorCode.IoFailure, "ndef.readOnly.nativeRejected"));
        }
        progress.CompleteMutation();
        return true;
      }, token).ConfigureAwait(false);
      if (result.Effects.Mutation != NfcMutationDisposition.NotAttempted)
        NfcTagOperation.EndTag(tag, services, NfcInvalidationReason.Reconfigured);
      return result.IsSuccess ? NfcResult.Success(context, result.Effects)
        : NfcResult.Failure(context, result.Error!, result.Effects);
    }, tag.SessionId, TagId, cancellationToken);
  }

  /// <inheritdoc />
  public Task<NfcResult> WriteAsync(NfcNdefMessage message, NfcNdefWriteOptions options,
    CancellationToken cancellationToken = default) {
    ArgumentNullException.ThrowIfNull(message);
    ArgumentNullException.ThrowIfNull(options);
    services.ThrowIfDisposed();
    var bytes = NfcNdefSerializer.Serialize(message);
    return services.Operations.ExecuteAsync(async (context, token) => {
      var result = await WithConnectionAsync(context, (native, progress) => {
        if (options.VerifyAfterWrite) progress.SetVerification(new(NfcVerificationState.Unavailable));
        using var prepared = native.PrepareWrite(bytes);
        var status = native.QueryStatus();
        if (status.IsWritable == false) throw new NfcConnectionException(new(NfcErrorCode.ReadOnly, "ndef.write.readOnly"));
        if (status.CapacityBytes is { } capacity && prepared.Length > capacity) {
          throw new NfcConnectionException(new(NfcErrorCode.CapacityExceeded, "ndef.write.capacity"));
        }
        progress.BeginMutation();
        prepared.Write();
        progress.CompleteMutation();
        if (options.VerifyAfterWrite) Verify(native, bytes, progress);
        return true;
      }, token).ConfigureAwait(false);
      return result.IsSuccess ? NfcResult.Success(context, result.Effects)
        : NfcResult.Failure(context, result.Error!, result.Effects);
    }, tag.SessionId, TagId, cancellationToken);
  }

  /// <summary>Compares complete logical record bytes after exactly one write, preserving native failures separately.</summary>
  /// <param name="native">The still-connected NDEF boundary used for both write and read-back.</param>
  /// <param name="expected">The validated canonical message, including binary type and identifier fields.</param>
  /// <param name="progress">The committed write and verification milestones.</param>
  /// <exception cref="NfcConnectionException">Verification failed, or the operation was interrupted.</exception>
  /// <remarks>
  ///   The written message is never empty, so a read-back with no message cannot prove a mismatch: the Android 16 NXP
  ///   stack answers from the NDEF length cached at discovery without tag I/O. The technology then reads the message
  ///   once more around that cache; if the tag still yields no message the result is
  ///   <see cref="NfcVerificationState.Unavailable"/>, not <see cref="NfcVerificationState.Mismatched"/>.
  /// </remarks>
  private void Verify(INfcNdefTechnology native, byte[] expected, NfcOperationProgress progress) {
    progress.ThrowIfInterrupted();
    NfcNdefMessage? actual;
    try {
      actual = ReadLive(native);
      if (actual is null && native.TryReadAfterWrite(progress.ThrowIfInterrupted, out var fresh)) {
        progress.ThrowIfInterrupted();
        actual = Validate(fresh);
      }
    }
    catch (Exception exception) when (mapError(exception) is not null || exception is NfcConnectionException) {
      var error = exception is NfcConnectionException boundary ? boundary.Error : mapError(exception)!;
      progress.SetVerification(new(NfcVerificationState.Unavailable, error));
      throw;
    }
    if (actual is null) {
      var unavailable = new NfcError(NfcErrorCode.IoFailure, "ndef.verify.unavailable");
      progress.SetVerification(new(NfcVerificationState.Unavailable, unavailable));
      throw new NfcConnectionException(unavailable);
    }
    var matches = NfcNdefSerializer.Serialize(actual).AsSpan().SequenceEqual(expected);
    var mismatch = matches ? null : new NfcError(NfcErrorCode.InvalidData, "ndef.verify.mismatch");
    progress.SetVerification(new(matches ? NfcVerificationState.Matched : NfcVerificationState.Mismatched, mismatch));
    if (mismatch is not null) throw new NfcConnectionException(mismatch);
  }

  /// <summary>Validates copied native records without converting malformed live data into a cache fallback.</summary>
  /// <param name="native">The connected live-read boundary.</param>
  /// <returns>A validated message, or the native absence of a message.</returns>
  /// <exception cref="NfcConnectionException">Native records cannot represent a valid complete NDEF message.</exception>
  private static NfcNdefMessage? ReadLive(INfcNdefTechnology native) => Validate(native.Read());

  /// <summary>Rejects copied native records that cannot form a valid complete NDEF message.</summary>
  /// <param name="message">The native message, or null for its absence.</param>
  /// <returns>The same message, or null.</returns>
  /// <exception cref="NfcConnectionException">The records cannot represent a valid complete NDEF message.</exception>
  private static NfcNdefMessage? Validate(NfcNdefMessage? message) {
    if (message is null) return null;
    try {
      NfcNdefSerializer.GetSerializedLength(message);
    }
    catch (ArgumentException) {
      throw new NfcConnectionException(new(NfcErrorCode.InvalidData, "ndef.read.invalid"));
    }
    return message;
  }

  /// <summary>Acquires, uses and releases one NDEF lease inside one observed public operation.</summary>
  /// <typeparam name="T">The public operation's successful value type.</typeparam>
  /// <param name="context">The single correlation shared by connect, command and cleanup.</param>
  /// <param name="operation">The synchronous worker operation and its effect milestones.</param>
  /// <param name="token">Cancels acquisition or I/O through independently scheduled native close.</param>
  /// <returns>The final operation result, including cleanup failures without losing known data effects.</returns>
  private Task<NfcResult<T>> WithConnectionAsync<T>(NfcOperationContext context,
    Func<INfcNdefTechnology, NfcOperationProgress, T> operation, CancellationToken token) where T : notnull =>
    NfcTagOperation.RunAsync(tag, services, factory, mapError, context, operation, token);
}
