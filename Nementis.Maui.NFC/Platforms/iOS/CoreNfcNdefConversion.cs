using CoreNFC;

namespace Nementis.Maui.NFC.Platforms.iOS;

/// <summary>
///   The single Core NFC to portable NDEF conversion, shared by live reads (<c>CoreNfcTag.ReadAsync</c>) and background
///   tag reading activities (<c>ndefMessagePayload</c>), so both deliver identical records.
/// </summary>
internal static class CoreNfcNdefConversion {
  /// <summary>Copies a native message into portable records without retaining native data.</summary>
  /// <param name="message">The native message, or null.</param>
  /// <returns>The portable message, or null when no message was given.</returns>
  internal static NfcNdefMessage? ToPortable(NFCNdefMessage? message) =>
    message is null ? null : new(message.Records.Select(ToPortable));

  /// <summary>Copies one native record, preserving its TNF, type, identifier and payload bytes.</summary>
  /// <param name="record">The native record.</param>
  /// <returns>The portable record.</returns>
  internal static NfcNdefRecord ToPortable(NFCNdefPayload record) => new(
    (NfcNdefTypeNameFormat)record.TypeNameFormat, record.Type.ToArray(),
    record.Identifier.ToArray(), record.Payload.ToArray());
}
