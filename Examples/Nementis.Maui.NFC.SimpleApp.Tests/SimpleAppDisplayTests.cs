using Xunit;

namespace Nementis.Maui.NFC.SimpleApp.Tests;

/// <summary>Exercises the example's actual presentation code without requiring a MAUI host or NFC hardware.</summary>
public class SimpleAppDisplayTests {
  /// <summary>Shows text and URI records using the portable RTD codecs, preserving record order.</summary>
  [Fact]
  public void DisplaysTextAndUriRecords() {
    var data = new NfcNdefData(NfcDataProvenance.Cached, new([
      NfcNdefRtd.CreateTextRecord("Hello NFC", "en"),
      NfcNdefRtd.CreateUriRecord("https://www.example.com")
    ]));

    Assert.Equal("Record 1\nText (en): Hello NFC\n\nRecord 2\nURI: https://www.example.com",
      NfcDisplay.DescribeRecords(data));
  }

  /// <summary>Never assumes that arbitrary record type, identifier or payload bytes represent text.</summary>
  [Fact]
  public void DisplaysBinaryRecordAsHex() {
    var record = new NfcNdefRecord(NfcNdefTypeNameFormat.Mime, [0xFF], [0x01], [0x00, 0xFE]);
    var data = new NfcNdefData(NfcDataProvenance.Cached, new([record]));

    Assert.Equal("Record 1\nTNF: Mime\nType (hex): FF\nIdentifier (hex): 01\nPayload (hex): 00FE",
      NfcDisplay.DescribeRecords(data));
  }

  /// <summary>Surfaces invalid Text/URI input rather than displaying a successful empty value.</summary>
  [Theory]
  [InlineData(0x54, "Text")]
  [InlineData(0x55, "URI")]
  public void DisplaysMalformedRecordError(byte type, string name) {
    var record = new NfcNdefRecord(NfcNdefTypeNameFormat.WellKnown, [type], null, []);
    var data = new NfcNdefData(NfcDataProvenance.Cached, new([record]));

    Assert.Contains($"Invalid {name} record: InvalidData / {NfcReasonCodes.InvalidData}", NfcDisplay.DescribeRecords(data));
  }

  /// <summary>Distinguishes deliberately skipped inspection from the absence of an available message.</summary>
  [Theory]
  [InlineData(NfcDataProvenance.NotInspected, "NDEF was not inspected.")]
  [InlineData(NfcDataProvenance.NoData, "No NDEF message was supplied.")]
  [InlineData(NfcDataProvenance.Live, "No NDEF message was supplied.")]
  public void DisplaysMissingMessageWithProvenance(NfcDataProvenance provenance, string expected) {
    Assert.Equal(expected, NfcDisplay.DescribeRecords(new(provenance, null)));
  }

  /// <summary>An available message containing no records is distinct from a missing message.</summary>
  [Fact]
  public void DisplaysEmptyMessage() {
    Assert.Equal("The NDEF message has no records.",
      NfcDisplay.DescribeRecords(new(NfcDataProvenance.Cached, new([]))));
  }

  /// <summary>Shows support, limits and cached provenance independently from message availability.</summary>
  [Fact]
  public void DisplaysTagMetadataWithoutInferringCapabilitiesFromRecords() {
    var snapshot = new NfcTagSnapshot([0x04, 0xAB], ["android.nfc.tech.Ndef"], [NfcProtocol.Ndef],
      new(NfcNdefSupport.Supported, false, 144, false, NfcDataProvenance.Cached),
      new(NfcDataProvenance.NoData, null));

    Assert.Equal("UID: 04AB\nTechnologies: android.nfc.tech.Ndef\nProtocols: Ndef"
      + "\nNDEF support: Supported\nWritable: No\nCapacity: 144 bytes"
      + "\nStatus provenance: Cached\nData provenance: NoData", NfcDisplay.DescribeTag(snapshot));
  }

  /// <summary>Unknown identifier, capacity and writability remain explicitly unknown.</summary>
  [Fact]
  public void DisplaysUnknownMetadata() {
    var snapshot = new NfcTagSnapshot(null, [], [],
      new(NfcNdefSupport.NotInspected, null, null, null, NfcDataProvenance.NotInspected),
      new(NfcDataProvenance.NotInspected, null));

    var display = NfcDisplay.DescribeTag(snapshot);
    Assert.Contains("UID: Not supplied", display);
    Assert.Contains("NDEF support: NotInspected", display);
    Assert.Contains("Writable: Unknown", display);
    Assert.Contains("Capacity: Unknown bytes", display);
  }
}
