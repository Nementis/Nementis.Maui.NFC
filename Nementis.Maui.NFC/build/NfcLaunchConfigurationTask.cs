// Compiled by RoslynCodeTaskFactory from Nementis.Maui.NFC.targets; not part of the library assembly.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

namespace Nementis.Maui.NFC.Build;

/// <summary>Generates or validates the Android manifest filters and iOS Associated Domains for NFC launch entries.</summary>
public sealed class NfcLaunchConfigurationTask : Task {
  /// <summary>The launch-from-tag guide; each code's anchor in its diagnostics reference is the lowercase code.</summary>
  // Must equal NfcLaunchGuide.Url (checked by LaunchGuideTests); the published guide address is not configuration.
  internal const string
    GuideUrl = "https://github.com/Nementis/Nementis.Maui.NFC/blob/main/Documentation/how-to/Launch-From-Tag.md"; // NOSONAR S1075
  /// <summary>Build code NFC1700; see the guide anchor <c>#nfc1700</c>.</summary>
  internal const string InvalidConfigurationCode = "NFC1700";
  /// <summary>Build code NFC1701; see the guide anchor <c>#nfc1701</c>.</summary>
  internal const string AndroidFilterMissingCode = "NFC1701";
  /// <summary>Build code NFC1702; see the guide anchor <c>#nfc1702</c>.</summary>
  internal const string AppLinksMissingCode = "NFC1702";
  /// <summary>Build code NFC1703; see the guide anchor <c>#nfc1703</c>.</summary>
  internal const string SchemeUnsupportedCode = "NFC1703";
  private const string AssociatedDomainsKey = "com.apple.developer.associated-domains";
  private const string NdefDiscovered = "android.nfc.action.NDEF_DISCOVERED";
  private const string View = "android.intent.action.VIEW";
  private static readonly XNamespace Android = "http://schemas.android.com/apk/res/android";
  private static readonly XNamespace Tools = "http://schemas.android.com/tools";

  /// <summary>Gets or sets the target platform: <c>android</c> or <c>ios</c>.</summary>
  [Required] public string Platform { get; set; } = string.Empty;
  /// <summary>Gets or sets the project directory used to resolve relative paths.</summary>
  [Required] public string ProjectDirectory { get; set; } = string.Empty;
  /// <summary>Gets or sets the <c>NfcLaunchUri</c> items.</summary>
  public ITaskItem[] LaunchUris { get; set; } = Array.Empty<ITaskItem>();
  /// <summary>Gets or sets the <c>NfcLaunchMimeType</c> items.</summary>
  public ITaskItem[] MimeTypes { get; set; } = Array.Empty<ITaskItem>();
  /// <summary>Gets or sets whether host configuration is generated instead of validated.</summary>
  public bool Generate { get; set; }
  /// <summary>Gets or sets the Android manifest produced by the Java stub generation.</summary>
  public string AndroidManifest { get; set; } = string.Empty;
  /// <summary>Gets or sets the Java name (or name suffix) of the activity receiving generated filters.</summary>
  public string EntryActivity { get; set; } = string.Empty;
  /// <summary>Gets or sets the path of the generated Android manifest overlay.</summary>
  public string OverlayPath { get; set; } = string.Empty;
  /// <summary>Gets or sets whether the Android manifest merger that applies overlays is enabled.</summary>
  public bool ManifestOverlaySupported { get; set; } = true;
  /// <summary>Gets or sets the iOS entitlements property list (<c>CodesignEntitlements</c>).</summary>
  public string EntitlementsPath { get; set; } = string.Empty;
  /// <summary>Gets or sets the iOS <c>CustomEntitlements</c> items, which override the property list.</summary>
  public ITaskItem[] CustomEntitlements { get; set; } = Array.Empty<ITaskItem>();

