using System.Collections.Immutable;

namespace Nementis.Maui.NFC.AndroidExtensions;

/// <summary>Defines one Android NDEF intent filter; separate filters are alternatives, not conjunctions.</summary>
/// <remarks>
///   MIME and URI fields within one filter use Android's native IntentFilter matching rules.
///   A MIME wildcard does not independently match every URI. Use separate MIME and URI filters when both are wanted.
/// </remarks>
public sealed record AndroidNfcNdefFilter {
  /// <summary>Gets an optional MIME type, including Android wildcards such as <c>text/*</c>.</summary>
  public string? MimeType { get; init; }
  /// <summary>Gets an optional case-sensitive URI scheme, without a colon.</summary>
  public string? Scheme { get; init; }
  /// <summary>Gets an optional URI authority host; requires <see cref="Scheme"/>.</summary>
  public string? Host { get; init; }
  /// <summary>Gets an optional authority port from 0 through 65535; requires <see cref="Host"/>.</summary>
  public int? Port { get; init; }
  /// <summary>Gets an optional literal URI path; requires <see cref="Host"/> and is not a pattern.</summary>
  public string? Path { get; init; }
}

/// <summary>Specifies exact native foreground-dispatch filters independently of shared discovery projection.</summary>
/// <remarks>
///   Empty NDEF filters and technology groups request Android's all-tag fallback (both native arrays are null).
///   Otherwise each NDEF filter or technology group may match independently. A technology group requires all its
///   names; separate groups are alternatives. Unknown technology names are preserved for native matching.
/// </remarks>
public sealed record AndroidNfcDispatchOptions {
  /// <summary>Gets alternative NDEF MIME/URI filters; defaults to no NDEF-specific filters.</summary>
  public ImmutableArray<AndroidNfcNdefFilter> NdefFilters { get; init; } = [];
  /// <summary>Gets the native OR-of-AND technology groups, not radio polling families.</summary>
  public ImmutableArray<ImmutableArray<string>> TechnologyGroups { get; init; } = [];

  /// <summary>Rejects malformed filters before any native resource is acquired.</summary>
  /// <exception cref="ArgumentException">A collection, filter, URI component or technology group is invalid.</exception>
  internal void Validate() {
    if (NdefFilters.IsDefault || TechnologyGroups.IsDefault) {
      throw new ArgumentException("Dispatch collections must be initialized.");
    }
    if (NdefFilters.Any(IsMalformed)) {
      throw new ArgumentException("Dispatch MIME/URI filters are malformed or contradictory.");
    }
    if (TechnologyGroups.Any(group => group.IsDefaultOrEmpty || group.Any(string.IsNullOrWhiteSpace))) {
      throw new ArgumentException("Each technology group must contain nonempty native technology names.");
    }
  }

  /// <summary>Detects a missing, empty, malformed or contradictory NDEF filter.</summary>
  /// <param name="filter">The requested filter, possibly null in an untrusted collection.</param>
  /// <returns>True when the filter cannot be registered exactly as requested.</returns>
  /// <remarks>
  ///   <see cref="Uri.CheckSchemeName"/> admits only ASCII scheme characters, so rejecting ASCII uppercase letters
  ///   enforces a lowercase scheme.
  /// </remarks>
  private static bool IsMalformed(AndroidNfcNdefFilter? filter) =>
    filter is null || (filter.MimeType is null && filter.Scheme is null)
    || (filter.MimeType is { } mime && !ValidMime(mime))
    || (filter.Scheme is { } scheme && (!Uri.CheckSchemeName(scheme) || scheme.Any(char.IsAsciiLetterUpper)))
    || (filter.Host is { } host && (string.IsNullOrWhiteSpace(host) || filter.Scheme is null))
    || (filter.Port is { } port && (filter.Host is null || port is < 0 or > 65535))
    || (filter.Path is { } path && (filter.Host is null || !path.StartsWith('/')));

  /// <summary>Validates the MIME syntax accepted by the native filter without broadening an invalid request.</summary>
  /// <param name="mime">The requested case-sensitive Android MIME pattern.</param>
  /// <returns>True for a type/subtype pair with valid, whole-token wildcards.</returns>
  private static bool ValidMime(string mime) {
    var parts = mime.Split('/');
    return parts.Length == 2 && parts.All(part => part.Length > 0
      && (part == "*" || part.All(character => char.IsAsciiLetterOrDigit(character)
        || "!#$%&'^_`|~.+-".Contains(character))))
      && (parts[0] != "*" || parts[1] == "*");
  }
}
