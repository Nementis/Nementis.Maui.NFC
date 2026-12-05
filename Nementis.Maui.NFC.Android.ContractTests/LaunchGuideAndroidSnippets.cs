using Android.Content;
using Nementis.Maui.NFC.AndroidExtensions;

namespace Nementis.Maui.NFC.Tests.Consumers;

// Compile-only Android snippets of Documentation/how-to/Launch-From-Tag.md. They need Android types, so
// they are compiled here for net10.0-android. LaunchGuideTests in the unit tests fails when a "#region snippet:" block
// differs from the guide. These methods are never executed.
internal static class LaunchGuideAndroidSnippets {
  internal static NfcIntegrationOptions Before() =>
  #region snippet: migration-before
    // Before: Android-only opt-in. The entry was drained into an active foreground-dispatch session.
    new AndroidNfcIntegrationOptions { EnableIntentLaunch = true };
  #endregion

  internal static async Task<bool> Drain(AndroidNfcIntentDelivery delivery, INfcScanSession session) {
    #region snippet: migration-drain
    // Still supported: publishes the pending entry's tag to the session's TagDiscovered handlers.
    // It shares one buffer with INfcLaunchEntryService: whichever surface takes the entry first consumes it.
    var delivered = await delivery.DeliverPendingAsync(session);
    #endregion
    return delivered.IsSuccess && delivered.Value;
  }

  internal static NfcIntegrationOptions After() =>
  #region snippet: migration-after
    // After: the portable opt-in, shared with iOS. Android-only options stay available on the same object.
    new AndroidNfcIntegrationOptions {
      LaunchEntry = new NfcLaunchEntryOptions { UriFilters = [new("https", "tags.example.org", "/nfc")] }
    };
  #endregion

  internal static bool AlreadyCaptured(Intent intent) =>
  #region snippet: android-consumed-marker
    // In your own activity callbacks: skip an NFC intent that the library already captured.
    intent.GetBooleanExtra(AndroidNfcLaunchExtensions.ConsumedIntentExtra, false);
  #endregion
}
