using Android.App;
using Android.Nfc;
using Android.OS;
using Microsoft.Extensions.Logging;
using Nementis.Maui.NFC.AndroidExtensions;

namespace Nementis.Maui.NFC.Platforms.Android;

/// <summary>Abstracts only the native reader calls so Android lifecycle wiring can run without NFC hardware.</summary>
internal interface IAndroidReaderApi {
  /// <summary>Gets real permission, adapter and reader-option availability without enabling discovery.</summary>
  NfcFeatureCapability DiscoveryCapability { get; }
  /// <summary>Applies the exact native flags and extras to a resumed activity.</summary>
  /// <param name="activity">The resumed owner.</param>
  /// <param name="callback">The retained Java reader callback.</param>
  /// <param name="flags">The requested native polling and behavior flags.</param>
  /// <param name="extras">Optional presence-check scheduling configuration.</param>
  void Enable(Activity activity, NfcAdapter.IReaderCallback callback, NfcReaderFlags flags, Bundle? extras);
  /// <summary>Disables the reader acquired through this API instance.</summary>
  /// <param name="activity">The same activity used for acquisition.</param>
  void Disable(Activity activity);
}

/// <summary>Retains native callback ownership and honors Android's synchronous pause boundary.</summary>
internal sealed class AndroidReaderModeAdapter : IAndroidReaderModeAdapter, IDisposable {
  /// <summary>Provides the native calls, replaceable only inside tests.</summary>
  private readonly IAndroidReaderApi _api;
  /// <summary>Provides current ownership and synchronous native suspension notifications.</summary>
  private readonly NfcLifecycle _lifecycle;
  /// <summary>Records sanitized native lifecycle failures, never identifiers or payloads.</summary>
  private readonly ILogger<AndroidReaderModeAdapter> _logger;
  /// <summary>Retains uncertain resources until confirmed release.</summary>
  private Registration? _registration;
  /// <summary>Tracks whether native disable is still required, independently of queued coordinator work.</summary>
  private bool _enabled;

  /// <summary>Creates a hardware-idle adapter and subscribes to native pause/destroy deadlines.</summary>
  /// <param name="api">The native reader API.</param>
  /// <param name="lifecycle">The lifecycle store shared with the coordinator.</param>
  /// <param name="logger">The sanitized lifecycle logger.</param>
  public AndroidReaderModeAdapter(IAndroidReaderApi api, NfcLifecycle lifecycle,
    ILogger<AndroidReaderModeAdapter> logger) {
    _api = api;
    _lifecycle = lifecycle;
    _logger = logger;
    lifecycle.OwnerSuspending += Suspend;
  }

  /// <inheritdoc />
  public NfcFeatureCapability DiscoveryCapability => _api.DiscoveryCapability;

  /// <inheritdoc />
  public NfcError? Enable(NfcSessionActivation activation, AndroidNfcReaderOptions options) {
    if (_registration is not null) {
      return new(NfcErrorCode.Busy, "android.reader.busy");
    }
    if (activation.Owner?.NativeOwner is not Activity activity
      || _lifecycle.Current.Owner != activation.Owner || activity.IsDestroyed || activity.IsFinishing) {
      return new(NfcErrorCode.NotAvailable, "android.activity.notResumed");
    }
    var capability = DiscoveryCapability;
    if (capability.Availability != NfcAvailability.Ready) {
      return new(capability.Availability == NfcAvailability.ConfigurationMissing
        ? NfcErrorCode.Configuration : NfcErrorCode.NotAvailable, capability.ReasonCode);
    }
    var callback = new AndroidReaderCallback(activation, !options.SkipNdefCheck);
    _registration = new(activation, activity, callback);
    using var extras = options.PresenceCheckDelayMilliseconds.HasValue ? new Bundle() : null;
    if (options.PresenceCheckDelayMilliseconds is { } milliseconds) {
      extras!.PutInt(NfcAdapter.ExtraReaderPresenceCheckDelay, milliseconds);
    }
    // An exception can follow partial native acquisition; cleanup must still be attempted.
    _enabled = true;
    var error = InvokeNative(() => _api.Enable(activity, callback, CreateFlags(options), extras),
      NfcErrorCode.NotAvailable, "android.reader.enable.failed");
    if (error is null) {
      return null;
    }
    return Disable() ?? error;
  }

  /// <inheritdoc />
  public NfcError? Disable() {
    if (_registration is not { } registration) {
      return null;
    }
    registration.Callback.Disarm();
    var error = DisableNative(registration);
    if (error is null) {
      _registration = null;
      registration.Callback.Dispose();
    }
    return error;
  }

