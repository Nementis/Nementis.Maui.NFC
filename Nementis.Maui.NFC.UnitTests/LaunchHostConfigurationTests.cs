using System.Diagnostics;
using System.Runtime.Loader;
using System.Text.Json;
using System.Xml.Linq;
using Nementis.Maui.NFC.Configuration;
using Nementis.Maui.NFC.Platforms.Android;
using Nementis.Maui.NFC.Platforms.iOS;

namespace Nementis.Maui.NFC.Tests;

/// <summary>Generates and validates the NFC launch host configuration at build time.</summary>
public sealed class LaunchHostConfigurationTests : IDisposable {
  private const string AssociatedDomainsMissing = "ios.launch.associatedDomains.missing";
  private const string ManifestFilterMissing = "android.launch.manifest.filterMissing";
  private static readonly XNamespace Android = "http://schemas.android.com/apk/res/android";
  private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("nfc-launch-config-");

  /// <summary>Creates an isolated sample directory pinned to the repository SDK.</summary>
  public LaunchHostConfigurationTests() {
    File.Copy(Path.Combine(RepositoryRoot, "global.json"), Path.Combine(_directory.FullName, "global.json"));
    File.WriteAllText(Path.Combine(_directory.FullName, "Directory.Build.props"), "<Project />");
  }

