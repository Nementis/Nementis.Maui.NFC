using System.Collections.Immutable;

namespace Nementis.Maui.NFC;

/// <summary>Validates portable scan options and applies their shared discovery filters.</summary>
internal static class NfcScanPolicy {
  /// <summary>Rejects undefined enumeration values and technology scans without protocol criteria.</summary>
  /// <param name="options">The requested scan policy.</param>
  /// <exception cref="ArgumentNullException">The options are null.</exception>
  /// <exception cref="ArgumentException">The options contain invalid discovery criteria.</exception>
  internal static void Validate(NfcScanOptions options) {
    ArgumentNullException.ThrowIfNull(options);
    if (!Enum.IsDefined(options.Mode) || !Enum.IsDefined(options.NonNdefPolicy) || options.Protocols is null
        || options.Protocols.Any(protocol => !Enum.IsDefined(protocol))
        || (options.Mode == NfcDiscoveryMode.Technology && options.Protocols.IsEmpty)) {
      throw new ArgumentException("Scan options contain invalid discovery criteria.", nameof(options));
    }
  }

  /// <summary>Applies the any-of protocol criteria and the NDEF policy once, without hiding other discovered protocols.</summary>
  /// <param name="options">The session's requested scan policy.</param>
  /// <param name="snapshot">The discovered tag's data.</param>
  /// <param name="matched">The ordered requested protocols the tag exposes.</param>
  /// <returns>True when the discovery must be published.</returns>
  internal static bool TryMatch(NfcScanOptions options, NfcTagSnapshot snapshot, out ImmutableArray<NfcProtocol> matched) {
    matched = options.Protocols.Intersect(snapshot.Protocols).Order().ToImmutableArray();
    var protocolRejected = !options.Protocols.IsEmpty && matched.IsEmpty;
    var ndefRejected = options.Mode == NfcDiscoveryMode.Ndef && snapshot.NdefStatus.Support != NfcNdefSupport.Supported
      && options.NonNdefPolicy == NfcNonNdefPolicy.Ignore;
    return !protocolRejected && !ndefRejected;
  }
}