  /// <summary>Stops native polling before OnPause/OnDestroy returns, even if dispatcher work is queued.</summary>
  /// <param name="owner">The activity whose native lifecycle boundary is executing on the main thread.</param>
  private void Suspend(NfcOwner owner) {
    if (_registration is { } registration && registration.Activation.Owner == owner) {
      registration.Callback.Disarm();
      registration.Activation.SuspendConnections?.Invoke();
      var error = DisableNative(registration);
      if (error is not null) {
        registration.Activation.Invalidate(NfcInvalidationReason.ResourceFailure, error);
      }
    }
  }

  /// <summary>Disables once and preserves the outstanding cleanup obligation on failure.</summary>
  /// <param name="registration">The retained native owner.</param>
  /// <returns>A resource failure, or null when native disable is confirmed.</returns>
  private NfcError? DisableNative(Registration registration) {
    if (!_enabled) {
      return null;
    }
    var error = InvokeNative(() => _api.Disable(registration.Activity),
      NfcErrorCode.ResourceFailure, "android.reader.disable.failed");
    if (error is null) {
      _enabled = false;
    }
    return error;
  }

  /// <summary>Maps documented native lifecycle failures without catching subscriber or programming exceptions.</summary>
  /// <param name="action">The short native reader-mode call.</param>
  /// <param name="code">The failure category if the native operation fails.</param>
  /// <param name="reason">The stable diagnostic reason.</param>
  /// <returns>The expected failure, or null on success.</returns>
  private NfcError? InvokeNative(Action action, NfcErrorCode code, string reason) {
    NfcError failure;
    try {
      action();
      return null;
    }
    catch (Exception error) when (error is Java.Lang.SecurityException
      or Java.Lang.IllegalStateException or Java.Lang.UnsupportedOperationException) {
      var domain = error.GetType().FullName;
      failure = code != NfcErrorCode.ResourceFailure && error is Java.Lang.SecurityException
        ? new(NfcErrorCode.Configuration, "android.permission.nfc.denied", domain)
        : new(code, reason, domain);
    }
    // Logged from the classified failure: native exception messages are not logged.
    _logger.LogWarning("NFC reader lifecycle failed: {Reason}; native domain {Domain}.", reason, failure.NativeDomain);
    return failure;
  }

  /// <summary>Maps only verified reader-mode flags; no discovery-technology KEEP/DISABLE flags are accepted.</summary>
  /// <param name="options">The validated Android reader configuration.</param>
  /// <returns>The native flag combination applied without silent option dropping.</returns>
  internal static NfcReaderFlags CreateFlags(AndroidNfcReaderOptions options) {
    var flags = (NfcReaderFlags)0;
    var polling = options.PollingTechnologies;
    if (polling.HasFlag(AndroidNfcPollingTechnologies.NfcA)) flags |= NfcReaderFlags.NfcA;
    if (polling.HasFlag(AndroidNfcPollingTechnologies.NfcB)) flags |= NfcReaderFlags.NfcB;
    if (polling.HasFlag(AndroidNfcPollingTechnologies.NfcF)) flags |= NfcReaderFlags.NfcF;
    if (polling.HasFlag(AndroidNfcPollingTechnologies.NfcV)) flags |= NfcReaderFlags.NfcV;
    if (polling.HasFlag(AndroidNfcPollingTechnologies.NfcBarcode)) flags |= NfcReaderFlags.NfcBarcode;
    if (options.SkipNdefCheck) flags |= NfcReaderFlags.SkipNdefCheck;
    if (options.NoPlatformSounds) flags |= NfcReaderFlags.NoPlatformSounds;
    return flags;
  }

  /// <summary>Unsubscribes lifecycle hooks and confirms any remaining resource release.</summary>
  /// <exception cref="IOException">Native reader cleanup cannot be confirmed.</exception>
  public void Dispose() {
    _lifecycle.OwnerSuspending -= Suspend;
    ThrowIfReleaseFailed(Disable());
  }

  /// <summary>Surfaces an unconfirmed native release instead of silently dropping the cleanup obligation.</summary>
  /// <param name="error">The release error, or null after confirmed release.</param>
  /// <exception cref="IOException">Native reader cleanup cannot be confirmed.</exception>
  private static void ThrowIfReleaseFailed(NfcError? error) {
    if (error is not null) {
      throw new IOException($"NFC reader release failed: {error.ReasonCode}");
    }
  }

  /// <summary>Groups exactly one native reader registration and its generation-bound callback.</summary>
  /// <param name="Activation">The owning activation.</param>
  /// <param name="Activity">The resumed activity used by the native calls.</param>
  /// <param name="Callback">The retained reader callback, disarmed before release.</param>
  private sealed record Registration(
    NfcSessionActivation Activation, Activity Activity, AndroidReaderCallback Callback);
}
