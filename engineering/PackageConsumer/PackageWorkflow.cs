using Microsoft.Extensions.DependencyInjection;
using Nementis.Maui.NFC;
using Nementis.Maui.NFC.Configuration;
#if ANDROID
using Nementis.Maui.NFC.AndroidExtensions;
#elif IOS
using Nementis.Maui.NFC.IosExtensions;
#endif

namespace Nementis.Maui.Nfc.PackageConsumer;

/// <summary>Compiles portable and native APIs from NuGet alone, without repository source or project references.</summary>
public static class PackageWorkflow {
#if !ANDROID && !IOS
  /// <summary>Exercises portable package dependencies, registration, codecs and truthful unsupported-target behavior.</summary>
  /// <param name="args">Package directory, exact validation version and comma-separated packaged framework identifiers.</param>
  /// <returns>Completion after every package smoke assertion succeeds.</returns>
  /// <exception cref="InvalidOperationException">A codec, registration alias or unsupported-target result is incorrect.</exception>
  public static async Task Main(string[] args) {
    var message = new NfcNdefMessage([NfcNdefRtd.CreateTextRecord("Package consumer", "en")]);
    var record = message.Records.Single();
    var decoded = NfcNdefRtd.DecodeTextRecord(record);
    if (!decoded.IsSuccess || decoded.Value.Text != "Package consumer") {
      throw new InvalidOperationException("The packaged portable RTD codec did not round-trip text.");
    }

    PackageInspection.Verify(args);
    await using var container = new ServiceCollection().AddNfc().BuildServiceProvider();
    var service = container.GetRequiredService<INfcService>();
    if (!ReferenceEquals(service, container.GetRequiredService<INfcSessionCoordinator>())) {
      throw new InvalidOperationException("Package registration created competing coordinators.");
    }
    if (service.Capabilities.Features.Any(feature => feature.Feature != NfcFeature.LaunchEntry &&
      feature.Support != NfcImplementationSupport.UnsupportedByPlatform)) {
      throw new InvalidOperationException("The portable target fabricated native support.");
    }
    var launchEntry = new NfcFeatureCapability(NfcFeature.LaunchEntry, NfcImplementationSupport.NotImplemented,
      NfcAvailability.Unknown, "launch.notImplemented");
    if (service.Capabilities.Features.Single(feature => feature.Feature == NfcFeature.LaunchEntry) != launchEntry) {
      throw new InvalidOperationException("The portable target did not report launch entry as not implemented.");
    }
    var result = await service.StartSessionAsync(new());
    if (result.IsSuccess || result.Error?.Code != NfcErrorCode.Unsupported) {
      throw new InvalidOperationException("The portable target did not return an explicit unsupported result.");
    }
  }
#endif

  /// <summary>Compiles the same live NDEF read and explicitly verified write against each packaged target.</summary>
  /// <param name="tag">A tag delivered by a user-owned active scan; never reconstructed from a snapshot.</param>
  /// <param name="message">The caller-confirmed replacement message.</param>
  /// <param name="cancellationToken">Cancels the live read or write.</param>
  /// <returns>The read failure, unsupported result, or original verified-write outcome including mutation and cleanup effects.</returns>
  public static async Task<NfcResult> ReadThenWriteAsync(
    INfcTag tag, NfcNdefMessage message, CancellationToken cancellationToken) {
    var ndef = tag.GetProtocol<INfcNdefTag>();
    if (ndef is null) {
      return NfcResult.Failure(NfcOperationContext.Create(tagId: tag.Id),
        new(NfcErrorCode.Unsupported, "consumer.ndef.unavailable"));
    }
    var read = await ndef.ReadAsync(cancellationToken);
    return read.IsSuccess
      ? await ndef.WriteAsync(message, new(VerifyAfterWrite: true), cancellationToken)
      : read;
  }

#if ANDROID
  /// <summary>Proves the Android package asset exposes its typed platform-only scan configuration.</summary>
  /// <returns>Foreground-dispatch options, without activating a reader or acquiring an activity.</returns>
  public static NfcScanOptions AndroidOptions() => new AndroidNfcScanOptions {
    Backend = NfcBackend.AndroidForegroundDispatch
  };
#elif IOS
  /// <summary>Proves the iOS package asset exposes its typed Core NFC host configuration.</summary>
  /// <returns>Declared TAG integration options; these do not certify signed entitlement authorization.</returns>
  public static NfcIntegrationOptions IosOptions() => new IosNfcIntegrationOptions {
    ReaderSessionFormats = ["TAG"]
  };
#endif
}
