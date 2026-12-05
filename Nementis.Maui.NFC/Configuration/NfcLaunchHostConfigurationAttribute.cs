using System.Collections.Immutable;
using System.ComponentModel;
using System.Reflection;

namespace Nementis.Maui.NFC.Configuration;

/// <summary>
///   Records the host launch configuration validated by the <c>Nementis.Maui.NFC.targets</c> build step.
///   The build adds it to the application assembly; applications do not declare it.
/// </summary>
/// <param name="associatedDomains">The effective <c>applinks:</c> hosts, separated by semicolons.</param>
/// <param name="findings">The launch-entry reason codes found by the build validation, separated by semicolons.</param>
[EditorBrowsable(EditorBrowsableState.Never)]
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false)]
public sealed class NfcLaunchHostConfigurationAttribute(string associatedDomains, string findings) : Attribute {
  /// <summary>Gets the effective <c>applinks:</c> hosts, separated by semicolons.</summary>
  public string AssociatedDomains { get; } = associatedDomains ?? string.Empty;
  /// <summary>Gets the launch-entry reason codes found by the build validation, separated by semicolons.</summary>
  public string Findings { get; } = findings ?? string.Empty;
}

/// <summary>Interprets the build-time host configuration embedded through <see cref="NfcLaunchHostConfigurationAttribute"/>.</summary>
internal sealed class NfcLaunchHostConfiguration {
  private NfcLaunchHostConfiguration(ImmutableArray<string> associatedDomains, ImmutableArray<string> findings) {
    AssociatedDomains = associatedDomains;
    Findings = findings;
  }

  /// <summary>Gets the lowercase <c>applinks:</c> hosts of the Associated Domains entitlement.</summary>
  internal ImmutableArray<string> AssociatedDomains { get; }
  /// <summary>Gets the reason codes found by the build validation.</summary>
  internal ImmutableArray<string> Findings { get; }

  /// <summary>Reads the configuration embedded in an application assembly.</summary>
  /// <param name="assembly">The application assembly, or null when unknown.</param>
  /// <returns>The embedded configuration, or null when the build did not validate the host configuration.</returns>
  internal static NfcLaunchHostConfiguration? Read(Assembly? assembly) {
    // Compared by name so that the attribute is read regardless of the load context that resolved the library.
    var data = assembly?.GetCustomAttributesData().FirstOrDefault(attribute =>
      attribute.AttributeType.FullName == typeof(NfcLaunchHostConfigurationAttribute).FullName);
    if (data is null || data.ConstructorArguments.Count != 2) return null;
    return Create(data.ConstructorArguments[0].Value as string, data.ConstructorArguments[1].Value as string);
  }

  /// <summary>Parses the semicolon-separated attribute values.</summary>
  /// <param name="associatedDomains">The effective <c>applinks:</c> hosts.</param>
  /// <param name="findings">The build validation reason codes.</param>
  /// <returns>The normalized configuration.</returns>
  internal static NfcLaunchHostConfiguration Create(string? associatedDomains, string? findings) =>
    new(Split(associatedDomains).Select(host => host.ToLowerInvariant()).ToImmutableArray(), Split(findings).ToImmutableArray());

  /// <summary>Gets whether the Associated Domains entitlement leaves an https launch filter without its <c>applinks:</c> host.</summary>
  /// <param name="options">The resolved launch-entry policy, or null when launch entry is disabled.</param>
  /// <returns>True when the build reported the finding or a runtime https filter host is not covered.</returns>
  internal bool IsAssociatedDomainsMissing(NfcLaunchEntryOptions? options) =>
    Findings.Contains(NfcLaunchEntryCapabilities.IosAssociatedDomainsMissingReason, StringComparer.Ordinal)
    || (options is not null && NfcLaunchEntryResolution.EnumerateUriFilters(options)
      .Where(filter => string.Equals(filter.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal))
      .Any(filter => !Covers(filter.Host.ToLowerInvariant())));

  private bool Covers(string host) => AssociatedDomains.Any(domain => domain == host
    || (domain.StartsWith("*.", StringComparison.Ordinal) && host.EndsWith(domain[1..], StringComparison.Ordinal)));

  private static string[] Split(string? value) =>
    (value ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
