using Android.App;
using Android.Content.PM;

namespace Nementis.Maui.NFC.ReferenceApp;

/// <summary>Hosts library-managed reader/dispatch lifecycles and explicitly opted-in system NFC entry.</summary>
/// <remarks>Manifest filters route only advertised MIME/URI/technology cases; they do not enable background scanning.</remarks>
[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, Exported = true, LaunchMode = LaunchMode.SingleTop,
  ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode
    | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
[IntentFilter(["android.nfc.action.NDEF_DISCOVERED"], Categories = ["android.intent.category.DEFAULT"], DataMimeType = "text/plain")]
[IntentFilter(["android.nfc.action.NDEF_DISCOVERED"], Categories = ["android.intent.category.DEFAULT"], DataScheme = "https")]
[IntentFilter(["android.nfc.action.TECH_DISCOVERED"], Categories = ["android.intent.category.DEFAULT"])]
[IntentFilter(["android.intent.action.VIEW"], Categories = ["android.intent.category.DEFAULT", "android.intent.category.BROWSABLE"],
  DataScheme = "https", DataHost = "mauitest.nementis.eu", DataPathPrefix = "/nfc/", AutoVerify = true)]
[MetaData("android.nfc.action.TECH_DISCOVERED", Resource = "@xml/nfc_technologies")]
public sealed class MainActivity : MauiAppCompatActivity { }
