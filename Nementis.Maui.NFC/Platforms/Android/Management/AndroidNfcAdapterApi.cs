using System.Collections.Immutable;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Nfc;
using Android.OS;
using Nementis.Maui.NFC.AndroidExtensions;

namespace Nementis.Maui.NFC.Platforms.Android;

/// <summary>Owns only a public adapter-state receiver; it never enables discovery or exposes privileged control.</summary>
internal sealed class AndroidNfcAdapterApi : BroadcastReceiver, IAndroidNfcAdapterApi {
  /// <summary>Retains application context, never an activity.</summary>
  private readonly Context _context = Application.Context;
  /// <summary>Refreshes shared capabilities through the same lifecycle reconciliation ingress.</summary>
  private readonly NfcLifecycle _lifecycle;
  /// <summary>Stores the committed semantic state, including transitions from native broadcasts.</summary>
  private AndroidNfcAdapterState _state;
  /// <summary>Tracks the single receiver registration for deterministic disposal.</summary>
  private bool _registered;

  /// <summary>Registers state observation, not scanning, and reads an initial hardware/radio snapshot.</summary>
  /// <param name="lifecycle">The coordinator's pre-resolution lifecycle store.</param>
  public AndroidNfcAdapterApi(NfcLifecycle lifecycle) {
    _lifecycle = lifecycle;
    var adapter = NfcAdapter.GetDefaultAdapter(_context);
    if (_context.CheckCallingOrSelfPermission(global::Android.Manifest.Permission.Nfc) != Permission.Granted)
      _state = AndroidNfcAdapterState.Unknown;
    else if (adapter is null) _state = AndroidNfcAdapterState.Unavailable;
    else _state = adapter.IsEnabled ? AndroidNfcAdapterState.On : AndroidNfcAdapterState.Off;
    using var filter = new IntentFilter(NfcAdapter.ActionAdapterStateChanged);
    if (OperatingSystem.IsAndroidVersionAtLeast(33))
      _context.RegisterReceiver(this, filter, ReceiverFlags.Exported);
    else _context.RegisterReceiver(this, filter);
    _registered = true;
  }

  /// <inheritdoc />
  public event EventHandler<AndroidNfcAdapterStateChangedEventArgs>? StateChanged;

  /// <inheritdoc />
  public NfcResult<AndroidNfcAdapterInfo> GetInfo(NfcOperationContext context) {
    if (_context.CheckCallingOrSelfPermission(global::Android.Manifest.Permission.Nfc) != Permission.Granted)
      return NfcResult<AndroidNfcAdapterInfo>.Failure(context, new(NfcErrorCode.Configuration, "android.permission.nfc.missing"));
    try {
      var adapter = NfcAdapter.GetDefaultAdapter(_context);
      if (adapter is null)
        return NfcResult<AndroidNfcAdapterInfo>.Success(context, new((int)Build.VERSION.SdkInt,
          AndroidNfcAdapterState.Unavailable, null, null, null, null, null, null, null, null, null));
      var info = new AndroidNfcAdapterInfo((int)Build.VERSION.SdkInt, _state, GetAntennaInfo(adapter),
        null, null, null, null, null, null, null, null);
      if (OperatingSystem.IsAndroidVersionAtLeast(29))
        info = info with { SecureNfcSupported = adapter.IsSecureNfcSupported, SecureNfcEnabled = adapter.IsSecureNfcEnabled };
      if (OperatingSystem.IsAndroidVersionAtLeast(35))
        info = info with {
          ReaderOptionSupported = adapter.IsReaderOptionSupported,
          ReaderOptionEnabled = adapter.IsReaderOptionEnabled,
          ObserveModeSupported = adapter.IsObserveModeSupported,
          ObserveModeEnabled = adapter.IsObserveModeEnabled
        };
      if (OperatingSystem.IsAndroidVersionAtLeast(36))
        info = info with {
          TagIntentPreferenceSupported = adapter.IsTagIntentAppPreferenceSupported,
          TagIntentAllowed = adapter.IsTagIntentAllowed
        };
      return NfcResult<AndroidNfcAdapterInfo>.Success(context, info);
    }
    catch (Exception exception) when (AndroidConnectionErrors.Map(exception) is not null) {
      return NfcResult<AndroidNfcAdapterInfo>.Failure(context, AndroidConnectionErrors.Map(exception)!);
    }
  }

