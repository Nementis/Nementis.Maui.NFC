using System.Collections.Immutable;
using Nementis.Maui.NFC.ReferenceApp.Models;
#if ANDROID
using Nementis.Maui.NFC.AndroidExtensions;
#elif IOS
using Nementis.Maui.NFC.IosExtensions;
#endif

namespace Nementis.Maui.NFC.ReferenceApp.Services;

/// <summary>Builds native discovery policies without leaking platform types into the workbench view model.</summary>
public static class PlatformConfiguration {
  /// <summary>Creates explicit reader/dispatch or Core NFC presentation controls for the current target.</summary>
  /// <returns>A configuration form with broad, NDEF-inspecting defaults and no invented protocol credentials.</returns>
  public static ScanConfiguration Create() {
#if ANDROID
    return new([
      Input("Backend", "AndroidReaderMode or AndroidForegroundDispatch", "AndroidReaderMode"),
      Input("Polling", "Comma-separated NfcA,NfcB,NfcF,NfcV,NfcBarcode", "NfcA,NfcB,NfcF,NfcV,NfcBarcode"),
      Input("Skip NDEF", "yes/no; incompatible with NDEF-required mode/filter", "no"),
      Input("Suppress sounds", "yes/no; reader-mode only", "no"),
      Input("Presence delay", "Optional nonnegative decimal milliseconds, not a command timeout"),
      Input("MIME filters", "Optional semicolon-separated MIME alternatives, e.g. text/plain;application/octet-stream"),
      Input("URI scheme", "Optional lowercase URI scheme; independent alternative to MIME filters"),
      Input("URI host", "Optional host for the URI scheme"),
      Input("URI port", "Optional decimal port 0-65535; requires host"),
      Input("URI path", "Optional literal path beginning with /; requires host"),
      Input("Technology groups", "Optional OR-of-AND: comma-separated names per group, semicolon between groups")
    ], BuildAndroid);
#elif IOS
    return new([
      Input("Backend", "IosNdefSession or IosTagSession", "IosTagSession"),
      Input("Polling", "Comma-separated Iso14443,Iso15693,Iso18092; FeliCa needs host system codes", "Iso14443,Iso15693"),
      Input("Operation timeout", "Optional positive decimal milliseconds; timeout invalidates the whole native session")
    ], BuildIos);
#else
    return new();
#endif
  }

