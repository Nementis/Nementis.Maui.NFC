namespace Nementis.Maui.NFC.AndroidExtensions;

/// <summary>
///   Exposes native Android ignore/debounce, not universal presence detection. Android can track only its
///   current ignore request; random/changing UIDs, other tags and controller polling affect the behavior.
/// </summary>
public interface IAndroidNfcIgnoreTag : INfcTagProtocol {
  /// <summary>
  ///   Occurs once when Android reports removal for an accepted request, on the owning dispatcher.
  ///   There is no guaranteed callback or deadline; notifications after session suspension/end are suppressed.
  /// </summary>
  event EventHandler? NativeRemoved;
  /// <summary>
  ///   Requests native ignore until removal for at least the debounce interval. Successful ignore ends the
  ///   old tag lifetime; keep this view subscribed if a removal notification is desired. No RF connection is opened.
  /// </summary>
  /// <param name="debounceMilliseconds">The nonnegative native removal debounce interval, in milliseconds.</param>
  /// <param name="cancellationToken">Cancels before native submission only; native ignore cannot be undone or interrupted.</param>
  /// <returns>A typed outcome; native false is failure, not success. Completed describes adapter ignore, not tag-data mutation.</returns>
  /// <exception cref="ArgumentOutOfRangeException">The debounce interval is negative.</exception>
  /// <exception cref="ObjectDisposedException">The managed session owner has been disposed.</exception>
  Task<NfcResult> IgnoreAsync(int debounceMilliseconds, CancellationToken cancellationToken = default);
}
