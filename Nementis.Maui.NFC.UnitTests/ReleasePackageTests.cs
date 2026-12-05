using System.Collections.Immutable;
using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Text;
using System.Text.Json;
using Nementis.Maui.Nfc.PackageConsumer;

namespace Nementis.Maui.NFC.Tests;

/// <summary>Exercises the actual clean-consumer archive verifier with deterministic package and portable-PDB fixtures.</summary>
public sealed class ReleasePackageTests : IDisposable {
  /// <summary>Identifies one validation-only version, never a published release.</summary>
  private const string Version = "0.0.0-test.validation";
  /// <summary>Owns a unique temporary directory containing only this test instance's archives.</summary>
  private readonly string _directory = Path.Combine(Path.GetTempPath(), "NfcPackageTests", Guid.NewGuid().ToString("N"));

  /// <summary>Creates fresh synthetic archives with valid metadata, documentation and portable SourceLink symbols.</summary>
  public ReleasePackageTests() {
    Directory.CreateDirectory(_directory);
    CreatePackage("Nementis.Maui.NFC.Contracts");
    CreatePackage("Nementis.Maui.NFC");
  }

  /// <summary>Accepts the expected package shape without native hardware, credentials or a repository build.</summary>
  [Fact]
  public void AcceptsCompleteValidationArchives() => PackageInspection.Verify([_directory, Version, "net10.0"]);

  /// <summary>Rejects missing package evidence instead of treating a restored assembly as proof of a release archive.</summary>
  /// <param name="entry">The required archive entry removed from the production package.</param>
  [Theory]
  [InlineData("README.md")]
  [InlineData("LICENSE")]
  [InlineData("lib/net10.0/Nementis.Maui.NFC.xml")]
  [InlineData("build/Nementis.Maui.NFC.targets")]
  [InlineData("buildTransitive/NfcLaunchConfigurationTask.cs")]
  public void RejectsMissingDocumentation(string entry) {
    using (var archive = ZipFile.Open(PackagePath("Nementis.Maui.NFC", "nupkg"), ZipArchiveMode.Update)) {
      archive.GetEntry(entry)!.Delete();
    }

    Assert.Throws<InvalidDataException>(() => PackageInspection.Verify([_directory, Version, "net10.0"]));
  }

  /// <summary>Rejects an archive that lacks symbols for its advertised target assembly.</summary>
  [Fact]
  public void RejectsMissingPortableSymbols() {
    using (var archive = ZipFile.Open(PackagePath("Nementis.Maui.NFC", "snupkg"), ZipArchiveMode.Update)) {
      archive.GetEntry("lib/net10.0/Nementis.Maui.NFC.pdb")!.Delete();
    }

    Assert.Throws<InvalidDataException>(() => PackageInspection.Verify([_directory, Version, "net10.0"]));
  }

  /// <summary>Requires a full target archive when both native targets are advertised, not a portable-only package.</summary>
  [Fact]
  public void RejectsMissingNativeTargetAssemblies() {
    Assert.Throws<InvalidDataException>(() => PackageInspection.Verify(
      [_directory, Version, "net10.0,net10.0-android,net10.0-ios"]));
  }

  /// <summary>Rejects symbols whose SourceLink payload points to a different repository.</summary>
  [Fact]
  public void RejectsIncorrectSourceLinkRepository() {
    using (var archive = ZipFile.Open(PackagePath("Nementis.Maui.NFC", "snupkg"), ZipArchiveMode.Update)) {
      archive.GetEntry("lib/net10.0/Nementis.Maui.NFC.pdb")!.Delete();
      WriteEntry(archive, "lib/net10.0/Nementis.Maui.NFC.pdb", CreateSymbols("https://example.org/unrelated/*"));
    }

    Assert.Throws<InvalidDataException>(() => PackageInspection.Verify([_directory, Version, "net10.0"]));
  }

  /// <summary>Rejects mismatched transitive contract versions even when all target assemblies and symbols exist.</summary>
  [Fact]
  public void RejectsMismatchedContractsDependency() {
    using (var archive = ZipFile.Open(PackagePath("Nementis.Maui.NFC", "nupkg"), ZipArchiveMode.Update)) {
      archive.GetEntry("Nementis.Maui.NFC.nuspec")!.Delete();
      WriteEntry(archive, "Nementis.Maui.NFC.nuspec", Encoding.UTF8.GetBytes(Manifest("Nementis.Maui.NFC", "1.0.0")));
    }

    Assert.Throws<InvalidDataException>(() => PackageInspection.Verify([_directory, Version, "net10.0"]));
  }