  /// <summary>Gets the generated Android manifest overlay, when one was written.</summary>
  [Output] public ITaskItem[] Overlay { get; private set; } = Array.Empty<ITaskItem>();
  /// <summary>Gets the effective <c>applinks:</c> hosts, separated by semicolons.</summary>
  [Output] public string AssociatedDomains { get; private set; } = string.Empty;
  /// <summary>Gets the launch-entry reason codes found by the validation, separated by semicolons.</summary>
  [Output] public string Findings { get; private set; } = string.Empty;
  /// <summary>Gets the complete associated-domains entitlement value to apply, or empty when unchanged.</summary>
  [Output] public string EntitlementValue { get; private set; } = string.Empty;

  /// <inheritdoc />
  public override bool Execute() {
    var uris = ParseUris();
    var mimeTypes = ParseMimeTypes();
    if (Log.HasLoggedErrors) return false;
    if (string.Equals(Platform, "android", StringComparison.OrdinalIgnoreCase)) ProcessAndroid(uris, mimeTypes);
    else if (string.Equals(Platform, "ios", StringComparison.OrdinalIgnoreCase)) ProcessIos(uris);
    return !Log.HasLoggedErrors;
  }

  private List<LaunchUri> ParseUris() {
    var result = new List<LaunchUri>();
    foreach (var item in LaunchUris) {
      if (item.ItemSpec.IndexOf("://", StringComparison.Ordinal) < 0
          || !Uri.TryCreate(item.ItemSpec, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host)) {
        Error(InvalidConfigurationCode,
          "NfcLaunchUri '{0}' must be an absolute URI with a scheme and a host, for example https://example.org/nfc.", item.ItemSpec);
        continue;
      }
      var path = uri.AbsolutePath;
      result.Add(new LaunchUri(item.ItemSpec, uri.Scheme.ToLowerInvariant(), uri.Host.ToLowerInvariant(), path == "/" ? null : path));
    }
    return result;
  }

  private List<string> ParseMimeTypes() {
    var result = new List<string>();
    foreach (var item in MimeTypes) {
      var mime = item.ItemSpec.Trim();
      var slash = mime.IndexOf('/');
      if (slash <= 0 || slash == mime.Length - 1 || slash != mime.LastIndexOf('/') || mime.Any(char.IsWhiteSpace)) {
        Error(InvalidConfigurationCode,
          "NfcLaunchMimeType '{0}' must be a MIME type/subtype, for example application/vnd.example.", item.ItemSpec);
        continue;
      }
      result.Add(mime.ToLowerInvariant());
    }
    return result;
  }

  private void ProcessAndroid(List<LaunchUri> uris, List<string> mimeTypes) {
    if (uris.Count == 0 && mimeTypes.Count == 0) return;
    var manifestPath = Resolve(AndroidManifest);
    if (manifestPath is null || !File.Exists(manifestPath)) {
      Log.LogMessage(MessageImportance.Low, "NFC launch configuration: no Android manifest at '{0}'.", AndroidManifest);
      return;
    }
    var manifest = XDocument.Load(manifestPath);
    var package = (string?)manifest.Root?.Attribute("package") ?? string.Empty;
    var activities = manifest.Root?.Element("application")?.Elements()
      .Where(element => element.Name.LocalName == "activity" || element.Name.LocalName == "activity-alias").ToList()
      ?? new List<XElement>();
    if (Generate) {
      GenerateAndroid(uris, mimeTypes, package, activities);
      return;
    }
    var filters = activities.SelectMany(activity => activity.Elements("intent-filter")).ToList();
    foreach (var uri in uris) {
      if (!filters.Any(filter => HasAction(filter, NdefDiscovered) && MatchesUri(filter, uri)))
        Warn(AndroidFilterMissingCode, manifestPath,
          "No activity declares an NDEF_DISCOVERED intent filter for NfcLaunchUri '{0}': the tag cannot launch the app. "
          + "Add the filter or set NfcGenerateLaunchConfiguration to true.", uri.Original);
      if (uri.Scheme == "https" && !filters.Any(filter => HasAction(filter, View) && MatchesUri(filter, uri)))
        Warn(AndroidFilterMissingCode, manifestPath,
          "No activity declares an ACTION_VIEW App Link intent filter for NfcLaunchUri '{0}'. "
          + "Add the filter with android:autoVerify=\"true\" or set NfcGenerateLaunchConfiguration to true.", uri.Original);
    }
    foreach (var mime in mimeTypes) {
      if (!filters.Any(filter => HasAction(filter, NdefDiscovered) && MatchesMime(filter, mime)))
        Warn(AndroidFilterMissingCode, manifestPath,
          "No activity declares an NDEF_DISCOVERED intent filter for NfcLaunchMimeType '{0}': the tag cannot launch the app. "
          + "Add the filter or set NfcGenerateLaunchConfiguration to true.", mime);
    }
  }

