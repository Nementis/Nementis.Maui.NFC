using System.Globalization;
using Nementis.Maui.NFC.AndroidExtensions;

namespace Nementis.Maui.NFC.SimpleApp;

/// <summary>Formats Android management diagnostics without inventing support for missing versioned metadata.</summary>
public static class AndroidManagementDisplay {
  /// <summary>Formats copied native state and nullable API-specific information without claiming radio control.</summary>
  /// <param name="info">The actual version-guarded adapter information.</param>
  /// <returns>A human-readable diagnostic report distinguishing missing information from false support.</returns>
  public static string Describe(AndroidNfcAdapterInfo info) =>
    $"Android API: {info.SdkVersion}\nAdapter: {info.State}"
    + $"\nSecure NFC (API 29): supported={Value(info.SecureNfcSupported)}, enabled={Value(info.SecureNfcEnabled)}"
    + $"\nReader option (API 35): supported={Value(info.ReaderOptionSupported)}, enabled={Value(info.ReaderOptionEnabled)}"
    + $"\nObserve mode (API 35): supported={Value(info.ObserveModeSupported)}, enabled={Value(info.ObserveModeEnabled)}"
    + $"\nTag intent preference (API 36): supported={Value(info.TagIntentPreferenceSupported)}, allowed={Value(info.TagIntentAllowed)}"
    + (info.Antenna is { } antenna
      ? $"\nAntenna metadata: {antenna.DeviceWidthMillimeters} x {antenna.DeviceHeightMillimeters} mm; foldable={antenna.IsFoldable}"
        + $"\nPositions (mm): {string.Join(", ",
          antenna.Antennas.Select(position => $"({position.XMillimeters}, {position.YMillimeters})"))}"
      : "\nAntenna metadata (API 34): unavailable / not reported")
    + "\nMetadata is diagnostic only. Settings navigation does not enable NFC.";

  /// <summary>Accepts only an explicit nonnegative native debounce interval, never a silent default.</summary>
  /// <param name="text">The entered invariant decimal millisecond count.</param>
  /// <param name="milliseconds">The validated value, meaningful only when true is returned.</param>
  /// <returns>True for a nonnegative 32-bit integer; false for missing, malformed, negative or overflowing input.</returns>
  public static bool TryParseDebounce(string? text, out int milliseconds) =>
    int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out milliseconds) && milliseconds >= 0;

  /// <summary>Checks the exact feature rather than inferring destructive capability from discovery or NDEF record count.</summary>
  /// <param name="capabilities">The current tag-specific capability report.</param>
  /// <param name="feature">The exact requested destructive or management feature.</param>
  /// <returns>True only when the feature is implemented and currently ready.</returns>
  public static bool IsReady(NfcCapabilitySnapshot capabilities, NfcFeature feature) =>
    capabilities.Features.Any(item => item.Feature == feature && item.Availability == NfcAvailability.Ready
      && item.Support is NfcImplementationSupport.Native or NfcImplementationSupport.Adapted);

  /// <summary>Distinguishes nullable unavailable information from a known false native value.</summary>
  /// <param name="value">The guarded native boolean, or null when unreported.</param>
  /// <returns>Yes, No, or an explicit unavailable description.</returns>
  private static string Value(bool? value) => value is null ? "unavailable / not reported" : value.Value ? "Yes" : "No";
}
