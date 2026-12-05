using System.Reflection;

namespace Nementis.Maui.NFC.Tests;

/// <summary>Fails when a production source file is neither compiled into the tests nor declared native-only.</summary>
public sealed class ProductionReferenceTests {
  /// <summary>Gets the production Platforms folder, found by walking up from the test output.</summary>
  private static string PlatformsDirectory { get; } = FindPlatformsDirectory();

  /// <summary>Requires every Platforms source file to be compiled into the tests or explicitly native-only.</summary>
  [Fact]
  public void EveryPlatformSourceFileIsCompiledOrDeclaredNativeOnly() {
    var compiled = Metadata("Nfc.PortableProduction");
    var nativeOnly = Metadata("Nfc.NativeOnlyProduction");
    var onDisk = Directory.EnumerateFiles(PlatformsDirectory, "*.cs", SearchOption.AllDirectories)
      .Select(path => Path.GetRelativePath(PlatformsDirectory, path).Replace('/', '\\'))
      .ToHashSet(StringComparer.OrdinalIgnoreCase);

    Assert.Empty(onDisk.Except(compiled, StringComparer.OrdinalIgnoreCase).Except(nativeOnly, StringComparer.OrdinalIgnoreCase));
    Assert.Empty(compiled.Except(onDisk, StringComparer.OrdinalIgnoreCase));
    Assert.Empty(nativeOnly.Except(onDisk, StringComparer.OrdinalIgnoreCase));
    Assert.Empty(compiled.Intersect(nativeOnly, StringComparer.OrdinalIgnoreCase));
  }

  /// <summary>Keeps the portable code under test by rejecting an empty or implausibly small compiled set.</summary>
  [Fact]
  public void PortablePlatformCodeIsCompiledIntoTheTests() {
    var compiled = Metadata("Nfc.PortableProduction");

    Assert.Contains(@"Android\ReaderMode\AndroidReaderModeProvider.cs", compiled);
    Assert.Contains(@"iOS\IosNfcProvider.cs", compiled);
  }

  /// <summary>Reads one pipe-separated list recorded by the test project build.</summary>
  /// <param name="key">The assembly metadata key.</param>
  /// <returns>The relative file paths below Platforms, with backslash separators.</returns>
  private static string[] Metadata(string key) {
    var value = typeof(ProductionReferenceTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
      .Single(attribute => attribute.Key == key).Value ?? "";
    // MSBuild records '/' separators on Linux and macOS.
    return value.Split('|', StringSplitOptions.RemoveEmptyEntries).Select(path => path.Replace('/', '\\')).ToArray();
  }

  /// <summary>Locates the production Platforms folder from the repository root.</summary>
  /// <returns>The absolute Platforms directory.</returns>
  private static string FindPlatformsDirectory() {
    for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent) {
      var platforms = Path.Combine(directory.FullName, "Nementis.Maui.NFC", "Platforms");
      if (Directory.Exists(platforms)) return platforms;
    }

    throw new DirectoryNotFoundException("The production Platforms folder was not found above the test output.");
  }
}
