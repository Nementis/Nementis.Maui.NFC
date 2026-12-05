using Microsoft.Maui.Hosting;
using Nementis.Maui.NFC.AndroidExtensions;
using Nementis.Maui.NFC.Configuration;
using Nementis.Maui.NFC.IosExtensions;

namespace Nementis.Maui.NFC.Tests.Documentation;

// Compiled documentation snippets of Documentation/how-to/Launch-From-Tag.md. Snippets that the
// reference app does not contain live here so that they compile against the current API. LaunchGuideTests fails when a
// "#region snippet:" block differs from the guide. These methods are compile-only: they are never executed.
internal static class LaunchGuideSnippets {
  internal static MauiAppBuilder QuickStart(MauiAppBuilder builder) =>
  #region snippet: quick-start-registration
    // MauiProgram.CreateMauiApp: the same shared code on Android and iOS.
    builder.UseNfc(new NfcIntegrationOptions {
      LaunchEntry = new NfcLaunchEntryOptions {
        UriFilters = [new NfcLaunchUriFilter("https", "tags.example.org", "/nfc")]
      }
    });
  #endregion

  internal static MauiAppBuilder IosEntryOnly(MauiAppBuilder builder) =>
  #region snippet: ios-entry-only
    builder.UseNfc(new IosNfcIntegrationOptions {
      LaunchEntry = new NfcLaunchEntryOptions {
        UriFilters = [new("https", "tags.example.org", "/nfc")]
      }
    });
  #endregion

  internal static bool AssociatedDomainsMissing(INfcService nfc) {
    #region snippet: ios-associated-domains-check
    // nfc is the resolved INfcService.
    var missing = nfc.Capabilities.Diagnostics.Any(d =>
      d.Feature == NfcFeature.LaunchEntry && d.Code == "ios.launch.associatedDomains.missing");
    #endregion
    return missing;
  }

  internal static void LogDiagnostics(INfcService nfc, INfcLaunchEntryService launch, Action<string> log) {
    #region snippet: launch-diagnostics
    // Availability: Ready on Android, Unknown on iOS (device dependent), ConfigurationMissing without the opt-in.
    log($"LaunchEntry: {launch.Capability.Availability} ({launch.Capability.ReasonCode})");
    foreach (var diagnostic in nfc.Capabilities.Diagnostics.Where(d => d.Feature == NfcFeature.LaunchEntry)) {
      // HelpLink points to the row of the code in the diagnostics reference of this guide.
      log($"{diagnostic.Kind} {diagnostic.Code}: {diagnostic.HelpLink}");
    }
    #endregion
  }

  internal static void AndroidDetails(NfcLaunchEntry entry, Action<string> log) {
    #region snippet: android-details
    // Portable check: only Android entries carry a snapshot (UID and technologies).
    if (entry.Snapshot is not null) log($"Technologies: {entry.Snapshot.Technologies.Length}");
    // Android-only data; GetAndroidDetails returns null for iOS entries.
    if (entry.GetAndroidDetails() is { } details) {
      log($"{details.Action}: {details.NdefMessages.Length} messages, MIME {details.MimeType ?? "none"}");
      log($"UID present: {details.TagId is not null}; technologies: {string.Join(", ", details.Technologies)}");
    }
    #endregion
  }

  internal static NfcLaunchContinuationOptions SameIdentifier() =>
  #region snippet: android-same-identifier
    // Android only: also require the same tag UID. The portable options have no UID, because iOS entries carry none.
    new AndroidNfcLaunchContinuationOptions { Match = NfcLaunchTagMatch.SameMessage, SameIdentifier = true };
  #endregion

  internal static async Task<NfcResult> OpenTagIntentPreference(INfcLaunchEntryService launch,
    IAndroidNfcAdapterManagement management) {
    #region snippet: android-tag-intent-preference
    // API 36: the user can forbid tag intents for the app. Send them to the system setting.
    if (launch.Capability.ReasonCode == "android.launch.tagIntent.restricted") {
      return await management.OpenSettingsAsync(AndroidNfcSettingsPage.TagIntentPreference);
    }
    #endregion
    return NfcResult.Success(NfcOperationContext.Create());
  }
}
