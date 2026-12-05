namespace Nementis.Maui.NFC;

/// <summary>
///   Identifies an expected NFC failure without requiring applications to parse native exception messages.
/// </summary>
public enum NfcErrorCode {
  /// <summary>The required NFC hardware or service is currently unavailable.</summary>
  NotAvailable,
  /// <summary>Host configuration or requested scan settings prevent the operation.</summary>
  Configuration,
  /// <summary>The platform, provider, tag or selected technology does not support the operation.</summary>
  Unsupported,
  /// <summary>A competing session, connection or operation already owns the required resources.</summary>
  Busy,
  /// <summary>The supplied tag handle is invalid for the current discovery lifetime.</summary>
  InvalidTag,
  /// <summary>The session that owns the requested operation has ended.</summary>
  SessionEnded,
  /// <summary>The tag left radio range or its native connection was lost.</summary>
  TagLost,
  /// <summary>The tag rejected the supplied authentication credentials.</summary>
  AuthenticationFailed,
  /// <summary>The supplied or received NFC data violates the applicable format constraints.</summary>
  InvalidData,
  /// <summary>The serialized message or command exceeds a known tag or transport limit.</summary>
  CapacityExceeded,
  /// <summary>The requested mutation cannot be performed because the tag is read-only.</summary>
  ReadOnly,
  /// <summary>A native input/output operation failed without a more specific classification.</summary>
  IoFailure,
  /// <summary>The operation exceeded its supported native timeout or managed deadline.</summary>
  Timeout,
  /// <summary>Cancellation won the race to commit the operation's final outcome.</summary>
  Cancelled,
  /// <summary>A required resource could not be acquired, released or confirmed safe to reuse.</summary>
  ResourceFailure
}

/// <summary>
///   Describes an expected NFC failure using stable application codes and optional native diagnostic details.
/// </summary>
/// <param name="Code">The portable failure category used for application control flow.</param>
/// <param name="ReasonCode">The stable reason identifier that the host can map to localized guidance.</param>
/// <param name="NativeDomain">The native error domain, or null when no native domain is available.</param>
/// <param name="NativeCode">The native error code, or null when no native code is available.</param>
public sealed record NfcError(
  NfcErrorCode Code, string ReasonCode, string? NativeDomain = null, string? NativeCode = null) {
  /// <summary>
  ///   Gets the portable reason code used by cross-platform consumers for localization and shared control flow.
  ///   The platform-specific <see cref="ReasonCode"/> remains available for diagnostics.
  /// </summary>
  public string PortableReasonCode => NfcReasonCodes.FromError(Code, ReasonCode);
}

/// <summary>
///   Describes the known data effect independently of operation failure, cancellation or cleanup.
/// </summary>
public enum NfcMutationDisposition {
  /// <summary>No mutating native call was attempted.</summary>
  NotAttempted,
  /// <summary>The native mutation returned successfully; this does not guarantee transactional durability.</summary>
  Completed,
  /// <summary>A mutation may have reached the tag, but its final effect cannot be established.</summary>
  OutcomeUnknown
}

/// <summary>
///   Identifies the outcome of explicitly requested read-back verification without changing write disposition.
/// </summary>
public enum NfcVerificationState {
  /// <summary>The caller did not request read-back verification.</summary>
  NotRequested,
  /// <summary>The read-back data matched the requested write.</summary>
  Matched,
  /// <summary>The read-back data differed from the requested write.</summary>
  Mismatched,
  /// <summary>Verification was requested but could not produce a comparison.</summary>
  Unavailable
}

/// <summary>
///   Describes a write's read-back comparison separately from whether the native write completed.
/// </summary>
/// <param name="State">The verification outcome, including whether verification was requested.</param>
/// <param name="Error">The verification failure details, or null when none apply.</param>
public sealed record NfcVerification(
  NfcVerificationState State, NfcError? Error = null);

/// <summary>
///   Preserves known mutation, verification and cleanup effects even when the operation fails or is cancelled.
/// </summary>
/// <param name="Mutation">The known disposition of any mutating native call.</param>
/// <param name="Verification">The read-back outcome, or null when verification was not requested.</param>
/// <param name="CleanupError">The resource-release failure, or null when cleanup did not report a failure.</param>
public sealed record NfcOperationEffects(
  NfcMutationDisposition Mutation = NfcMutationDisposition.NotAttempted,
  NfcVerification? Verification = null,
  NfcError? CleanupError = null);

