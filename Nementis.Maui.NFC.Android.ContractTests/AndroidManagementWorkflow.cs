using Nementis.Maui.NFC.AndroidExtensions;

namespace Nementis.Maui.NFC.Tests.Consumers;

/// <summary>Compile-tests independently consumed Android management interfaces, without executing mutations as a binding probe.</summary>
public static class AndroidManagementWorkflow {
  /// <summary>Invokes only the explicitly requested optional read-only operation after host-owned consent.</summary>
  /// <param name="tag">The current owned discovery whose view must exist.</param>
  /// <param name="token">Cancels without undoing irreversible native effects.</param>
  /// <returns>The actual locking result, or Unsupported without fallback.</returns>
  public static Task<NfcResult> LockConsentedDisposableTagAsync(INfcTag tag, CancellationToken token) =>
    tag.GetProtocol<INfcNdefReadOnlyTag>() is { } view ? view.MakeReadOnlyAsync(token)
      : Task.FromResult(NfcResult.Failure(NfcOperationContext.Create(tag.SessionId, tag.Id),
        new(NfcErrorCode.Unsupported, "consumer.readOnly.unavailable")));

  /// <summary>Invokes one deliberately selected formatting operation with a complete required initial message.</summary>
  /// <param name="view">The exact NdefFormatable capability obtained from a live discovery.</param>
  /// <param name="message">The host's complete initial message.</param>
  /// <param name="permanentlyReadOnly">True only after explicit additional host consent for permanent locking.</param>
  /// <param name="token">Cancels through independent close with truthful partial-mutation effects.</param>
  /// <returns>The one native formatting outcome, without write fallback or retry.</returns>
  public static Task<NfcResult> FormatConsentedDisposableTagAsync(IAndroidNdefFormatableTag view,
    NfcNdefMessage message, bool permanentlyReadOnly, CancellationToken token) => permanentlyReadOnly
      ? view.FormatReadOnlyAsync(message, token) : view.FormatAsync(message, token);

  /// <summary>Shows that ignore callbacks and SDK-gated metadata are public typed contracts, not native-handle escapes.</summary>
  /// <param name="ignore">The exact current tag's ignore view, retained by its host after acceptance.</param>
  /// <param name="removed">The host callback, which it must unsubscribe when its session ends.</param>
  /// <param name="management">The DI-resolved public management service.</param>
  /// <param name="token">Cancels before the native management request is submitted.</param>
  /// <returns>The guarded information result; this compile-only consumer does not submit ignore or radio control.</returns>
  public static Task<NfcResult<AndroidNfcAdapterInfo>> ObserveAndInspectAsync(IAndroidNfcIgnoreTag ignore,
    EventHandler removed, IAndroidNfcAdapterManagement management, CancellationToken token) {
    ignore.NativeRemoved += removed;
    return management.GetInfoAsync(token);
  }
}
