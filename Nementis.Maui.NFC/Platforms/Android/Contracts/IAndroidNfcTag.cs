using Android.Nfc.Tech;

namespace Nementis.Maui.NFC.AndroidExtensions;

/// <summary>
///   Exposes Android-specific connection acquisition on the same discovered tag and coordinator.
///   This view is available only in the Android target and does not create an independent native owner.
/// </summary>
public interface IAndroidNfcTag : INfcTag {
  /// <summary>Gets copied barcode discovery metadata, or null when absent; this property never opens a native connection.</summary>
  AndroidNfcBarcodeMetadata? Barcode { get; }

  /// <summary>Acquires the optional exact Classic technology for retained authentication and block/value workflows.</summary>
  /// <param name="timeout">An optional positive software acquisition deadline.</param>
  /// <param name="cancellationToken">Cancels acquisition through independent native close.</param>
  /// <returns>An owned typed connection, or Unsupported when the actual tag/controller lacks Classic support.</returns>
  /// <exception cref="ArgumentOutOfRangeException">The deadline is invalid.</exception>
  /// <exception cref="ObjectDisposedException">The tag's managed owner was disposed.</exception>
  Task<NfcResult<IAndroidMifareClassicConnection>> OpenMifareClassicConnectionAsync(
    TimeSpan? timeout = null, CancellationToken cancellationToken = default);

  /// <summary>Acquires the optional exact Ultralight technology without substituting raw NFC-A.</summary>
  /// <param name="timeout">An optional positive software acquisition deadline.</param>
  /// <param name="cancellationToken">Cancels acquisition through independent native close.</param>
  /// <returns>An owned typed connection, or Unsupported when the actual tag/controller lacks Ultralight support.</returns>
  /// <exception cref="ArgumentOutOfRangeException">The deadline is invalid.</exception>
  /// <exception cref="ObjectDisposedException">The tag's managed owner was disposed.</exception>
  Task<NfcResult<IAndroidMifareUltralightConnection>> OpenMifareUltralightConnectionAsync(
    TimeSpan? timeout = null, CancellationToken cancellationToken = default);

  /// <summary>Acquires a retained raw connection to one exact Android technology without selecting the first tag technology.</summary>
  /// <param name="technology">The exact native raw transport; absent optional technologies return Unsupported.</param>
  /// <param name="timeout">An optional positive software acquisition deadline.</param>
  /// <param name="cancellationToken">Cancels acquisition through independent native close.</param>
  /// <returns>An owned raw connection, or a typed unsupported, busy, lifetime, cancellation or cleanup failure.</returns>
  /// <exception cref="ArgumentOutOfRangeException">The technology or deadline is invalid.</exception>
  /// <exception cref="ObjectDisposedException">The managed owner was disposed.</exception>
  Task<NfcResult<IAndroidNfcRawConnection>> OpenRawConnectionAsync(AndroidNfcRawTechnology technology,
    TimeSpan? timeout = null, CancellationToken cancellationToken = default);

  /// <summary>
  ///   Acquires an exclusive connection to the exact requested native technology on a worker thread.
  ///   Only one technology may remain connected; unavailable technology returns Unsupported and competing access returns Busy.
  /// </summary>
  /// <typeparam name="TTechnology">The exact Android tag technology binding to acquire, such as <see cref="MifareClassic"/>.</typeparam>
  /// <param name="timeout">An optional finite positive software deadline for acquisition; null adds no deadline.</param>
  /// <param name="cancellationToken">Cancels acquisition or interrupts native work through independent connection close.</param>
  /// <returns>
  ///   An owned connection on success, or a typed acquisition, lifetime, cancellation or cleanup failure.
  ///   The caller must asynchronously dispose any returned connection.
  /// </returns>
  /// <exception cref="ObjectDisposedException">The managed tag owner has already been disposed.</exception>
  /// <exception cref="ArgumentOutOfRangeException">The optional deadline is not finite and positive.</exception>
  Task<NfcResult<IAndroidNfcConnection<TTechnology>>> OpenConnectionAsync<TTechnology>(
    TimeSpan? timeout = null, CancellationToken cancellationToken = default) where TTechnology : Java.Lang.Object, ITagTechnology;
}

