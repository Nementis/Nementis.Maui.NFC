namespace Nementis.Maui.NFC.SimpleApp;

/// <summary>Formats immutable NFC snapshots and operation results without implying unsupported live capabilities.</summary>
internal static class NfcDisplay {
  /// <summary>Allows explicit retries after host/radio correction without
  ///   bypassing typed preparation failures or cleanup ownership.</summary>
  /// <param name="discovery">The service's discovery feature report, not a tag-specific capability.</param>
  /// <returns>True for implemented discovery that is ready or can be explicitly retried after configuration/radio correction.</returns>
  internal static bool CanRequestSession(NfcFeatureCapability discovery) =>
    discovery.Support is NfcImplementationSupport.Native or NfcImplementationSupport.Adapted
      && discovery.Availability is NfcAvailability.Ready or NfcAvailability.Disabled or NfcAvailability.ConfigurationMissing;

  /// <summary>Formats the same initialization or tag report on either platform without native casts or scanning.</summary>
  /// <param name="snapshot">The immutable report, with tag-specific limits queried separately through its operation views.</param>
  /// <returns>Implementation, availability, cancellation, discovery provenance and scoped configuration diagnostics.</returns>
  internal static string DescribeCapabilities(NfcCapabilitySnapshot snapshot) {
    var report = string.Join("\n", snapshot.Features.Select(feature =>
      $"{feature.Feature}: {feature.Support} / {feature.Availability}"
        + $"\nReason: {DescribeReason(feature.PortableReasonCode, feature.ReasonCode)}; cancellation: {feature.Cancellation}"));
    if (snapshot.Discovery is { } discovery) {
      report += $"\nBackends: {string.Join(", ", discovery.Backends)}"
        + $"\nCurrent backend: {discovery.ActiveBackend?.ToString() ?? "None"}"
        + $"\nExact protocol filters: {discovery.ProtocolFilterApplication}"
        + $"\nSystem UI required: {discovery.SystemUiRequired}"
        + $"\nDiscovery NDEF data/status provenance: {discovery.NdefDataProvenance} / {discovery.NdefStatusProvenance}";
    }
    report += "\nCommand support, capacities and timeouts are per tag/operation, not global radio guarantees.";
    if (!snapshot.Diagnostics.IsEmpty) report += "\nDiagnostics:\n" + string.Join("\n",
      snapshot.Diagnostics.Select(diagnostic => $"{diagnostic.Kind} / {diagnostic.Feature?.ToString() ?? "Provider"}: {diagnostic.Code}"));
    return report;
  }

  /// <summary>Formats native NDEF metadata without implying that connected cached getters are live RF queries.</summary>
  /// <param name="status">The immutable metadata and its actual provenance.</param>
  /// <returns>A human-readable support, limit and freshness report.</returns>
  internal static string DescribeStatus(NfcNdefStatus status) =>
    $"NDEF support: {status.Support}\nWritable: {status.IsWritable switch { true => "Yes", false => "No", null => "Unknown" }}"
    + $"\nCapacity: {status.CapacityBytes?.ToString() ?? "Unknown"} bytes"
    + $"\nStatus provenance: {status.Provenance}";

  /// <summary>Shows known mutation effects separately from operation, verification and cleanup failures.</summary>
  /// <param name="result">The committed outcome, including failures after successful transmission.</param>
  /// <returns>A report that never recommends replaying an uncertain or completed write.</returns>
  internal static string DescribeResult(NfcResult result) =>
    $"{(result.IsSuccess ? "Operation succeeded." : $"Operation failed: {DescribeError(result.Error!)}")}"
    + $"\nMutation: {result.Effects.Mutation}"
    + $"\nVerification: {result.Effects.Verification?.State ?? NfcVerificationState.NotRequested}"
    + (result.Effects.Verification?.Error is { } verification
      ? $"\nVerification error: {DescribeError(verification)}" : "")
    + (result.Effects.CleanupError is { } cleanup ? $"\nCleanup error: {DescribeError(cleanup)}" : "")
    + (result.Effects.Mutation == NfcMutationDisposition.OutcomeUnknown
      ? "\nThe tag may have changed. Do not automatically retry." : "");

