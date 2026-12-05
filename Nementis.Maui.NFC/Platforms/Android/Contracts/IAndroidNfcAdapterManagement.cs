using System.Collections.Immutable;

namespace Nementis.Maui.NFC.AndroidExtensions;

/// <summary>Represents public Android adapter state, not scan-session state.</summary>
public enum AndroidNfcAdapterState {
  /// <summary>State has not been inspected, for example because the host lacks the NFC permission.</summary>
  Unknown,
  /// <summary>No NFC adapter is installed.</summary>
  Unavailable,
  /// <summary>The adapter is disabled.</summary>
  Off,
  /// <summary>The adapter is being enabled.</summary>
  TurningOn,
  /// <summary>The adapter is enabled; this does not certify per-feature availability.</summary>
  On,
  /// <summary>The adapter is being disabled.</summary>
  TurningOff
}

/// <summary>Identifies user-controlled settings destinations, not radio-control commands.</summary>
public enum AndroidNfcSettingsPage {
  /// <summary>The device's NFC settings screen.</summary>
  Nfc,
  /// <summary>The API 36 per-app tag-intent preference screen, where supported.</summary>
  TagIntentPreference
}

/// <summary>Copies one native antenna position without implying radio coverage.</summary>
/// <param name="XMillimeters">The native horizontal coordinate in millimeters.</param>
/// <param name="YMillimeters">The native vertical coordinate in millimeters.</param>
public sealed record AndroidNfcAntennaPosition(int XMillimeters, int YMillimeters);

/// <summary>Copies nullable API 34 antenna metadata without retaining native objects.</summary>
/// <param name="DeviceWidthMillimeters">The native device width.</param>
/// <param name="DeviceHeightMillimeters">The native device height.</param>
/// <param name="IsFoldable">The native foldable-device indication.</param>
/// <param name="Antennas">The immutable native antenna coordinate list.</param>
public sealed record AndroidNfcAntennaInfo(int DeviceWidthMillimeters, int DeviceHeightMillimeters,
  bool IsFoldable, ImmutableArray<AndroidNfcAntennaPosition> Antennas);

/// <summary>Reports guarded public information. Null means unavailable/unreported, never false support.</summary>
/// <param name="SdkVersion">The actual runtime Android API level used for guards.</param>
/// <param name="State">The adapter state; no adapter is explicitly Unavailable.</param>
/// <param name="Antenna">Optional API 34 native antenna metadata.</param>
/// <param name="SecureNfcSupported">API 29 secure-NFC support, or null below that API/no adapter.</param>
/// <param name="SecureNfcEnabled">API 29 secure-NFC state, or null below that API/no adapter.</param>
/// <param name="ReaderOptionSupported">API 35 reader-option support, or null below that API/no adapter.</param>
/// <param name="ReaderOptionEnabled">API 35 reader-option state, or null below that API/no adapter.</param>
/// <param name="ObserveModeSupported">API 35 observe-mode support; this is not an emulation service.</param>
/// <param name="ObserveModeEnabled">API 35 observe-mode state, or null when unavailable.</param>
/// <param name="TagIntentPreferenceSupported">API 36 per-app tag-intent preference support.</param>
/// <param name="TagIntentAllowed">API 36 current per-app tag-intent permission.</param>
public sealed record AndroidNfcAdapterInfo(int SdkVersion, AndroidNfcAdapterState State,
  AndroidNfcAntennaInfo? Antenna, bool? SecureNfcSupported, bool? SecureNfcEnabled,
  bool? ReaderOptionSupported, bool? ReaderOptionEnabled, bool? ObserveModeSupported, bool? ObserveModeEnabled,
  bool? TagIntentPreferenceSupported, bool? TagIntentAllowed);

/// <summary>Describes a committed semantic adapter-state change; duplicate native broadcasts are suppressed.</summary>
/// <param name="previous">The previous state.</param>
/// <param name="current">The new state.</param>
public sealed class AndroidNfcAdapterStateChangedEventArgs(AndroidNfcAdapterState previous, AndroidNfcAdapterState current) : EventArgs {
  /// <summary>Gets the state before this transition.</summary>
  public AndroidNfcAdapterState Previous { get; } = previous;
  /// <summary>Gets the committed current state.</summary>
  public AndroidNfcAdapterState Current { get; } = current;
}

/// <summary>Provides public Android diagnostics and settings through the host's existing NFC registration.</summary>
public interface IAndroidNfcAdapterManagement {
  /// <summary>Occurs on the owning dispatcher after a native adapter-state transition commits.</summary>
  event EventHandler<AndroidNfcAdapterStateChangedEventArgs>? StateChanged;
  /// <summary>Reads version-guarded metadata without a scan session, activity, RF operation or radio change.</summary>
  /// <param name="cancellationToken">Cancels before the native metadata query.</param>
  /// <returns>Copied information, including explicit missing hardware, or a typed configuration/native failure.</returns>
  /// <exception cref="ObjectDisposedException">The managed service has been disposed.</exception>
  Task<NfcResult<AndroidNfcAdapterInfo>> GetInfoAsync(CancellationToken cancellationToken = default);
  /// <summary>Opens a supported user settings activity. Success is navigation only, never proof NFC was enabled.</summary>
  /// <param name="page">The requested settings destination; unsupported API/device combinations return Unsupported.</param>
  /// <param name="cancellationToken">Cancels before navigation; navigation cannot be undone.</param>
  /// <returns>Success after Android accepts navigation, or an actionable unsupported/configuration failure.</returns>
  /// <exception cref="ArgumentOutOfRangeException">The destination is undefined.</exception>
  /// <exception cref="ObjectDisposedException">The managed service has been disposed.</exception>
  Task<NfcResult> OpenSettingsAsync(AndroidNfcSettingsPage page = AndroidNfcSettingsPage.Nfc,
    CancellationToken cancellationToken = default);
  /// <summary>Explicitly rejects privileged radio enable/disable instead of silently redirecting to settings.</summary>
  /// <param name="enabled">The desired radio state; neither value invokes restricted native control APIs.</param>
  /// <param name="cancellationToken">Cancels before producing the unsupported result.</param>
  /// <returns>Unsupported with the stable privileged-radio-control reason for ordinary applications.</returns>
  /// <exception cref="ObjectDisposedException">The managed service has been disposed.</exception>
  Task<NfcResult> SetRadioEnabledAsync(bool enabled, CancellationToken cancellationToken = default);
  /// <summary>Observes queued state notifications, including subscriber/dispatcher faults.</summary>
  /// <returns>Completion of all notifications admitted before this call.</returns>
  Task WhenIdleAsync();
}
