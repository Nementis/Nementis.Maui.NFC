namespace Nementis.Maui.NFC.Tests;

/// <summary>Proves that the shared capability/view agreement check rejects providers that misdeclare their views.</summary>
public sealed class NfcConformanceSelfTests {
  /// <summary>The unmodified production tag satisfies the agreement check used by every provider suite.</summary>
  /// <returns>Completion of the positive control.</returns>
  [Fact]
  public async Task TruthfulProviderTagPasses() {
    await using var fixture = new AndroidReaderModeConformanceFixture();
    var tag = await fixture.DiscoverAsync(await fixture.StartAsync());
    NfcConformance.AssertViewsMatchCapabilities(new MisdeclaredTag(tag, snapshot => snapshot));
  }

  /// <summary>Hiding a view, or declaring an exposed view unimplemented or unavailable, fails the suite.</summary>
  /// <param name="misdeclaration">The misdeclaration applied to a real production tag.</param>
  /// <returns>Completion of the negative assertion.</returns>
  [Theory]
  [InlineData("hiddenReadyView")]
  [InlineData("exposedNotImplemented")]
  [InlineData("exposedUnknownSupport")]
  [InlineData("exposedUnavailable")]
  public async Task MisdeclaringProviderTagFails(string misdeclaration) {
    await using var fixture = new AndroidReaderModeConformanceFixture();
    var tag = await fixture.DiscoverAsync(await fixture.StartAsync());
    INfcTag misdeclared = misdeclaration switch {
      "hiddenReadyView" => new MisdeclaredTag(tag, snapshot => snapshot, typeof(INfcIso7816Tag)),
      "exposedNotImplemented" => new MisdeclaredTag(tag, snapshot => MisdeclaredTag.Rewrite(snapshot, NfcFeature.Iso7816,
        feature => feature with { Support = NfcImplementationSupport.NotImplemented })),
      "exposedUnknownSupport" => new MisdeclaredTag(tag, snapshot => MisdeclaredTag.Rewrite(snapshot, NfcFeature.NdefMakeReadOnly,
        feature => feature with { Support = NfcImplementationSupport.Unknown })),
      "exposedUnavailable" => new MisdeclaredTag(tag, snapshot => MisdeclaredTag.Rewrite(
        MisdeclaredTag.Rewrite(snapshot, NfcFeature.NdefRead, feature => feature with { Availability = NfcAvailability.TagUnsupported }),
        NfcFeature.NdefWrite, feature => feature with { Availability = NfcAvailability.TagUnsupported })),
      _ => throw new ArgumentOutOfRangeException(nameof(misdeclaration))
    };

    Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => NfcConformance.AssertViewsMatchCapabilities(misdeclared));
    NfcConformance.AssertViewsMatchCapabilities(tag);
  }
}
