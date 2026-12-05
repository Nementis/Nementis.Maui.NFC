using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Nementis.Maui.NFC.Tests.Documentation;

/// <summary>
///   Keeps Documentation/how-to/Launch-From-Tag.md aligned with the compiled code: sections, snippets,
///   the diagnostics reference, help links, links and the documents that must point to the guide.
/// </summary>
public sealed partial class LaunchGuideTests {
  private const string GuidePath = "Documentation/how-to/Launch-From-Tag.md";

  private static readonly string[] Sections = [
    "Overview", "Prerequisites", "Quick start", "iOS configuration", "Android configuration", "Writing launch tags",
    "Receiving entries", "Continue with the tag", "Android-only features", "iOS simulations and limits",
    "Diagnostics reference", "Troubleshooting", "Security", "Testing", "Migration"
  ];

  /// <summary>The guide has its fifteen task sections, in task order.</summary>
  [Fact]
  public void GuideHasTheFifteenSectionsInTaskOrder() =>
    Assert.Equal(Sections, SectionHeading().Matches(WithoutFences(Guide)).Select(match => match.Groups[1].Value.Trim()));

  /// <summary>Every C# snippet is a compiled region (unused regions are checked by DocumentationReadabilityTests).</summary>
  [Fact]
  public void EveryCSharpSnippetIsACompiledRegion() =>
    Assert.True(DocumentationSources.AssertCSharpBlocksAreCompiled(Guide, DocumentationSources.LoadRegions()).Count >= 15);

  /// <summary>The JSON and XML snippets (verification files, entitlements, manifest, MSBuild) are well formed.</summary>
  [Fact]
  public void JsonAndXmlSnippetsAreWellFormed() {
    var json = Blocks(Guide, "json").ToList();
    var xml = Blocks(Guide, "xml").ToList();
    Assert.Equal(2, json.Count);
    Assert.All(json, block => JsonDocument.Parse(block.Body).Dispose());
    Assert.Equal(5, xml.Count);
    Assert.All(xml, block => XElement.Parse(
      $"<root xmlns:android=\"http://schemas.android.com/apk/res/android\">{block.Body}</root>"));
  }

  /// <summary>Every launch-entry reason code and every launch build code has a complete, anchored row.</summary>
  [Fact]
  public void DiagnosticsReferenceCoversEveryReasonCodeAndBuildWarning() {
    var section = Section("Diagnostics reference");
    var buildCodes = BuildCodes();
    Assert.Equal(["NFC1700", "NFC1701", "NFC1702", "NFC1703"], buildCodes);
    string[] codes = [
      .. NfcLaunchEntryCapabilities.ReasonCatalog.Select(reason => reason.Code), .. buildCodes,
      NfcLaunchEntryCapabilities.NotImplementedReason, NfcLaunchContinuationRunner.TimeoutReason,
      NfcLaunchContinuationRunner.MessageMissingReason, NfcLaunchContinuationRunner.PrimaryUriMissingReason,
      NfcLaunchContinuationRunner.IdentifierMissingReason, NfcLaunchContinuationRunner.CleanupFailedReason
    ];
    foreach (var code in codes) {
      var prefix = $"| <a id=\"{NfcLaunchGuide.GetAnchor(code)}\"></a>`{code}` |";
      var row = section.Split('\n').SingleOrDefault(line => line.StartsWith(prefix, StringComparison.Ordinal));
      Assert.True(row is not null, $"The diagnostics reference has no row for {code}.");
      var cells = row!.Trim('|').Split('|').Select(cell => cell.Trim()).ToArray();
      Assert.Equal(5, cells.Length);
      Assert.All(cells, cell => Assert.NotEmpty(cell));
    }
  }