/// <summary>
///   Owns an exclusive Android native connection and retains authentication or selection across sequential commands.
///   Failed cleanup quarantines the owner instead of admitting a competing connection.
/// </summary>
/// <typeparam name="TTechnology">The exact Android technology type borrowed by native command callbacks.</typeparam>
/// <remarks>
///   Asynchronous disposal is idempotent and performs non-cancellable release. It throws <see cref="IOException"/>
///   when resource release cannot be confirmed rather than returning success.
/// </remarks>
public interface IAndroidNfcConnection<TTechnology> : IAsyncDisposable
  where TTechnology : Java.Lang.Object, ITagTechnology {
  /// <summary>Gets the opaque identity of this connection lease, independent of the native tag identifier.</summary>
  Guid Id { get; }
  /// <summary>Gets the identity of the scan session that owns this connection.</summary>
  Guid SessionId { get; }
  /// <summary>Gets the discovered tag lifetime identity to which this connection is exclusively bound.</summary>
  Guid TagId { get; }
  /// <summary>Gets whether this lease remains valid; true does not guarantee continued radio presence.</summary>
  bool IsValid { get; }
  /// <summary>Occurs when this lease becomes unusable because of tag, session, owner or resource invalidation.</summary>
  event EventHandler<NfcInvalidatedEventArgs>? Invalidated;

  /// <summary>
  ///   Invokes one synchronous worker callback with the connected native technology under this exclusive lease.
  ///   The borrowed object must not be retained, closed, reconfigured or used asynchronously.
  ///   Concurrent submissions return Busy, and native commands are never replayed automatically.
  /// </summary>
  /// <typeparam name="T">The non-null value returned by the synchronous callback.</typeparam>
  /// <param name="operation">The non-null callback that borrows the native technology only until it returns.</param>
  /// <param name="mayMutate">Whether the callback may change tag data, allowing uncertain effects to survive interruption.</param>
  /// <param name="timeout">An optional finite positive software deadline; native technology timeouts remain independent.</param>
  /// <param name="cancellationToken">Cancels the request or closes the connection independently of blocked native I/O.</param>
  /// <returns>
  ///   The committed callback value or a typed native failure, preserving mutation and cleanup effects.
  ///   Native false values and protocol status responses remain the caller's responsibility to interpret.
  /// </returns>
  /// <exception cref="ArgumentNullException">The <paramref name="operation"/> is null.</exception>
  /// <exception cref="ObjectDisposedException">The managed connection has already been disposed.</exception>
  /// <exception cref="ArgumentOutOfRangeException">The optional deadline is not finite and positive.</exception>
  /// <remarks>
  ///   Callback programming exceptions propagate normally rather than becoming NFC failures.
  ///   Only native-boundary failures are mapped to typed results; native access is advanced, not safe by construction.
  /// </remarks>
  Task<NfcResult<T>> ExecuteNativeAsync<T>(
    Func<TTechnology, T> operation, bool mayMutate = false, TimeSpan? timeout = null,
    CancellationToken cancellationToken = default)
    where T : notnull;

  /// <summary>
  ///   Idempotently closes the native connection and reports cleanup failures without permitting unsafe reacquisition.
  /// </summary>
  /// <param name="cancellationToken">Cancels the close request; cancellation does not certify resource release.</param>
  /// <returns>The committed release outcome, including explicit cancellation or resource failure when applicable.</returns>
  /// <exception cref="ObjectDisposedException">The managed connection has already been disposed.</exception>
  Task<NfcResult> CloseAsync(CancellationToken cancellationToken = default);
}
