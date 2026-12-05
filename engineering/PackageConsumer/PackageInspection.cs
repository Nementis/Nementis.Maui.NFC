#if !ANDROID && !IOS
using System.IO.Compression;
using System.Reflection.Metadata;
using System.Text.Json;
using System.Xml.Linq;

namespace Nementis.Maui.Nfc.PackageConsumer;

/// <summary>Asserts release archive metadata, target assets, XML documentation and SourceLink-enabled portable symbols.</summary>
internal static class PackageInspection {
  /// <summary>Validates both locally built packages without loading repository assemblies or contacting a feed.</summary>
  /// <param name="args">The package directory, exact version and comma-separated expected target framework prefixes.</param>
  /// <exception cref="InvalidDataException">A required release artifact, metadata value or symbol is missing or inconsistent.</exception>
  internal static void Verify(string[] args) {
    Require(args.Length == 3, "Supply the package directory, version and expected frameworks.");
    foreach (var id in new[] { "Nementis.Maui.NFC", "Nementis.Maui.NFC.Contracts" }) {
      using var package = ZipFile.OpenRead(Path.Combine(args[0], $"{id}.{args[1]}.nupkg"));
      using var symbols = ZipFile.OpenRead(Path.Combine(args[0], $"{id}.{args[1]}.snupkg"));
      using var manifest = package.GetEntry($"{id}.nuspec")!.Open();
      var metadata = XDocument.Load(manifest).Descendants().Single(element => element.Name.LocalName == "metadata");
      Require(Value(metadata, "id") == id && Value(metadata, "version") == args[1], "Package identity/version mismatch.");
      Require(Value(metadata, "license") == "MIT", "The package must declare the MIT license.");
      Require(package.GetEntry("LICENSE") is not null, "The original MIT copyright/license notice is missing.");
      Require(Value(metadata, "readme") == "README.md" && package.GetEntry("README.md") is not null,
        "The package README is missing.");
      var repository = metadata.Elements().Single(element => element.Name.LocalName == "repository");
      Require((string?)repository.Attribute("url") == "https://github.com/Nementis/Nementis.Maui.NFC"
        && (string?)repository.Attribute("type") == "git"
        && repository.Attribute("commit")?.Value.Length == 40, "Repository/commit metadata is missing.");
      var sourcePrefix = $"https://raw.githubusercontent.com/Nementis/Nementis.Maui.NFC/{repository.Attribute("commit")!.Value}/";

      var frameworks = id.EndsWith(".Contracts", StringComparison.Ordinal) ? ["net10.0"] : args[2].Split(',');
      var libraries = package.Entries.Where(entry => entry.FullName.StartsWith("lib/", StringComparison.Ordinal)
        && entry.FullName.EndsWith(".dll", StringComparison.Ordinal)).ToArray();
      Require(libraries.Length == frameworks.Length, "The package has missing or unexpected target assemblies.");
      foreach (var framework in frameworks) {
        var matches = libraries.Where(entry => framework == "net10.0" ? entry.FullName.Split('/')[1] == framework
          : entry.FullName.Split('/')[1].StartsWith(framework, StringComparison.Ordinal)).ToArray();
        Require(matches.Length == 1, $"Expected exactly one {framework} assembly.");
        var library = matches[0];
        Require(package.GetEntry(Path.ChangeExtension(library.FullName, ".xml")) is not null,
          $"Missing XML documentation for {library.FullName}.");
        using (var documentation = package.GetEntry(Path.ChangeExtension(library.FullName, ".xml"))!.Open()) {
          Require(XDocument.Load(documentation).Descendants("member").Any(), "The XML documentation is empty.");
        }
        var pdb = symbols.GetEntry(Path.ChangeExtension(library.FullName, ".pdb"));
        Require(pdb is not null, $"Missing portable symbols for {library.FullName}.");
        using var buffer = new MemoryStream();
        using (var source = pdb!.Open()) source.CopyTo(buffer);
        buffer.Position = 0;
        using var provider = MetadataReaderProvider.FromPortablePdbStream(buffer);
        var reader = provider.GetMetadataReader();
        var links = reader.CustomDebugInformation.Select(handle => reader.GetCustomDebugInformation(handle))
          .Where(info => reader.GetGuid(info.Kind) == new Guid("CC110556-A091-4D38-9FEC-25AB9A351A6A")).ToArray();
        Require(links.Length == 1, "The portable PDB must contain SourceLink information.");
        using var json = JsonDocument.Parse(reader.GetBlobBytes(links[0].Value));
        Require(json.RootElement.GetProperty("documents").EnumerateObject().Any(document =>
          document.Value.GetString()!.StartsWith(sourcePrefix, StringComparison.Ordinal)),
          "The SourceLink mapping does not identify this repository commit.");
      }

      VerifyDependencies(metadata, id, args[1], frameworks.Length);
      if (id == "Nementis.Maui.NFC") {
        foreach (var folder in new[] { "build", "buildTransitive" })
          foreach (var file in new[] { "Nementis.Maui.NFC.targets", "NfcLaunchConfigurationTask.cs" })
            Require(package.GetEntry($"{folder}/{file}") is not null,
              $"The launch-configuration build asset {folder}/{file} is missing.");
      }
    }
    Console.WriteLine("PASS: package metadata, framework assets, build assets, XML docs, portable symbols and SourceLink.");
  }

  /// <summary>Checks runtime dependency isolation and version alignment for every advertised framework.</summary>
  /// <param name="metadata">The package metadata containing all target dependency groups.</param>
  /// <param name="id">The exact implementation or contracts package identifier.</param>
  /// <param name="version">The validation version required for the transitive contracts package.</param>
  /// <param name="frameworkCount">The number of implementation targets requiring a contracts dependency.</param>
  /// <exception cref="InvalidDataException">Build tooling leaked into runtime dependencies or contracts are not aligned.</exception>
  private static void VerifyDependencies(XElement metadata, string id, string version, int frameworkCount) {
    var dependencies = metadata.Descendants().Where(element => element.Name.LocalName == "dependency").ToArray();
    Require(dependencies.All(dependency => !((string?)dependency.Attribute("id"))!
      .StartsWith("Microsoft.SourceLink", StringComparison.Ordinal)), "SourceLink tooling leaked into runtime dependencies.");
    if (id == "Nementis.Maui.NFC") {
      var contracts = dependencies.Where(dependency =>
        (string?)dependency.Attribute("id") == "Nementis.Maui.NFC.Contracts").ToArray();
      Require(contracts.Length == frameworkCount && contracts.All(dependency =>
        dependency.Attribute("version")!.Value.TrimStart('[').Split(',')[0].TrimEnd(']') == version),
        "Every target must depend on the matching contracts package version.");
    }
  }

  /// <summary>Reads one required package metadata element, preserving missing-field failures.</summary>
  /// <param name="metadata">The NuGet metadata element.</param>
  /// <param name="name">The required local element name, independent of the nuspec XML namespace.</param>
  /// <returns>The exact metadata value.</returns>
  private static string Value(XElement metadata, string name) =>
    metadata.Elements().Single(element => element.Name.LocalName == name).Value;

  /// <summary>Fails the package smoke run rather than accepting an incomplete release archive.</summary>
  /// <param name="condition">The required artifact invariant.</param>
  /// <param name="message">The actionable failure description.</param>
  /// <exception cref="InvalidDataException">The invariant is false.</exception>
  private static void Require(bool condition, string message) {
    if (!condition) throw new InvalidDataException(message);
  }
}
#endif
