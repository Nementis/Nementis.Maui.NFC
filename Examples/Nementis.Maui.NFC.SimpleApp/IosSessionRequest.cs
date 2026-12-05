namespace Nementis.Maui.NFC.SimpleApp;

/// <summary>Identifies an explicit operation selected before presenting the iOS system sheet.</summary>
internal enum IosSampleOperation {
  /// <summary>Reads current NDEF data.</summary>
  ReadNdef,
  /// <summary>Queries native NDEF support, writability and capacity.</summary>
  QueryStatus,
  /// <summary>Replaces the entire NDEF message and verifies it once.</summary>
  WriteNdef,
  /// <summary>Sends one user-supplied structured APDU under a retained connection.</summary>
  SendApdu,
  /// <summary>Permanently converts a writable NDEF tag to read-only after explicit confirmation.</summary>
  MakeReadOnly
}

/// <summary>Captures input and consent-sensitive data before the native sheet prevents access to app controls.</summary>
/// <param name="Operation">The explicitly selected operation.</param>
/// <param name="Message">The complete replacement message, present only for a write.</param>
/// <param name="Command">The semantic APDU, present only for an APDU operation.</param>
internal sealed record IosSessionRequest(IosSampleOperation Operation, NfcNdefMessage? Message, NfcApduCommand? Command) {
  /// <summary>Gets whether starting this request requires an explicit mutation-risk confirmation.</summary>
  internal bool RequiresConsent =>
    Operation is IosSampleOperation.WriteNdef or IosSampleOperation.SendApdu or IosSampleOperation.MakeReadOnly;
  /// <summary>Gets the appropriate portable discovery intent for this preselected workflow.</summary>
  internal NfcDiscoveryMode Mode => Operation == IosSampleOperation.SendApdu ? NfcDiscoveryMode.Technology : NfcDiscoveryMode.Ndef;

  /// <summary>Validates and freezes all user input before native acquisition or presentation.</summary>
  /// <param name="operation">The selected operation; invalid values are rejected.</param>
  /// <param name="text">User-entered replacement text; writes require an explicit nonempty value.</param>
  /// <param name="header">The four-byte hexadecimal APDU header.</param>
  /// <param name="data">Optional APDU data, without encoded length fields.</param>
  /// <param name="expectedLength">Optional semantic decimal Le.</param>
  /// <returns>The immutable preselected operation; no NFC work or consent is performed here.</returns>
  /// <exception cref="ArgumentOutOfRangeException">The operation is undefined.</exception>
  /// <exception cref="FormatException">The write text or APDU input is invalid.</exception>
  internal static IosSessionRequest Prepare(IosSampleOperation operation, string? text,
    string? header, string? data, string? expectedLength) {
    if (!Enum.IsDefined(operation)) throw new ArgumentOutOfRangeException(nameof(operation));
    if (operation == IosSampleOperation.WriteNdef && string.IsNullOrEmpty(text))
      throw new FormatException("Enter replacement text before starting the scan.");
    return new(operation,
      operation == IosSampleOperation.WriteNdef ? new([NfcNdefRtd.CreateTextRecord(text!, "en")]) : null,
      operation == IosSampleOperation.SendApdu ? ProtocolDisplay.ParseApdu(header, data, expectedLength) : null);
  }
}
