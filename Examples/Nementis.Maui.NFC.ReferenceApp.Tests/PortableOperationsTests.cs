using Nementis.Maui.NFC.ReferenceApp.Models;
using Nementis.Maui.NFC.ReferenceApp.Services;
using Xunit;

namespace Nementis.Maui.NFC.ReferenceApp.Tests;

/// <summary>Compile-tests independent portable consumers and asserts exact argument/result semantics without hardware claims.</summary>
public sealed class PortableOperationsTests {
  /// <summary>Requires distinct executable coverage of every portable command family and no prefilled command or credential.</summary>
  [Fact]
  public void CatalogCoversPortableContractWithoutHiddenInput() {
    var operations = PortableOperations.Create().ToArray();
    Assert.Equal(21, operations.Length);
    Assert.Equal(operations.Length, operations.Select(operation => operation.Id).Distinct().Count());
    Assert.All(operations.SelectMany(operation => operation.Inputs), input => Assert.Empty(input.Value));
    Assert.Contains(operations, operation => operation.Id == "ndef.message");
    Assert.Contains(operations, operation => operation.Id == "ndef.launch");
    Assert.Contains(operations, operation => operation.Id == "apdu.retained");
    Assert.Contains(operations, operation => operation.Id == "v.custom");
    Assert.Contains(operations, operation => operation.Id == "f.write");
    Assert.Contains(operations, operation => operation.Id == "ultralight.write");
  }

  /// <summary>Writes the exact binary/multi-record/TNF/type/identifier bytes and preserves explicit verification.</summary>
  /// <returns>Completion of the portable consumer write.</returns>
  [Fact]
  public async Task FullMessageConsumerPreservesEveryRecordField() {
    var original = new NfcNdefMessage([
      NfcNdefRtd.CreateTextRecord("Hello", "en"),
      new(NfcNdefTypeNameFormat.Mime, "application/octet-stream"u8.ToArray(), [0x12, 0x34], [0, 0xFF, 0x10])
    ]);
    using var prepared = Prepare("ndef.message", new() {
      ["Message hex"] = Convert.ToHexString(NfcNdefSerializer.Serialize(original)),
      ["Verify"] = "yes"
    });
    var tag = new ConsumerTag();
    var ndef = new ConsumerNdef();
    tag.Views.Add(typeof(INfcNdefTag), ndef);
    Assert.NotNull(prepared.Warning);
    await prepared.Execute(tag, (_, _) => { }, default);
    Assert.Equal(NfcNdefSerializer.Serialize(original), NfcNdefSerializer.Serialize(ndef.Written!));
    Assert.True(ndef.WriteOptions!.VerifyAfterWrite);
  }

  /// <summary>Distinguishes UTF-8/UTF-16 creation and tests the explicit no-verification branch.</summary>
  /// <param name="id">The selected text-encoding workflow.</param>
  /// <param name="encoding">The expected codec encoding.</param>
  /// <returns>Completion of the exact full-message write.</returns>
  [Theory]
  [InlineData("ndef.text", NfcNdefTextEncoding.Utf8)]
  [InlineData("ndef.utf16", NfcNdefTextEncoding.Utf16)]
  public async Task TextConsumerUsesSelectedEncoding(string id, NfcNdefTextEncoding encoding) {
    using var prepared = Prepare(id, new() { ["Text"] = "Hello", ["Language"] = "en", ["Verify"] = "no" });
    var tag = new ConsumerTag();
    var ndef = new ConsumerNdef();
    tag.Views.Add(typeof(INfcNdefTag), ndef);
    await prepared.Execute(tag, (_, _) => { }, default);
    var expected = new NfcNdefMessage([NfcNdefRtd.CreateTextRecord("Hello", "en", encoding)]);
    Assert.Equal(NfcNdefSerializer.Serialize(expected), NfcNdefSerializer.Serialize(ndef.Written!));
    Assert.False(ndef.WriteOptions!.VerifyAfterWrite);
  }

  /// <summary>Reports the exact committed live-read result rather than cache fallback or a second operation.</summary>
  /// <returns>Completion of one read consumer.</returns>
  [Fact]
  public async Task ReadPreservesOriginalOutcomeAndLiveNullMessage() {
    using var prepared = Prepare("ndef.read", []);
    var ndef = new ConsumerNdef();
    var tag = new ConsumerTag();
    tag.Views.Add(typeof(INfcNdefTag), ndef);
    NfcResult? received = null;
    string? details = null;
    await prepared.Execute(tag, (result, text) => { received = result; details = text; }, default);
    Assert.Same(ndef.ReadResult, received);
    Assert.Equal(1, ndef.Reads);
    Assert.Contains("Live", details);
    Assert.Contains("No NDEF message", details);
  }

  /// <summary>Does not fabricate success or use a different protocol when a view is unavailable.</summary>
  /// <returns>The expected explicit unsupported consumer exception.</returns>
  [Fact]
  public async Task UnsupportedViewDoesNotBecomeAnEmptyRead() {
    using var prepared = Prepare("ndef.read", []);
    await Assert.ThrowsAsync<NotSupportedException>(() =>
      prepared.Execute(new ConsumerTag(), (_, _) => Assert.Fail("No result should be fabricated."), default));
  }

  /// <summary>Shows raw identifiers/payloads even when a recognized record also has semantic decoding.</summary>
  [Fact]
  public void RecognizedRecordPresentationKeepsRawFields() {
    var text = NfcNdefRtd.CreateTextRecord("Hello", "en");
    var record = new NfcNdefRecord(text.TypeNameFormat, text.Type, [0x12, 0x34], text.Payload);
    var presentation = PortableOperations.DescribeNdef(new(NfcDataProvenance.Cached, new([record])));
    Assert.Contains("Hello", presentation);
    Assert.Contains("ID=1234", presentation);
    Assert.Contains("TNF=WellKnown", presentation);
    Assert.Contains("Cached", presentation);
  }

  /// <summary>Rejects malformed data before acquiring a scanner or showing a consent dialog.</summary>
  /// <param name="id">The command family to validate.</param>
  /// <param name="field">The invalid field to supply.</param>
  /// <param name="value">The malformed or out-of-range value.</param>
  [Theory]
  [InlineData("ndef.message", "Message hex", "D0")]
  [InlineData("v.read", "Address", "256")]
  [InlineData("v.read", "Address", "")]
  [InlineData("ultralight.write", "Address", "-1")]
  public void InvalidArgumentsFailBeforeExecution(string id, string field, string value) =>
    Assert.Throws<FormatException>(() => Prepare(id, new() { [field] = value }));

  /// <summary>Prepares one portable operation using fresh forms and captured values.</summary>
  /// <param name="id">The stable operation key.</param>
  /// <param name="values">The explicitly provided arguments.</param>
  /// <returns>The validated request.</returns>
  internal static PreparedOperation Prepare(string id, Dictionary<string, string> values) =>
    PortableOperations.Create().Single(operation => operation.Id == id).Prepare(values);
}
