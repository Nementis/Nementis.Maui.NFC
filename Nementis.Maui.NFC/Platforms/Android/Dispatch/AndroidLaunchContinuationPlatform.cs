namespace Nementis.Maui.NFC.AndroidExtensions;

/// <summary>Continues on Android through foreground dispatch, reusing the launch tag retained by the intent inbox.</summary>
/// <param name="inbox">The pre-DI intent inbox that owns the dispatch binding and the shared launch buffer.</param>
internal sealed class AndroidLaunchContinuationPlatform(AndroidIntentInbox inbox) : INfcLaunchContinuationPlatform {
  /// <inheritdoc />
  public NfcLaunchContinuationPlan Plan(NfcLaunchContinuationOptions options) =>
    AndroidLaunchContinuationPlanning.Plan(options);

  /// <inheritdoc />
  public bool TryPublishRetained(INfcScanSession session, NfcLaunchEntry entry) =>
    entry.CanContinueWithTag && inbox.PublishRetained(session, entry);
}
