using System.Collections.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Nementis.Maui.NFC.ReferenceApp.Models;

/// <summary>Collects editable discovery intent and builds a new immutable policy only on an explicit request.</summary>
public sealed class ScanConfiguration : ObservableObject {
  /// <summary>Transforms shared options using the selected platform's actual extension contracts.</summary>
  private readonly Func<NfcScanOptions, IReadOnlyDictionary<string, string>, NfcScanOptions> _platform;
  /// <summary>Retains the selected discovery intent until Build snapshots it.</summary>
  private NfcDiscoveryMode _mode = NfcDiscoveryMode.Tag;
  /// <summary>Retains explicit any-of protocol names independently of platform radio polling.</summary>
  private string _protocols = "";
  /// <summary>Controls whether incompatible tags are reported during NDEF discovery.</summary>
  private bool _notifyIncompatible;
  /// <summary>Retains the application-owned instruction shown before a tag is detected.</summary>
  private string _promptScanning = "Hold one tag near your device.";
  /// <summary>Retains the application-owned status shown once a tag is connected.</summary>
  private string _promptConnected = "Connected. Keep the tag in place.";
  /// <summary>Retains the application-owned instruction shown when several tags are detected.</summary>
  private string _promptMultipleTags = "Remove all but one tag.";

  /// <summary>Creates a shared configuration form with optional platform-specific controls.</summary>
  /// <param name="inputs">The native option inputs, or null for a portable consumer.</param>
  /// <param name="platform">The platform policy builder, or null to retain shared options.</param>
  public ScanConfiguration(OperationInput[]? inputs = null,
    Func<NfcScanOptions, IReadOnlyDictionary<string, string>, NfcScanOptions>? platform = null) {
    Inputs = inputs ?? [];
    _platform = platform ?? ((options, _) => options);
  }

  /// <summary>Gets the three orthogonal discovery intents.</summary>
  public IReadOnlyList<NfcDiscoveryMode> Modes { get; } = Enum.GetValues<NfcDiscoveryMode>();
  /// <summary>Gets or sets the intent for the next start or explicit reconfiguration.</summary>
  public NfcDiscoveryMode Mode { get => _mode; set => SetProperty(ref _mode, value); }
  /// <summary>Gets or sets comma-separated exact protocol names; blank applies no narrowing.</summary>
  public string Protocols { get => _protocols; set => SetProperty(ref _protocols, value); }
  /// <summary>Gets or sets whether incompatible non-NDEF tags should be reported.</summary>
  public bool NotifyIncompatible { get => _notifyIncompatible; set => SetProperty(ref _notifyIncompatible, value); }
  /// <summary>Gets or sets the portable instruction shown before detection; blank supplies no text.</summary>
  public string PromptScanning { get => _promptScanning; set => SetProperty(ref _promptScanning, value); }
  /// <summary>Gets or sets the portable status shown after connection; blank supplies no text.</summary>
  public string PromptConnected { get => _promptConnected; set => SetProperty(ref _promptConnected, value); }
  /// <summary>Gets or sets the portable instruction for several detected tags; blank supplies no text.</summary>
  public string PromptMultipleTags { get => _promptMultipleTags; set => SetProperty(ref _promptMultipleTags, value); }
  /// <summary>Gets the platform's explicit options; these do not silently reconfigure an active reader.</summary>
  public OperationInput[] Inputs { get; }

  /// <summary>Validates shared input and snapshots both shared and native configuration transactionally.</summary>
  /// <returns>The exact requested immutable options; effective options are reported separately after acceptance.</returns>
  /// <exception cref="FormatException">An enum, filter, combination or duration is invalid.</exception>
  public NfcScanOptions Build() {
    if (!Enum.IsDefined(Mode)) throw new FormatException("Select a defined discovery mode.");
    var protocols = Protocols.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
      .Select(ParseEnum<NfcProtocol>).ToImmutableHashSet();
    if (Mode == NfcDiscoveryMode.Technology && protocols.IsEmpty)
      throw new FormatException("Technology mode requires at least one protocol criterion.");
    var options = new NfcScanOptions {
      Mode = Mode,
      Protocols = protocols,
      NonNdefPolicy = NotifyIncompatible ? NfcNonNdefPolicy.NotifyIncompatible : NfcNonNdefPolicy.Ignore
    };
    var prompt = new NfcScanPrompt(Text(PromptScanning), Text(PromptMultipleTags), Text(PromptConnected));
    var built = _platform(options, Inputs.ToDictionary(input => input.Name, input => input.Value));
    return built with { Prompt = prompt == new NfcScanPrompt() ? null : prompt };
  }

  /// <summary>Maps a blank prompt entry to an absent text rather than an invalid empty message.</summary>
  /// <param name="text">The captured entry.</param>
  /// <returns>The trimmed text, or null when blank.</returns>
  private static string? Text(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

  /// <summary>Parses an exact enum name without accepting undefined or numeric values.</summary>
  /// <typeparam name="T">The option enum.</typeparam>
  /// <param name="text">The explicit option name.</param>
  /// <returns>A defined enum value.</returns>
  /// <exception cref="FormatException">The name is invalid.</exception>
  public static T ParseEnum<T>(string text) where T : struct, Enum =>
    Enum.TryParse<T>(text, true, out var value) && Enum.IsDefined(value) && !int.TryParse(text, out _)
      ? value : throw new FormatException($"Enter one of: {string.Join(", ", Enum.GetNames<T>())}.");

  /// <summary>Parses an explicit yes/no option without dropping unknown values.</summary>
  /// <param name="text">The user-supplied boolean name.</param>
  /// <returns>The selected value.</returns>
  /// <exception cref="FormatException">The input is neither yes nor no.</exception>
  public static bool YesNo(string text) => text.Trim().ToLowerInvariant() switch {
    "yes" => true,
    "no" => false,
    _ => throw new FormatException("Enter yes or no.")
  };
}
