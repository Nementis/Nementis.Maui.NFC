using Microsoft.Extensions.Logging.Abstractions;
using Nementis.Maui.NFC.AndroidExtensions;
using Nementis.Maui.NFC.Platforms.Android;

namespace Nementis.Maui.NFC.Tests;

/// <summary>Tests production ignore arbitration and adapter management without inventing native hardware support.</summary>
public sealed class AndroidManagementTests {
  /// <summary>Gates exact destructive operations without converting skipped
  ///   inspection into absence or inferring support from records.</summary>
  /// <param name="support">The discovered NDEF inspection/support state.</param>
  /// <param name="writable">The nullable native cached writability.</param>
  /// <param name="canLock">The nullable native CanMakeReadOnly result.</param>
  /// <param name="formatable">Whether the exact native formatting technology was enumerated.</param>
  /// <param name="lockAvailability">The expected read-only capability availability.</param>
  /// <param name="formatAvailability">The expected formatting capability availability.</param>
  /// <param name="lockReason">The stable reason for the exact read-only capability.</param>
  [Theory]
  [InlineData(NfcNdefSupport.NotInspected, null, null, false, NfcAvailability.Unknown, NfcAvailability.Unknown,
    "android.ndef.notInspected")]
  [InlineData(NfcNdefSupport.Unknown, null, null, false, NfcAvailability.Unknown, NfcAvailability.Unknown,
    "android.ndef.notInspected")]
  [InlineData(NfcNdefSupport.NotInspected, null, null, true, NfcAvailability.Unknown, NfcAvailability.Ready,
    "android.ndef.notInspected")]
  [InlineData(NfcNdefSupport.Unknown, null, null, true, NfcAvailability.Unknown, NfcAvailability.Ready,
    "android.ndef.notInspected")]
  [InlineData(NfcNdefSupport.Unsupported, null, null, false, NfcAvailability.TagUnsupported, NfcAvailability.TagUnsupported,
    "android.ndef.unsupported")]
  [InlineData(NfcNdefSupport.Unsupported, null, null, true, NfcAvailability.TagUnsupported, NfcAvailability.Ready,
    "android.ndef.unsupported")]
  [InlineData(NfcNdefSupport.Supported, true, true, false, NfcAvailability.Ready, NfcAvailability.TagUnsupported,
    "android.ndef.readOnly.status.cached")]
  [InlineData(NfcNdefSupport.Supported, false, true, false, NfcAvailability.TagUnsupported, NfcAvailability.TagUnsupported,
    "ndef.readOnly.alreadyReadOnly")]
  [InlineData(NfcNdefSupport.Supported, true, false, false, NfcAvailability.TagUnsupported, NfcAvailability.TagUnsupported,
    "ndef.readOnly.notSupported")]
  [InlineData(NfcNdefSupport.Supported, true, null, false, NfcAvailability.Unknown, NfcAvailability.TagUnsupported,
    "ndef.readOnly.unknown")]
  public void DestructiveCapabilitiesRespectActualInspection(NfcNdefSupport support, bool? writable, bool? canLock,
    bool formatable, NfcAvailability lockAvailability, NfcAvailability formatAvailability, string lockReason) {
    var snapshot = new NfcTagSnapshot(null, formatable ? ["android.nfc.tech.NdefFormatable"] : [],
      support == NfcNdefSupport.Supported ? [NfcProtocol.Ndef] : [],
      new(support, writable, null, canLock, NfcDataProvenance.Cached), new(NfcDataProvenance.NoData, null));
    var readOnly = AndroidTagManagementCapabilities.Get(NfcFeature.NdefMakeReadOnly, snapshot);
    var format = AndroidTagManagementCapabilities.Get(NfcFeature.NdefFormat, snapshot);
    Assert.Equal(lockAvailability, readOnly.Availability);
    Assert.Equal(lockReason, readOnly.ReasonCode);
    Assert.Equal(formatAvailability, format.Availability);
    Assert.Equal(formatAvailability switch {
      NfcAvailability.Ready => "android.ndef.format.tagDependent",
      NfcAvailability.Unknown => "android.ndef.notInspected",
      _ => "android.ndef.format.unavailable"
    }, format.ReasonCode);
    Assert.Equal(NfcCancellationSupport.SoftwareClose, readOnly.Cancellation);
    Assert.Equal(NfcCancellationSupport.SoftwareClose, format.Cancellation);
    var ignore = AndroidTagManagementCapabilities.Get(NfcFeature.AndroidIgnore, snapshot);
    Assert.Equal(NfcAvailability.Ready, ignore.Availability);
    Assert.Equal(NfcCancellationSupport.Unsupported, ignore.Cancellation);
  }

