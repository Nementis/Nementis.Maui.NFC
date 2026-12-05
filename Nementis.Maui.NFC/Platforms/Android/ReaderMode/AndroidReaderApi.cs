using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Nfc;

namespace Nementis.Maui.NFC.Platforms.Android;

/// <summary>Calls public Android NFC APIs without exposing an adapter that bypasses ownership arbitration.</summary>
internal sealed class AndroidReaderApi : IAndroidReaderApi {
  /// <summary>Retains the exact native adapter until disable succeeds.</summary>
  private NfcAdapter? _adapter;

  /// <inheritdoc />
  public NfcFeatureCapability DiscoveryCapability => GetDiscoveryCapability(checkReaderOption: true);

  /// <summary>Queries shared adapter availability without imposing a reader-only setting on foreground dispatch.</summary>
  /// <param name="checkReaderOption">Whether to check Android's API 35 reader-mode option.</param>
  /// <returns>The real permission, hardware and adapter state, without activating native discovery.</returns>
  internal static NfcFeatureCapability GetDiscoveryCapability(bool checkReaderOption) {
    var (availability, reason) = Classify(Application.Context, checkReaderOption);
    return AndroidDiscoveryClassification.Create(availability, reason);
  }

  /// <summary>Classifies permission, hardware, adapter state and the backend-specific user setting in precedence order.</summary>
  /// <param name="context">The application context used for the permission and adapter queries.</param>
  /// <param name="checkReaderOption">Whether to check Android's API 35 reader-mode option instead of the tag-intent preference.</param>
  /// <returns>The first failing condition, or the backend-specific ready reason.</returns>
  private static (NfcAvailability Availability, string Reason) Classify(Context context, bool checkReaderOption) {
    if (context.CheckCallingOrSelfPermission(global::Android.Manifest.Permission.Nfc) != Permission.Granted) {
      return (NfcAvailability.ConfigurationMissing, "android.permission.nfc.missing");
    }
    if (NfcAdapter.GetDefaultAdapter(context) is not { } adapter) {
      return (NfcAvailability.HardwareMissing, "adapter.hardware.missing");
    }
    if (!adapter.IsEnabled) {
      return (NfcAvailability.Disabled, "adapter.disabled");
    }
    if (checkReaderOption) {
      return OperatingSystem.IsAndroidVersionAtLeast(35) && adapter.IsReaderOptionSupported && !adapter.IsReaderOptionEnabled
        ? (NfcAvailability.Disabled, "android.reader.option.disabled")
        : (NfcAvailability.Ready, "android.reader.ready");
    }
    return OperatingSystem.IsAndroidVersionAtLeast(36) && adapter.IsTagIntentAppPreferenceSupported && !adapter.IsTagIntentAllowed
      ? (NfcAvailability.Restricted, "android.intent.preference.denied")
      : (NfcAvailability.Ready, "android.dispatch.ready");
  }

  /// <summary>Checks the API 36 per-app tag-intent preference; below API 36 the check is skipped without error.</summary>
  /// <returns>True only when the preference is supported and the user disallowed tag intents for this app.</returns>
  internal static bool IsTagIntentRestricted() {
    if (!OperatingSystem.IsAndroidVersionAtLeast(36)) return false;
    try {
      return NfcAdapter.GetDefaultAdapter(Application.Context) is { } adapter
        && adapter.IsTagIntentAppPreferenceSupported && !adapter.IsTagIntentAllowed;
    }
    catch (Java.Lang.SecurityException) {
      return false;
    }
  }

  /// <inheritdoc />
  public void Enable(Activity activity, NfcAdapter.IReaderCallback callback, NfcReaderFlags flags, Bundle? extras) {
    _adapter = NfcAdapter.GetDefaultAdapter(activity)
      ?? throw new Java.Lang.UnsupportedOperationException("NFC adapter is unavailable.");
    _adapter.EnableReaderMode(activity, callback, flags, extras);
  }

  /// <inheritdoc />
  public void Disable(Activity activity) {
    _adapter?.DisableReaderMode(activity);
    _adapter = null;
  }
}
