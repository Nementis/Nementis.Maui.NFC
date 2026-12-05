using Android.App;
using Android.Content;
using Android.Nfc;
using Android.OS;
using Android.Runtime;
using Nementis.Maui.NFC.AndroidExtensions;
using Nementis.Maui.NFC.Platforms.Android;

namespace Nementis.Maui.NFC.Android.DeviceTests;

/// <summary>Checks actual Android state-receiver and guarded metadata bindings without RF or destructive tag operations.</summary>
[Instrumentation(Name = "org.nementis.nfc.devicetests.ManagementInstrumentation",
  TargetPackage = "org.nementis.nfc.devicetests")]
public sealed class ManagementInstrumentation : Instrumentation {
  /// <summary>Constructs the managed peer launched by Android instrumentation.</summary>
  /// <param name="handle">The JNI peer handle.</param>
  /// <param name="ownership">The JNI ownership policy.</param>
  public ManagementInstrumentation(IntPtr handle, JniHandleOwnership ownership) : base(handle, ownership) { }

  /// <summary>Starts the worker without blocking Android's main callback thread.</summary>
  /// <param name="arguments">Optional instrumentation arguments.</param>
  public override void OnCreate(Bundle? arguments) { base.OnCreate(arguments); Start(); }

  /// <summary>Reports an explicit failure if native guards, receiver normalization or duplicate suppression are incorrect.</summary>
  public override void OnStart() {
    using var results = new Bundle();
    try {
      RunOnMainSync(VerifyNativeStateAndMetadata);
      results.PutString("stream",
        "PASS: Android management guarded metadata, state normalization, duplicate suppression and receiver release. No RF tested.\n");
      Finish(Result.Ok, results);
    }
    catch (Exception exception) {
      results.PutString("stream", $"FAIL: {exception}\n");
      Finish(Result.Canceled, results);
    }
  }

  /// <summary>Exercises the production receiver using synthetic intents, never changing the actual device radio.</summary>
  private void VerifyNativeStateAndMetadata() {
    var lifecycle = new NfcLifecycle();
    using var api = new AndroidNfcAdapterApi(lifecycle);
    var transitions = new List<AndroidNfcAdapterStateChangedEventArgs>();
    var refreshes = 0;
    api.StateChanged += (_, args) => transitions.Add(args);
    lifecycle.Changed += (_, _) => refreshes++;
    using var intent = new Intent(NfcAdapter.ActionAdapterStateChanged);
    api.OnReceive(TargetContext, intent.PutExtra(NfcAdapter.ExtraAdapterState, NfcAdapter.StateTurningOn));
    api.OnReceive(TargetContext, intent.PutExtra(NfcAdapter.ExtraAdapterState, NfcAdapter.StateTurningOn));
    api.OnReceive(TargetContext, intent.PutExtra(NfcAdapter.ExtraAdapterState, NfcAdapter.StateOn));
    api.OnReceive(TargetContext, intent.PutExtra(NfcAdapter.ExtraAdapterState, -100));
    Require(transitions.Count == 2 && refreshes == 2, "Native duplicate/invalid broadcasts were not suppressed.");
    Require(transitions[0].Current == AndroidNfcAdapterState.TurningOn
      && transitions[1].Previous == AndroidNfcAdapterState.TurningOn
      && transitions[1].Current == AndroidNfcAdapterState.On, "Native state transition order was lost.");
    var result = api.GetInfo(NfcOperationContext.Create());
    Require(result.IsSuccess, result.Error?.ReasonCode ?? "Native metadata failed.");
    var info = result.Value;
    if ((int)Build.VERSION.SdkInt < 29) Require(info.SecureNfcSupported is null, "Unguarded API 29 metadata.");
    if ((int)Build.VERSION.SdkInt < 34) Require(info.Antenna is null, "Unguarded API 34 antenna metadata.");
    if ((int)Build.VERSION.SdkInt < 35)
      Require(info.ReaderOptionSupported is null && info.ObserveModeSupported is null, "Unguarded API 35 metadata.");
    if ((int)Build.VERSION.SdkInt < 36) {
      Require(info.TagIntentAllowed is null, "Unguarded API 36 metadata.");
      Require(api.OpenSettings(AndroidNfcSettingsPage.TagIntentPreference)?.Code == NfcErrorCode.Unsupported,
        "An API 36 settings action was invoked on an older device.");
    }
    api.Dispose();
    api.OnReceive(TargetContext, intent.PutExtra(NfcAdapter.ExtraAdapterState, NfcAdapter.StateOff));
    Require(transitions.Count == 2, "Disposed native state receiver published a callback.");
  }

  /// <summary>Fails instrumentation without reporting incomplete native checks as success.</summary>
  /// <param name="condition">The required invariant.</param>
  /// <param name="message">The actionable failure description.</param>
  /// <exception cref="InvalidOperationException">The invariant did not hold.</exception>
  private static void Require(bool condition, string message) {
    if (!condition) throw new InvalidOperationException(message);
  }
}