  /// <summary>Creates a configuration input with a documented safe default where appropriate.</summary>
  /// <param name="name">The native option name.</param>
  /// <param name="hint">Its exact format and restriction.</param>
  /// <param name="value">The explicit initial option, never a command or credential.</param>
  /// <returns>The editable option.</returns>
  private static OperationInput Input(string name, string hint, string value = "") => new(name, hint) { Value = value };

#if ANDROID
  /// <summary>Builds exact Android reader or foreground-dispatch policy, retaining independent URI/MIME alternatives.</summary>
  /// <param name="shared">The already validated portable intent and any-of protocol criteria.</param>
  /// <param name="values">The captured native options.</param>
  /// <returns>A reader/dispatch request; native acceptance and effective options remain library responsibilities.</returns>
  /// <exception cref="FormatException">An option is malformed or contradicts the selected backend/intent.</exception>
  private static NfcScanOptions BuildAndroid(NfcScanOptions shared, IReadOnlyDictionary<string, string> values) {
    var backend = ScanConfiguration.ParseEnum<NfcBackend>(values["Backend"]);
    if (backend is not (NfcBackend.AndroidReaderMode or NfcBackend.AndroidForegroundDispatch))
      throw new FormatException("Select an Android backend.");
    var polling = values["Polling"].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
      .Select(ScanConfiguration.ParseEnum<AndroidNfcPollingTechnologies>)
      .Aggregate(AndroidNfcPollingTechnologies.None, (all, next) => all | next);
    var skip = ScanConfiguration.YesNo(values["Skip NDEF"]);
    if (skip && (shared.Mode == NfcDiscoveryMode.Ndef || shared.Protocols.Contains(NfcProtocol.Ndef)))
      throw new FormatException("Skipping NDEF contradicts an NDEF-required policy.");
    var filters = values["MIME filters"].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
      .Select(mime => new AndroidNfcNdefFilter { MimeType = mime }).ToList();
    var scheme = Optional(values["URI scheme"]);
    var host = Optional(values["URI host"]);
    var path = Optional(values["URI path"]);
    var port = Optional(values["URI port"]) is { } portText ? ProtocolDisplay.ParseNumber(portText, 65535) : (int?)null;
    if (scheme is not null || host is not null || path is not null || port is not null)
      filters.Add(new() { Scheme = scheme, Host = host, Port = port, Path = path });
    var groups = values["Technology groups"].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
      .Select(group => group.Split(',', StringSplitOptions.TrimEntries).ToImmutableArray()).ToImmutableArray();
    var sounds = ScanConfiguration.YesNo(values["Suppress sounds"]);
    var delay = Optional(values["Presence delay"]) is { } delayText ? ProtocolDisplay.ParseNumber(delayText, int.MaxValue) : (int?)null;
    if (backend == NfcBackend.AndroidForegroundDispatch && (skip || sounds || delay is not null))
      throw new FormatException("Reader-only skip/sound/presence settings cannot be applied to foreground dispatch.");
    if (backend == NfcBackend.AndroidReaderMode && (filters.Count > 0 || !groups.IsEmpty))
      throw new FormatException("Dispatch filters require the foreground-dispatch backend.");
    if (polling == AndroidNfcPollingTechnologies.None) throw new FormatException("Request at least one polling family.");
    return new AndroidNfcScanOptions {
      Mode = shared.Mode,
      NonNdefPolicy = shared.NonNdefPolicy,
      Protocols = shared.Protocols,
      Backend = backend,
      Reader = new() {
        PollingTechnologies = polling,
        SkipNdefCheck = skip,
        NoPlatformSounds = sounds,
        PresenceCheckDelayMilliseconds = delay
      },
      Dispatch = new() { NdefFilters = filters.ToImmutableArray(), TechnologyGroups = groups }
    };
  }

  /// <summary>Retains optional native filter components as absent rather than empty strings.</summary>
  /// <param name="text">The captured component.</param>
  /// <returns>Trimmed text or null for absence.</returns>
  private static string? Optional(string text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
#elif IOS
  /// <summary>Builds explicit Core NFC backend, polling and per-command timeout; prompt texts are portable.</summary>
  /// <param name="shared">The portable intent/filter policy.</param>
  /// <param name="values">The captured presentation options.</param>
  /// <returns>The exact Core NFC request; it does not certify entitlements or provisioning.</returns>
  /// <exception cref="FormatException">A backend, polling family or timeout is invalid.</exception>
  private static NfcScanOptions BuildIos(NfcScanOptions shared, IReadOnlyDictionary<string, string> values) {
    var backend = ScanConfiguration.ParseEnum<NfcBackend>(values["Backend"]);
    if (backend is not (NfcBackend.IosNdefSession or NfcBackend.IosTagSession))
      throw new FormatException("Select an iOS backend.");
    var polling = values["Polling"].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
      .Select(ScanConfiguration.ParseEnum<IosNfcPollingOptions>).Aggregate((IosNfcPollingOptions)0, (all, next) => all | next);
    if (polling == 0) throw new FormatException("Select at least one Core NFC polling family.");
    var timeout = string.IsNullOrWhiteSpace(values["Operation timeout"]) ? (TimeSpan?)null
      : TimeSpan.FromMilliseconds(ProtocolDisplay.ParseNumber(values["Operation timeout"], int.MaxValue));
    if (timeout <= TimeSpan.Zero) throw new FormatException("Operation timeout must be positive or blank.");
    return new IosNfcScanOptions {
      Mode = shared.Mode, NonNdefPolicy = shared.NonNdefPolicy, Protocols = shared.Protocols,
      Backend = backend, Polling = polling, OperationTimeout = timeout
    };
  }
#endif
}
