namespace Nementis.Maui.NFC;

/// <summary>
///   Creates generation-bound native activations whose callbacks never publish for a stale owner, session or
///   generation, and the activity-free tag contexts that discovered tags retain.
/// </summary>
/// <param name="state">The session state machine validating and applying every callback.</param>
/// <param name="provider">The discovery boundary, consulted for its owner requirement.</param>
/// <param name="lifecycle">The host's retained activity/window lifetimes.</param>
/// <param name="operations">The shared operation execution engine retained by tag contexts.</param>
/// <param name="pipeline">The ordered mutation and notification pipeline.</param>
internal sealed class NfcActivationIngress(NfcSessionStateMachine state, INfcPlatformProvider provider,
  NfcLifecycle lifecycle, NfcOperationExecutor operations, NfcMutationPipeline pipeline) {
  private long _generation;

  /// <summary>Allocates a generation-bound native ingress that never publishes stale owner/session callbacks.</summary>
  /// <param name="session">The owning managed scan session.</param>
  /// <param name="options">The prepared configuration for this activation.</param>
  /// <param name="owner">The current resumed native owner, if required.</param>
  /// <returns>The retained native activation callbacks.</returns>
  public NfcSessionActivation Create(NfcScanSession session, NfcEffectiveScanOptions options, NfcOwner? owner) {
    var generation = ++_generation;
    return new NfcSessionActivation(session.Id, generation, owner, options, (reason, error) =>
      pipeline.Track(pipeline.MutateAsync(() => {
        if (!state.IsDisposed && state.Current == session && state.Activation?.Generation == generation) {
          state.End(session, reason, error ?? new NfcError(NfcErrorCode.SessionEnded, "session.native.ended"));
        }
      }))) {
      Discover = snapshot => pipeline.Track(pipeline.MutateAsync(() => {
        if (IsDiscoveryCurrent(session, generation, owner)) {
          state.PublishDiscovery(session, new NfcDiscoveredTag(session.Id, snapshot));
        }
      })),
      TagContext = CreateTagContext(session, generation),
      Activated = () => pipeline.Track(pipeline.MutateAsync(() => state.ConfirmActivation(session, generation))),
      TrackWork = pipeline.Track,
      SuspendConnections = () => {
        if (state.Activation?.Generation == generation) {
          Volatile.Write(ref session.SuspendedGeneration, generation);
          state.Connections.Suspend(NfcInvalidationReason.OwnerChanged);
        }
      },
      DiscoverNative = tag => pipeline.Track(pipeline.MutateAsync(() => {
        if (IsDiscoveryCurrent(session, generation, owner)) state.PublishDiscovery(session, tag);
      }))
    };
  }

  /// <summary>Checks on the dispatcher that a discovery still belongs to the active session, generation and owner.</summary>
  private bool IsDiscoveryCurrent(NfcScanSession session, long generation, NfcOwner? owner) {
    var currentOwner = lifecycle.Current;
    return !state.IsDisposed && state.Current == session && session.State == NfcSessionState.Active
      && state.Activation?.Generation == generation
      && (!provider.RequiresOwner || (currentOwner.Owner == owner && currentOwner.Generation == session.OwnerGeneration));
  }

  /// <summary>Creates worker services in a separate closure so retained tags never capture the previous activity.</summary>
  /// <param name="session">The managed session, containing no native owner.</param>
  /// <param name="generation">The activation identity used to reject stale workers.</param>
  /// <returns>Activity-free operation and notification services for one generation.</returns>
  private NfcTagContext CreateTagContext(NfcScanSession session, long generation) => new(
    session.Id, state.Connections, operations, session.ThrowIfDisposed,
    notification => pipeline.Track(pipeline.DispatchAsync(notification)),
    () => GetTagLifetimeError(session, generation),
    (tag, error) => pipeline.Track(pipeline.MutateAsync(() => {
      if (state.Current == session && state.Activation?.Generation == generation && session.Tags.Contains(tag)
          && tag.Invalidate(NfcInvalidationReason.TagLost, error)) {
        pipeline.Notify(() => tag.RaiseInvalidated(NfcInvalidationReason.TagLost));
      }
    })));

  /// <summary>Reads one activation and lifecycle snapshot without retaining a previous native activity in a worker closure.</summary>
  /// <param name="session">The managed session owning the operation.</param>
  /// <param name="generation">The exact activation that originally discovered the tag.</param>
  /// <returns>A lifetime failure, or null while the original activation is still current.</returns>
  internal NfcError? GetTagLifetimeError(NfcScanSession session, long generation) {
    var activation = state.Activation;
    var current = lifecycle.Current;
    return state.Current != session || activation?.Generation != generation
      || Volatile.Read(ref session.SuspendedGeneration) == generation
      || (provider.RequiresOwner && (current.Owner != activation.Owner || current.Generation != session.OwnerGeneration))
      ? new(NfcErrorCode.InvalidTag, "tag.activation.ended") : null;
  }
}
