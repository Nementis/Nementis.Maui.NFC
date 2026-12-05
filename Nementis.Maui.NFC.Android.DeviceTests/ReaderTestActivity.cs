using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Nfc;
using Android.OS;
using Microsoft.Maui.LifecycleEvents;

[assembly: UsesPermission(global::Android.Manifest.Permission.Nfc)]

namespace Nementis.Maui.NFC.Android.DeviceTests;

/// <summary>Delivers real Android Activity callbacks to the lifecycle delegates installed by production UseNfc.</summary>
[Activity(Exported = true, LaunchMode = LaunchMode.SingleTop)]
[IntentFilter([NfcAdapter.ActionNdefDiscovered], Categories = [Intent.CategoryDefault], DataMimeType = "text/plain")]
[IntentFilter([NfcAdapter.ActionNdefDiscovered], Categories = [Intent.CategoryDefault],
  DataScheme = "https", DataHost = "example.org", DataPath = "/nfc")]
[IntentFilter([NfcAdapter.ActionTechDiscovered], Categories = [Intent.CategoryDefault])]
[MetaData(NfcAdapter.ActionTechDiscovered, Resource = "@xml/nfc_technologies")]
public sealed class ReaderTestActivity : Activity {
  /// <summary>Gets or sets the lifecycle service from the instrumented MAUI registration.</summary>
  internal static ILifecycleEventService? Events { get; set; }
  /// <summary>Gets or sets a one-shot signal used to await real activity recreation/resume without timing sleeps.</summary>
  internal static TaskCompletionSource<ReaderTestActivity>? NextResume { get; set; }

  /// <summary>Forwards actual Android creation to the registered MAUI lifecycle adapter.</summary>
  /// <param name="savedInstanceState">The optional Android recreation state.</param>
  protected override void OnCreate(Bundle? savedInstanceState) {
    base.OnCreate(savedInstanceState);
    Events!.InvokeEvents<AndroidLifecycle.OnCreate>(nameof(AndroidLifecycle.OnCreate),
      callback => callback(this, savedInstanceState));
  }

  /// <summary>Forwards the actual Android resume boundary.</summary>
  protected override void OnResume() {
    base.OnResume();
    Events!.InvokeEvents<AndroidLifecycle.OnResume>(nameof(AndroidLifecycle.OnResume), callback => callback(this));
    var completion = NextResume;
    NextResume = null;
    completion?.TrySetResult(this);
  }

  /// <summary>Forwards a real Android intent callback to production NFC intent routing.</summary>
  /// <param name="intent">The newly delivered NFC or unrelated activity intent.</param>
  protected override void OnNewIntent(Intent? intent) {
    base.OnNewIntent(intent);
    Events!.InvokeEvents<AndroidLifecycle.OnNewIntent>(nameof(AndroidLifecycle.OnNewIntent),
      callback => callback(this, intent));
  }

  /// <summary>Forwards pause before returning to Android, enforcing synchronous native reader shutdown.</summary>
  protected override void OnPause() {
    Events!.InvokeEvents<AndroidLifecycle.OnPause>(nameof(AndroidLifecycle.OnPause), callback => callback(this));
    base.OnPause();
  }

  /// <summary>Forwards destruction and releases the activity lifetime.</summary>
  protected override void OnDestroy() {
    Events?.InvokeEvents<AndroidLifecycle.OnDestroy>(nameof(AndroidLifecycle.OnDestroy), callback => callback(this));
    base.OnDestroy();
  }
}