  /// <summary>Preserves actual native acceptance and publishes at most one removal after tag invalidation.</summary>
  /// <param name="accepted">The exact native ignore result.</param>
  /// <param name="synchronousRemoval">Whether removal races the native submission's return.</param>
  /// <returns>Completion of acceptance, effect, invalidation and callback assertions.</returns>
  [Theory]
  [InlineData(true, false)]
  [InlineData(true, true)]
  [InlineData(false, false)]
  [InlineData(false, true)]
  public async Task IgnoreDoesNotInventSuccessOrPresence(bool accepted, bool synchronousRemoval) {
    var host = new IgnoreHost { Accepted = accepted, SynchronousRemoval = synchronousRemoval };
    var notifications = 0;
    host.View.NativeRemoved += (_, _) => {
      Assert.False(host.Tag.IsValid);
      Assert.False(host.Owner.IsBusy);
      notifications++;
    };
    var result = await host.View.IgnoreAsync(450);
    Assert.Equal(450, host.Debounce);
    Assert.Equal(accepted, result.IsSuccess);
    Assert.Equal(accepted ? NfcMutationDisposition.Completed : NfcMutationDisposition.OutcomeUnknown, result.Effects.Mutation);
    Assert.False(host.Tag.IsValid);
    host.Removed!();
    host.Removed();
    Assert.Equal(accepted ? 1 : 0, notifications);
    Assert.Same(result, Assert.Single(host.Results));
    Assert.False(host.Owner.IsBusy);
  }

  /// <summary>Rejects competing ownership, ended sessions and pre-cancellation before native ignore submission.</summary>
  /// <param name="condition">The failed native-admission requirement.</param>
  /// <returns>Completion of typed failure, no native submission and unchanged-tag assertions.</returns>
  [Theory]
  [InlineData("busy")]
  [InlineData("session")]
  [InlineData("cancelled")]
  public async Task IgnoreRespectsOwnershipAndLifetime(string condition) {
    var host = new IgnoreHost();
    if (condition == "busy") Assert.True(host.Owner.TryBeginConfiguration());
    if (condition == "session") host.SessionError = new(NfcErrorCode.SessionEnded, "test.session.ended");
    using var cancellation = new CancellationTokenSource();
    if (condition == "cancelled") await cancellation.CancelAsync();
    try {
      var result = await host.View.IgnoreAsync(0, cancellation.Token);
      Assert.Equal(condition == "busy" ? NfcErrorCode.Busy
        : condition == "session" ? NfcErrorCode.SessionEnded : NfcErrorCode.Cancelled, result.Error!.Code);
      Assert.Equal(NfcMutationDisposition.NotAttempted, result.Effects.Mutation);
      Assert.Equal(0, host.Submissions);
      Assert.True(host.Tag.IsValid);
      Assert.Same(result, Assert.Single(host.Results));
    }
    finally { if (condition == "busy") host.Owner.EndConfiguration(); }
  }

  /// <summary>Returns and observes cancellation admitted by the worker before the native request, without losing gate cleanup.</summary>
  /// <returns>Completion of typed cancellation, unchanged tag and exactly-once observation assertions.</returns>
  [Fact]
  public async Task IgnoreCancellationDuringAdmissionIsObservedWithoutNativeSubmission() {
    var host = new IgnoreHost();
    using var cancellation = new CancellationTokenSource();
    host.OnLifetimeCheck = cancellation.Cancel;
    var result = await host.View.IgnoreAsync(0, cancellation.Token);
    Assert.Equal(NfcErrorCode.Cancelled, result.Error!.Code);
    Assert.Equal(NfcMutationDisposition.NotAttempted, result.Effects.Mutation);
    Assert.Equal(0, host.Submissions);
    Assert.True(host.Tag.IsValid);
    Assert.False(host.Owner.IsBusy);
    Assert.Same(result, Assert.Single(host.Results));
  }

