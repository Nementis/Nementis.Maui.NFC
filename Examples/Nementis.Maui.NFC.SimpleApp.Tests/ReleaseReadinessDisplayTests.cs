using Xunit;

namespace Nementis.Maui.NFC.SimpleApp.Tests;

/// <summary>Tests the sample's real release presentation without hardware, native prompts or a parallel capability provider.</summary>
public sealed class ReleaseReadinessDisplayTests {
  /// <summary>Shows the loaded validation identity while distinguishing clean package consumption from source integration.</summary>
  /// <param name="packageReference">The dependency mode compiled into the sample application.</param>
  /// <param name="expected">The exact dependency-mode explanation the user must see.</param>
  [Theory]
  [InlineData(true, "NuGet PackageReference (no library ProjectReference).")]
  [InlineData(false, "source ProjectReference (not a clean NuGet consumer).")]
  public void ShowsActualDependencyMode(bool packageReference, string expected) {
    var display = ReleaseReadinessDisplay.DescribeBuild("0.0.0-local.validation+revision", packageReference);

    Assert.Contains("Loaded library: 0.0.0-local.validation+revision", display);
    Assert.Contains(expected, display);
    Assert.DoesNotContain("production-ready", display);
  }

  /// <summary>Rejects missing build identity instead of presenting it as a valid release version.</summary>
  /// <param name="version">A missing or whitespace-only informational version.</param>
  [Theory]
  [InlineData(null)]
  [InlineData("")]
  [InlineData(" ")]
  public void RejectsMissingVersion(string? version) {
    Assert.ThrowsAny<ArgumentException>(() => ReleaseReadinessDisplay.DescribeBuild(version!, false));
  }

  /// <summary>Keeps Android and iPhone sign-off explicitly open regardless of native capability or package build success.</summary>
  [Fact]
  public void SeparatesHardwareMilestonesFromToolingEvidence() {
    Assert.Contains("Android reader/writer milestone: hardware sign-off OPEN", ReleaseReadinessDisplay.Gates);
    Assert.Contains("Cross-platform milestone: hardware sign-off OPEN", ReleaseReadinessDisplay.Gates);
    Assert.Contains("supported physical iPhone", ReleaseReadinessDisplay.Gates);
    Assert.Contains("not proof of RF behavior", ReleaseReadinessDisplay.Gates);
    Assert.Contains("experimental", ReleaseReadinessDisplay.Gates);
    Assert.Contains("No package is published", ReleaseReadinessDisplay.Gates);
  }
}
