namespace Nementis.Maui.NFC.Platforms.Android;

/// <summary>Maps established Android technology names without inferring protocols from identifiers or unknown names.</summary>
internal static class AndroidDiscoverySnapshot {
  /// <summary>Creates copied discovery metadata shared by native reader and future intent ingress.</summary>
  /// <param name="identifier">The optional native identifier; never interpreted as manufacturer information.</param>
  /// <param name="technologies">The native technology names, including unknown entries.</param>
  /// <param name="status">NDEF support established by inspection, independently of message record count.</param>
  /// <param name="data">The optional cached message and its explicit provenance.</param>
  /// <returns>An immutable snapshot with only established portable protocol families.</returns>
  internal static NfcTagSnapshot Create(byte[]? identifier, string[] technologies,
    NfcNdefStatus status, NfcNdefData data) {
    var protocols = new HashSet<NfcProtocol>();
    if (technologies.Contains("android.nfc.tech.IsoDep")) protocols.Add(NfcProtocol.Iso7816);
    if (technologies.Contains("android.nfc.tech.NfcV")) protocols.Add(NfcProtocol.Iso15693);
    if (technologies.Contains("android.nfc.tech.NfcF")) protocols.Add(NfcProtocol.FeliCa);
    if (technologies.Contains("android.nfc.tech.MifareClassic")
      || technologies.Contains("android.nfc.tech.MifareUltralight")) protocols.Add(NfcProtocol.Mifare);
    if (status.Support == NfcNdefSupport.Supported) protocols.Add(NfcProtocol.Ndef);
    return new(identifier, technologies, protocols, status, data);
  }
}