  /// <summary>Diagnostics and build codes link to their row of the guide; other codes have no link.</summary>
  [Fact]
  public void HelpLinksPointToTheGuideAnchors() {
    Assert.Equal($"https://github.com/Nementis/Nementis.Maui.NFC/blob/main/{GuidePath}", NfcLaunchGuide.Url);
    var anchors = Anchors(Guide);
    foreach (var reason in NfcLaunchEntryCapabilities.ReasonCatalog) {
      var link = NfcLaunchEntryCapabilities.Diagnostic(reason.Code).HelpLink;
      Assert.Equal($"{NfcLaunchGuide.Url}#{NfcLaunchGuide.GetAnchor(reason.Code)}", link);
      Assert.Contains(link!.Split('#')[1], anchors);
    }
    Assert.Equal($"{NfcLaunchGuide.Url}#nfc1702", NfcLaunchGuide.GetHelpLink("NFC1702"));
    Assert.Null(new NfcCapabilityDiagnostic("prompt.hostRendered", NfcCapabilityDiagnosticKind.Limitation).HelpLink);
    Assert.Null(NfcLaunchGuide.GetHelpLink("android.intent.tag.missing"));
    Assert.Null(NfcLaunchGuide.GetHelpLink("NFC1800"));
    var task = Read("Nementis.Maui.NFC/build/NfcLaunchConfigurationTask.cs");
    Assert.Contains($"GuideUrl = \"{NfcLaunchGuide.Url}\"", task);
    Assert.DoesNotMatch(LogWithoutCode(), task);
  }

  /// <summary>Every relative link of the guide, and every guide link from other documents, resolves.</summary>
  [Fact]
  public void LinksAndAnchorsResolve() {
    var guide = Path.Combine(Root, GuidePath);
    foreach (var target in Links(Guide)) AssertResolves(guide, target);
    var documents = Directory.GetFiles(Path.Combine(Root, "Documentation"), "*.md", SearchOption.AllDirectories)
      .Append(Path.Combine(Root, "README.md"));
    foreach (var document in documents) {
      foreach (var target in Links(Read(document)).Where(link => link.StartsWith("Launch-From-Tag.md", StringComparison.Ordinal)
        || link.Contains("/Launch-From-Tag.md", StringComparison.Ordinal))) {
        AssertResolves(document, target);
      }
    }
  }

  /// <summary>The READMEs, the configuration guide, the XML docs and the solution link to the guide.</summary>
  [Fact]
  public void GuideIsLinkedFromTheRequiredDocuments() {
    foreach (var readme in new[] { "README.md", "Nementis.Maui.NFC/README.md" }) {
      var text = Read(readme);
      Assert.Matches(@"(?m)^## Launch from a tag\s*$", text);
      Assert.Contains(readme == "README.md" ? GuidePath : NfcLaunchGuide.Url, text);
    }
    Assert.DoesNotContain("](Documentation/", Read("Nementis.Maui.NFC/README.md"));
    Assert.Contains("](Launch-From-Tag.md", Read("Documentation/how-to/Configure-Host-Manifest-and-Entitlements.md"));
    Assert.Contains(NfcLaunchGuide.Url, Read("Nementis.Maui.NFC.Contracts/NfcLaunch.cs"));
    Assert.Contains(NfcLaunchGuide.Url, Read("Nementis.Maui.NFC/Configuration/NfcApplicationBuilderExtensions.cs"));
    Assert.Matches(@"Documentation\\how-to\\Launch-From-Tag\.md = Documentation\\how-to\\Launch-From-Tag\.md",
      Read("Nementis.Maui.NFC.Full.sln"));
  }

  /// <summary>Both READMEs contain every row of the guide's expected parity matrix.</summary>
  [Fact]
  public void ReadmesContainTheExpectedParityMatrix() {
    var start = Guide.IndexOf("| Behavior | Android | iOS | Uniform result |", StringComparison.Ordinal);
    Assert.True(start >= 0, "The guide has no expected parity matrix.");
    var rows = Guide[start..].Split('\n').TakeWhile(line => line.StartsWith('|')).ToList();
    Assert.Equal(14, rows.Count);
    foreach (var document in new[] { "README.md", "Nementis.Maui.NFC/README.md" }) {
      var lines = Read(document).Split('\n').Select(line => line.TrimEnd()).ToHashSet();
      Assert.All(rows, row => Assert.Contains(row.TrimEnd(), lines));
    }
  }

  private static string Root => DocumentationSources.Root;

  private static string Guide { get; } = Read(GuidePath);

  private static string Read(string path) => DocumentationSources.Read(path);

  private static IEnumerable<(string Preceding, string Body)> Blocks(string markdown, string language) =>
    DocumentationSources.Blocks(markdown, language);

