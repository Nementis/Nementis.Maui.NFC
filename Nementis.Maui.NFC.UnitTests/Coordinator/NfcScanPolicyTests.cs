namespace Nementis.Maui.NFC.Tests.Coordinator;

public class NfcScanPolicyTests {
  [Fact]
  public void ValidateAcceptsDefaultsAndRejectsInvalidCriteria() {
    NfcScanPolicy.Validate(new());
    NfcScanPolicy.Validate(new() { Mode = NfcDiscoveryMode.Technology, Protocols = [NfcProtocol.Iso7816] });
    Assert.Throws<ArgumentNullException>(() => NfcScanPolicy.Validate(null!));
    Assert.Throws<ArgumentException>(() => NfcScanPolicy.Validate(new() { Mode = (NfcDiscoveryMode)99 }));
    Assert.Throws<ArgumentException>(() => NfcScanPolicy.Validate(new() { NonNdefPolicy = (NfcNonNdefPolicy)99 }));
    Assert.Throws<ArgumentException>(() => NfcScanPolicy.Validate(new() { Protocols = null! }));
    Assert.Throws<ArgumentException>(() => NfcScanPolicy.Validate(new() { Protocols = [(NfcProtocol)99] }));
    Assert.Throws<ArgumentException>(() => NfcScanPolicy.Validate(new() { Mode = NfcDiscoveryMode.Technology }));
  }

  [Fact]
  public void TryMatchReturnsOrderedAnyOfMatchesAndRejectsTagsWithoutAny() {
    var options = new NfcScanOptions {
      Mode = NfcDiscoveryMode.Technology,
      Protocols = [NfcProtocol.Mifare, NfcProtocol.Iso7816, NfcProtocol.FeliCa]
    };
    var tag = CoordinatorComponents.Tag(NfcNdefSupport.Unsupported,
      NfcProtocol.Mifare, NfcProtocol.Iso7816, NfcProtocol.Iso15693);

    Assert.True(NfcScanPolicy.TryMatch(options, tag, out var matched));
    Assert.Equal([NfcProtocol.Iso7816, NfcProtocol.Mifare], matched.ToArray());
    Assert.False(NfcScanPolicy.TryMatch(options,
      CoordinatorComponents.Tag(NfcNdefSupport.Supported, NfcProtocol.Ndef), out matched));
    Assert.Empty(matched);
  }

  [Fact]
  public void TryMatchAppliesNonNdefPolicyOnlyToNdefScans() {
    var incompatible = CoordinatorComponents.Tag(NfcNdefSupport.Unsupported, NfcProtocol.Iso7816);

    Assert.False(NfcScanPolicy.TryMatch(new(), incompatible, out _));
    Assert.True(NfcScanPolicy.TryMatch(new() { NonNdefPolicy = NfcNonNdefPolicy.NotifyIncompatible }, incompatible, out _));
    Assert.True(NfcScanPolicy.TryMatch(new(), CoordinatorComponents.Tag(NfcNdefSupport.Supported), out var matched));
    Assert.Empty(matched);
    Assert.True(NfcScanPolicy.TryMatch(new() { Mode = NfcDiscoveryMode.Technology, Protocols = [NfcProtocol.Iso7816] },
      incompatible, out _));
  }
}
