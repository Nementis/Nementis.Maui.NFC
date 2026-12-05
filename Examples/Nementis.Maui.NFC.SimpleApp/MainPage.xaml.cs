using System.Reflection;
using Nementis.Maui.NFC.Examples;

namespace Nementis.Maui.NFC.SimpleApp;

/// <summary>Offers focused examples without acquiring NFC resources on the navigation menu.</summary>
public partial class MainPage : ContentPage {
  /// <summary>Creates example pages using the same host-registered NFC coordinator.</summary>
  private readonly IServiceProvider _services;
  /// <summary>Provides the shared side-effect-free report before the user chooses or starts a scan.</summary>
  private readonly INfcService _nfc;
  /// <summary>Retains the last example until its work has completed cleanup.</summary>
  private NfcScanPage? _activePage;
  /// <summary>Prevents rapid navigation from opening competing example pages.</summary>
  private bool _navigating;

  /// <summary>Initializes the example menu without starting discovery.</summary>
  /// <param name="services">The host's page and NFC registrations.</param>
  /// <param name="nfc">The same coordinator used by every focused example on either platform.</param>
  public MainPage(IServiceProvider services, INfcService nfc) {
    InitializeComponent();
    _services = services;
    _nfc = nfc;
    InitializationCapabilitiesLabel.Text = NfcDisplay.DescribeCapabilities(_nfc.Capabilities);
    ReleaseBuildLabel.Text = ReleaseReadinessDisplay.DescribeBuild(
      typeof(NfcCoordinator).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? "Version metadata not supplied",
#if NFC_PACKAGE_REFERENCE
      true
#else
      false
#endif
    );
    ReleaseGatesLabel.Text = ReleaseReadinessDisplay.Gates;
#if !ANDROID
    RawPageButton.IsEnabled = false;
    MifarePageButton.IsEnabled = false;
    ManagementPageButton.IsEnabled = false;
#endif
#if !IOS
    IosPageButton.IsEnabled = false;
#endif
  }

  /// <summary>Observes semantic report changes while the menu is visible, without acquiring a native reader.</summary>
  protected override void OnAppearing() {
    base.OnAppearing();
    _nfc.CapabilitiesChanged += OnCapabilitiesChanged;
    InitializationCapabilitiesLabel.Text = NfcDisplay.DescribeCapabilities(_nfc.Capabilities);
  }

  /// <summary>Removes the menu subscription before another example owns its presentation.</summary>
  protected override void OnDisappearing() {
    _nfc.CapabilitiesChanged -= OnCapabilitiesChanged;
    base.OnDisappearing();
  }

  /// <summary>Displays the already committed immutable report on the library's UI dispatcher.</summary>
  /// <param name="sender">The shared service.</param>
  /// <param name="e">The previous and current semantic capability snapshots.</param>
  private void OnCapabilitiesChanged(object? sender, NfcCapabilitiesChangedEventArgs e) =>
    InitializationCapabilitiesLabel.Text = NfcDisplay.DescribeCapabilities(e.Current);

  /// <summary>Drains the last example's resources when the application window is destroyed.</summary>
  /// <returns>Completion of active scan and connection cleanup, or immediate completion before any example opens.</returns>
  internal Task StopScanningAsync() => _activePage?.StopScanningAsync() ?? Task.CompletedTask;

  /// <summary>Opens the portable NDEF example only after the previous example releases its resources.</summary>
  /// <param name="sender">The NDEF navigation button.</param>
  /// <param name="e">The click notification.</param>
  private void OnNdefPageClicked(object? sender, EventArgs e) => RunHandler(OpenExampleAsync<NdefPage>);

  /// <summary>Opens semantic portable protocols without importing native types or acquiring a tag on the menu.</summary>
  /// <param name="sender">The portable protocol navigation button.</param>
  /// <param name="e">The click notification.</param>
  private void OnProtocolPageClicked(object? sender, EventArgs e) => RunHandler(OpenExampleAsync<ProtocolPage>);

  /// <summary>Opens the pre-presentation iOS workflow without acquiring a native session on the menu.</summary>
  /// <param name="sender">The iOS navigation button.</param>
  /// <param name="e">The click notification.</param>
  private void OnIosPageClicked(object? sender, EventArgs e) => RunHandler(OpenExampleAsync<IosSessionPage>);

  /// <summary>Opens the Android-only raw/native example without creating a portable raw-frame claim.</summary>
  /// <param name="sender">The Android navigation button.</param>
  /// <param name="e">The click notification.</param>
  private void OnRawPageClicked(object? sender, EventArgs e) {
#if ANDROID
    RunHandler(OpenExampleAsync<AndroidRawPage>);
#endif
  }

  /// <summary>Opens the typed Android example only after the last page has completed native release.</summary>
  /// <param name="sender">The typed MIFARE navigation button.</param>
  /// <param name="e">The click notification.</param>
  private void OnMifarePageClicked(object? sender, EventArgs e) {
#if ANDROID
    RunHandler(OpenExampleAsync<AndroidMifarePage>);
#endif
  }

  /// <summary>Opens explicit Android destructive/management operations without starting them from the menu.</summary>
  /// <param name="sender">The Android management navigation button.</param>
  /// <param name="e">The click notification.</param>
  private void OnManagementPageClicked(object? sender, EventArgs e) {
#if ANDROID
    RunHandler(OpenExampleAsync<AndroidManagementPage>);
#endif
  }

  /// <summary>Runs a navigation handler without <c>async void</c> and shows any exception in an alert.</summary>
  /// <param name="work">The navigation work, started synchronously on the UI thread.</param>
  private void RunHandler(Func<Task> work) =>
    SampleEvents.Run(work, error => DisplayAlertAsync("Navigation failed", SampleEvents.Describe(error), "OK"));

  /// <summary>Serializes page transitions through deterministic NFC release rather than sharing stale tag handles.</summary>
  /// <typeparam name="TPage">The focused example page registered by the MAUI host.</typeparam>
  /// <returns>Completion of prior cleanup and navigation to a new, initially idle example.</returns>
  private async Task OpenExampleAsync<TPage>() where TPage : NfcScanPage {
    if (_navigating) return;
    _navigating = true;
    try {
      await StopScanningAsync();
      _activePage = _services.GetRequiredService<TPage>();
      await Navigation.PushAsync(_activePage);
    }
    finally { _navigating = false; }
  }
}