  /// <summary>Suppresses late native removal when the original session no longer permits notifications.</summary>
  /// <returns>Completion of stale-callback and native-limitation assertions.</returns>
  [Fact]
  public async Task IgnoreRemovalAfterSessionEndIsNotDelivered() {
    var host = new IgnoreHost();
    var notifications = 0;
    host.View.NativeRemoved += (_, _) => notifications++;
    Assert.True((await host.View.IgnoreAsync(0)).IsSuccess);
    host.SessionError = new(NfcErrorCode.SessionEnded, "test.session.ended");
    host.Removed!();
    Assert.Equal(0, notifications);
  }

  /// <summary>Does not claim that cancellation can undo a native ignore already submitted to Android.</summary>
  /// <param name="accepted">The actual native acceptance, preserved even when cancellation arrives during submission.</param>
  /// <returns>Completion of noninterruptible native-request semantics.</returns>
  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public async Task IgnoreCancellationAfterNativeSubmissionDoesNotInventRollback(bool accepted) {
    var host = new IgnoreHost { Accepted = accepted };
    using var cancellation = new CancellationTokenSource();
    host.OnSubmit = cancellation.Cancel;
    var result = await host.View.IgnoreAsync(0, cancellation.Token);
    Assert.Equal(accepted, result.IsSuccess);
    Assert.Equal(accepted ? NfcMutationDisposition.Completed : NfcMutationDisposition.OutcomeUnknown, result.Effects.Mutation);
    Assert.False(host.Tag.IsValid);
    Assert.False(host.Owner.IsBusy);
    Assert.Same(result, Assert.Single(host.Results));
  }

  /// <summary>Rejects invalid debounce/disposal as arguments and maps only actual native-boundary errors.</summary>
  /// <returns>Completion of exception, effect and exclusive-gate release assertions.</returns>
  [Fact]
  public async Task IgnoreValidationAndNativeFailureAreExplicit() {
    var host = new IgnoreHost();
    Assert.Throws<ArgumentOutOfRangeException>(() => { _ = host.View.IgnoreAsync(-1); });
    Assert.Equal(0, host.Submissions);
    host.OnSubmit = () => throw new IOException();
    var result = await host.View.IgnoreAsync(0);
    Assert.Equal(NfcErrorCode.IoFailure, result.Error!.Code);
    Assert.Equal(NfcMutationDisposition.OutcomeUnknown, result.Effects.Mutation);
    Assert.False(host.Owner.IsBusy);
    host.Disposed = true;
    Assert.Throws<ObjectDisposedException>(() => { _ = host.View.IgnoreAsync(0); });
  }

  /// <summary>Uses the shared dispatcher and observer while keeping missing/versioned information explicitly nullable.</summary>
  /// <returns>Completion of copied snapshot, no settings call and same-result observation assertions.</returns>
  [Fact]
  public async Task MetadataDoesNotActivateSettingsOrInventVersionedSupport() {
    var api = new AdapterApi();
    var observer = new Observer();
    var dispatcher = new NfcEventDispatcher();
    using var service = new AndroidNfcAdapterManagement(api, dispatcher, new(dispatcher, [observer]));
    var result = await service.GetInfoAsync();
    Assert.Same(api.Info, result.Value);
    Assert.Equal(AndroidNfcAdapterState.Unavailable, result.Value.State);
    Assert.Null(result.Value.Antenna);
    Assert.Null(result.Value.ReaderOptionSupported);
    Assert.Null(result.Value.TagIntentAllowed);
    Assert.Equal(0, api.SettingsCalls);
    Assert.Same(result, Assert.Single(observer.Results));
  }

  /// <summary>Reports navigation failure without interpreting settings as successful radio enablement.</summary>
  /// <param name="unsupported">Whether Android lacks the requested settings destination.</param>
  /// <returns>Completion of exact destination and nonmutating navigation result assertions.</returns>
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task SettingsNavigationPreservesNativeOutcome(bool unsupported) {
    var api = new AdapterApi {
      SettingsError = unsupported
      ? new(NfcErrorCode.Unsupported, "android.settings.tagIntent.requiresApi36") : null
    };
    var dispatcher = new NfcEventDispatcher();
    using var service = new AndroidNfcAdapterManagement(api, dispatcher, new(dispatcher, []));
    var result = await service.OpenSettingsAsync(AndroidNfcSettingsPage.TagIntentPreference);
    Assert.Equal(unsupported, !result.IsSuccess);
    Assert.Equal(api.SettingsError, result.Error);
    Assert.Equal(AndroidNfcSettingsPage.TagIntentPreference, api.Destination);
    Assert.Equal(NfcMutationDisposition.NotAttempted, result.Effects.Mutation);
    Assert.Equal(0, api.InfoCalls);
  }