  /// <summary>Shows the portable category and code, followed by the detailed platform code when it adds information.</summary>
  /// <param name="error">The typed error; its message-free codes contain no UID or payload.</param>
  /// <returns><c>Code / portable (detailed)</c>, or <c>Code / portable</c> when both codes are equal.</returns>
  internal static string DescribeError(NfcError error) =>
    $"{error.Code} / {DescribeReason(error.PortableReasonCode, error.ReasonCode)}";

  /// <summary>Appends the detailed reason code to the portable one only when they differ.</summary>
  /// <param name="portable">The cross-platform reason code.</param>
  /// <param name="detailed">The platform-specific reason code.</param>
  /// <returns><c>portable (detailed)</c>, or the portable code alone.</returns>
  internal static string DescribeReason(string portable, string detailed) =>
    string.IsNullOrEmpty(detailed) || detailed == portable ? portable : $"{portable} ({detailed})";

  /// <summary>Describes cached discovery data independently of live message availability.</summary>
  /// <param name="snapshot">The immutable discovery snapshot, which can outlive its operational tag.</param>
  /// <returns>The identifier, technologies, protocols and NDEF metadata with explicit provenance.</returns>
  internal static string DescribeTag(NfcTagSnapshot snapshot) {
    var uid = snapshot.Identifier.IsEmpty ? "Not supplied" : Convert.ToHexString(snapshot.Identifier.AsSpan());
    return $"UID: {uid}\nTechnologies: {string.Join(", ", snapshot.Technologies)}"
      + $"\nProtocols: {string.Join(", ", snapshot.Protocols.Order())}"
      + $"\n{DescribeStatus(snapshot.NdefStatus)}\nData provenance: {snapshot.NdefData.Provenance}";
  }

  /// <summary>Shows message records without treating unavailable or uninspected data as an empty message.</summary>
  /// <param name="data">The immutable cached or live data and its provenance.</param>
  /// <returns>A record listing or an explicit description of message absence.</returns>
  internal static string DescribeRecords(NfcNdefData data) {
    if (data.Message is null) {
      return data.Provenance == NfcDataProvenance.NotInspected
        ? "NDEF was not inspected." : "No NDEF message was supplied.";
    }
    if (data.Message.Records.IsEmpty) return "The NDEF message has no records.";
    return string.Join("\n\n", data.Message.Records.Select((record, index) =>
      $"Record {index + 1}\n{DescribeRecord(record)}"));
  }

  /// <summary>Decodes known Text/URI RTDs and preserves every other binary field as hexadecimal.</summary>
  /// <param name="record">The immutable record to present without changing its bytes.</param>
  /// <returns>A decoded record or an explicit malformed-data report.</returns>
  private static string DescribeRecord(NfcNdefRecord record) {
    if (record.TypeNameFormat == NfcNdefTypeNameFormat.WellKnown && record.Type is [0x54]) {
      var text = NfcNdefRtd.DecodeTextRecord(record);
      return text.Error is { } textError ? $"Invalid Text record: {DescribeError(textError)}"
        : $"Text ({text.Value.LanguageCode}): {text.Value.Text}";
    }
    if (record.TypeNameFormat == NfcNdefTypeNameFormat.WellKnown && record.Type is [0x55]) {
      var uri = NfcNdefRtd.DecodeUriRecord(record);
      return uri.Error is { } uriError ? $"Invalid URI record: {DescribeError(uriError)}"
        : $"URI: {uri.Value}";
    }
    return $"TNF: {record.TypeNameFormat}\nType (hex): {Convert.ToHexString(record.Type.AsSpan())}"
      + $"\nIdentifier (hex): {Convert.ToHexString(record.Identifier.AsSpan())}"
      + $"\nPayload (hex): {Convert.ToHexString(record.Payload.AsSpan())}";
  }
}
