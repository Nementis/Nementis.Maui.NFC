using Android.App;
using Android.Nfc;
using Android.OS;

namespace Nementis.Maui.NFC.Platforms.Android;

/// <summary>Submits Android's single native ignore registration without exposing the adapter to applications.</summary>
internal static class AndroidTagIgnoreApi {
  /// <summary>Creates a removal listener whose managed callback is weakly retained by the native service.</summary>
  /// <param name="tag">The original discovery handle.</param>
  /// <param name="debounce">The validated nonnegative native debounce interval.</param>
  /// <param name="removed">The view-owned callback; the consumer must retain its view to observe removal.</param>
  /// <returns>The actual native acceptance flag, never converted to unconditional success.</returns>
  /// <exception cref="NfcConnectionException">NFC hardware is unavailable.</exception>
  internal static bool Ignore(Tag tag, int debounce, Action removed) {
    var adapter = NfcAdapter.GetDefaultAdapter(Application.Context)
      ?? throw new NfcConnectionException(new(NfcErrorCode.NotAvailable, "adapter.hardware.missing"));
    var listener = new RemovalListener(removed);
    using var handler = new Handler(Looper.MainLooper!);
    try {
      var accepted = adapter.Ignore(tag, debounce, listener, handler);
      if (!accepted) listener.Dispose();
      return accepted;
    }
    catch {
      listener.Dispose();
      throw;
    }
  }

  /// <summary>Allows Android to retain its listener without rooting the session or tag through application callbacks.</summary>
  /// <param name="removed">The callback owned strongly by the operation view until it is no longer observed.</param>
  private sealed class RemovalListener(Action removed) : Java.Lang.Object, NfcAdapter.IOnTagRemovedListener {
    /// <summary>Retains the target weakly because Android provides no ordinary-app unignore operation.</summary>
    private readonly WeakReference<Action> _removed = new(removed);
    /// <inheritdoc />
    public void OnTagRemoved() {
      if (_removed.TryGetTarget(out var callback)) callback();
    }
  }
}
