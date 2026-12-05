using Nementis.Maui.NFC;

namespace Nementis.Maui.NFC.Examples;

/// <summary>Projects the library's committed outcomes into notifications without submitting any NFC work.</summary>
/// <remarks>Register this instance as an <see cref="INfcOperationObserver"/> before resolving the NFC coordinator.</remarks>
public sealed class CompletionObserver : INfcOperationObserver {
  /// <summary>Occurs on the library's ordered dispatcher with the exact result returned to the awaiting caller.</summary>
  public event EventHandler<NfcResult>? Completed;

  /// <summary>Forwards one committed outcome; it neither retries nor wraps the original operation.</summary>
  /// <param name="result">The original result, including correlation, mutation, verification and cleanup information.</param>
  /// <exception cref="ArgumentNullException">The result is null.</exception>
  public void OnCompleted(NfcResult result) {
    ArgumentNullException.ThrowIfNull(result);
    Completed?.Invoke(this, result);
  }
}
