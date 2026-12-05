using System.Text.RegularExpressions;

namespace Nementis.Maui.NFC.Tests;

/// <summary>Verifies portable diagnostic code mapping for capability and error reports.</summary>
public sealed partial class PortableReasonCodeTests {
  /// <summary>Matches a quoted dotted reason-code literal and captures it.</summary>
  [GeneratedRegex("\"([a-z][a-z0-9]*(?:\\.[a-z0-9-]+)+)\"")]
  private static partial Regex ReasonLiteralPattern();

  /// <summary>Exposes portable codes on both capability and error contracts without changing platform detail codes.</summary>
  [Fact]
  public void ContractsExposePortableReasonCodes() {
    var catalog = new[] {
      NfcReasonCodes.HardwareMissing,
      NfcReasonCodes.RadioDisabled,
      NfcReasonCodes.ConfigurationMissing,
      NfcReasonCodes.SessionRequired,
      NfcReasonCodes.TagRequired,
      NfcReasonCodes.Busy,
      NfcReasonCodes.FeatureNotImplemented,
      NfcReasonCodes.UnsupportedByPlatform,
      NfcReasonCodes.ProtocolAbsentOnTag,
      NfcReasonCodes.NdefReadOnly,
      NfcReasonCodes.VerificationUnavailable,
      NfcReasonCodes.Generic
    };
    Assert.All(catalog, code => Assert.False(string.IsNullOrWhiteSpace(code)));
    Assert.Equal(catalog.Length, catalog.Distinct(StringComparer.Ordinal).Count());

    var capability = new NfcFeatureCapability(
      NfcFeature.Discovery, NfcImplementationSupport.Native, NfcAvailability.Disabled, "adapter.disabled");
    Assert.Equal("adapter.disabled", capability.ReasonCode);
    Assert.Equal(NfcReasonCodes.RadioDisabled, capability.PortableReasonCode);

    var error = new NfcError(NfcErrorCode.Configuration, "android.permission.nfc.missing");
    Assert.Equal("android.permission.nfc.missing", error.ReasonCode);
    Assert.Equal(NfcReasonCodes.ConfigurationMissing, error.PortableReasonCode);
  }

  /// <summary>Maps the physical-device finding reasons to their intended portable categories rather than token heuristics.</summary>
  /// <param name="code">The portable error category reported with the reason.</param>
  /// <param name="reason">The detailed reason code.</param>
  /// <param name="portable">The expected portable reason code.</param>
  [Theory]
  [InlineData(NfcErrorCode.IoFailure, "ndef.verify.unavailable", NfcReasonCodes.VerificationUnavailable)]
  [InlineData(NfcErrorCode.TagLost, "android.tag.outOfDate", NfcReasonCodes.TagRequired)]
  [InlineData(NfcErrorCode.Configuration, "android.permission.nfc.denied", NfcReasonCodes.ConfigurationMissing)]
  public void DeviceFindingReasonsMapToPortableCodes(NfcErrorCode code, string reason, string portable) =>
    Assert.Equal(portable, new NfcError(code, reason).PortableReasonCode);

  /// <summary>Keeps limitation diagnostics out of failure categories such as capacity exceeded.</summary>
  /// <param name="reason">A limitation diagnostic code, not an operation failure.</param>
  [Theory]
  [InlineData("ios.ndef.capacity.terminatorReserved")]
  [InlineData("android.ndef.read.nullAmbiguous")]
  public void LimitationDiagnosticsMapToGeneric(string reason) {
    Assert.True(NfcReasonCodes.TryGetPortableReasonCode(reason, out var portable));
    Assert.Equal(NfcReasonCodes.Generic, portable);
  }

  /// <summary>Fails when reason literals emitted by provider/integration code are left without a portable mapping.</summary>
  [Fact]
  public void ProviderReasonLiteralsHavePortableMappings() {
    var unmapped = ReadProviderReasonLiterals()
      .Where(reason => !NfcReasonCodes.TryGetPortableReasonCode(reason, out var portable)
        || string.IsNullOrWhiteSpace(portable))
      .OrderBy(reason => reason, StringComparer.Ordinal)
      .ToArray();

    Assert.True(unmapped.Length == 0,
      "Unmapped provider reason codes: " + string.Join(", ", unmapped));
  }

  private static HashSet<string> ReadProviderReasonLiterals() {
    var root = FindRepositoryRoot();
    var projectPath = Path.Combine(root, "Nementis.Maui.NFC");
    var literals = new HashSet<string>(StringComparer.Ordinal);

    foreach (var file in Directory.EnumerateFiles(projectPath, "*.cs", SearchOption.AllDirectories)) {
      if (file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
          || file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)) {
        continue;
      }

      var content = File.ReadAllText(file);
      foreach (Match match in ReasonLiteralPattern().Matches(content)) {
        var candidate = match.Groups[1].Value;
        if (LooksLikeProviderReasonCode(candidate)) literals.Add(candidate);
      }
    }

    return literals;
  }

  private static bool LooksLikeProviderReasonCode(string candidate) {
    if (candidate.StartsWith("android.nfc.tech.", StringComparison.Ordinal)
        || candidate.StartsWith("com.apple.", StringComparison.Ordinal)
        || candidate.StartsWith("org.nementis.", StringComparison.Ordinal)) {
      return false;
    }

    var prefix = candidate.Split('.')[0];
    return prefix is "adapter" or "android" or "capabilities" or "connection"
      or "felica" or "ios" or "iso15693" or "iso7816" or "launch"
      or "mifare" or "ndef" or "operation" or "platform" or "prompt"
      or "protocol" or "provider" or "session" or "tag";
  }

  private static string FindRepositoryRoot() {
    for (var current = new DirectoryInfo(AppContext.BaseDirectory); current is not null; current = current.Parent) {
      if (File.Exists(Path.Combine(current.FullName, "Nementis.Maui.NFC.Full.sln"))) return current.FullName;
    }
    throw new InvalidOperationException("Repository root not found.");
  }
}
