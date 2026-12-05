namespace Nementis.Maui.NFC;

/// <summary>Managed ownership facts that restrict or refine the provider's native capability report.</summary>
/// <param name="Quarantine">The unresolved native cleanup failure, if any.</param>
/// <param name="ConnectionError">The retained connection cleanup failure, if any.</param>
/// <param name="ConnectionsBusy">Whether a tag connection or its cleanup is still outstanding.</param>
/// <param name="NativeReleasePending">Whether asynchronous native session release has not completed yet.</param>
/// <param name="SessionState">The current session's state, or null without a current session.</param>
/// <param name="SessionOptions">The current session's effective options, or null without a current session.</param>
internal readonly record struct NfcOwnershipStatus(
  NfcError? Quarantine, NfcError? ConnectionError, bool ConnectionsBusy, bool NativeReleasePending,
  NfcSessionState? SessionState, NfcEffectiveScanOptions? SessionOptions);

/// <summary>Aggregates native capabilities with managed ownership state and publishes only semantic changes.</summary>
/// <param name="initial">The snapshot reported before any ownership restriction applies.</param>
internal sealed class NfcCapabilityAggregator(NfcCapabilitySnapshot initial) {
  private volatile NfcCapabilitySnapshot _current = initial;

  /// <summary>Gets the last published snapshot.</summary>
  public NfcCapabilitySnapshot Current => _current;

  /// <summary>Recomputes the snapshot and replaces <see cref="Current"/> when it differs semantically.</summary>
  /// <param name="native">The provider's current native report.</param>
  /// <param name="status">The managed ownership facts.</param>
  /// <param name="previous">The snapshot that was current before this update.</param>
  /// <returns>True when a different snapshot was published.</returns>
  public bool TryUpdate(NfcCapabilitySnapshot native, NfcOwnershipStatus status, out NfcCapabilitySnapshot previous) {
    var snapshot = Compose(native, status);
    previous = _current;
    if (previous.SemanticallyEquals(snapshot)) return false;
    _current = snapshot;
    return true;
  }

  /// <summary>Combines native availability with session ownership, retained cleanup and the effective discovery policy.</summary>
  /// <param name="native">The provider's current native report.</param>
  /// <param name="status">The managed ownership facts.</param>
  /// <returns>The snapshot visible to applications.</returns>
  internal static NfcCapabilitySnapshot Compose(NfcCapabilitySnapshot native, NfcOwnershipStatus status) {
    var snapshot = native;
    if (GetAvailability(status) is { } availability) snapshot = Restrict(snapshot, status, availability);
    if (status.SessionOptions is { } effective) snapshot = ApplySession(snapshot, effective, status.SessionState);
    return snapshot;
  }

  /// <summary>Applies the ownership restriction to the restricted features of a snapshot.</summary>
  /// <param name="snapshot">The snapshot to restrict.</param>
  /// <param name="status">The managed ownership facts.</param>
  /// <param name="availability">The ownership restriction from <see cref="GetAvailability"/>.</param>
  /// <returns>The snapshot with the restricted features' availability and reason replaced.</returns>
  private static NfcCapabilitySnapshot Restrict(NfcCapabilitySnapshot snapshot, NfcOwnershipStatus status,
    NfcAvailability availability) {
    var reasonCode = status.Quarantine?.ReasonCode ?? status.ConnectionError?.ReasonCode ?? availability switch {
      NfcAvailability.Busy => "session.busy",
      NfcAvailability.Suspended => "session.suspended",
      _ => "session.restricted"
    };
    return new(snapshot.Features.Select(feature => IsRestricted(feature, availability, status.ConnectionsBusy)
        ? feature with { Availability = availability, ReasonCode = reasonCode } : feature),
      snapshot.Diagnostics, snapshot.Discovery);
  }

  /// <summary>Applies the current session's effective discovery policy and limitations to a snapshot.</summary>
  /// <param name="snapshot">The snapshot to refine.</param>
  /// <param name="effective">The current session's effective options.</param>
  /// <param name="state">The current session's state.</param>
  /// <returns>The snapshot with the session's discovery behavior and limitation diagnostics.</returns>
  private static NfcCapabilitySnapshot ApplySession(NfcCapabilitySnapshot snapshot, NfcEffectiveScanOptions effective,
    NfcSessionState? state) =>
    new(snapshot.Features, snapshot.Diagnostics.Concat(effective.Limitations.Select(code =>
      new NfcCapabilityDiagnostic(code, NfcCapabilityDiagnosticKind.Limitation, NfcFeature.Discovery))),
      RefineDiscovery(snapshot.Discovery, effective, state));

  /// <summary>Refines the provider's discovery behavior with the current session's effective policy.</summary>
  /// <param name="behavior">The provider's discovery behavior, or null when it reports none.</param>
  /// <param name="effective">The current session's effective options.</param>
  /// <param name="state">The current session's state.</param>
  /// <returns>The refined discovery behavior, or null when the provider reports none.</returns>
  private static NfcDiscoveryCapability? RefineDiscovery(NfcDiscoveryCapability? behavior, NfcEffectiveScanOptions effective,
    NfcSessionState? state) {
    if (behavior is null) return null;
    var inspected = effective.NdefInspected;
    return behavior with {
      ActiveBackend = state == NfcSessionState.Active ? effective.Backend : null,
      ProtocolFilterApplication = effective.FilterApplication,
      SystemUiRequired = effective.SystemUiRequired,
      NdefDataProvenance = inspected ? behavior.NdefDataProvenance : NfcDataProvenance.NotInspected,
      NdefStatusProvenance = inspected ? behavior.NdefStatusProvenance : NfcDataProvenance.NotInspected
    };
  }

  /// <summary>Combines managed session availability with cleanup retained after an old session has ended.</summary>
  /// <param name="status">The managed ownership facts.</param>
  /// <returns>The current ownership restriction, or null when the provider's native availability applies unchanged.</returns>
  internal static NfcAvailability? GetAvailability(NfcOwnershipStatus status) {
    if (status.Quarantine is not null || status.ConnectionError?.Code == NfcErrorCode.ResourceFailure) {
      return NfcAvailability.Restricted;
    }
    if (status.SessionState is { } state) {
      return state == NfcSessionState.Suspended ? NfcAvailability.Suspended : NfcAvailability.Busy;
    }
    return status.ConnectionsBusy || status.NativeReleasePending ? NfcAvailability.Busy : null;
  }

  /// <summary>
  ///   Restricts usable implemented features, except adapter management and launch entry. A plain busy session only
  ///   restricts discovery backends, unless a connection is also outstanding.
  /// </summary>
  private static bool IsRestricted(NfcFeatureCapability feature, NfcAvailability availability, bool connectionsBusy) =>
    feature.Support is NfcImplementationSupport.Native or NfcImplementationSupport.Adapted
    && feature.Feature != NfcFeature.AndroidAdapterManagement
    && feature.Feature != NfcFeature.LaunchEntry
    && feature.Availability is NfcAvailability.Ready or NfcAvailability.SessionRequired
      or NfcAvailability.TagRequired or NfcAvailability.Busy or NfcAvailability.Suspended
    && (feature.Feature is NfcFeature.Discovery or NfcFeature.AndroidReaderMode or NfcFeature.AndroidForegroundDispatch
      || availability != NfcAvailability.Busy || connectionsBusy);
}
