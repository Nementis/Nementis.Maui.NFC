namespace Nementis.Maui.NFC.AndroidExtensions;

/// <summary>Requests Android reader polling families, not guaranteed controller or tag support.</summary>
[Flags]
public enum AndroidNfcPollingTechnologies {
  /// <summary>No polling; invalid for a reader-mode scan.</summary>
  None = 0,
  /// <summary>Requests NFC-A polling.</summary>
  NfcA = 1,
  /// <summary>Requests NFC-B polling.</summary>
  NfcB = 2,
  /// <summary>Requests NFC-F polling.</summary>
  NfcF = 4,
  /// <summary>Requests NFC-V polling.</summary>
  NfcV = 8,
  /// <summary>Requests NFC Barcode polling where the device supports it.</summary>
  NfcBarcode = 16,
  /// <summary>Requests all public reader-mode polling families, subject to native hardware support.</summary>
  All = NfcA | NfcB | NfcF | NfcV | NfcBarcode
}

/// <summary>Defines immutable Android reader-mode configuration available from the Android target only.</summary>
public sealed record AndroidNfcReaderOptions {
  /// <summary>Gets requested polling families; defaults broadly to A/B/F/V and Barcode.</summary>
  public AndroidNfcPollingTechnologies PollingTechnologies { get; init; } = AndroidNfcPollingTechnologies.All;
  /// <summary>
  ///   Gets whether Android skips NDEF checking and may omit its Ndef technology.
  ///   Incompatible with NDEF mode or an explicit NDEF criterion; reported as NotInspected.
  /// </summary>
  public bool SkipNdefCheck { get; init; }
  /// <summary>Gets whether Android suppresses its platform discovery sounds; defaults to false.</summary>
  public bool NoPlatformSounds { get; init; }
  /// <summary>
  ///   Gets the nonnegative presence-check delay in milliseconds, or null to retain the OS default.
  ///   This schedules Android presence checking; it is not an RF command timeout or a removal event guarantee.
  /// </summary>
  public int? PresenceCheckDelayMilliseconds { get; init; }
}

/// <summary>
///   Extends portable discovery intent with explicit Android reader options.
///   Reader mode temporarily changes controller behavior, including card-emulation availability.
/// </summary>
public sealed record AndroidNfcScanOptions : NfcScanOptions {
  /// <summary>
  ///   Gets the mutually exclusive Android discovery transport. Defaults to reader mode.
  ///   Foreground dispatch routes NFC intents to the resumed activity through an explicit mutable pending intent.
  /// </summary>
  public NfcBackend Backend { get; init; } = NfcBackend.AndroidReaderMode;
  /// <summary>Gets the non-null immutable reader configuration; defaults to broad polling with NDEF checks.</summary>
  public AndroidNfcReaderOptions Reader { get; init; } = new();
  /// <summary>Gets the exact foreground-dispatch filters, used only when <see cref="Backend"/> selects dispatch.</summary>
  public AndroidNfcDispatchOptions Dispatch { get; init; } = new();
}
