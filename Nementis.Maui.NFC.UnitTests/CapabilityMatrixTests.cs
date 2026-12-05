using System.Text;
using Nementis.Maui.NFC.AndroidExtensions;
using Nementis.Maui.NFC.Platforms.Android;
using Nementis.Maui.NFC.Platforms.iOS;

namespace Nementis.Maui.NFC.Tests;

/// <summary>Keeps the committed capability matrix generated from the providers' snapshots.</summary>
public sealed class CapabilityMatrixTests {
  /// <summary>Fails when a provider classification changes without regenerating the committed matrix.</summary>
  [Fact]
  public void CommittedMatrixMatchesProviderSnapshots() {
    var expected = CapabilityMatrixGenerator.Render(
      CapabilityMatrixGenerator.AndroidSnapshot(), CapabilityMatrixGenerator.IosSnapshot());
    var path = Path.Combine(FindRepositoryRoot(), CapabilityMatrixGenerator.RelativePath);
    if (Environment.GetEnvironmentVariable(CapabilityMatrixGenerator.UpdateVariable) == "1")
      File.WriteAllText(path, expected, new UTF8Encoding(false));
    Assert.True(File.Exists(path), $"{CapabilityMatrixGenerator.RelativePath} is missing; regenerate it.");
    var committed = File.ReadAllText(path).ReplaceLineEndings("\n");
    Assert.True(committed == expected,
      $"{CapabilityMatrixGenerator.RelativePath} is stale. Regenerate it with " +
      $"{CapabilityMatrixGenerator.UpdateVariable}=1 and the command in CONTRIBUTING.md, then commit the result.");
  }

  /// <summary>Proves that every rendered classification column participates in drift detection.</summary>
  [Fact]
  public void ChangingAnyRenderedClassificationChangesTheMatrix() {
    var android = CapabilityMatrixGenerator.AndroidSnapshot();
    var ios = CapabilityMatrixGenerator.IosSnapshot();
    var baseline = CapabilityMatrixGenerator.Render(android, ios);

    var support = Replace(android, NfcFeature.Mifare,
      item => item with { Support = NfcImplementationSupport.Adapted });
    var cancellation = Replace(ios, NfcFeature.Iso7816,
      item => item with { Cancellation = NfcCancellationSupport.SoftwareClose });
    var experimental = new NfcCapabilitySnapshot(ios.Features,
      ios.Diagnostics.Where(item => !(item.Code == CapabilityMatrixGenerator.ExperimentalCode && item.Feature == NfcFeature.FeliCa)),
      ios.Discovery);

    Assert.NotEqual(baseline, CapabilityMatrixGenerator.Render(support, ios));
    Assert.NotEqual(baseline, CapabilityMatrixGenerator.Render(android, cancellation));
    Assert.NotEqual(baseline, CapabilityMatrixGenerator.Render(android, experimental));
    Assert.Equal(baseline, CapabilityMatrixGenerator.Render(
      Replace(android, NfcFeature.Mifare, item => item with { Availability = NfcAvailability.Disabled }), ios));
  }

  /// <summary>Renders one row per shared feature and the experimental status reported by both providers.</summary>
  [Fact]
  public void MatrixRendersEveryFeatureAndExperimentalStatus() {
    var matrix = CapabilityMatrixGenerator.Render(
      CapabilityMatrixGenerator.AndroidSnapshot(), CapabilityMatrixGenerator.IosSnapshot());

    foreach (var feature in Enum.GetValues<NfcFeature>())
      Assert.Contains($"\n| `{feature}` |", matrix, StringComparison.Ordinal);
    Assert.Contains("| `FeliCa` | Adapted | SoftwareClose | Yes | Native | SessionInvalidation | Yes |", matrix,
      StringComparison.Ordinal);
    Assert.Contains("| `NdefFormat` | Native | SoftwareClose | No | UnsupportedByPlatform | Unsupported | No |", matrix,
      StringComparison.Ordinal);
  }

  private static NfcCapabilitySnapshot Replace(
    NfcCapabilitySnapshot snapshot, NfcFeature feature, Func<NfcFeatureCapability, NfcFeatureCapability> change) =>
    new(snapshot.Features.Select(item => item.Feature == feature ? change(item) : item), snapshot.Diagnostics,
      snapshot.Discovery);

  private static string FindRepositoryRoot() {
    for (var current = new DirectoryInfo(AppContext.BaseDirectory); current is not null; current = current.Parent) {
      if (File.Exists(Path.Combine(current.FullName, "Nementis.Maui.NFC.Full.sln"))) return current.FullName;
    }
    throw new InvalidOperationException("Repository root not found.");
  }
}

/// <summary>Renders the static Android/iOS classification of the production providers as Markdown.</summary>
internal static class CapabilityMatrixGenerator {
  /// <summary>The committed matrix path relative to the repository root.</summary>
  internal const string RelativePath = "Documentation/reference/Capability-Matrix.md";
  /// <summary>Set to <c>1</c> to rewrite the committed matrix instead of only comparing it.</summary>
  internal const string UpdateVariable = "NFC_UPDATE_CAPABILITY_MATRIX";
  /// <summary>The shared diagnostic that marks a feature as experimental.</summary>
  internal const string ExperimentalCode = "protocol.experimental";

