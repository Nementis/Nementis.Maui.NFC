using Nementis.Maui.NFC.AndroidExtensions;

namespace Nementis.Maui.NFC.Tests.Consumers;

/// <summary>Compile-checks explicit dispatch entry consumption without relying on unfinished application samples.</summary>
public static class AndroidDispatchWorkflow {
  /// <summary>Starts dispatch, subscribes before draining entry, and releases the owned scan on every exit path.</summary>
  /// <param name="service">The single DI-owned NFC service.</param>
  /// <param name="delivery">The Android delivery service configured with launch opt-in by the host.</param>
  /// <param name="onTag">The discovery subscriber attached before buffered entry is consumed.</param>
  /// <param name="cancellationToken">Cancels startup or consumption with a typed cancelled outcome.</param>
  /// <returns>Whether entry was submitted, or a typed start/entry failure retaining its correlation and effects.</returns>
  /// <exception cref="ArgumentNullException">A required service or subscriber is null.</exception>
  /// <exception cref="IOException">Owned scan cleanup cannot be confirmed.</exception>
  /// <remarks>
  ///   This short-lived compile-only consumer does not perform RF I/O or certify device support.
  ///   An application should retain its session for as long as the user-owned scanning workflow requires.
  /// </remarks>
  public static async Task<NfcResult<bool>> ReceiveEntryAsync(INfcService service,
    AndroidNfcIntentDelivery delivery, EventHandler<NfcTagDiscoveredEventArgs> onTag,
    CancellationToken cancellationToken = default) {
    ArgumentNullException.ThrowIfNull(service);
    ArgumentNullException.ThrowIfNull(delivery);
    ArgumentNullException.ThrowIfNull(onTag);
    var started = await service.StartSessionAsync(new AndroidNfcScanOptions {
      Backend = NfcBackend.AndroidForegroundDispatch,
      Mode = NfcDiscoveryMode.Tag,
      Dispatch = new() {
        NdefFilters = [new() { MimeType = "text/plain" }, new() { Scheme = "https" }],
        TechnologyGroups = [["android.nfc.tech.NfcA", "android.nfc.tech.IsoDep"]]
      }
    }, cancellationToken);
    if (!started.IsSuccess) return NfcResult<bool>.Failure(started.Context, started.Error!, started.Effects);
    await using var session = started.Value;
    session.TagDiscovered += onTag;
    return await delivery.DeliverPendingAsync(session, cancellationToken);
  }
}