  private static string Section(string title) {
    var start = Guide.IndexOf($"\n## {title}\n", StringComparison.Ordinal);
    var end = Guide.IndexOf("\n## ", start + 1, StringComparison.Ordinal);
    return Guide[start..(end < 0 ? Guide.Length : end)];
  }

  // The task declares each code once as a constant; every declared code must be emitted through Warn or Error.
  private static List<string> BuildCodes() {
    var task = Read("Nementis.Maui.NFC/build/NfcLaunchConfigurationTask.cs");
    var codes = CodeConstant().Matches(task).ToList();
    Assert.All(codes, code => Assert.Matches($"(?:Warn|Error)\\({code.Groups[1].Value},", task));
    return codes.Select(code => code.Groups[2].Value).Order(StringComparer.Ordinal).ToList();
  }

  private static string WithoutFences(string markdown) =>
    Fence().Replace(markdown, "");

  private static IEnumerable<string> Links(string markdown) =>
    LinkTarget().Matches(InlineCode().Replace(WithoutFences(markdown), ""))
      .Select(match => match.Groups["target"].Value)
      .Where(target => !target.StartsWith("http", StringComparison.Ordinal) && !target.StartsWith("mailto:", StringComparison.Ordinal));

  private static void AssertResolves(string document, string target) {
    var hash = target.IndexOf('#');
    var path = hash < 0 ? target : target[..hash];
    var file = path.Length == 0 ? document : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(document)!, path));
    Assert.True(File.Exists(file) || Directory.Exists(file), $"{Path.GetFileName(document)}: '{target}' does not exist.");
    if (hash >= 0 && file.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) {
      Assert.True(Anchors(Read(file)).Contains(target[(hash + 1)..]), $"{Path.GetFileName(document)}: anchor '{target}' not found.");
    }
  }

  // GitHub heading slugs (lowercase, punctuation removed, spaces to hyphens, -1/-2 for duplicates) and explicit ids.
  private static HashSet<string> Anchors(string markdown) {
    var anchors = new HashSet<string>(StringComparer.Ordinal);
    foreach (Match heading in Heading().Matches(WithoutFences(markdown))) {
      var slug = SlugExcluded().Replace(heading.Groups[1].Value.ToLowerInvariant(), "").Replace(' ', '-');
      var unique = slug;
      for (var index = 1; !anchors.Add(unique); index++) unique = $"{slug}-{index}";
    }
    foreach (Match id in ExplicitId().Matches(markdown)) anchors.Add(id.Groups[1].Value);
    return anchors;
  }

  /// <summary>Matches a second-level heading and captures its title.</summary>
  [GeneratedRegex(@"(?m)^## (.+)$")]
  private static partial Regex SectionHeading();

  /// <summary>Matches a build log call that passes no diagnostic code.</summary>
  [GeneratedRegex("Log\\.Log(Warning|Error)\\(null, \"NFC")]
  private static partial Regex LogWithoutCode();

  /// <summary>Matches a diagnostic-code constant and captures its name and value.</summary>
  [GeneratedRegex("const string (\\w+) = \"(NFC170\\d)\"")]
  private static partial Regex CodeConstant();

  /// <summary>Matches a fenced code block.</summary>
  [GeneratedRegex(@"(?ms)^[ \t]*```.*?^[ \t]*```[ \t]*$")]
  private static partial Regex Fence();

  /// <summary>Matches an inline code span.</summary>
  [GeneratedRegex("`[^`\n]*`")]
  private static partial Regex InlineCode();

  /// <summary>Matches a Markdown link and captures its target.</summary>
  [GeneratedRegex(@"\]\((?<target>[^)\s]+)\)")]
  private static partial Regex LinkTarget();

  /// <summary>Matches any heading and captures its text.</summary>
  [GeneratedRegex(@"(?m)^#{1,6} (.+?)\s*$")]
  private static partial Regex Heading();

  /// <summary>Matches the characters that GitHub removes from heading slugs.</summary>
  [GeneratedRegex(@"[^\p{L}\p{Nd}\s_-]")]
  private static partial Regex SlugExcluded();

  /// <summary>Matches an explicit HTML id and captures its value.</summary>
  [GeneratedRegex("id=\"([^\"]+)\"")]
  private static partial Regex ExplicitId();
}
