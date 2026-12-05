using Android.App;
using Android.Content;
using Android.Nfc;
using Android.OS;
using Microsoft.Extensions.Logging;
using Nementis.Maui.NFC.AndroidExtensions;

namespace Nementis.Maui.NFC.Platforms.Android;

/// <summary>Isolates final native foreground-dispatch calls for deterministic Android binding/lifecycle tests.</summary>
internal interface IAndroidDispatchApi {
  /// <summary>Gets real adapter/permission availability without acquiring discovery.</summary>
  NfcFeatureCapability DiscoveryCapability { get; }
  /// <summary>Gets whether the API 36 tag-intent preference is supported and disallowed; false below API 36.</summary>
  bool TagIntentRestricted => false;
  /// <summary>Registers exact native filters and a feature-specific explicit pending intent.</summary>
  /// <param name="activity">The current resumed owner.</param>
  /// <param name="pendingIntent">The mutable explicit activity-delivery token.</param>
  /// <param name="filters">Alternative NDEF filters, or null for no NDEF-specific filters.</param>
  /// <param name="technologies">Native OR-of-AND technology groups, or null when absent.</param>
  void Enable(Activity activity, PendingIntent pendingIntent, IntentFilter[]? filters, string[][]? technologies);
  /// <summary>Disables dispatch for the original owner before pause returns.</summary>
  /// <param name="activity">The activity used for registration.</param>
  void Disable(Activity activity);
}

/// <summary>Invokes Android foreground-dispatch APIs without exposing a second adapter owner.</summary>
internal sealed class AndroidDispatchApi : IAndroidDispatchApi {
  /// <summary>Retains the exact native adapter until release succeeds.</summary>
  private NfcAdapter? _adapter;
  /// <inheritdoc />
  public NfcFeatureCapability DiscoveryCapability =>
    AndroidReaderApi.GetDiscoveryCapability(checkReaderOption: false) with { Feature = NfcFeature.AndroidForegroundDispatch };
  /// <inheritdoc />
  public bool TagIntentRestricted => AndroidReaderApi.IsTagIntentRestricted();
  /// <inheritdoc />
  public void Enable(Activity activity, PendingIntent pendingIntent, IntentFilter[]? filters, string[][]? technologies) {
    _adapter = NfcAdapter.GetDefaultAdapter(activity)
      ?? throw new Java.Lang.UnsupportedOperationException("NFC adapter is unavailable.");
    _adapter.EnableForegroundDispatch(activity, pendingIntent, filters, technologies);
  }
  /// <inheritdoc />
  public void Disable(Activity activity) {
    _adapter?.DisableForegroundDispatch(activity);
    _adapter = null;
  }
}

/// <summary>Owns dispatch registration, explicit pending-intent lifetime and synchronous native pause cleanup.</summary>
internal sealed class AndroidForegroundDispatchAdapter : IAndroidForegroundDispatchAdapter, IDisposable {
  /// <summary>Uses a stable feature-specific request code, independent of tag identifiers and session generations.</summary>
  internal const int RequestCode = 0x4E464305;
  /// <summary>Provides only the final native registration calls.</summary>
  private readonly IAndroidDispatchApi _api;
  /// <summary>Arbitrates current activity ownership and synchronous suspension.</summary>
  private readonly NfcLifecycle _lifecycle;
  /// <summary>Disarms live delivery independently of queued coordinator mutations.</summary>
  private readonly AndroidIntentInbox _inbox;
  /// <summary>Records stable reasons and native domains, never intent extras or tag data.</summary>
  private readonly ILogger<AndroidForegroundDispatchAdapter> _logger;
  /// <summary>Retains resources after uncertain release so another backend cannot bypass cleanup.</summary>
  private Registration? _registration;
  /// <summary>Tracks native release separately from the pending-intent/activation lifetime.</summary>
  private bool _enabled;

  /// <summary>Creates an idle dispatch adapter and installs the synchronous pause deadline.</summary>
  /// <param name="api">The final native NFC boundary.</param>
  /// <param name="lifecycle">The shared activity owner store.</param>
  /// <param name="inbox">The pre-DI intent adapter.</param>
  /// <param name="logger">The sanitized lifecycle logger.</param>
  public AndroidForegroundDispatchAdapter(IAndroidDispatchApi api, NfcLifecycle lifecycle,
    AndroidIntentInbox inbox, ILogger<AndroidForegroundDispatchAdapter> logger) {
    _api = api;
    _lifecycle = lifecycle;
    _inbox = inbox;
    _logger = logger;
    lifecycle.OwnerSuspending += Suspend;
  }

