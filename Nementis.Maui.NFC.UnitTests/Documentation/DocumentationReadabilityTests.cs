using System.Text.RegularExpressions;

namespace Nementis.Maui.NFC.Tests.Documentation;

/// <summary>
///   Enforces the documentation readability rules: every document starts with a summary (purpose, platforms,
///   stable/experimental status) and every how-to guide contains a C# sample compiled by this project.
/// </summary>
public sealed partial class DocumentationReadabilityTests {
  /// <summary>Gets the documentation pages: every Markdown file of Documentation/.</summary>
  public static TheoryData<string> Documents() {
    var root = DocumentationSources.Root;
    var data = new TheoryData<string>();
    foreach (var file in Directory.GetFiles(Path.Combine(root, "Documentation"), "*.md", SearchOption.AllDirectories)
      .Order(StringComparer.Ordinal)) {
      data.Add(Path.GetRelativePath(root, file).Replace('\\', '/'));
    }
    return data;
  }

  /// <summary>The first paragraph after the title states purpose, platforms and a stable or experimental status.</summary>
  [Theory]
  [MemberData(nameof(Documents))]
  public void DocumentStartsWithASummary(string document) {
    var lines = DocumentationSources.Read(document).Split('\n');
    Assert.StartsWith("# ", lines[0]);
    var summary = string.Join(" ", lines.Skip(1)
      .SkipWhile(line => line.Length == 0 || CommentLine().IsMatch(line))
      .TakeWhile(line => line.Length > 0));
    Assert.Matches(@"\*\*Purpose:\*\* \S", summary);
    Assert.Matches(@"\*\*Platforms:\*\* \S", summary);
    Assert.Matches(@"\*\*Status:\*\* (stable|experimental)\b", summary);
  }

  /// <summary>Every how-to guide has a C# sample, and each C# block is a compiled snippet region.</summary>
  [Fact]
  public void EveryHowToGuideHasACompiledSample() {
    var regions = DocumentationSources.LoadRegions();
    var used = new HashSet<string>();
    var guides = Directory.GetFiles(Path.Combine(DocumentationSources.Root, "Documentation", "how-to"), "*.md");
    Assert.NotEmpty(guides);
    foreach (var guide in guides) {
      var names = DocumentationSources.AssertCSharpBlocksAreCompiled(DocumentationSources.Read(guide), regions);
      Assert.True(names.Count > 0, $"{Path.GetFileName(guide)} has no compiled C# sample.");
      used.UnionWith(names);
    }
    Assert.Empty(regions.Keys.Except(used));
  }

  /// <summary>Matches a line that consists of one HTML comment.</summary>
  [GeneratedRegex(@"^<!--.*-->$")]
  private static partial Regex CommentLine();
}
