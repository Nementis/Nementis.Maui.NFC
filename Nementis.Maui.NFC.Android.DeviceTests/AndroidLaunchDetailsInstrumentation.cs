using Android.App;
using Android.Content;
using Android.Nfc;
using Android.OS;
using Android.Runtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui.Hosting;
using Microsoft.Maui.LifecycleEvents;
using Nementis.Maui.NFC.AndroidExtensions;
using Nementis.Maui.NFC.Configuration;
using Nementis.Maui.NFC.Platforms.Android;

namespace Nementis.Maui.NFC.Android.DeviceTests;

/// <summary>
///   Verifies the Android launch details on the real <see cref="AndroidIntentInbox"/> with a genuine native <see cref="Tag"/>: every
///   accepted action carries real extras into <see cref="AndroidNfcLaunchDetails"/>, an <c>ACTION_VIEW</c> is an NFC
///   entry only with <c>EXTRA_TAG</c>, and the API 36 tag-intent preference check is guarded. The tag is an Android
///   mock tag, so no RF I/O is performed or certified; physical-tag <c>ACTION_VIEW</c> delivery is verified separately.
/// </summary>
[Instrumentation(Name = "org.nementis.nfc.devicetests.AndroidLaunchDetailsInstrumentation",
  TargetPackage = "org.nementis.nfc.devicetests")]
public sealed class AndroidLaunchDetailsInstrumentation : SuiteInstrumentation {
  /// <summary>The URI of the first delivered NDEF message, also used as the intent data.</summary>
  private const string Uri = "https://example.org/nfc/launch-details";
  /// <summary>The URI of the second delivered NDEF message.</summary>
  private const string SecondUri = "https://example.org/nfc/launch-details/second";
  /// <summary>The MIME type placed on the delivering intent.</summary>
  private const string MimeType = "application/vnd.nementis.launch-details";
  /// <summary>The Android technology name copied from the mock tag.</summary>
  private const string NfcATechnology = "android.nfc.tech.NfcA";
  /// <summary>The tag identifier delivered through <c>EXTRA_ID</c>, distinct from the tag's own identifier.</summary>
  private static readonly byte[] ExtraId = [0xDE, 0xAD, 0xBE, 0xEF];

  /// <summary>Constructs the managed peer requested by Android's instrumentation loader.</summary>
  /// <param name="handle">The Java instrumentation peer handle.</param>
  /// <param name="ownership">The JNI reference ownership policy.</param>
  public AndroidLaunchDetailsInstrumentation(IntPtr handle, JniHandleOwnership ownership) : base(handle, ownership) { }

  /// <inheritdoc />
  protected override string PassMessage =>
    "Android launch details for every action, ACTION_VIEW with and without EXTRA_TAG, consumed marker and API 36 guard.";

  /// <summary>Runs the production-service path, then the focused inbox checks.</summary>
  /// <returns>Completion after every assertion and deterministic activity/container cleanup.</returns>
  protected override async Task RunSuiteAsync() {
    var context = TargetContext ?? throw new InvalidOperationException("Missing instrumentation target context.");
    var tag = LaunchProjectionInstrumentation.CreateMockTag();
    ServiceProvider? services = null;
    ReaderTestActivity? activity = null;
    RunOnMainSync(() => {
      var builder = MauiApp.CreateBuilder();
      builder.UseNfc(new NfcIntegrationOptions { LaunchEntry = new() });
      services = builder.Services.BuildServiceProvider();
      ReaderTestActivity.Events = services.GetRequiredService<ILifecycleEventService>();
    });
    try {
      using var initial = Delivery(context, NfcAdapter.ActionTagDiscovered, tag);
      initial.AddFlags(ActivityFlags.NewTask);
      activity = (ReaderTestActivity)StartActivitySync(initial)!;
      var service = services!.GetRequiredService<INfcLaunchEntryService>();

      var cold = (await service.TakePendingAsync().ConfigureAwait(false)).Value;
      RequireDetails(cold, NfcLaunchSource.AndroidTagDiscovered, NfcAdapter.ActionTagDiscovered, "Initial delivery");

      RunOnMainSync(() => {
        using var view = Delivery(context, Intent.ActionView, tag);
        CallActivityOnNewIntent(activity, view);
      });
      var viewed = (await service.TakePendingAsync().ConfigureAwait(false)).Value;
      RequireDetails(viewed, NfcLaunchSource.AndroidViewWithTag, Intent.ActionView, "OnNewIntent ACTION_VIEW with tag");

      RunOnMainSync(() => {
        VerifyEveryActionCarriesDetails(activity, tag);
        VerifyViewWithoutTagIsOrdinary(activity, tag);
        VerifyConsumedMarkerAndCopies(activity, tag);
        VerifyTagIntentPreferenceGuard();
      });
    }
    finally {
      if (activity is not null) {
        RunOnMainSync(activity.Finish);
        WaitForIdleSync();
      }
      if (services is not null) await services.DisposeAsync().ConfigureAwait(false);
      ReaderTestActivity.Events = null;
      ReaderTestActivity.NextResume = null;
    }
  }

