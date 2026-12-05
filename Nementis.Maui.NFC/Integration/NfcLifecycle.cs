namespace Nementis.Maui.NFC;

/// <summary>
///   Retains lifecycle state before DI resolution. Each owner is created once and destroyed once;
///   callbacks for destroyed owners cannot revive them or remove another window's ownership.
/// </summary>
public sealed class NfcLifecycle {
  private readonly Lock _gate = new();
  private readonly Dictionary<Guid, NfcOwner> _owners = [];
  private readonly List<NfcOwner> _resumed = [];
  private long _generation;

  /// <summary>Occurs synchronously on Android's main-thread pause/destroy boundary, before queued reconciliation.</summary>
  internal event Action<NfcOwner>? OwnerSuspending;

  /// <summary>Occurs after resumed ownership or native availability changes; it does not perform RF I/O.</summary>
  public event EventHandler? Changed;

  /// <summary>Requests capability reconciliation after native adapter state changes without changing activity ownership.</summary>
  internal void RefreshCapabilities() => Changed?.Invoke(this, EventArgs.Empty);

  /// <summary>Gets an atomic generation and most recently resumed living owner, or null when none is resumed.</summary>
  public (long Generation, NfcOwner? Owner) Current {
    get {
      lock (_gate) {
        return (_generation, _resumed.LastOrDefault());
      }
    }
  }

  /// <summary>Records a native lifetime before service resolution, without activating discovery.</summary>
  /// <param name="owner">The newly created activity/window identity.</param>
  /// <exception cref="ArgumentNullException">The owner is null.</exception>
  public void Created(NfcOwner owner) {
    ArgumentNullException.ThrowIfNull(owner);
    lock (_gate) {
      _owners.TryAdd(owner.Id, owner);
    }
  }

  /// <summary>Selects a previously created, living owner as the most recently resumed window.</summary>
  /// <param name="owner">The owner entering its native resume callback.</param>
  /// <exception cref="ArgumentNullException">The owner is null.</exception>
  public void Resumed(NfcOwner owner) => Update(owner, resume: true, destroy: false);
  /// <summary>Disables native discovery synchronously, then relinquishes resumed ownership.</summary>
  /// <param name="owner">The activity entering OnPause; native hosts must call on the platform main thread.</param>
  /// <exception cref="ArgumentNullException">The owner is null.</exception>
  public void Paused(NfcOwner owner) {
    ArgumentNullException.ThrowIfNull(owner);
    OwnerSuspending?.Invoke(owner);
    Update(owner, resume: false, destroy: false);
  }

  /// <summary>Releases native discovery before removing this activity's lifetime and strong references.</summary>
  /// <param name="owner">The activity entering OnDestroy; native hosts must call on the platform main thread.</param>
  /// <exception cref="ArgumentNullException">The owner is null.</exception>
  public void Destroyed(NfcOwner owner) {
    ArgumentNullException.ThrowIfNull(owner);
    OwnerSuspending?.Invoke(owner);
    Update(owner, resume: false, destroy: true);
  }

  private void Update(NfcOwner owner, bool resume, bool destroy) {
    ArgumentNullException.ThrowIfNull(owner);
    bool changed;
    lock (_gate) {
      if (!_owners.ContainsKey(owner.Id)) {
        return;
      }
      var previous = _resumed.LastOrDefault();
      _resumed.Remove(owner);
      if (resume) {
        _resumed.Add(owner);
      }
      if (destroy) {
        _owners.Remove(owner.Id);
      }
      changed = previous != _resumed.LastOrDefault();
      if (changed) {
        _generation++;
      }
    }
    if (changed) {
      Changed?.Invoke(this, EventArgs.Empty);
    }
  }
}