  /// <inheritdoc />
  public NfcFeatureCapability DiscoveryCapability => _api.DiscoveryCapability;
  /// <inheritdoc />
  public bool IntentLaunchEnabled => _inbox.LaunchEnabled;
  /// <inheritdoc />
  public bool TagIntentRestricted => _api.TagIntentRestricted;

  /// <inheritdoc />
  public NfcError? Enable(NfcSessionActivation activation, AndroidNfcDispatchOptions options) {
    if (_registration is not null) return new(NfcErrorCode.Busy, "android.dispatch.busy");
    if (activation.Owner?.NativeOwner is not Activity activity || _lifecycle.Current.Owner != activation.Owner
      || activity.IsDestroyed || activity.IsFinishing) {
      return new(NfcErrorCode.NotAvailable, "android.activity.notResumed");
    }
    IntentFilter[]? filters = null;
    var token = Guid.NewGuid().ToString("N");
    try {
      var error = InvokeNative(() => {
        filters = CreateFilters(options);
        using var intent = new Intent(activity, activity.GetType());
        intent.AddFlags(ActivityFlags.SingleTop);
        // Intent identity excludes extras; a private category avoids colliding with a host's pending intents.
        intent.AddCategory("org.nementis.maui.nfc.FOREGROUND_DISPATCH");
        intent.PutExtra(AndroidIntentInbox.DispatchTokenExtra, token);
        using var creatorOptions = CreatePendingIntentOptions();
        var pending = PendingIntent.GetActivity(activity, RequestCode, intent, CreatePendingIntentFlags(), creatorOptions)
          ?? throw new InvalidOperationException("Android did not create the dispatch pending intent.");
        _registration = new(activation, activity, pending);
        _enabled = true;
        _api.Enable(activity, pending, filters,
          options.TechnologyGroups.IsEmpty ? null : options.TechnologyGroups.Select(group => group.ToArray()).ToArray());
      }, NfcErrorCode.NotAvailable, "android.dispatch.enable.failed");
      if (error is not null) return Disable(NfcInvalidationReason.ResourceFailure) ?? error;
      _inbox.Attach(activation, token);
      return null;
    }
    finally {
      if (filters is not null) foreach (var filter in filters) filter.Dispose();
    }
  }

  /// <inheritdoc />
  public NfcError? Disable(NfcInvalidationReason reason) {
    if (_registration is not { } registration) return null;
    _inbox.Detach(registration.Activation, reason == NfcInvalidationReason.OwnerChanged);
    var error = DisableNative(registration);
    if (error is not null) return error;
    error = InvokeNative(registration.PendingIntent.Cancel,
      NfcErrorCode.ResourceFailure, "android.dispatch.pendingIntent.cancel.failed");
    if (error is not null) return error;
    registration.PendingIntent.Dispose();
    _registration = null;
    return null;
  }

  /// <summary>Disarms delivery and disables native dispatch before the real activity pause/destroy callback returns.</summary>
  /// <param name="owner">The activity executing its lifecycle boundary.</param>
  private void Suspend(NfcOwner owner) {
    if (_registration is not { } registration || registration.Activation.Owner != owner) return;
    registration.Activation.SuspendConnections?.Invoke();
    _inbox.Detach(registration.Activation, suspending: true);
    var error = DisableNative(registration);
    if (error is not null) registration.Activation.Invalidate(NfcInvalidationReason.ResourceFailure, error);
  }

  /// <summary>Confirms native disable once, retaining the cleanup obligation on failure.</summary>
  /// <param name="registration">The original registration, never a replacement activity.</param>
  /// <returns>A cleanup failure, or null on confirmed release.</returns>
  private NfcError? DisableNative(Registration registration) {
    if (!_enabled) return null;
    var error = InvokeNative(() => _api.Disable(registration.Activity),
      NfcErrorCode.ResourceFailure, "android.dispatch.disable.failed");
    if (error is null) _enabled = false;
    return error;
  }

  /// <summary>Maps documented native failures while leaving programming and subscriber exceptions observable.</summary>
  /// <param name="action">The native registration or release call.</param>
  /// <param name="code">The default portable failure category.</param>
  /// <param name="reason">The stable diagnostic reason.</param>
  /// <returns>A typed failure, or null on success.</returns>
  private NfcError? InvokeNative(Action action, NfcErrorCode code, string reason) {
    NfcError failure;
    try {
      action();
      return null;
    }
    catch (Exception error) when (error is Java.Lang.SecurityException or Java.Lang.IllegalStateException
      or Java.Lang.UnsupportedOperationException or Java.Lang.IllegalArgumentException) {
      var domain = error.GetType().FullName;
      failure = code != NfcErrorCode.ResourceFailure && error is Java.Lang.SecurityException
        ? new(NfcErrorCode.Configuration, "android.permission.nfc.denied", domain)
        : new(code, reason, domain);
    }
    // Logged from the classified failure: native exception messages are not logged.
    _logger.LogWarning("NFC dispatch lifecycle failed: {Reason}; native domain {Domain}.", reason, failure.NativeDomain);
    return failure;
  }

