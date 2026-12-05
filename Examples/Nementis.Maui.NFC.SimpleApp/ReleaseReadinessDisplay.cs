namespace Nementis.Maui.NFC.SimpleApp;

/// <summary>Explains release validation independently of live capabilities, without scanning or inventing device evidence.</summary>
internal static class ReleaseReadinessDisplay {
  /// <summary>Gets the separate Android and cross-platform hardware gates; a successful build never closes them.</summary>
  internal const string Gates =
    "Android reader/writer milestone: hardware sign-off OPEN. Run reader and dispatch discovery, live NDEF read/write/verification, "
    + "protocol/retained connection and lifecycle/interruption checks on physical Android devices.\n"
    + "Cross-platform milestone: hardware sign-off OPEN. The shared NDEF workflow must also pass on a supported physical iPhone, "
    + "including signed entitlements, system dismissal/timeout and protocol configuration. "
    + "Android-only raw APIs remain unsupported on iOS.\n"
    + "CI, package-only consumption and Release/AOT/trimming builds are tooling evidence, not proof of RF behavior. "
    + "Non-APDU Android portable protocols remain experimental. No package is published by validation.";

  /// <summary>Describes the loaded library identity and the sample's actual dependency mode without claiming a release is ready.</summary>
  /// <param name="informationalVersion">The loaded library's informational version, including any source revision.</param>
  /// <param name="packageReference">Whether this sample was built using the opt-in exact NuGet package reference.</param>
  /// <returns>The version and source/package integration description, separate from hardware capabilities and sign-off.</returns>
  /// <exception cref="ArgumentException">The library version is null, empty or whitespace.</exception>
  internal static string DescribeBuild(string informationalVersion, bool packageReference) {
    ArgumentException.ThrowIfNullOrWhiteSpace(informationalVersion);
    return $"Loaded library: {informationalVersion}\n"
      + (packageReference ? "Integration: NuGet PackageReference (no library ProjectReference)."
        : "Integration: source ProjectReference (not a clean NuGet consumer).");
  }
}
