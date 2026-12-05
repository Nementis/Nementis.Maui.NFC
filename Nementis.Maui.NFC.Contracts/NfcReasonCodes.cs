namespace Nementis.Maui.NFC;

/// <summary>Provides portable, cross-platform diagnostic reason codes.</summary>
public static class NfcReasonCodes {
  /// <summary>The required NFC hardware is unavailable.</summary>
  public const string HardwareMissing = "portable.hardware.missing";
  /// <summary>The NFC radio or required reader option is disabled.</summary>
  public const string RadioDisabled = "portable.radio.disabled";
  /// <summary>Host configuration or permissions are missing.</summary>
  public const string ConfigurationMissing = "portable.configuration.missing";
  /// <summary>An active scan session is required.</summary>
  public const string SessionRequired = "portable.session.required";
  /// <summary>An active tag is required.</summary>
  public const string TagRequired = "portable.tag.required";
  /// <summary>A competing operation owns the required resource.</summary>
  public const string Busy = "portable.busy";
  /// <summary>The feature is not implemented.</summary>
  public const string FeatureNotImplemented = "portable.feature.notImplemented";
  /// <summary>The platform does not expose the required capability.</summary>
  public const string UnsupportedByPlatform = "portable.platform.unsupported";
  /// <summary>The tag does not expose the required protocol or technology.</summary>
  public const string ProtocolAbsentOnTag = "portable.protocol.absentOnTag";
  /// <summary>The requested NDEF mutation cannot be performed because the tag is read-only.</summary>
  public const string NdefReadOnly = "portable.ndef.readOnly";

  /// <summary>A cancellation committed as the final outcome.</summary>
  public const string Cancelled = "portable.operation.cancelled";
  /// <summary>A timeout committed as the final outcome.</summary>
  public const string Timeout = "portable.operation.timeout";
  /// <summary>Malformed or unsupported data was supplied or received.</summary>
  public const string InvalidData = "portable.operation.invalidData";
  /// <summary>A native input/output failure occurred.</summary>
  public const string IoFailure = "portable.operation.ioFailure";
  /// <summary>A mutation exceeded a known capacity limit.</summary>
  public const string CapacityExceeded = "portable.operation.capacityExceeded";
  /// <summary>Authentication failed.</summary>
  public const string AuthenticationFailed = "portable.operation.authenticationFailed";
  /// <summary>Native cleanup or resource release failed.</summary>
  public const string ResourceFailure = "portable.operation.resourceFailure";
  /// <summary>
  ///   A requested read-back after a completed write could not observe the tag's content, so the write is neither
  ///   confirmed nor disproved.
  /// </summary>
  public const string VerificationUnavailable = "portable.verification.unavailable";
  /// <summary>A generic portable fallback used when no stronger portable category applies.</summary>
  public const string Generic = "portable.generic";

  /// <summary>
  ///   The ordered rules that map reason codes without an exact mapping by their tokens. The first matching rule wins;
  ///   tokens are compared case-insensitively.
  /// </summary>
  private static readonly (Func<string, bool> Matches, string PortableReasonCode)[] TokenRules = [
    (code => ContainsAny(code, "hardware.missing", "readingUnavailable"), HardwareMissing),
    (code => ContainsAny(code, "radioDisabled", "option.disabled") || code.EndsWith(".disabled", StringComparison.Ordinal),
      RadioDisabled),
    (code => ContainsAny(code, "permission", "configuration", "entitlement", "notEnabled", "invalidParameters",
      "route.invalid", "scheme.unsupported"), ConfigurationMissing),
    (code => ContainsAny(code, "notImplemented"), FeatureNotImplemented),
    (code => ContainsAny(code, "unsupportedByPlatform") || code == "platform.unsupported", UnsupportedByPlatform),
    (code => ContainsAny(code, "readOnly"), NdefReadOnly),
    (code => ContainsAny(code, "protocol.absent", "technology.unavailable", "technology.unsupported"), ProtocolAbsentOnTag),
    (code => ContainsAny(code, "busy", "systemBusy"), Busy),
    (code => ContainsAny(code, "session.ended", "notActive", "suspended"), SessionRequired),
    (code => ContainsAny(code, "tagRequired", "tag.missing", "tag.lost", "tagLost", "tagNotConnected",
      "tag.activation.ended", "tag.operation.ended", "tag.lifetime.ended"), TagRequired),
    (code => ContainsAny(code, "cancelled"), Cancelled),
    (code => ContainsAny(code, "timeout", "deadline"), Timeout),
    (code => ContainsAny(code, "capacity"), CapacityExceeded),
    (code => ContainsAny(code, "invalid", "missing"), InvalidData),
    (code => ContainsAny(code, "authentication"), AuthenticationFailed),
    (code => ContainsAny(code, "cleanup", "close.failed", "release.failed"), ResourceFailure),
    (code => ContainsAny(code, ".io", "native.failure"), IoFailure)
  ];