  /// <summary>Never forwards privileged radio requests or pre-cancelled metadata/settings requests to native APIs.</summary>
  /// <param name="enabled">The requested privileged radio state.</param>
  /// <returns>Completion of explicit unsupported and no-native-submission assertions.</returns>
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task PrivilegedControlIsUnavailableAndCancellationAvoidsNativeCalls(bool enabled) {
    var api = new AdapterApi();
    var dispatcher = new NfcEventDispatcher();
    using var service = new AndroidNfcAdapterManagement(api, dispatcher, new(dispatcher, []));
    var privileged = await service.SetRadioEnabledAsync(enabled);
    Assert.Equal(NfcErrorCode.Unsupported, privileged.Error!.Code);
    Assert.Equal("android.radio.privilegedControl.unavailable", privileged.Error.ReasonCode);
    using var cancellation = new CancellationTokenSource();
    await cancellation.CancelAsync();
    Assert.Equal(NfcErrorCode.Cancelled, (await service.GetInfoAsync(cancellation.Token)).Error!.Code);
    Assert.Equal(NfcErrorCode.Cancelled, (await service.OpenSettingsAsync(cancellationToken: cancellation.Token)).Error!.Code);
    Assert.Equal(0, api.InfoCalls + api.SettingsCalls);
  }

  /// <summary>Dispatches semantic native transitions and exposes subscriber faults instead of converting them to NFC errors.</summary>
  /// <returns>Completion of transition ordering, exception observation and deterministic unsubscribe assertions.</returns>
  [Fact]
  public async Task StateNotificationsAreOrderedObservedAndUnsubscribed() {
    var api = new AdapterApi();
    var dispatcher = new NfcEventDispatcher();
    using var service = new AndroidNfcAdapterManagement(api, dispatcher, new(dispatcher, []));
    var states = new List<AndroidNfcAdapterState>();
    service.StateChanged += (_, args) => states.Add(args.Current);
    api.Publish(AndroidNfcAdapterState.Off, AndroidNfcAdapterState.TurningOn);
    api.Publish(AndroidNfcAdapterState.TurningOn, AndroidNfcAdapterState.On);
    await service.WhenIdleAsync();
    Assert.Equal([AndroidNfcAdapterState.TurningOn, AndroidNfcAdapterState.On], states);
    service.StateChanged += (_, _) => throw new InvalidOperationException("Consumer failure.");
    api.Publish(AndroidNfcAdapterState.On, AndroidNfcAdapterState.TurningOff);
    await Assert.ThrowsAsync<InvalidOperationException>(() => service.WhenIdleAsync());
    service.Dispose();
    api.Publish(AndroidNfcAdapterState.TurningOff, AndroidNfcAdapterState.Off);
    Assert.Equal(3, states.Count);
    Assert.Throws<ObjectDisposedException>(() => { _ = service.GetInfoAsync(); });
    Assert.Throws<ObjectDisposedException>(() => { _ = service.OpenSettingsAsync(); });
    Assert.Throws<ObjectDisposedException>(() => { _ = service.SetRadioEnabledAsync(true); });
    Assert.Throws<ArgumentOutOfRangeException>(() => { _ = service.OpenSettingsAsync((AndroidNfcSettingsPage)99); });
  }

