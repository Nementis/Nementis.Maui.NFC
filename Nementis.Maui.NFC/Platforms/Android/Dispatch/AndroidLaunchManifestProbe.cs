using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Nfc;

namespace Nementis.Maui.NFC.Platforms.Android;

/// <summary>Resolves <c>NDEF_DISCOVERED</c> intents against the installed package through the package manager.</summary>
internal sealed class AndroidLaunchManifestProbe : IAndroidLaunchManifestProbe {
  /// <inheritdoc />
  public bool? ResolvesNdefDiscovered(string? uri, string? mimeType) {
    try {
      var context = Application.Context;
      var intent = new Intent(NfcAdapter.ActionNdefDiscovered).SetPackage(context.PackageName);
      if (uri is not null) intent.SetData(global::Android.Net.Uri.Parse(uri));
      else if (mimeType is not null) intent.SetType(mimeType);
      var manager = context.PackageManager;
      if (manager is null) return null;
      var activities = OperatingSystem.IsAndroidVersionAtLeast(33)
        ? manager.QueryIntentActivities(intent, PackageManager.ResolveInfoFlags.Of((long)PackageInfoFlags.MatchDefaultOnly))
        : QueryLegacy(manager, intent);
      return activities.Count > 0;
    }
    catch (Java.Lang.Throwable) {
      return null;
    }
  }

#pragma warning disable CA1422 // The flags overload is the only one available below API 33.
  private static IList<ResolveInfo> QueryLegacy(PackageManager manager, Intent intent) =>
    manager.QueryIntentActivities(intent, PackageInfoFlags.MatchDefaultOnly);
#pragma warning restore CA1422
}
