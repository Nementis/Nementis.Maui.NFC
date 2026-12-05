using Nementis.Maui.NFC.AndroidExtensions;
using Nementis.Maui.NFC.ReferenceApp.Models;
using Nementis.Maui.NFC.ReferenceApp.Services;
using Xunit;

namespace Nementis.Maui.NFC.ReferenceApp.Tests;

/// <summary>Tests the production native option form against actual extension contracts, without a native reader.</summary>
public sealed class ScanConfigurationTests {
  /// <summary>Requests all documented polling families with NDEF checking rather than a single NFC-A default.</summary>
  [Fact]
  public void ReaderDefaultsRemainBroadAndInspectable() {
    var options = Assert.IsType<AndroidNfcScanOptions>(PlatformConfiguration.Create().Build());
    Assert.Equal(NfcBackend.AndroidReaderMode, options.Backend);
    Assert.Equal(AndroidNfcPollingTechnologies.All, options.Reader.PollingTechnologies);
    Assert.False(options.Reader.SkipNdefCheck);
    Assert.Equal(NfcDiscoveryMode.Tag, options.Mode);
  }

  /// <summary>Keeps MIME/URI alternatives and OR-of-AND technology groups structurally independent.</summary>
  [Fact]
  public void DispatchPreservesExactAlternativesAndGroups() {
    var form = PlatformConfiguration.Create();
    Set(form, "Backend", "AndroidForegroundDispatch");
    Set(form, "MIME filters", "text/plain;application/octet-stream");
    Set(form, "URI scheme", "https");
    Set(form, "URI host", "example.org");
    Set(form, "URI path", "/nfc");
    Set(form, "Technology groups", "android.nfc.tech.NfcA,android.nfc.tech.IsoDep;android.nfc.tech.NfcV");
    var options = Assert.IsType<AndroidNfcScanOptions>(form.Build());
    Assert.Equal(3, options.Dispatch.NdefFilters.Length);
    Assert.Null(options.Dispatch.NdefFilters[2].MimeType);
    Assert.Equal("https", options.Dispatch.NdefFilters[2].Scheme);
    Assert.Equal([2, 1], options.Dispatch.TechnologyGroups.Select(group => group.Length).ToArray());
  }

  /// <summary>Rejects contradictory skip-NDEF requests before native activation.</summary>
  [Fact]
  public void NdefModeCannotSkipNdefInspection() {
    var form = PlatformConfiguration.Create();
    form.Mode = NfcDiscoveryMode.Ndef;
    Set(form, "Skip NDEF", "yes");
    Assert.Throws<FormatException>(() => form.Build());
  }

  /// <summary>Does not silently ignore dispatch-only filters when reader mode is selected.</summary>
  [Fact]
  public void ReaderModeRejectsDispatchFilters() {
    var form = PlatformConfiguration.Create();
    Set(form, "MIME filters", "text/plain");
    Assert.Throws<FormatException>(() => form.Build());
  }

  /// <summary>Requires explicit criteria and rejects undefined/numeric protocol identifiers.</summary>
  /// <param name="protocols">The invalid technology-mode filter.</param>
  [Theory]
  [InlineData("")]
  [InlineData("999")]
  [InlineData("Unknown")]
  public void TechnologyModeRequiresExactProtocolNames(string protocols) =>
    Assert.Throws<FormatException>(() => new ScanConfiguration { Mode = NfcDiscoveryMode.Technology, Protocols = protocols }.Build());

  /// <summary>Configures prompt texts through the portable options on any platform, preserving the native policy type.</summary>
  [Fact]
  public void PromptIsConfiguredThroughPortableOptions() {
    var form = PlatformConfiguration.Create();
    form.PromptScanning = " Scan here ";
    form.PromptConnected = "";
    form.PromptMultipleTags = "One tag only";
    var options = Assert.IsType<AndroidNfcScanOptions>(form.Build());
    Assert.Equal(new NfcScanPrompt(Scanning: "Scan here", MultipleTags: "One tag only"), options.Prompt);
  }

  /// <summary>Supplies no prompt at all when every text is blank, leaving library defaults in effect.</summary>
  [Fact]
  public void BlankPromptTextsYieldNoPrompt() {
    var form = new ScanConfiguration { PromptScanning = " ", PromptConnected = "", PromptMultipleTags = "" };
    Assert.Null(form.Build().Prompt);
  }

  /// <summary>Sets one native option without accessing platform UI.</summary>
  /// <param name="form">The production option form.</param>
  /// <param name="name">The native option name.</param>
  /// <param name="value">The explicit requested value.</param>
  private static void Set(ScanConfiguration form, string name, string value) =>
    form.Inputs.Single(input => input.Name == name).Value = value;
}