  /// <inheritdoc />
  public void Dispose() {
    try { _directory.Delete(true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
  }

  /// <summary>Without generation, Android reports NFC1701 for each URI, App Link and MIME type lacking a manifest filter.</summary>
  [Fact]
  public void AndroidValidationWarnsForMissingFilters() {
    WriteManifest(new XElement("activity", new XAttribute(Android + "name", "crc64.MainActivity"),
      Filter("android.nfc.action.NDEF_DISCOVERED", Data("https", "example.org", "/nfc"))));

    var result = Run("NfcProcessAndroidLaunchConfiguration", "android",
      Items("https://example.org/nfc", "myapp://tag"), Mime("application/vnd.example"));

    Assert.Equal(0, result.ExitCode);
    var warnings = result.Codes("NFC1701");
    Assert.Equal(3, warnings.Count);
    Assert.Contains(warnings, line => line.Contains("ACTION_VIEW") && line.Contains("https://example.org/nfc"));
    Assert.Contains(warnings, line => line.Contains("NDEF_DISCOVERED") && line.Contains("myapp://tag"));
    Assert.Contains(warnings, line => line.Contains("application/vnd.example"));
  }

  /// <summary>Generation writes NDEF and verified App Link filters on the launcher activity and adds the overlay.</summary>
  /// <remarks>The Android SDK builds applications with <c>OutputType=Library</c> and <c>AndroidApplication=true</c>.</remarks>
  [Fact]
  public void AndroidGenerationWritesTheManifestOverlay() {
    WriteManifest(new XElement("activity", new XAttribute(Android + "name", "crc64.MainActivity"),
      Filter("android.intent.action.MAIN", new XElement("category",
        new XAttribute(Android + "name", "android.intent.category.LAUNCHER")))));

    var result = Run("NfcProcessAndroidLaunchConfiguration", "android",
      Items("https://Example.org/nfc", "myapp://tag") + Mime("application/vnd.example"),
      properties: ["NfcGenerateLaunchConfiguration=true", "AndroidManifestMerger=manifestmerger.jar",
        "OutputType=Library", "AndroidApplication=true"],
      getItem: "AndroidManifestOverlay");

    Assert.Equal(0, result.ExitCode);
    Assert.Empty(result.Codes("NFC170"));
    var overlayPath = Assert.Single(result.Items("AndroidManifestOverlay"));
    var activity = Assert.Single(XDocument.Load(overlayPath).Root!.Element("application")!.Elements("activity"));
    Assert.Equal("crc64.MainActivity", (string?)activity.Attribute(Android + "name"));
    var filters = activity.Elements("intent-filter").Select(filter => (
      Action: (string?)filter.Element("action")!.Attribute(Android + "name"),
      AutoVerify: (string?)filter.Attribute(Android + "autoVerify"),
      Data: string.Join(",", filter.Elements("data").Select(data => string.Join("|",
        data.Attributes().Select(attribute => $"{attribute.Name.LocalName}={attribute.Value}")))))).ToList();
    Assert.Equal([
      ("android.nfc.action.NDEF_DISCOVERED", null, "scheme=https|host=example.org|pathPrefix=/nfc"),
      ("android.intent.action.VIEW", "true", "scheme=https|host=example.org|pathPrefix=/nfc"),
      ("android.nfc.action.NDEF_DISCOVERED", null, "scheme=myapp|host=tag"),
      ("android.nfc.action.NDEF_DISCOVERED", null, "mimeType=application/vnd.example")
    ], filters);
  }

  /// <summary>Generation needs one unambiguous entry activity and the manifest merger that applies overlays.</summary>
  [Fact]
  public void AndroidGenerationReportsAmbiguousEntryAndMissingMerger() {
    WriteManifest(
      new XElement("activity", new XAttribute(Android + "name", "a.MainActivity")),
      new XElement("activity", new XAttribute(Android + "name", "b.MainActivity")));

    var ambiguous = Run("NfcProcessAndroidLaunchConfiguration", "android", Items("https://example.org/nfc"),
      properties: ["NfcGenerateLaunchConfiguration=true", "AndroidManifestMerger=manifestmerger.jar",
        "NfcLaunchEntryActivity=MainActivity"]);
    var selected = Run("NfcProcessAndroidLaunchConfiguration", "android", Items("https://example.org/nfc"),
      properties: ["NfcGenerateLaunchConfiguration=true", "AndroidManifestMerger=manifestmerger.jar",
        "NfcLaunchEntryActivity=b.MainActivity"]);
    var legacy = Run("NfcProcessAndroidLaunchConfiguration", "android", Items("https://example.org/nfc"),
      properties: ["NfcGenerateLaunchConfiguration=true", "AndroidManifestMerger=legacy", "NfcLaunchEntryActivity=b.MainActivity"]);

    Assert.NotEqual(0, ambiguous.ExitCode);
    Assert.Contains(ambiguous.Codes("NFC1700"), line => line.Contains("several activities"));
    Assert.Equal(0, selected.ExitCode);
    Assert.Equal(0, legacy.ExitCode);
    Assert.Contains(legacy.Codes("NFC1701"), line => line.Contains("manifestmerger.jar"));
  }

  /// <summary>Invalid launch URIs and MIME types fail the build with NFC1700.</summary>
  [Fact]
  public void InvalidItemsFailTheBuild() {
    var result = Run("NfcProcessIosLaunchConfiguration", "ios", Items("example.org/nfc") + Mime("vnd.example"));

    Assert.NotEqual(0, result.ExitCode);
    Assert.Equal(2, result.Codes("NFC1700").Count);
  }

  /// <summary>Without generation, iOS reports NFC1702 per uncovered host, NFC1703 per non-https scheme, and the finding.</summary>
  [Fact]
  public void IosValidationWarnsAndRecordsTheFinding() {
    WriteEntitlements("applinks:covered.org", "applinks:*.wild.org?mode=developer", "webcredentials:example.org");

    var result = Run("NfcProcessIosLaunchConfiguration", "ios",
      Items("https://covered.org/a", "https://tags.wild.org/a", "https://example.org/nfc", "myapp://tag"),
      properties: ["CodesignEntitlements=Entitlements.plist"], getProperty: ["_NfcAssociatedDomains", "_NfcLaunchFindings"]);

    Assert.Equal(0, result.ExitCode);
    Assert.Contains("applinks:example.org", Assert.Single(result.Codes("NFC1702")));
    Assert.Contains("myapp://tag", Assert.Single(result.Codes("NFC1703")));
    Assert.Equal("covered.org;*.wild.org", result.Property("_NfcAssociatedDomains"));
    Assert.Equal(AssociatedDomainsMissing, result.Property("_NfcLaunchFindings"));
  }

  /// <summary>Every NFC1700-NFC1703 diagnostic carries the guide anchor of its code as HelpLink.</summary>
  [Fact]
  public void BuildCodesLinkToTheGuide() {
    WriteManifest(new XElement("activity", new XAttribute(Android + "name", "crc64.MainActivity")));
    WriteEntitlements("applinks:covered.org");

    var results = new[] {
      Run("NfcProcessAndroidLaunchConfiguration", "android", Items("https://example.org/nfc"), captureHelpLinks: true),
      Run("NfcProcessIosLaunchConfiguration", "ios", Items("https://example.org/nfc", "myapp://tag"),
        properties: ["CodesignEntitlements=Entitlements.plist"], captureHelpLinks: true),
      Run("NfcProcessIosLaunchConfiguration", "ios", Items("example.org/nfc"), captureHelpLinks: true)
    };

    var lines = results.SelectMany(result => result.HelpLinks).Distinct().Order(StringComparer.Ordinal).ToList();
    string[] codes = ["NFC1700", "NFC1701", "NFC1702", "NFC1703"];
    Assert.Equal(codes.Select(code => $"{code} {NfcLaunchGuide.GetHelpLink(code)}"), lines);
  }

  /// <summary>Generation appends the missing applinks: hosts to the CustomEntitlements, which take precedence over the plist.</summary>
  [Fact]
  public void IosGenerationAppendsAssociatedDomains() {
    WriteEntitlements("applinks:ignored.org");
    var custom = """
      <CustomEntitlements Include="com.apple.developer.associated-domains" Type="StringArray" ArraySeparator=","
                          Value="applinks:covered.org,webcredentials:covered.org" />
      """;

    var result = Run("NfcProcessIosLaunchConfiguration", "ios", Items("https://covered.org/a", "https://example.org/nfc") + custom,
      properties: ["CodesignEntitlements=Entitlements.plist", "NfcGenerateLaunchConfiguration=true"],
      getItem: "CustomEntitlements", getProperty: ["_NfcLaunchFindings"]);

    Assert.Equal(0, result.ExitCode);
    Assert.Empty(result.Codes("NFC1702"));
    Assert.Equal(string.Empty, result.Property("_NfcLaunchFindings"));
    var entitlement = Assert.Single(result.ItemMetadata("CustomEntitlements"));
    Assert.Equal("StringArray", entitlement["Type"]);
    Assert.Equal(";", entitlement["ArraySeparator"]);
    Assert.Equal("applinks:covered.org;webcredentials:covered.org;applinks:example.org", entitlement["Value"]);
  }

  /// <summary>
  ///   E2E: the iOS build embeds its finding in the application assembly, and the provider built from that assembly reports
  ///   <c>ios.launch.associatedDomains.missing</c> without any injected flag; a complete entitlement reports nothing.
  /// </summary>
  /// <param name="covered">Whether the entitlements declare the launch host.</param>
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public void IosBuildFindingReachesTheProvider(bool covered) {
    WriteEntitlements(covered ? "applinks:example.org" : "applinks:other.org");
    File.WriteAllText(Path.Combine(_directory.FullName, "Program.cs"), "System.Console.WriteLine();");
    var library = typeof(NfcLaunchHostConfigurationAttribute).Assembly.Location;

    var result = Run("Build", "ios", Items("https://example.org/nfc") + $"""
      <Reference Include="Nementis.Maui.NFC" HintPath="{library}" Private="false" />
      """, properties: ["CodesignEntitlements=Entitlements.plist"], getProperty: ["TargetPath"]);

    Assert.Equal(0, result.ExitCode);
    var context = new AssemblyLoadContext(nameof(IosBuildFindingReachesTheProvider), isCollectible: true);
    try {
      using var stream = new MemoryStream(File.ReadAllBytes(result.Property("TargetPath")));
      var configuration = NfcLaunchHostConfiguration.Read(context.LoadFromStream(stream));
      Assert.NotNull(configuration);
      var launchEntry = new NfcLaunchEntryOptions { UriFilters = [new("https", "example.org", "/nfc")] };

      var codes = new IosNfcProvider(new IosBaselineTests.ReaderApi(), true, launchEntry, configuration).Capabilities
        .Diagnostics.Select(item => item.Code);

      Assert.Equal(!covered, codes.Contains(AssociatedDomainsMissing));
    }
    finally {
      context.Unload();
    }
  }

  /// <summary>An assembly built without the validation is unknown and reports nothing; runtime filters are still checked.</summary>
  [Fact]
  public void HostConfigurationCoversRuntimeFilters() {
    var launchEntry = new NfcLaunchEntryOptions {
      UriFilters = [new("https", "Tags.Wild.org", null), new("myapp", "tag", null)]
    };

    Assert.Null(NfcLaunchHostConfiguration.Read(typeof(LaunchHostConfigurationTests).Assembly));
    Assert.False(NfcLaunchHostConfiguration.Create("*.wild.org", "").IsAssociatedDomainsMissing(launchEntry));
    Assert.True(NfcLaunchHostConfiguration.Create("wild.org", "").IsAssociatedDomainsMissing(launchEntry));
    Assert.True(NfcLaunchHostConfiguration.Create("*.wild.org", AssociatedDomainsMissing).IsAssociatedDomainsMissing(null));
    Assert.DoesNotContain(AssociatedDomainsMissing,
      new IosNfcProvider(new IosBaselineTests.ReaderApi(), true, launchEntry).Capabilities.Diagnostics.Select(item => item.Code));
  }

  /// <summary>
  ///   E2E: the Android provider reports <c>android.launch.manifest.filterMissing</c> only from a negative package-manager
  ///   resolution of a configured filter, checks each filter once, and stays silent when the check is inconclusive.
  /// </summary>
  /// <param name="resolution">The package-manager answer for the MIME type.</param>
  /// <param name="reported">Whether the finding is expected.</param>
  [Theory]
  [InlineData(true, false)]
  [InlineData(false, true)]
  [InlineData(null, false)]
  public void AndroidPackageManagerFindingReachesTheProvider(bool? resolution, bool reported) {
    var probe = new LaunchEntryCapabilitySnapshotTests.ManifestProbe((uri, _) => uri is null ? resolution : true);
    var launchEntry = new NfcLaunchEntryOptions {
      UriFilters = [new("https", "example.org", "/nfc"), new("myapp", "tag", null)],
      MimeTypes = ["application/vnd.example"]
    };
    var provider = new AndroidReaderModeProvider(new Reader(), new Dispatch(), launchEntry, probe);

    var first = provider.Capabilities.Diagnostics.Select(item => item.Code).ToList();
    var second = provider.Capabilities.Diagnostics.Select(item => item.Code).ToList();

    Assert.Equal(reported, first.Contains(ManifestFilterMissing));
    Assert.Equal(first, second);
    Assert.Equal(["https://example.org/nfc", "myapp://tag/", "application/vnd.example"], probe.Checked);
  }

  /// <summary>
  ///   Gets the path of an MSBuild logger that records the code and help link of every warning and error; the console
  ///   logger does not print help links. It is compiled once against the SDK's own Microsoft.Build.Framework.
  /// </summary>
  private static Lazy<string> HelpLinkLogger { get; } = new(BuildHelpLinkLogger);

  private static string BuildHelpLinkLogger() {
    var directory = Directory.CreateTempSubdirectory("nfc-helplink-logger-").FullName;
    File.Copy(Path.Combine(RepositoryRoot, "global.json"), Path.Combine(directory, "global.json"));
    File.WriteAllText(Path.Combine(directory, "Directory.Build.props"), "<Project />");
    File.WriteAllText(Path.Combine(directory, "HelpLinkLogger.csproj"), """
      <Project Sdk="Microsoft.NET.Sdk">
        <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
        <ItemGroup>
          <Reference Include="Microsoft.Build.Framework" HintPath="$(MSBuildToolsPath)\Microsoft.Build.Framework.dll" Private="false" />
        </ItemGroup>
      </Project>
      """);
    File.WriteAllText(Path.Combine(directory, "HelpLinkLogger.cs"), """
      using Microsoft.Build.Framework;
      public sealed class HelpLinkLogger : ILogger {
        private readonly object _gate = new();
        public LoggerVerbosity Verbosity { get; set; }
        public string? Parameters { get; set; }
        public void Initialize(IEventSource source) {
          source.WarningRaised += (_, args) => Write(args.Code, args.HelpLink);
          source.ErrorRaised += (_, args) => Write(args.Code, args.HelpLink);
        }
        public void Shutdown() { }
        private void Write(string? code, string? link) { lock (_gate) System.IO.File.AppendAllText(Parameters!, code + " " + link + "\n"); }
      }
      """);
    var start = new ProcessStartInfo("dotnet") { WorkingDirectory = directory, RedirectStandardOutput = true, UseShellExecute = false };
    foreach (var argument in new[] { "build", "-nologo", "-v:q", "-nodeReuse:false", "-p:Nullable=enable", "-o", "out" })
      start.ArgumentList.Add(argument);
    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    if (process.ExitCode != 0) throw new InvalidOperationException(output);
    return Path.Combine(directory, "out", "HelpLinkLogger.dll");
  }

  private static string RepositoryRoot { get; } = FindRepositoryRoot();

  private static string FindRepositoryRoot() {
    for (var current = new DirectoryInfo(AppContext.BaseDirectory); current is not null; current = current.Parent) {
      if (File.Exists(Path.Combine(current.FullName, "Nementis.Maui.NFC.Full.sln"))) return current.FullName;
    }
    throw new InvalidOperationException("Repository root not found.");
  }

  private static string Items(params string[] uris) =>
    string.Concat(uris.Select(uri => $"""<NfcLaunchUri Include="{uri}" />"""));

  private static string Mime(params string[] mimeTypes) =>
    string.Concat(mimeTypes.Select(mime => $"""<NfcLaunchMimeType Include="{mime}" />"""));

  private static XElement Filter(string action, params XElement[] content) =>
    new("intent-filter", new XElement("action", new XAttribute(Android + "name", action)), content);

  private static XElement Data(string scheme, string host, string pathPrefix) =>
    new("data", new XAttribute(Android + "scheme", scheme), new XAttribute(Android + "host", host),
      new XAttribute(Android + "pathPrefix", pathPrefix));

  private void WriteManifest(params XElement[] activities) =>
    new XDocument(new XElement("manifest", new XAttribute(XNamespace.Xmlns + "android", Android.NamespaceName),
      new XAttribute("package", "com.example.app"), new XElement("application", activities)))
      .Save(Path.Combine(_directory.FullName, "AndroidManifest.xml"));

  private void WriteEntitlements(params string[] domains) =>
    new XDocument(new XElement("plist", new XAttribute("version", "1.0"), new XElement("dict",
      new XElement("key", "com.apple.developer.associated-domains"),
      new XElement("array", domains.Select(domain => new XElement("string", domain))))))
      .Save(Path.Combine(_directory.FullName, "Entitlements.plist"));

  private BuildResult Run(string target, string platform, string items, string? extra = null, string[]? properties = null,
    string? getItem = null, string[]? getProperty = null, bool captureHelpLinks = false) {
    var targets = Path.Combine(RepositoryRoot, "Nementis.Maui.NFC", "build", "Nementis.Maui.NFC.targets");
    File.WriteAllText(Path.Combine(_directory.FullName, "Sample.csproj"), $"""
      <Project Sdk="Microsoft.NET.Sdk">
        <PropertyGroup>
          <TargetFramework>net10.0</TargetFramework>
          <OutputType>Exe</OutputType>
          <_NfcLaunchPlatform>{platform}</_NfcLaunchPlatform>
          <_NfcAndroidManifest>AndroidManifest.xml</_NfcAndroidManifest>
        </PropertyGroup>
        <ItemGroup>{items}{extra}</ItemGroup>
        <Import Project="{targets}" />
      </Project>
      """);
    var start = new ProcessStartInfo("dotnet") {
      WorkingDirectory = _directory.FullName,
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false
    };
    foreach (var argument in new[] { target == "Build" ? "build" : "msbuild", "Sample.csproj", "-nologo", "-v:m", "-nodeReuse:false" })
      start.ArgumentList.Add(argument);
    // Without an explicit target, -getProperty/-getItem only evaluate the project.
    start.ArgumentList.Add($"-t:{target}");
    foreach (var property in properties ?? []) start.ArgumentList.Add($"-p:{property}");
    if (getItem is not null) start.ArgumentList.Add($"-getItem:{getItem}");
    // MSBuild prints JSON only when several values are requested.
    foreach (var property in (getProperty ?? []).Append("MSBuildProjectName").Where(_ => getProperty is not null || getItem is not null))
      start.ArgumentList.Add($"-getProperty:{property}");
    var helpLinks = Path.Combine(_directory.FullName, "help-links.txt");
    File.Delete(helpLinks);
    if (captureHelpLinks) start.ArgumentList.Add($"-logger:HelpLinkLogger,{HelpLinkLogger.Value};{helpLinks}");
    using var process = Process.Start(start)!;
    var error = process.StandardError.ReadToEndAsync();
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    return new(process.ExitCode, output + error.Result, getItem is not null || getProperty is not null,
      File.Exists(helpLinks) ? File.ReadAllLines(helpLinks).ToList() : []);
  }

  private sealed class BuildResult {
    private readonly string _output;
    private readonly JsonElement? _json;

    public BuildResult(int exitCode, string output, bool json, List<string> helpLinks) {
      ExitCode = exitCode;
      _output = output;
      HelpLinks = helpLinks;
      var start = output.IndexOf('{');
      if (json && start >= 0) _json = JsonDocument.Parse(output[start..(output.LastIndexOf('}') + 1)]).RootElement;
    }

    public int ExitCode { get; }

    /// <summary>Gets one "code helpLink" line per warning or error, recorded by <see cref="HelpLinkLogger"/>.</summary>
    public List<string> HelpLinks { get; }

    public List<string> Codes(string code) =>
      _output.Split('\n').Select(line => line.Trim()).Where(line => line.Contains($" {code}", StringComparison.Ordinal))
        .Distinct().ToList();

    public string Property(string name) => _json?.GetProperty("Properties").GetProperty(name).GetString()
      ?? throw new InvalidOperationException(_output);

    public List<string> Items(string name) =>
      ItemMetadata(name).Select(item => item["FullPath"]).ToList();

    public List<Dictionary<string, string>> ItemMetadata(string name) =>
      (_json ?? throw new InvalidOperationException(_output)).GetProperty("Items").GetProperty(name).EnumerateArray()
        .Select(item => item.EnumerateObject().ToDictionary(field => field.Name, field => field.Value.GetString() ?? ""))
        .ToList();
  }

  private sealed class Reader : IAndroidReaderModeAdapter {
    public NfcFeatureCapability DiscoveryCapability { get; } = new(NfcFeature.Discovery,
      NfcImplementationSupport.Native, NfcAvailability.Ready, "test.reader.boundary");
    public NfcError? Enable(NfcSessionActivation activation, AndroidExtensions.AndroidNfcReaderOptions options) => null;
    public NfcError? Disable() => null;
  }

  private sealed class Dispatch : IAndroidForegroundDispatchAdapter {
    public NfcFeatureCapability DiscoveryCapability { get; } = new(NfcFeature.AndroidForegroundDispatch,
      NfcImplementationSupport.Native, NfcAvailability.Ready, "test.dispatch.boundary");
    public bool IntentLaunchEnabled => true;
    public bool TagIntentRestricted => false;
    public NfcError? Enable(NfcSessionActivation activation, AndroidExtensions.AndroidNfcDispatchOptions options) => null;
    public NfcError? Disable(NfcInvalidationReason invalidation) => null;
  }
}