/// <summary>
///   Correlates a committed operation with its owning session and tag without exposing native handles.
/// </summary>
/// <param name="OperationId">The provider-allocated operation identity; results require a nonempty value.</param>
/// <param name="SessionId">The owning session identity, or null for operations outside a session.</param>
/// <param name="TagId">The discovered tag lifetime identity, or null for operations without a tag.</param>
public sealed record NfcOperationContext(Guid OperationId, Guid? SessionId = null, Guid? TagId = null) {
  /// <summary>
  ///   Creates a correlation context with a new operation identity and optional session and tag identities.
  /// </summary>
  /// <param name="sessionId">The owning session identity, or null when no session applies.</param>
  /// <param name="tagId">The discovered tag lifetime identity, or null when no tag applies.</param>
  /// <returns>A context containing a newly generated, nonempty operation identity.</returns>
  public static NfcOperationContext Create(Guid? sessionId = null, Guid? tagId = null) =>
    new(Guid.NewGuid(), sessionId, tagId);
}

/// <summary>
///   Represents a committed NFC outcome, including correlation, expected failure and known data effects.
///   Expected failures, including cancellation, are returned rather than thrown.
/// </summary>
public class NfcResult {
  /// <summary>Gets the operation identity and any owning session and tag identities.</summary>
  public NfcOperationContext Context { get; }
  /// <summary>Gets the expected failure details, or null when the operation succeeded.</summary>
  public NfcError? Error { get; }
  /// <summary>Gets the known mutation, verification and cleanup effects, including on failed operations.</summary>
  public NfcOperationEffects Effects { get; }
  /// <summary>Gets whether the operation has no committed failure; verification details remain separate.</summary>
  public bool IsSuccess => Error is null;

  /// <summary>
  ///   Initializes an outcome and validates its correlation and cleanup consistency.
  /// </summary>
  /// <param name="context">The non-null operation context with a nonempty operation identity.</param>
  /// <param name="error">The expected failure, or null to represent success.</param>
  /// <param name="effects">The known operation effects, or null to use an unattempted mutation with no failures.</param>
  /// <exception cref="ArgumentNullException">The <paramref name="context"/> is null.</exception>
  /// <exception cref="ArgumentException">
  ///   The operation identity is empty, or a successful outcome includes a cleanup failure.
  /// </exception>
  protected NfcResult(NfcOperationContext context, NfcError? error, NfcOperationEffects? effects) {
    ArgumentNullException.ThrowIfNull(context);
    if (context.OperationId == Guid.Empty) {
      throw new ArgumentException("An operation ID is required.", nameof(context));
    }
    Context = context;
    Error = error;
    Effects = effects ?? new();
    if (error is null && Effects.CleanupError is not null) {
      throw new ArgumentException("Failed cleanup cannot produce a successful result.", nameof(effects));
    }
  }

  /// <summary>
  ///   Creates a successful no-value outcome while retaining any known mutation or verification effects.
  /// </summary>
  /// <param name="context">The non-null correlation context with a nonempty operation identity.</param>
  /// <param name="effects">The known effects, or null to use the default effects.</param>
  /// <returns>A successful outcome with no expected failure.</returns>
  /// <exception cref="ArgumentNullException">The <paramref name="context"/> is null.</exception>
  /// <exception cref="ArgumentException">
  ///   The operation identity is empty, or <paramref name="effects"/> contains a cleanup failure.
  /// </exception>
  public static NfcResult Success(NfcOperationContext context, NfcOperationEffects? effects = null) =>
    new(context, null, effects);

  /// <summary>
  ///   Creates a failed no-value outcome without discarding known data effects or cleanup diagnostics.
  /// </summary>
  /// <param name="context">The non-null correlation context with a nonempty operation identity.</param>
  /// <param name="error">The non-null expected failure, including cancellation when applicable.</param>
  /// <param name="effects">The known effects, or null to use the default effects.</param>
  /// <returns>A failed outcome containing the supplied failure and effects.</returns>
  /// <exception cref="ArgumentNullException">The <paramref name="context"/> or <paramref name="error"/> is null.</exception>
  /// <exception cref="ArgumentException">The context's operation identity is empty.</exception>
  public static NfcResult Failure(
    NfcOperationContext context, NfcError error, NfcOperationEffects? effects = null) {
    ArgumentNullException.ThrowIfNull(error);
    return new(context, error, effects);
  }
}