  /// <summary>Sends each accepted action with real extras and checks the detail copy and the launch source.</summary>
  /// <param name="activity">The actual Android entry activity.</param>
  /// <param name="tag">The native tag carried by every delivery.</param>
  private static void VerifyEveryActionCarriesDetails(Activity activity, Tag tag) {
    var (_, buffer, inbox) = LaunchProjectionInstrumentation.CreateInbox(activity);
    foreach (var (action, source) in new[] {
      (NfcAdapter.ActionNdefDiscovered, NfcLaunchSource.AndroidNdefDiscovered),
      (NfcAdapter.ActionTechDiscovered, NfcLaunchSource.AndroidTechDiscovered),
      (NfcAdapter.ActionTagDiscovered, NfcLaunchSource.AndroidTagDiscovered),
      (Intent.ActionView, NfcLaunchSource.AndroidViewWithTag) }) {
      using var intent = Delivery(activity, action, tag);
      inbox.Receive(activity, intent, initial: false);
      var slot = buffer.Take(activity);
      Require(slot is { Error: null, Entry: not null }, $"{action} was not projected onto a launch entry.");
      RequireDetails(slot!.Entry, source, action, action);
    }
  }

  /// <summary>Checks that <c>ACTION_VIEW</c> without <c>EXTRA_TAG</c> stays an ordinary deep link.</summary>
  /// <param name="activity">The actual Android entry activity.</param>
  /// <param name="tag">The native tag used for the control delivery.</param>
  private static void VerifyViewWithoutTagIsOrdinary(Activity activity, Tag tag) {
    var (_, buffer, inbox) = LaunchProjectionInstrumentation.CreateInbox(activity);
    using (var deepLink = new Intent(activity, typeof(ReaderTestActivity))) {
      deepLink.SetAction(Intent.ActionView);
      deepLink.SetData(global::Android.Net.Uri.Parse(Uri));
      inbox.Receive(activity, deepLink, initial: false);
      Require(buffer.Take(activity) is null, "An ACTION_VIEW without NFC extras was captured as an entry or an error.");
      Require(!deepLink.GetBooleanExtra(AndroidNfcLaunchExtensions.ConsumedIntentExtra, false),
        "An ordinary ACTION_VIEW deep link was marked as consumed.");
    }
    using var tagged = Delivery(activity, Intent.ActionView, tag);
    inbox.Receive(activity, tagged, initial: false);
    Require(buffer.Take(activity) is { Entry.Source: NfcLaunchSource.AndroidViewWithTag },
      "ACTION_VIEW with EXTRA_TAG was not accepted after an ordinary deep link.");
  }

  /// <summary>Checks the documented consumed marker, single capture per intent and independence of the detail copies.</summary>
  /// <param name="activity">The actual Android entry activity.</param>
  /// <param name="tag">The native tag carried by the delivery.</param>
  private static void VerifyConsumedMarkerAndCopies(Activity activity, Tag tag) {
    var (_, buffer, inbox) = LaunchProjectionInstrumentation.CreateInbox(activity);
    using var intent = Delivery(activity, NfcAdapter.ActionNdefDiscovered, tag);
    Require(!intent.GetBooleanExtra(AndroidNfcLaunchExtensions.ConsumedIntentExtra, false),
      "The consumed marker was present before capture.");
    inbox.Receive(activity, intent, initial: false);
    Require(intent.GetBooleanExtra(AndroidNfcLaunchExtensions.ConsumedIntentExtra, false),
      "The documented consumed marker was not set on the captured intent.");
    var entry = buffer.Take(activity)?.Entry ?? throw new InvalidOperationException("The delivery was not captured.");
    inbox.Receive(activity, intent, initial: false);
    Require(buffer.Take(activity) is null, "A marked intent was captured a second time.");

    var details = entry.GetAndroidDetails()!;
    var mutable = intent.GetByteArrayExtra(NfcAdapter.ExtraId)!;
    mutable[0] ^= 0xFF;
    Require(details.TagId!.Value.SequenceEqual(ExtraId), "The details tag id aliased the native extra.");
    Require(entry.GetAndroidDetails() is { } same && ReferenceEquals(same, details),
      "GetAndroidDetails did not return the same details for the same entry.");
  }