  /// <summary>Copies optional API 34 antenna metadata while releasing each native metadata object.</summary>
  /// <param name="adapter">The installed NFC adapter, not a discovery or radio-control owner.</param>
  /// <returns>Immutable reported antenna geometry, or null on older APIs or when native metadata is absent.</returns>
  private static AndroidNfcAntennaInfo? GetAntennaInfo(NfcAdapter adapter) {
    if (!OperatingSystem.IsAndroidVersionAtLeast(34)) return null;
    using var info = adapter.NfcAntennaInfo;
    if (info is null) return null;
    var positions = ImmutableArray.CreateBuilder<AndroidNfcAntennaPosition>();
    foreach (var item in info.AvailableNfcAntennas) {
      using (item) positions.Add(new(item.LocationX, item.LocationY));
    }
    return new(info.DeviceWidth, info.DeviceHeight, info.IsDeviceFoldable, positions.ToImmutable());
  }

  /// <inheritdoc />
  public NfcError? OpenSettings(AndroidNfcSettingsPage page) {
    try {
      if (page == AndroidNfcSettingsPage.TagIntentPreference) {
        if (!OperatingSystem.IsAndroidVersionAtLeast(36))
          return new(NfcErrorCode.Unsupported, "android.settings.tagIntent.requiresApi36");
        var adapter = NfcAdapter.GetDefaultAdapter(_context);
        if (adapter is null) return new(NfcErrorCode.NotAvailable, "adapter.hardware.missing");
        if (!adapter.IsTagIntentAppPreferenceSupported)
          return new(NfcErrorCode.Unsupported, "android.settings.tagIntent.notSupported");
      }
      using var intent = new Intent(page == AndroidNfcSettingsPage.Nfc
        ? global::Android.Provider.Settings.ActionNfcSettings : NfcAdapter.ActionChangeTagIntentPreference);
      intent.AddFlags(ActivityFlags.NewTask);
      _context.StartActivity(intent);
      return null;
    }
    catch (ActivityNotFoundException exception) {
      return new(NfcErrorCode.Unsupported, "android.settings.activityUnavailable", exception.GetType().FullName);
    }
    catch (Exception exception) when (AndroidConnectionErrors.Map(exception) is not null) {
      return AndroidConnectionErrors.Map(exception);
    }
  }

  /// <summary>Commits native transitions before notifying the coordinator and management facade.</summary>
  /// <param name="context">The receiver's application context.</param>
  /// <param name="intent">The native adapter-state broadcast; unrelated/malformed values are ignored.</param>
  public override void OnReceive(Context? context, Intent? intent) {
    if (!_registered || intent?.Action != NfcAdapter.ActionAdapterStateChanged) return;
    var state = intent.GetIntExtra(NfcAdapter.ExtraAdapterState, -1) switch {
      NfcAdapter.StateOff => AndroidNfcAdapterState.Off,
      NfcAdapter.StateTurningOn => AndroidNfcAdapterState.TurningOn,
      NfcAdapter.StateOn => AndroidNfcAdapterState.On,
      NfcAdapter.StateTurningOff => AndroidNfcAdapterState.TurningOff,
      _ => (AndroidNfcAdapterState?)null
    };
    if (state is null || state == _state) return;
    var previous = _state;
    _state = state.Value;
    _lifecycle.RefreshCapabilities();
    StateChanged?.Invoke(this, new(previous, _state));
  }

  /// <summary>Unregisters only this receiver; no adapter, scan or other application's resource is changed.</summary>
  /// <param name="disposing">Whether managed ownership is being released.</param>
  protected override void Dispose(bool disposing) {
    if (disposing && _registered) {
      _context.UnregisterReceiver(this);
      _registered = false;
    }
    base.Dispose(disposing);
  }
}