  /// <summary>Gets the Android report of the production provider with fully configured native boundaries.</summary>
  /// <returns>The snapshot whose static classification matches the device provider.</returns>
  internal static NfcCapabilitySnapshot AndroidSnapshot() =>
    new AndroidReaderModeProvider(new Reader(), new Dispatch(), new NfcLaunchEntryOptions()).Capabilities;

  /// <summary>Gets the iOS report of the production provider with a fully configured Core NFC boundary.</summary>
  /// <returns>The snapshot whose static classification matches the device provider.</returns>
  internal static NfcCapabilitySnapshot IosSnapshot() =>
    new IosNfcProvider(new IosBaselineTests.ReaderApi(), true, new NfcLaunchEntryOptions()).Capabilities;

  /// <summary>Renders support, cancellation and experimental status; availability is runtime state and is omitted.</summary>
  /// <param name="android">The Android provider report.</param>
  /// <param name="ios">The iOS provider report.</param>
  /// <returns>Deterministic Markdown using LF line endings.</returns>
  internal static string Render(NfcCapabilitySnapshot android, NfcCapabilitySnapshot ios) {
    var builder = new StringBuilder();
    builder.Append("""
      # NFC capability matrix

      **Purpose:** list the Android and iOS support, cancellation and experimental status of every feature.
      **Platforms:** Android, iOS. **Status:** stable.

      <!-- Generated file: do not edit. Regenerate as described in CONTRIBUTING.md. -->

      This matrix is generated by `CapabilityMatrixTests` from the `NfcCapabilitySnapshot` reports of the
      Android and iOS providers. CI fails when it differs from the providers, so it cannot drift silently.

      It lists static classifications only. Runtime availability (permissions, hardware, radio state, host
      configuration, sessions and tags) is reported by `INfcService.GetCapabilities()` and is not shown here.

      - **Support**: `NfcImplementationSupport` (`Native`, `Adapted`, `NotImplemented`, `UnsupportedByPlatform`).
      - **Cancellation**: `NfcCancellationSupport` reported for the feature.
      - **Experimental**: `Yes` when the provider reports the `protocol.experimental` diagnostic for the feature;
        such features require validation on physical devices.

      | Feature | Android Support | Android Cancellation | Android Experimental | iOS Support | iOS Cancellation | iOS Experimental |
      |---|---|---|---|---|---|---|

      """.ReplaceLineEndings("\n"));
    foreach (var feature in Enum.GetValues<NfcFeature>()) {
      builder.Append($"| `{feature}` |");
      AppendPlatform(builder, android, feature);
      AppendPlatform(builder, ios, feature);
      builder.Append('\n');
    }
    builder.Append("""

      ## Launch-entry reason codes

      Reason codes reported as `NfcFeature.LaunchEntry` diagnostics, with the diagnostic kind, the reporting
      platforms and the portable code. Conditional codes are reported only when their
      condition holds; the snapshot tests prove that each provider can report exactly the codes listed for it.

      | Reason code | Kind | Android | iOS | Portable code |
      |---|---|---|---|---|

      """.ReplaceLineEndings("\n"));
    foreach (var reason in NfcLaunchEntryCapabilities.ReasonCatalog) {
      NfcReasonCodes.TryGetPortableReasonCode(reason.Code, out var portable);
      builder.Append($"| `{reason.Code}` | {reason.Kind} | ")
        .Append(reason.Platforms.HasFlag(NfcLaunchReasonPlatforms.Android) ? "Yes" : "No").Append(" | ")
        .Append(reason.Platforms.HasFlag(NfcLaunchReasonPlatforms.Ios) ? "Yes" : "No")
        .Append($" | `{portable}` |\n");
    }
    return builder.ToString();
  }

  private static void AppendPlatform(StringBuilder builder, NfcCapabilitySnapshot snapshot, NfcFeature feature) {
    var capability = snapshot.Features.Single(item => item.Feature == feature);
    var experimental = snapshot.Diagnostics.Any(item => item.Code == ExperimentalCode && item.Feature == feature);
    builder.Append($" {capability.Support} | {capability.Cancellation} | {(experimental ? "Yes" : "No")} |");
  }

  /// <summary>Reports the production discovery classification; never activates a reader.</summary>
  private sealed class Reader : IAndroidReaderModeAdapter {
    public NfcFeatureCapability DiscoveryCapability { get; } =
      AndroidDiscoveryClassification.Create(NfcAvailability.Ready, "android.reader.ready");
    public NfcError? Enable(NfcSessionActivation activation, AndroidNfcReaderOptions options) =>
      throw new NotSupportedException();
    public NfcError? Disable() => throw new NotSupportedException();
  }

  /// <summary>Reports the production dispatch classification; never registers dispatch.</summary>
  private sealed class Dispatch : IAndroidForegroundDispatchAdapter {
    public NfcFeatureCapability DiscoveryCapability { get; } =
      AndroidDiscoveryClassification.Create(NfcAvailability.Ready, "android.dispatch.ready")
        with { Feature = NfcFeature.AndroidForegroundDispatch };
    public bool IntentLaunchEnabled => true;
    public NfcError? Enable(NfcSessionActivation activation, AndroidNfcDispatchOptions options) =>
      throw new NotSupportedException();
    public NfcError? Disable(NfcInvalidationReason reason) => throw new NotSupportedException();
  }
}
