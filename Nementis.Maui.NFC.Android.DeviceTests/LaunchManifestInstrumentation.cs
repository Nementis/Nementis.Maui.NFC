using Android.App;
using Android.Runtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui.Hosting;
using Nementis.Maui.NFC.Configuration;
using Nementis.Maui.NFC.Platforms.Android;

namespace Nementis.Maui.NFC.Android.DeviceTests;

/// <summary>
///   Verifies the generated launch host configuration end to end on the installed package: the project imports the
///   package targets with generation enabled, so the <c>NDEF_DISCOVERED</c> filters of <see cref="GeneratedUri"/> and
///   <see cref="GeneratedMimeType"/> exist only because the build generated them. The real <c>PackageManager</c>
///   probe and the production provider must find them and report <c>android.launch.manifest.filterMissing</c>
///   only for filters the manifest does not declare.
/// </summary>
[Instrumentation(Name = "org.nementis.nfc.devicetests.LaunchManifestInstrumentation",
  TargetPackage = "org.nementis.nfc.devicetests")]
public sealed class LaunchManifestInstrumentation : SuiteInstrumentation {
  /// <summary>The launch URI declared only as an <c>NfcLaunchUri</c> item in the project file.</summary>
  private const string GeneratedUri = "https://launch.example.org/launch";
  /// <summary>The MIME type declared only as an <c>NfcLaunchMimeType</c> item in the project file.</summary>
  private const string GeneratedMimeType = "application/vnd.nementis.launch";
  /// <summary>The host configuration finding reported for a launch filter the manifest does not resolve.</summary>
  private const string FilterMissing = "android.launch.manifest.filterMissing";

  /// <summary>Constructs the managed peer requested by Android's instrumentation loader.</summary>
  /// <param name="handle">The Java instrumentation peer handle.</param>
  /// <param name="ownership">The JNI reference ownership policy.</param>
  public LaunchManifestInstrumentation(IntPtr handle, JniHandleOwnership ownership) : base(handle, ownership) { }

  /// <inheritdoc />
  protected override string PassMessage =>
    "generated launch filters resolved by PackageManager and filterMissing reported only for undeclared filters.";

  /// <summary>Checks the native probe, then the diagnostics of the provider registered by production <c>UseNfc</c>.</summary>
  /// <returns>Completion after every assertion and container disposal.</returns>
  protected override async Task RunSuiteAsync() {
    var probe = new AndroidLaunchManifestProbe();
    Require(probe.ResolvesNdefDiscovered(GeneratedUri, null) == true, "The generated URI filter was not resolved.");
    Require(probe.ResolvesNdefDiscovered(null, GeneratedMimeType) == true, "The generated MIME filter was not resolved.");
    Require(probe.ResolvesNdefDiscovered("https://example.org/nfc", null) == true,
      "The filter declared by [IntentFilter] was not resolved.");
    Require(probe.ResolvesNdefDiscovered("https://missing.example.org/", null) == false,
      "An undeclared URI was resolved.");
    Require(probe.ResolvesNdefDiscovered(null, "application/vnd.nementis.missing") == false,
      "An undeclared MIME type was resolved.");

    Require(!await ReportsFilterMissingAsync(new() {
      UriFilters = [new("https", "launch.example.org", "/launch")],
      MimeTypes = [GeneratedMimeType]
    }).ConfigureAwait(false), "filterMissing was reported although the generated filters are installed.");
    Require(await ReportsFilterMissingAsync(new() {
      UriFilters = [new("https", "launch.example.org", "/launch"), new("https", "missing.example.org", null)]
    }).ConfigureAwait(false), "filterMissing was not reported for an undeclared URI filter.");
    Require(await ReportsFilterMissingAsync(new() { MimeTypes = ["application/vnd.nementis.missing"] })
      .ConfigureAwait(false), "filterMissing was not reported for an undeclared MIME type.");
  }

  /// <summary>Registers the launch entry through production <c>UseNfc</c> and reads the provider diagnostics.</summary>
  /// <param name="launchEntry">The launch-entry filters checked against the installed manifest.</param>
  /// <returns>Whether the provider reports <see cref="FilterMissing"/>.</returns>
  private async Task<bool> ReportsFilterMissingAsync(NfcLaunchEntryOptions launchEntry) {
    ServiceProvider? services = null;
    RunOnMainSync(() => {
      var builder = MauiApp.CreateBuilder();
      builder.UseNfc(new NfcIntegrationOptions { LaunchEntry = launchEntry });
      services = builder.Services.BuildServiceProvider();
    });
    try {
      return services!.GetRequiredService<INfcPlatformProvider>().Capabilities.Diagnostics
        .Any(diagnostic => diagnostic.Code == FilterMissing);
    }
    finally {
      await services!.DisposeAsync().ConfigureAwait(false);
    }
  }
}
