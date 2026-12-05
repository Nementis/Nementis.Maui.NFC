using Android.App;
using Android.Content.PM;

namespace Nementis.Maui.NFC.LaunchEvidenceApp;

// Only ACTION_VIEW filters are declared, deliberately, so a tag can reach this app only as ACTION_VIEW. Android 16 with
// the NFC flag send_view_intent_for_url_tag_dispatch converts http/https URL tags to ACTION_VIEW + EXTRA_TAG (https
// filter). The custom scheme is never converted: it serves the negative case of a plain deep link without EXTRA_TAG.
[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, Exported = true, LaunchMode = LaunchMode.SingleTop,
  ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode
    | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
[IntentFilter(["android.intent.action.VIEW"],
  Categories = ["android.intent.category.DEFAULT", "android.intent.category.BROWSABLE"],
  DataScheme = "nementis-nfctest", DataHost = "view")]
[IntentFilter(["android.intent.action.VIEW"],
  Categories = ["android.intent.category.DEFAULT", "android.intent.category.BROWSABLE"],
  DataScheme = "https", DataHost = "nfctest.nementis.eu", DataPathPrefix = "/view/")]
public sealed class MainActivity : MauiAppCompatActivity { }