  private void GenerateAndroid(List<LaunchUri> uris, List<string> mimeTypes, string package, List<XElement> activities) {
    if (!ManifestOverlaySupported) {
      Warn(AndroidFilterMissingCode, null,
        "NfcGenerateLaunchConfiguration requires AndroidManifestMerger=manifestmerger.jar; no Android intent filter was generated.");
      return;
    }
    var named = activities.Where(activity => activity.Name.LocalName == "activity")
      .Select(activity => new Activity(activity, FullName((string?)activity.Attribute(Android + "name"), package)))
      .Where(activity => activity.Name.Length > 0).ToList();
    List<Activity> candidates;
    var requested = EntryActivity.Trim();
    if (requested.Length == 0) {
      candidates = named.Where(activity => activity.Element.Elements("intent-filter").Any(filter =>
        HasAction(filter, "android.intent.action.MAIN")
        && filter.Elements("category").Any(category =>
          (string?)category.Attribute(Android + "name") == "android.intent.category.LAUNCHER")))
        .ToList();
    } else {
      var fullName = FullName(requested, package);
      candidates = named.Where(activity => activity.Name == fullName).ToList();
      if (candidates.Count == 0)
        candidates = named.Where(activity => activity.Name.EndsWith("." + requested.TrimStart('.'), StringComparison.Ordinal)).ToList();
    }
    if (candidates.Count != 1) {
      Error(InvalidConfigurationCode,
        (candidates.Count == 0 ? "NFC launch configuration: no entry activity found{0}."
          : "NFC launch configuration: several activities match{0}.") + " Set NfcLaunchEntryActivity to the activity's Java name.",
        requested.Length == 0 ? " (MAIN/LAUNCHER)" : $" for NfcLaunchEntryActivity '{requested}'");
      return;
    }
    var activityElement = new XElement("activity", new XAttribute(Android + "name", candidates[0].Name));
    foreach (var uri in uris) {
      activityElement.Add(new XElement("intent-filter",
        Action(NdefDiscovered), Category("android.intent.category.DEFAULT"), Data(uri)));
      if (uri.Scheme == "https") {
        activityElement.Add(new XElement("intent-filter", new XAttribute(Android + "autoVerify", "true"),
          Action(View), Category("android.intent.category.DEFAULT"), Category("android.intent.category.BROWSABLE"), Data(uri)));
      }
    }
    if (mimeTypes.Count > 0) {
      activityElement.Add(new XElement("intent-filter", Action(NdefDiscovered), Category("android.intent.category.DEFAULT"),
        mimeTypes.Select(mime => new XElement("data", new XAttribute(Android + "mimeType", mime)))));
    }
    var overlay = new XDocument(new XElement("manifest",
      new XAttribute(XNamespace.Xmlns + "android", Android.NamespaceName),
      new XAttribute(XNamespace.Xmlns + "tools", Tools.NamespaceName),
      new XElement("application", activityElement)));
    var overlayPath = Resolve(OverlayPath)!;
    Directory.CreateDirectory(Path.GetDirectoryName(overlayPath)!);
    var content = overlay.ToString();
    if (!File.Exists(overlayPath) || File.ReadAllText(overlayPath) != content) File.WriteAllText(overlayPath, content);
    Overlay = new ITaskItem[] { new TaskItem(overlayPath) };
    Log.LogMessage(MessageImportance.Normal, "NFC launch configuration: generated intent filters for '{0}' in '{1}'.",
      candidates[0].Name, overlayPath);
  }