  /// <summary>Deletes only the unique fixture directory after its archive streams have been disposed.</summary>
  public void Dispose() => Directory.Delete(_directory, recursive: true);

  /// <summary>Writes one package and symbol archive with the same framework and package identity.</summary>
  /// <param name="id">The production or portable-contract package identifier.</param>
  private void CreatePackage(string id) {
    using (var archive = ZipFile.Open(PackagePath(id, "nupkg"), ZipArchiveMode.Create)) {
      WriteEntry(archive, $"{id}.nuspec", Encoding.UTF8.GetBytes(Manifest(id, Version)));
      WriteEntry(archive, "README.md", Encoding.UTF8.GetBytes("Validation fixture"));
      WriteEntry(archive, "LICENSE", Encoding.UTF8.GetBytes("MIT license fixture"));
      WriteEntry(archive, $"lib/net10.0/{id}.dll", [0]);
      WriteEntry(archive, $"lib/net10.0/{id}.xml",
        Encoding.UTF8.GetBytes("<doc><members><member name=\"T:Example\"><summary>Documented.</summary></member></members></doc>"));
      if (id == "Nementis.Maui.NFC")
        foreach (var folder in new[] { "build", "buildTransitive" })
          foreach (var file in new[] { "Nementis.Maui.NFC.targets", "NfcLaunchConfigurationTask.cs" })
            WriteEntry(archive, $"{folder}/{file}", Encoding.UTF8.GetBytes("<Project />"));
    }
    using var symbols = ZipFile.Open(PackagePath(id, "snupkg"), ZipArchiveMode.Create);
    WriteEntry(symbols, $"lib/net10.0/{id}.pdb",
      CreateSymbols("https://raw.githubusercontent.com/Nementis/Nementis.Maui.NFC/" + new string('a', 40) + "/*"));
  }

  /// <summary>Builds a minimal namespaced nuspec matching the production metadata requirements.</summary>
  /// <param name="id">The archive's exact package identifier.</param>
  /// <param name="contractsVersion">The production package's required contracts dependency.</param>
  /// <returns>A complete nuspec XML document for one portable target.</returns>
  private static string Manifest(string id, string contractsVersion) => $"""
    <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
      <metadata>
        <id>{id}</id><version>{Version}</version><license type="expression">MIT</license><readme>README.md</readme>
        <repository type="git" url="https://github.com/Nementis/Nementis.Maui.NFC" commit="{new string('a', 40)}" />
        <dependencies><group targetFramework="net10.0">
          {(id == "Nementis.Maui.NFC" ? $"<dependency id=\"Nementis.Maui.NFC.Contracts\" version=\"{contractsVersion}\" />" : "")}
        </group></dependencies>
      </metadata>
    </package>
    """;

  /// <summary>Creates a real portable PDB carrying one module-level SourceLink custom-debug-information record.</summary>
  /// <param name="sourceUrl">The SourceLink mapping to be asserted or deliberately rejected.</param>
  /// <returns>Serialized portable-PDB bytes consumable by the production package verifier.</returns>
  private static byte[] CreateSymbols(string sourceUrl) {
    var metadata = new MetadataBuilder();
    metadata.AddCustomDebugInformation(MetadataTokens.EntityHandle(1),
      metadata.GetOrAddGuid(new Guid("CC110556-A091-4D38-9FEC-25AB9A351A6A")),
      metadata.GetOrAddBlob(JsonSerializer.SerializeToUtf8Bytes(
        new { documents = new Dictionary<string, string> { ["*"] = sourceUrl } })));
    var rows = new int[64];
    rows[0] = 1;
    var pdb = new PortablePdbBuilder(metadata, ImmutableArray.CreateRange(rows), default);
    var blob = new BlobBuilder();
    pdb.Serialize(blob);
    return blob.ToArray();
  }

  /// <summary>Writes an entry once and closes its stream before archive mutation or inspection.</summary>
  /// <param name="archive">The current fixture archive opened for create/update.</param>
  /// <param name="name">The canonical ZIP entry path.</param>
  /// <param name="contents">The entry's complete immutable test bytes.</param>
  private static void WriteEntry(ZipArchive archive, string name, byte[] contents) {
    using var stream = archive.CreateEntry(name).Open();
    stream.Write(contents);
  }

  /// <summary>Resolves an archive inside this test's exclusively owned temporary directory.</summary>
  /// <param name="id">The exact fixture package identifier.</param>
  /// <param name="extension">The NuGet archive or symbol archive extension.</param>
  /// <returns>The absolute fixture path.</returns>
  private string PackagePath(string id, string extension) => Path.Combine(_directory, $"{id}.{Version}.{extension}");
}
