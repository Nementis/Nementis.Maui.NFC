namespace Nementis.Maui.NFC.Tests;

/// <summary>
///   Supplies one production provider, wired to a simulated native backend, to <see cref="NfcProviderConformanceTests{TFixture}"/>.
///   Members expose only portable contracts; each fixture keeps its native test doubles private.
/// </summary>
/// <remarks>
///   <see cref="DiscoverAsync"/> must yield a writable NDEF tag whose live message is the English text record
///   <see cref="NfcConformance.InitialText"/> and which exposes ISO 7816 answering every APDU with SW 9000.
///   Any other difference between providers must be visible only through the tag's declared capabilities.
/// </remarks>
public interface INfcConformanceFixture : IAsyncDisposable {
  /// <summary>Gets the production service resolved with the fixture's provider.</summary>
  INfcService Service { get; }
  /// <summary>Gets the monotonic number of simulated native calls, including technology lookups.</summary>
  int NativeIo { get; }
  /// <summary>Starts a native-confirmed session able to discover the fixture's tag.</summary>
  /// <returns>The active production session.</returns>
  Task<INfcScanSession> StartAsync();
  /// <summary>Publishes one native discovery through the provider and waits until the pipeline is idle.</summary>
  /// <param name="session">The active session receiving the discovery.</param>
  /// <returns>The tag published through <see cref="INfcScanSession.TagDiscovered"/>.</returns>
  Task<INfcTag> DiscoverAsync(INfcScanSession session);
  /// <summary>Simulates the operating system ending the native session and waits until the pipeline is idle.</summary>
  /// <returns>Completion of the native end and its notifications.</returns>
  Task EndNativeSessionAsync();
  /// <summary>Makes the next native NDEF write block until the provider's declared cancellation mechanism interrupts it.</summary>
  /// <returns>A task completing once the blocked write has been admitted by the native backend.</returns>
  Task BlockNextWrite();
  /// <summary>
  ///   Makes native release of the current session fail from now on, so stopping and disposing it report a cleanup
  ///   failure that stays quarantined. Fixture disposal then tolerates the retained release failure.
  /// </summary>
  void FailCleanup();
  /// <summary>Waits until queued coordinator work and ordered notifications have completed.</summary>
  /// <returns>Completion of all pending work.</returns>
  Task WhenIdleAsync();
}