  private void ProcessIos(List<LaunchUri> uris) {
    foreach (var uri in uris.Where(uri => uri.Scheme != "https"))
      Warn(SchemeUnsupportedCode, null,
        "NfcLaunchUri '{0}' uses the '{1}' scheme: iOS background tag reading launches the app only for https universal links.",
        uri.Original, uri.Scheme);
    var entries = ReadAssociatedDomains();
    var missing = uris.Where(uri => uri.Scheme == "https").Select(uri => uri.Host).Distinct()
      .Where(host => !Covers(entries, host)).ToList();
    if (Generate && missing.Count > 0) {
      entries.AddRange(missing.Select(host => "applinks:" + host));
      EntitlementValue = string.Join(";", entries);
      missing.Clear();
    }
    foreach (var host in missing)
      Warn(AppLinksMissingCode, null,
        "The Associated Domains entitlement has no 'applinks:{0}' entry: iOS cannot launch the app from the tag. "
        + "Add it to the entitlements or set NfcGenerateLaunchConfiguration to true.", host);
    AssociatedDomains = string.Join(";", entries.Select(AppLinkHost).Where(host => host is not null).Distinct());
    Findings = missing.Count > 0 ? "ios.launch.associatedDomains.missing" : string.Empty;
  }

  private List<string> ReadAssociatedDomains() {
    var custom = CustomEntitlements.LastOrDefault(item => item.ItemSpec == AssociatedDomainsKey);
    if (custom is not null) {
      if (string.Equals(custom.GetMetadata("Type"), "Remove", StringComparison.OrdinalIgnoreCase)) return new List<string>();
      var separator = custom.GetMetadata("ArraySeparator");
      return custom.GetMetadata("Value").Split(separator.Length > 0 ? separator.ToCharArray() : new[] { ';' },
        StringSplitOptions.RemoveEmptyEntries).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
    }
    var path = Resolve(EntitlementsPath);
    if (path is null || !File.Exists(path)) return new List<string>();
    var dictionary = XDocument.Load(path).Root?.Element("dict");
    var key = dictionary?.Elements("key").FirstOrDefault(element => element.Value.Trim() == AssociatedDomainsKey);
    var array = key?.ElementsAfterSelf().FirstOrDefault();
    return array?.Name.LocalName == "array"
      ? array.Elements("string").Select(element => element.Value.Trim()).Where(value => value.Length > 0).ToList()
      : new List<string>();
  }

  private static string? AppLinkHost(string entry) {
    if (!entry.StartsWith("applinks:", StringComparison.OrdinalIgnoreCase)) return null;
    var host = entry.Substring("applinks:".Length);
    var query = host.IndexOf('?');
    return (query >= 0 ? host.Substring(0, query) : host).Trim().ToLowerInvariant();
  }

  private static bool Covers(IEnumerable<string> entries, string host) =>
    entries.Select(AppLinkHost).Any(domain => domain is not null && (domain == host
      || (domain.StartsWith("*.", StringComparison.Ordinal) && host.EndsWith(domain.Substring(1), StringComparison.Ordinal))));

  /// <summary>Gets the help link of a build code: its anchor in the guide's diagnostics reference.</summary>
  internal static string HelpLink(string code) => GuideUrl + "#" + code.ToLowerInvariant();