/// <summary>
///   Represents a committed NFC outcome whose value is available only on success.
///   Failed operations retain correlation and data effects without exposing a success-shaped default value.
/// </summary>
/// <typeparam name="T">
///   The value type returned by a successful operation. <see cref="Success"/> always rejects null; a nullable
///   <typeparamref name="T"/> carries a successful null only when the result is created by <see cref="SuccessOrNull"/>.
/// </typeparam>
public sealed class NfcResult<T> : NfcResult {
  /// <summary>Stores the successful value, or the unused default value of a failed outcome.</summary>
  private readonly T? _value;
  /// <summary>
  ///   Gets the successful operation value; inspect <see cref="NfcResult.IsSuccess"/> before accessing it.
  ///   It is null only for a success explicitly created by <see cref="SuccessOrNull"/>.
  /// </summary>
  /// <exception cref="InvalidOperationException">The operation failed and therefore has no value.</exception>
  public T Value => IsSuccess ? _value! : throw new InvalidOperationException("The operation failed.");

  /// <summary>
  ///   Initializes the value-bearing outcome after a factory has selected success or failure.
  /// </summary>
  /// <param name="context">The correlation context validated by the base result constructor.</param>
  /// <param name="value">The successful value, or the unused default value for a failed outcome.</param>
  /// <param name="error">The expected failure, or null for success.</param>
  /// <param name="effects">The known operation effects, or null to use the default effects.</param>
  /// <exception cref="ArgumentNullException">The <paramref name="context"/> is null.</exception>
  /// <exception cref="ArgumentException">The operation identity or cleanup consistency is invalid.</exception>
  private NfcResult(NfcOperationContext context, T? value, NfcError? error, NfcOperationEffects? effects)
    : base(context, error, effects) {
    _value = value;
  }

  /// <summary>
  ///   Creates a successful outcome containing a non-null value and any known operation effects.
  /// </summary>
  /// <param name="context">The non-null correlation context with a nonempty operation identity.</param>
  /// <param name="value">The non-null value produced by the operation.</param>
  /// <param name="effects">The known effects, or null to use the default effects.</param>
  /// <returns>A successful outcome exposing <paramref name="value"/> through <see cref="Value"/>.</returns>
  /// <exception cref="ArgumentNullException">The <paramref name="context"/> or <paramref name="value"/> is null.</exception>
  /// <exception cref="ArgumentException">The operation identity is empty or the effects contain a cleanup failure.</exception>
  public static NfcResult<T> Success(
    NfcOperationContext context, T value, NfcOperationEffects? effects = null) {
    ArgumentNullException.ThrowIfNull(value);
    return new(context, value, null, effects);
  }

  /// <summary>
  ///   Creates a successful outcome whose value may be null, for operations where "nothing available" is an expected
  ///   success rather than a failure (for example, no pending launch entry). Prefer <see cref="Success"/> otherwise.
  /// </summary>
  /// <param name="context">The non-null correlation context with a nonempty operation identity.</param>
  /// <param name="value">The value produced by the operation, or null when the operation found nothing.</param>
  /// <param name="effects">The known effects, or null to use the default effects.</param>
  /// <returns>A successful outcome exposing <paramref name="value"/>, possibly null, through <see cref="Value"/>.</returns>
  /// <exception cref="ArgumentNullException">The <paramref name="context"/> is null.</exception>
  /// <exception cref="ArgumentException">The operation identity is empty or the effects contain a cleanup failure.</exception>
  public static NfcResult<T> SuccessOrNull(
    NfcOperationContext context, T? value, NfcOperationEffects? effects = null) =>
    new(context, value, null, effects);

  /// <summary>
  ///   Creates a failed outcome whose value is inaccessible while preserving correlation and known effects.
  /// </summary>
  /// <param name="context">The non-null correlation context with a nonempty operation identity.</param>
  /// <param name="error">The non-null expected failure.</param>
  /// <param name="effects">The known effects, or null to use the default effects.</param>
  /// <returns>A failed outcome whose <see cref="Value"/> accessor throws.</returns>
  /// <exception cref="ArgumentNullException">The <paramref name="context"/> or <paramref name="error"/> is null.</exception>
  /// <exception cref="ArgumentException">The context's operation identity is empty.</exception>
  public new static NfcResult<T> Failure(
    NfcOperationContext context, NfcError error, NfcOperationEffects? effects = null) {
    ArgumentNullException.ThrowIfNull(error);
    return new(context, default, error, effects);
  }
}
