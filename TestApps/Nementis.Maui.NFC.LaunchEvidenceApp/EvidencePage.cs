using System.Text;
using Build = Android.OS.Build;
using Nementis.Maui.NFC.AndroidExtensions;

namespace Nementis.Maui.NFC.LaunchEvidenceApp;

/// <summary>
///   Shows what the library captured for a real tag read, to verify launch-from-tag behaviour on devices. It only consumes
///   buffered entries: it starts no session and performs no RF I/O. Payloads, URIs and tag identifiers are never displayed or logged.
/// </summary>
public sealed class EvidencePage : ContentPage {
  private readonly INfcLaunchEntryService _launch;
  private readonly INfcService _nfc;
  private readonly IAndroidNfcAdapterManagement _management;
  private readonly Label _device = new();
  private readonly Label _preference = new();
  private readonly Label _capability = new();
  private readonly Editor _log = new() { IsReadOnly = true, AutoSize = EditorAutoSizeOption.TextChanges, MinimumHeightRequest = 200 };
  private readonly List<string> _reports = [];

  public EvidencePage(INfcLaunchEntryService launch, INfcService nfc, IAndroidNfcAdapterManagement management) {
    _launch = launch;
    _nfc = nfc;
    _management = management;
    Title = "NFC launch evidence";
    _device.Text =
      $"Device: {DeviceInfo.Manufacturer} {DeviceInfo.Model} | Android {DeviceInfo.VersionString} (API {(int)Build.VERSION.SdkInt})";

    var take = new Button { Text = "Take pending entry" };
    take.Clicked += async (_, _) => await TakeAsync("manual");
    var refresh = new Button { Text = "Refresh tag-intent preference" };
    refresh.Clicked += async (_, _) => await RefreshStateAsync();
    var settings = new Button { Text = "Open tag-intent settings (API 36)" };
    settings.Clicked += async (_, _) => Record(await OpenSettingsAsync());
    var copy = new Button { Text = "Copy evidence report" };
    copy.Clicked += async (_, _) => await Clipboard.Default.SetTextAsync(BuildReport());

    Content = new ScrollView {
      Content = new VerticalStackLayout {
        Padding = 16,
        Spacing = 8,
        Children = {
          new Label { Text = "Scan a physical NDEF URI tag (nementis-nfctest://view/... or https://nfctest.nementis.eu/view/...) " +
            "with this app closed (cold) and then open (warm). Expect source AndroidViewWithTag.", FontSize = 14 },
          _device, _capability, _preference, take, refresh, settings, copy, _log
        }
      }
    };

    _launch.EntryAvailable += (_, _) => MainThread.BeginInvokeOnMainThread(async () => {
      if (IsForeground) await TakeAsync("event");
    });
  }

  // EntryAvailable is process-wide: when Android routes a tag into another task of this app, only the page of the
  // foreground activity may take the entry, otherwise a hidden page would consume it and the visible log stays empty.
  private bool IsForeground => Window?.Handler?.PlatformView is Android.App.Activity activity
    && ReferenceEquals(activity, Platform.CurrentActivity);

  protected override async void OnAppearing() {
    base.OnAppearing();
    await RefreshStateAsync();
    // Cold entries were buffered before any subscription, so no event is raised for them.
    await TakeAsync("appearing");
  }

  private async Task RefreshStateAsync() {
    var capability = _nfc.Capabilities.Features.FirstOrDefault(f => f.Feature == NfcFeature.LaunchEntry);
    _capability.Text = capability is null
      ? "LaunchEntry capability: not reported"
      : $"LaunchEntry capability: {capability.Availability} ({capability.ReasonCode})";
    var info = await _management.GetInfoAsync();
    _preference.Text = info.IsSuccess
      ? $"Tag-intent preference: supported={Format(info.Value!.TagIntentPreferenceSupported)}, allowed={Format(
        info.Value.TagIntentAllowed)}"
      : $"Tag-intent preference: unavailable ({info.Error!.ReasonCode})";
  }

  private async Task<string> OpenSettingsAsync() {
    var result = await _management.OpenSettingsAsync(AndroidNfcSettingsPage.TagIntentPreference);
    return result.IsSuccess ? "Opened tag-intent settings" : $"Open settings failed: {result.Error!.Code} / {result.Error.ReasonCode}";
  }

  private async Task TakeAsync(string trigger) {
    var result = await _launch.TakePendingAsync();
    if (!result.IsSuccess) {
      Record($"[{trigger}] TAKE failed: {result.Error!.Code} / {result.Error.ReasonCode}");
      return;
    }
    if (result.Value is not { } entry) {
      if (trigger == "manual") Record("[manual] nothing pending");
      return;
    }
    var details = entry.GetAndroidDetails();
    var report = new StringBuilder($"[{trigger}] {entry.Activation} {entry.Source} | canContinueWithTag {entry.CanContinueWithTag}");
    report.Append($" | ndef records {entry.Ndef.Message?.Records.Length ?? 0}");
    if (details is not null) {
      report.Append($" | action {details.Action} | messages {details.NdefMessages.Length}")
        .Append($" | hasEXTRA_ID {details.TagId is not null} | techs {string.Join(',', details.Technologies.Select(Short))}")
        .Append($" | dataScheme {SchemeOf(details.DataUri)} | mime {details.MimeType ?? "-"}")
        .Append($" | component {details.ComponentName ?? "-"}");
    }
    var line = report.ToString();
    _reports.Add(line);
    Record(line);
    await RefreshStateAsync();
  }

  private string BuildReport() {
    var header = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm} | {_device.Text} | {_capability.Text} | {_preference.Text}";
    return _reports.Count == 0 ? header : header + Environment.NewLine + string.Join(Environment.NewLine, _reports);
  }

  private void Record(string message) => _log.Text = $"{DateTimeOffset.Now:HH:mm:ss}  {message}{Environment.NewLine}{_log.Text}";

  private static string Format(bool? value) => value?.ToString() ?? "n/a";
  private static string Short(string tech) => tech[(tech.LastIndexOf('.') + 1)..];
  private static string SchemeOf(string? uri) => uri is not null && uri.IndexOf(':') is var i and > 0 ? uri[..i] : "-";
}