  private void Warn(string code, string? file, string message, params object[] args) =>
    this.Log.LogWarning(null, code, null, HelpLink(code), file, 0, 0, 0, 0, message, args);

  private void Error(string code, string message, params object[] args) =>
    this.Log.LogError(null, code, null, HelpLink(code), null, 0, 0, 0, 0, message, args);

  private static XElement Action(string name) => new XElement("action", new XAttribute(Android + "name", name));

  private static XElement Category(string name) => new XElement("category", new XAttribute(Android + "name", name));

  private static XElement Data(LaunchUri uri) {
    var data = new XElement("data", new XAttribute(Android + "scheme", uri.Scheme), new XAttribute(Android + "host", uri.Host));
    if (uri.PathPrefix is not null) data.Add(new XAttribute(Android + "pathPrefix", uri.PathPrefix));
    return data;
  }

  private static bool HasAction(XElement filter, string action) =>
    filter.Elements("action").Any(element => (string?)element.Attribute(Android + "name") == action);

  private static bool MatchesUri(XElement filter, LaunchUri uri) {
    var data = filter.Elements("data").ToList();
    if (!Values(data, "scheme").Contains(uri.Scheme)) return false;
    var hosts = Values(data, "host");
    if (hosts.Count > 0 && !hosts.Any(host => host == "*" || host == uri.Host
        || (host.StartsWith("*.", StringComparison.Ordinal) && uri.Host.EndsWith(host.Substring(1), StringComparison.Ordinal))))
      return false;
    var path = uri.PathPrefix ?? "/";
    var exact = Values(data, "path");
    var prefixes = Values(data, "pathPrefix");
    var patterns = Values(data, "pathPattern").Concat(Values(data, "pathAdvancedPattern")).Concat(Values(data, "pathSuffix")).ToList();
    if (exact.Count == 0 && prefixes.Count == 0 && patterns.Count == 0) return true;
    // Patterns are not evaluated: a declared pattern is accepted rather than reporting a possibly false warning.
    return patterns.Count > 0 || exact.Contains(path) || prefixes.Any(prefix => path.StartsWith(prefix, StringComparison.Ordinal));
  }

  private static bool MatchesMime(XElement filter, string mime) =>
    Values(filter.Elements("data").ToList(), "mimeType").Any(value => value == "*/*" || value == mime
      || (value.EndsWith("/*", StringComparison.Ordinal)
        && mime.StartsWith(value.Substring(0, value.Length - 1), StringComparison.Ordinal)));

  private static List<string> Values(List<XElement> data, string attribute) {
    var caseSensitive = attribute.StartsWith("path", StringComparison.Ordinal);
    return data.Select(element => (string?)element.Attribute(Android + attribute))
      .Where(value => !string.IsNullOrEmpty(value))
      .Select(value => caseSensitive ? value! : value!.ToLowerInvariant()).ToList();
  }

  private static string FullName(string? name, string package) =>
    string.IsNullOrEmpty(name) ? string.Empty
      : name![0] == '.' ? package + name
      : name.IndexOf('.') >= 0 || package.Length == 0 ? name : package + "." + name;

  // String parameters are not normalized by MSBuild: on macOS/Linux a '\' would otherwise become part of a file name.
  private string? Resolve(string path) =>
    string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(Path.Combine(NormalizeSeparators(ProjectDirectory), NormalizeSeparators(path)));

  private static string NormalizeSeparators(string path) =>
    path.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);

  private sealed class Activity {
    public Activity(XElement element, string name) {
      Element = element;
      Name = name;
    }
    public XElement Element { get; }
    public string Name { get; }
  }

  private sealed class LaunchUri {
    public LaunchUri(string original, string scheme, string host, string? pathPrefix) {
      Original = original;
      Scheme = scheme;
      Host = host;
      PathPrefix = pathPrefix;
    }
    public string Original { get; }
    public string Scheme { get; }
    public string Host { get; }
    public string? PathPrefix { get; }
  }
}