  /// <summary>Uses explicit mutability only where the Android API exposes that flag.</summary>
  /// <returns>UpdateCurrent plus Mutable on API 31+, and UpdateCurrent on API 26-30.</returns>
  internal static PendingIntentFlags CreatePendingIntentFlags() => PendingIntentFlags.UpdateCurrent
    | (OperatingSystem.IsAndroidVersionAtLeast(31) ? PendingIntentFlags.Mutable : 0);

  /// <summary>Opts the host, as pending-intent creator, into the activity start performed by the NFC service.</summary>
  /// <returns>
  ///   Creator options allowing the start while the host is visible on API 36+, allowing it on API 34-35, and null on
  ///   API 26-33, where the creator mode does not exist.
  /// </returns>
  /// <remarks>
  ///   The NFC service sends the pending intent from a background system process, so the start relies on the creator's
  ///   visible window. Since API 35 a creator that does not opt in is blocked (result code 102) and the tag is lost.
  /// </remarks>
  internal static Bundle? CreatePendingIntentOptions() {
    if (!OperatingSystem.IsAndroidVersionAtLeast(34)) return null;
    using var options = ActivityOptions.MakeBasic()!;
    if (OperatingSystem.IsAndroidVersionAtLeast(36)) {
      options.SetPendingIntentCreatorBackgroundActivityStartMode(BackgroundActivityStartMode.AllowIfVisible);
    }
    else {
#pragma warning disable CA1422 // MODE_BACKGROUND_ACTIVITY_START_ALLOWED is the only opt-in on API 34-35.
      options.SetPendingIntentCreatorBackgroundActivityStartMode(BackgroundActivityStartMode.Allowed);
#pragma warning restore CA1422
    }
    return options.ToBundle();
  }

  /// <summary>Builds exact native NDEF filters without treating a MIME wildcard as universal URI matching.</summary>
  /// <param name="options">The validated immutable dispatch options.</param>
  /// <returns>Owned native filters in caller order, or null when no NDEF-specific filters were requested.</returns>
  internal static IntentFilter[]? CreateFilters(AndroidNfcDispatchOptions options) =>
    options.NdefFilters.IsEmpty ? null : options.NdefFilters.Select(filter => {
      var native = new IntentFilter(NfcAdapter.ActionNdefDiscovered);
      native.AddCategory(Intent.CategoryDefault);
      if (filter.MimeType is { } mime) native.AddDataType(mime);
      if (filter.Scheme is { } scheme) native.AddDataScheme(scheme);
      if (filter.Host is { } host) native.AddDataAuthority(host, filter.Port?.ToString(
        System.Globalization.CultureInfo.InvariantCulture));
      if (filter.Path is { } path) native.AddDataPath(path, Pattern.Literal);
      return native;
    }).ToArray();

  /// <summary>Unsubscribes lifecycle hooks and confirms native/pending-intent release.</summary>
  /// <exception cref="IOException">Native dispatch release cannot be confirmed.</exception>
  public void Dispose() {
    _lifecycle.OwnerSuspending -= Suspend;
    ThrowIfReleaseFailed(Disable(NfcInvalidationReason.Disposed));
  }

  /// <summary>Surfaces an unconfirmed native release instead of silently dropping the cleanup obligation.</summary>
  /// <param name="error">The release error, or null after confirmed release.</param>
  /// <exception cref="IOException">Native dispatch release cannot be confirmed.</exception>
  private static void ThrowIfReleaseFailed(NfcError? error) {
    if (error is not null) throw new IOException($"NFC dispatch release failed: {error.ReasonCode}");
  }

  /// <summary>Retains exactly the owner whose pending intent and native registration must be released.</summary>
  /// <param name="Activation">The generation-bound coordinator ingress.</param>
  /// <param name="Activity">The original resumed activity.</param>
  /// <param name="PendingIntent">The owned explicit, mutable native delivery token.</param>
  private sealed record Registration(NfcSessionActivation Activation, Activity Activity, PendingIntent PendingIntent);
}
