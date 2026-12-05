using System.Text.RegularExpressions;

namespace Nementis.Maui.NFC.Tests.Documentation;

/// <summary>Reads the repository documents and the compiled "#region snippet:" blocks that the guides quote.</summary>
internal static partial class DocumentationSources {
  /// <summary>The projects whose "#region snippet: name" blocks are quoted by the documentation.</summary>
  internal static readonly string[] SnippetSources = [
    "Examples/Nementis.Maui.NFC.ReferenceApp", "Nementis.Maui.NFC.UnitTests/Documentation",
    "Nementis.Maui.NFC.Android.ContractTests"
  ];

  /// <summary>Gets the repository root, which contains the full solution.</summary>
  internal static string Root { get; } = FindRoot();

  /// <summary>Reads a file with LF line endings.</summary>
  /// <param name="path">An absolute path or a path relative to the repository root.</param>
  /// <returns>The file text with LF line endings.</returns>
  internal static string Read(string path) =>
    File.ReadAllText(Path.IsPathRooted(path) ? path : Path.Combine(Root, path)).Replace("\r\n", "\n");

  /// <summary>
  ///   Loads every compiled snippet: the text between "#region snippet: name" and "#endregion", dedented, without
  ///   surrounding blank lines.
  /// </summary>
  /// <returns>The snippet bodies by name.</returns>
  internal static Dictionary<string, string> LoadRegions() {
    var regions = new Dictionary<string, string>();
    var files = SnippetSources.SelectMany(source => Directory.GetFiles(Path.Combine(Root, source), "*.cs", SearchOption.AllDirectories))
      .Where(file => !file.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => part is "bin" or "obj"));
    foreach (var file in files) {
      string? name = null;
      var body = new List<string>();
      foreach (var line in Read(file).Split('\n')) {
        var start = SnippetStart().Match(line);
        if (start.Success) {
          name = start.Groups[1].Value;
          body.Clear();
        }
        else if (name is not null && RegionEnd().IsMatch(line)) {
          Assert.True(regions.TryAdd(name, Dedent(body)), $"Duplicate snippet region '{name}'.");
          name = null;
        }
        else if (name is not null) {
          body.Add(line.TrimEnd());
        }
      }
    }
    return regions;
  }

  /// <summary>Enumerates the fenced blocks of one language, including blocks indented inside list items.</summary>
  /// <param name="markdown">The Markdown text with LF line endings.</param>
  /// <param name="language">The fence language, for example <c>csharp</c>.</param>
  /// <returns>The trimmed line before each block and the dedented block body.</returns>
  internal static IEnumerable<(string Preceding, string Body)> Blocks(string markdown, string language) {
    foreach (Match match in Regex.Matches(markdown, $@"(?m)^(?<indent>[ \t]*)```{language}\n(?<body>(?:.*\n)*?)\k<indent>```[ \t]*$")) {
      var before = markdown[..match.Index].TrimEnd('\n');
      var preceding = before[(before.LastIndexOf('\n') + 1)..].Trim();
      var indent = match.Groups["indent"].Value.Length;
      var body = string.Join("\n", match.Groups["body"].Value.TrimEnd('\n').Split('\n')
        .Select(line => line.Length >= indent ? line[indent..] : line.TrimStart()));
      yield return (preceding, body);
    }
  }

  /// <summary>Asserts that every C# block of a document is a compiled snippet region, marked by its name.</summary>
  /// <param name="markdown">The document text.</param>
  /// <param name="regions">The compiled regions from <see cref="LoadRegions"/>.</param>
  /// <returns>The names of the regions the document uses.</returns>
  internal static List<string> AssertCSharpBlocksAreCompiled(string markdown, IReadOnlyDictionary<string, string> regions) {
    var used = new List<string>();
    foreach (var block in Blocks(markdown, "csharp")) {
      var marker = SnippetMarker().Match(block.Preceding);
      Assert.True(marker.Success, $"C# block without a snippet marker after: {block.Preceding}");
      var name = marker.Groups[1].Value;
      Assert.True(regions.TryGetValue(name, out var region), $"No compiled region 'snippet: {name}'.");
      Assert.Equal(region, block.Body);
      used.Add(name);
    }
    return used;
  }

  private static string FindRoot() {
    for (var current = new DirectoryInfo(AppContext.BaseDirectory); current is not null; current = current.Parent) {
      if (File.Exists(Path.Combine(current.FullName, "Nementis.Maui.NFC.Full.sln"))) return current.FullName;
    }
    throw new InvalidOperationException("Repository root not found.");
  }

  private static string Dedent(List<string> lines) {
    var body = lines.SkipWhile(string.IsNullOrEmpty).Reverse().SkipWhile(string.IsNullOrEmpty).Reverse().ToList();
    var indent = body.Where(line => line.Length > 0).Min(line => line.Length - line.TrimStart().Length);
    return string.Join("\n", body.Select(line => line.Length == 0 ? line : line[indent..]));
  }

  /// <summary>Matches the start of a snippet region and captures its name.</summary>
  [GeneratedRegex(@"^\s*#region snippet:\s*(\S+)\s*$")]
  private static partial Regex SnippetStart();

  /// <summary>Matches the end of a region.</summary>
  [GeneratedRegex(@"^\s*#endregion\b")]
  private static partial Regex RegionEnd();

  /// <summary>Matches the snippet marker that precedes a quoted sample and captures the region name.</summary>
  [GeneratedRegex(@"^<!-- snippet: (\S+) -->$")]
  private static partial Regex SnippetMarker();
}