  /// <summary>
  ///   Resolves the portable code for an operation error while preserving the original platform-specific reason code.
  /// </summary>
  /// <param name="code">The portable error category.</param>
  /// <param name="reasonCode">The platform-specific reason code.</param>
  /// <returns>The mapped portable reason code.</returns>
  public static string FromError(NfcErrorCode code, string reasonCode) {
    if (TryGetPortableReasonCode(reasonCode, out var mapped) && mapped != Generic) return mapped;
    return code switch {
      NfcErrorCode.NotAvailable => HardwareMissing,
      NfcErrorCode.Configuration => ConfigurationMissing,
      NfcErrorCode.Unsupported => UnsupportedByPlatform,
      NfcErrorCode.Busy => Busy,
      NfcErrorCode.InvalidTag or NfcErrorCode.SessionEnded or NfcErrorCode.TagLost => TagRequired,
      NfcErrorCode.AuthenticationFailed => AuthenticationFailed,
      NfcErrorCode.InvalidData => InvalidData,
      NfcErrorCode.CapacityExceeded => CapacityExceeded,
      NfcErrorCode.ReadOnly => NdefReadOnly,
      NfcErrorCode.IoFailure => IoFailure,
      NfcErrorCode.Timeout => Timeout,
      NfcErrorCode.Cancelled => Cancelled,
      NfcErrorCode.ResourceFailure => ResourceFailure,
      _ => Generic
    };
  }

  /// <summary>
  ///   Resolves the portable code for a capability reason while preserving the original platform-specific reason code.
  /// </summary>
  /// <param name="feature">The reported feature.</param>
  /// <param name="support">The implementation support classification.</param>
  /// <param name="availability">The current availability classification.</param>
  /// <param name="reasonCode">The platform-specific reason code.</param>
  /// <returns>The mapped portable reason code.</returns>
  public static string FromCapability(NfcFeature feature, NfcImplementationSupport support,
    NfcAvailability availability, string reasonCode) {
    if (support == NfcImplementationSupport.NotImplemented) return FeatureNotImplemented;
    if (support == NfcImplementationSupport.UnsupportedByPlatform) return UnsupportedByPlatform;
    return availability switch {
      NfcAvailability.HardwareMissing => HardwareMissing,
      NfcAvailability.Disabled => RadioDisabled,
      NfcAvailability.ConfigurationMissing => ConfigurationMissing,
      NfcAvailability.SessionRequired => SessionRequired,
      NfcAvailability.Busy => Busy,
      NfcAvailability.TagRequired or NfcAvailability.TagInvalidated => TagRequired,
      NfcAvailability.TagUnsupported when feature == NfcFeature.NdefWrite && Contains(reasonCode, "readOnly")
        => NdefReadOnly,
      NfcAvailability.TagUnsupported => ProtocolAbsentOnTag,
      _ => TryGetPortableReasonCode(reasonCode, out var mapped) ? mapped : Generic
    };
  }

  /// <summary>Attempts to map a reason code to a portable reason code.</summary>
  /// <param name="reasonCode">The platform-specific reason code.</param>
  /// <param name="portableReasonCode">The mapped portable reason code.</param>
  /// <returns>True when the input reason code is non-empty and a portable code was produced.</returns>
  public static bool TryGetPortableReasonCode(string reasonCode, out string portableReasonCode) {
    if (string.IsNullOrWhiteSpace(reasonCode)) {
      portableReasonCode = Generic;
      return false;
    }
    if (TryGetExactPortableReasonCode(reasonCode, out portableReasonCode)) return true;
    portableReasonCode = TokenRules.FirstOrDefault(rule => rule.Matches(reasonCode)).PortableReasonCode ?? Generic;
    return true;
  }

  private static bool TryGetExactPortableReasonCode(string reasonCode, out string portableReasonCode) {
    portableReasonCode = reasonCode switch {
      "adapter.hardware.missing" or "ios.coreNfc.readingUnavailable" => HardwareMissing,
      "adapter.disabled" or "ios.native.radioDisabled" or "android.reader.option.disabled" => RadioDisabled,
      "provider.notImplemented" or "launch.notImplemented" => FeatureNotImplemented,
      "platform.unsupported" => UnsupportedByPlatform,
      "ndef.write.readOnly" or "ios.ndef.readOnly" => NdefReadOnly,
      "operation.cancelled" => Cancelled,
      "protocol.technology.absent" => ProtocolAbsentOnTag,
      "ndef.verify.unavailable" => VerificationUnavailable,
      "android.tag.outOfDate" => TagRequired,
      "android.ndef.read.nullAmbiguous" => Generic,
      "ios.ndef.capacity.terminatorReserved" => Generic,
      // Launch-entry reason codes: configuration findings, the platform gap, and behavioral limitations.
      "launch.notEnabled" or "ios.launch.scheme.unsupported" or "ios.launch.associatedDomains.missing"
        or "android.launch.manifest.filterMissing" => ConfigurationMissing,
      "ios.launch.routing.techTag.unsupportedByPlatform" => UnsupportedByPlatform,
      "launch.entry.notBackgroundScanning" or "launch.entry.untrusted" or "launch.scheme.insecure"
        or "launch.filter.rejected" or "ios.launch.userConfirmationRequired" or "ios.launch.firstUriRecordOnly"
        or "ios.launch.noTagIdentity" or "ios.launch.unavailableDuringSession" or "ios.launch.deviceDependent"
        or "ios.launch.continuation.requiresRetap" or "android.launch.tagIntent.restricted" => Generic,
      _ => string.Empty
    };
    return portableReasonCode.Length > 0;
  }

  private static bool Contains(string value, string token) =>
    value.Contains(token, StringComparison.OrdinalIgnoreCase);

  /// <summary>Gets whether a reason code contains any of the tokens, ignoring case.</summary>
  /// <param name="value">The reason code.</param>
  /// <param name="tokens">The tokens to find.</param>
  /// <returns>True when at least one token occurs in the reason code.</returns>
  private static bool ContainsAny(string value, params ReadOnlySpan<string> tokens) {
    foreach (var token in tokens) {
      if (Contains(value, token)) return true;
    }
    return false;
  }
}