  /// <summary>
  ///   Checks the API 36 tag-intent preference check: older levels skip it without error and never report a restriction;
  ///   on API 36 the result must match the platform preference.
  /// </summary>
  private static void VerifyTagIntentPreferenceGuard() {
    var restricted = AndroidReaderApi.IsTagIntentRestricted();
    if (!OperatingSystem.IsAndroidVersionAtLeast(36)) {
      Require(!restricted, "The API 36 preference check reported a restriction on an older level.");
      return;
    }
    var adapter = NfcAdapter.GetDefaultAdapter(Application.Context);
    Require(restricted == (adapter is not null && adapter.IsTagIntentAppPreferenceSupported && !adapter.IsTagIntentAllowed),
      "The tag-intent restriction did not match the platform preference.");
    var capability = NfcLaunchEntryCapabilities.Android(true, restricted);
    Require(capability.Availability == (restricted ? NfcAvailability.Restricted : NfcAvailability.Ready),
      "The launch capability did not follow the preference check.");
  }

  /// <summary>Builds an intent with every extra the details type exposes.</summary>
  /// <param name="context">The context that owns the explicit component.</param>
  /// <param name="action">One of the delivering actions.</param>
  /// <param name="tag">The native tag put in <c>EXTRA_TAG</c>.</param>
  /// <returns>The crafted intent addressed to the entry activity.</returns>
  private static Intent Delivery(Context context, string action, Tag tag) {
    var intent = new Intent(context, typeof(ReaderTestActivity));
    intent.SetAction(action);
    intent.SetDataAndType(global::Android.Net.Uri.Parse(Uri), MimeType);
    intent.PutExtra(NfcAdapter.ExtraTag, tag);
    intent.PutExtra(NfcAdapter.ExtraId, (byte[])ExtraId.Clone());
    using var first = new NdefMessage([NdefRecord.CreateUri(Uri)!]);
    using var second = new NdefMessage([NdefRecord.CreateUri(SecondUri)!]);
    intent.PutExtra(NfcAdapter.ExtraNdefMessages, new IParcelable[] { first, second });
    return intent;
  }

  /// <summary>Asserts the projection and every field of the attached Android details.</summary>
  /// <param name="entry">The entry taken from the service or slot.</param>
  /// <param name="source">The expected launch source.</param>
  /// <param name="action">The delivering action expected in the details.</param>
  /// <param name="scenario">The delivery being checked, used in failure messages.</param>
  private static void RequireDetails(NfcLaunchEntry? entry, NfcLaunchSource source, string action, string scenario) {
    Require(entry is not null, $"{scenario} did not produce a launch entry.");
    Require(entry!.Source == source, $"{scenario} had source {entry.Source}.");
    var details = entry.GetAndroidDetails();
    Require(details is not null, $"{scenario} had no Android details.");
    Require(details!.Action == action, $"{scenario} reported action {details.Action}.");
    Require(details.NdefMessages.Length == 2 && details.NdefMessages.All(message => message.Records.Length == 1),
      $"{scenario} did not copy every NDEF message.");
    Require(DecodeUri(details, 0) == Uri && DecodeUri(details, 1) == SecondUri,
      $"{scenario} did not preserve NDEF message order and content.");
    Require(details.TagId is { } id && id.SequenceEqual(ExtraId), $"{scenario} did not copy EXTRA_ID.");
    Require(details.Technologies.Contains(NfcATechnology), $"{scenario} did not copy the technology list.");
    Require(details.DataUri == Uri && details.MimeType == MimeType, $"{scenario} did not copy the data URI and MIME type.");
    Require(details.ComponentName?.Contains(nameof(ReaderTestActivity)) == true,
      $"{scenario} did not copy the component name.");
  }

  /// <summary>Decodes the URI record of one copied message.</summary>
  /// <param name="details">The details under test.</param>
  /// <param name="index">The message index.</param>
  /// <returns>The decoded URI, or null when the record is not a well-known URI.</returns>
  private static string? DecodeUri(AndroidNfcLaunchDetails details, int index) =>
    NfcNdefRtd.DecodeUriRecord(details.NdefMessages[index].Records[0]) is { IsSuccess: true } result ? result.Value : null;
}
