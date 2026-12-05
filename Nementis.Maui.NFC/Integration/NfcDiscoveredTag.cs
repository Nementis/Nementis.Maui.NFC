namespace Nementis.Maui.NFC;

/// <summary>Owns one immutable discovery lifetime independently of RF presence or native connection state.</summary>
/// <param name="sessionId">The scan session owning this handle.</param>
/// <param name="snapshot">The immutable discovery data; this is not a live connection.</param>
internal class NfcDiscoveredTag(Guid sessionId, NfcTagSnapshot snapshot) : INfcTag {
  /// <summary>Stores validity separately from radio presence, which discovery cannot guarantee.</summary>
  private NfcError? _lifetimeError;

  /// <inheritdoc />
  public Guid Id { get; } = Guid.NewGuid();
  /// <inheritdoc />
  public Guid SessionId { get; } = sessionId;
  /// <inheritdoc />
  public bool IsValid => LifetimeError is null;
  /// <summary>Gets the first committed lifetime failure for use by connection workers.</summary>
  internal NfcError? LifetimeError => Volatile.Read(ref _lifetimeError);
  /// <inheritdoc />
  public virtual NfcTagSnapshot Snapshot { get; } = snapshot;
  /// <inheritdoc />
  public virtual NfcCapabilitySnapshot Capabilities { get; } = new(
    Enum.GetValues<NfcFeature>().Select(feature => new NfcFeatureCapability(
      feature, NfcImplementationSupport.NotImplemented, NfcAvailability.Unknown, "tag.operations.notImplemented")));

  /// <summary>Overlays live ownership on immutable implementation facts without promoting absent or unimplemented operations.</summary>
  /// <param name="report">The discovery's immutable feature facts and diagnostics.</param>
  /// <param name="services">The same session and connection gate used for actual operation admission.</param>
  /// <returns>A new immutable snapshot reflecting invalidation, resource quarantine or a competing connection.</returns>
  protected NfcCapabilitySnapshot ReportCapabilities(NfcCapabilitySnapshot report, NfcTagContext services) {
    var lifetime = LifetimeError ?? services.LifetimeError();
    var error = lifetime ?? services.Connections.Error;
    if (error is null) return report;
    var availability = GetRestrictedAvailability(lifetime, error);
    return new(report.Features.Select(feature =>
      feature.Support is NfcImplementationSupport.Native or NfcImplementationSupport.Adapted
        && (lifetime is not null || feature.Availability == NfcAvailability.Ready)
        ? feature with { Availability = availability, ReasonCode = error.ReasonCode } : feature),
      report.Diagnostics, report.Discovery);
  }

  /// <summary>Selects the availability that live ownership imposes on implemented features.</summary>
  /// <param name="lifetime">The committed tag or session lifetime failure, if any.</param>
  /// <param name="error">The lifetime failure or the connection gate's quarantine or competing-access failure.</param>
  /// <returns>Invalidated after the lifetime ended, restricted by quarantine, and otherwise busy.</returns>
  private static NfcAvailability GetRestrictedAvailability(NfcError? lifetime, NfcError error) {
    if (lifetime is not null) return NfcAvailability.TagInvalidated;
    return error.Code == NfcErrorCode.ResourceFailure ? NfcAvailability.Restricted : NfcAvailability.Busy;
  }

  /// <summary>Maps the condition ending a discovery lifetime to the error code committed without a native failure.</summary>
  /// <param name="reason">The lifecycle or tag condition ending this discovery.</param>
  /// <returns>The committed error code.</returns>
  private static NfcErrorCode GetLifetimeErrorCode(NfcInvalidationReason reason) => reason switch {
    NfcInvalidationReason.TagLost => NfcErrorCode.TagLost,
    NfcInvalidationReason.OwnerChanged or NfcInvalidationReason.Reconfigured or NfcInvalidationReason.Replaced
      => NfcErrorCode.InvalidTag,
    _ => NfcErrorCode.SessionEnded
  };
  /// <inheritdoc />
  public event EventHandler<NfcInvalidatedEventArgs>? Invalidated;

  /// <inheritdoc />
  public virtual TProtocol? GetProtocol<TProtocol>() where TProtocol : class, INfcTagProtocol => null;

  /// <summary>Ends the handle before any application invalidation subscriber is invoked.</summary>
  /// <param name="reason">The lifecycle or tag condition ending this discovery.</param>
  /// <param name="error">The native failure, when one is available.</param>
  /// <returns>True only for the first lifetime transition.</returns>
  internal virtual bool Invalidate(NfcInvalidationReason reason, NfcError? error = null) =>
    Interlocked.CompareExchange(ref _lifetimeError,
      error ?? new NfcError(GetLifetimeErrorCode(reason), "tag.lifetime.ended"), null) is null;

  /// <summary>Publishes an already committed lifetime end on the owning dispatcher.</summary>
  /// <param name="reason">The condition ending this discovery lifetime.</param>
  internal void RaiseInvalidated(NfcInvalidationReason reason) =>
    Invalidated?.Invoke(this, new(SessionId, Id, reason));
}
