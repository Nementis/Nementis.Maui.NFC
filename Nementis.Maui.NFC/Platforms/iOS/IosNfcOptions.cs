using System.Collections.Immutable;

namespace Nementis.Maui.NFC.IosExtensions;

/// <summary>Identifies Core NFC tag-session polling families, not Android technologies or command permissions.</summary>
[Flags]
public enum IosNfcPollingOptions {
  /// <summary>Polls ISO 14443 tags, including configured ISO 7816 applications and supported MIFARE families.</summary>
  Iso14443 = 1,
  /// <summary>Polls ISO 15693 vicinity tags.</summary>
  Iso15693 = 2,
  /// <summary>Polls FeliCa tags; the host must configure permitted system codes.</summary>
  Iso18092 = 4
}

/// <summary>Declares host reader formats for diagnostics, without claiming to inspect the signed provisioning profile.</summary>
/// <remarks>
/// Add TAG to com.apple.developer.nfc.readersession.formats in the signed entitlements for both reader kinds.
/// The legacy NDEF entitlement value is not supported by current signing requirements.
/// Core NFC remains authoritative about authorization. Usage text, AIDs and system codes are read from Info.plist.
/// A host that only receives background launch entries (<see cref="NfcIntegrationOptions.LaunchEntry"/>) and opens no
/// reader session needs neither the reader entitlement nor this declaration.
/// </remarks>
public sealed class IosNfcIntegrationOptions : NfcIntegrationOptions {
  /// <summary>Gets the host-declared entitlement formats; declare only TAG, including for NDEF sessions.</summary>
  public ImmutableHashSet<string> ReaderSessionFormats { get; init; } = ImmutableHashSet<string>.Empty;
}

/// <summary>Configures one explicitly user-initiated Core NFC system sheet.</summary>
/// <remarks>
/// NDEF intent uses an NFCNDEFReaderSession unless Backend explicitly selects a tag session.
/// A connected tag remains selected for sequential operations. Reconfiguration requires stop and a new user action.
/// Multiple tags are never resolved by choosing the first entry; the user must remove extras before polling restarts.
/// </remarks>
public sealed record IosNfcScanOptions : NfcScanOptions {
  /// <summary>Gets the optional exact iOS backend; null chooses NDEF for NDEF intent and Tag otherwise.</summary>
  public NfcBackend? Backend { get; init; }
  /// <summary>Gets the exact tag-session polling families; NDEF sessions use native NDEF polling instead.</summary>
  public IosNfcPollingOptions Polling { get; init; } = IosNfcPollingOptions.Iso14443 | IosNfcPollingOptions.Iso15693;
  /// <summary>Gets an optional per-command deadline; expiry invalidates the entire native session.</summary>
  public TimeSpan? OperationTimeout { get; init; }
}