  /// <summary>Hosts the production ignore implementation with a replaceable native submission boundary.</summary>
  private sealed class IgnoreHost : INfcOperationObserver {
    /// <summary>Gets the shared connection/configuration gate.</summary>
    internal NfcConnectionOwner Owner { get; } = new(NullLogger.Instance);
    /// <summary>Gets the original discovery lifetime.</summary>
    internal NfcDiscoveredTag Tag { get; } = new(Guid.NewGuid(), new(null, [], [],
      new(NfcNdefSupport.Unknown, null, null, null, NfcDataProvenance.NotInspected), new(NfcDataProvenance.NoData, null)));
    /// <summary>Gets the production native-ignore workflow.</summary>
    internal AndroidNfcIgnoreTag View { get; }
    /// <summary>Gets committed outcomes observed by identity.</summary>
    internal List<NfcResult> Results { get; } = [];
    /// <summary>Gets or sets the actual native ignore acceptance.</summary>
    internal bool Accepted { get; set; } = true;
    /// <summary>Gets or sets a callback racing submission return.</summary>
    internal bool SynchronousRemoval { get; set; }
    /// <summary>Gets or sets native submission failure/cancellation injection.</summary>
    internal Action? OnSubmit { get; set; }
    /// <summary>Gets or sets cancellation injection after worker admission but before the native submission check.</summary>
    internal Action? OnLifetimeCheck { get; set; }
    /// <summary>Gets the retained native removal callback.</summary>
    internal Action? Removed { get; private set; }
    /// <summary>Gets or sets current session invalidity independently of ignored tag invalidation.</summary>
    internal NfcError? SessionError { get; set; }
    /// <summary>Gets or sets managed owner disposal.</summary>
    internal bool Disposed { get; set; }
    /// <summary>Counts native ignore calls.</summary>
    internal int Submissions;
    /// <summary>Gets the exact native debounce argument.</summary>
    internal int Debounce { get; private set; }
    /// <summary>Wires production arbitration and observation without opening an RF transport.</summary>
    internal IgnoreHost() {
      var dispatcher = new NfcEventDispatcher(action => { action(); return Task.CompletedTask; });
      var services = new NfcTagContext(Tag.SessionId, Owner, new(dispatcher, [this]),
        () => ObjectDisposedException.ThrowIf(Disposed, this), action => action(), () => {
          OnLifetimeCheck?.Invoke();
          return SessionError;
        }, (_, _) => { });
      View = new(Tag, services, (debounce, removed) => {
        Submissions++;
        Debounce = debounce;
        Removed = removed;
        OnSubmit?.Invoke();
        if (SynchronousRemoval) removed();
        return Accepted;
      }, exception => exception is IOException ? new(NfcErrorCode.IoFailure, "test.ignore.io") : null);
    }
    /// <inheritdoc />
    public void OnCompleted(NfcResult result) => Results.Add(result);
  }

  /// <summary>Replaces only public metadata/settings and state broadcasts, never a scanner or successful radio toggle.</summary>
  private sealed class AdapterApi : IAndroidNfcAdapterApi {
    /// <inheritdoc />
    public event EventHandler<AndroidNfcAdapterStateChangedEventArgs>? StateChanged;
    /// <summary>Gets a native snapshot with missing hardware and unavailable versioned metadata.</summary>
    internal AndroidNfcAdapterInfo Info { get; } = new(26, AndroidNfcAdapterState.Unavailable,
      null, null, null, null, null, null, null, null, null);
    /// <summary>Gets or sets a native settings/SDK failure.</summary>
    internal NfcError? SettingsError { get; set; }
    /// <summary>Gets the exact requested settings destination.</summary>
    internal AndroidNfcSettingsPage Destination { get; private set; }
    /// <summary>Counts native metadata calls.</summary>
    internal int InfoCalls;
    /// <summary>Counts native settings calls.</summary>
    internal int SettingsCalls;
    /// <inheritdoc />
    public NfcResult<AndroidNfcAdapterInfo> GetInfo(NfcOperationContext context) {
      InfoCalls++;
      return NfcResult<AndroidNfcAdapterInfo>.Success(context, Info);
    }
    /// <inheritdoc />
    public NfcError? OpenSettings(AndroidNfcSettingsPage page) {
      SettingsCalls++;
      Destination = page;
      return SettingsError;
    }
    /// <summary>Publishes one deliberately supplied native state transition.</summary>
    /// <param name="previous">The state before the transition.</param>
    /// <param name="current">The committed new state.</param>
    internal void Publish(AndroidNfcAdapterState previous, AndroidNfcAdapterState current) =>
      StateChanged?.Invoke(this, new(previous, current));
  }

  /// <summary>Records the actual shared executor's committed results by identity.</summary>
  private sealed class Observer : INfcOperationObserver {
    /// <summary>Gets committed outcomes in dispatcher order.</summary>
    internal List<NfcResult> Results { get; } = [];
    /// <inheritdoc />
    public void OnCompleted(NfcResult result) => Results.Add(result);
  }
}
