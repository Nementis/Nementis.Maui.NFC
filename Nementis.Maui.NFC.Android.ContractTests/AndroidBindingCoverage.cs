using System.Runtime.Versioning;
using Android.App;
using Android.Content;
using Android.Nfc;
using Android.Nfc.Tech;

namespace Nementis.Maui.NFC.Tests.Consumers;

/// <summary>
///   Contains compile-only probes of Android NFC binding signatures and API-level availability annotations.
///   These methods are not test workflows and must not be executed as hardware checks.
/// </summary>
/// <remarks>
///   Several probes contain writes, formatting, read-only conversion or controller changes solely to verify signatures.
///   They deliberately omit runtime ownership, consent and cleanup orchestration and are unsafe to run as examples.
/// </remarks>
public static class AndroidBindingCoverage {
  private sealed class TechnologyBindings {
    public required Tag Tag { get; init; }
    public required Ndef Ndef { get; init; }
    public required NdefFormatable Formatable { get; init; }
    public required NdefMessage Message { get; init; }
    public required IsoDep IsoDep { get; init; }
    public required NfcA NfcA { get; init; }
    public required NfcB NfcB { get; init; }
    public required NfcF NfcF { get; init; }
    public required NfcV NfcV { get; init; }
    public required MifareClassic MifareClassic { get; init; }
    public required MifareUltralight MifareUltralight { get; init; }
    public required NfcBarcode Barcode { get; init; }
    public required byte[] Data { get; init; }
  }

  /// <summary>Checks native NDEF construction, byte access, serialization and convenience-factory signatures.</summary>
  /// <param name="message">A native message used to compile record enumeration and serialized-length access.</param>
  /// <param name="record">A native record used to compile type, identifier, payload and conversion access.</param>
  /// <param name="data">Placeholder bytes used to type-check native constructors and binary record factories.</param>
  public static void NdefRecords(NdefMessage message, NdefRecord record, byte[] data) {
    _ = new NdefMessage(data);
    _ = new NdefMessage([record]);
    _ = new NdefRecord(NdefRecord.TnfUnknown, [], [], data);
    _ = message.GetRecords();
    _ = message.ByteArrayLength;
    _ = message.ToByteArray();
    _ = record.Tnf;
    _ = record.GetTypeInfo();
    _ = record.GetId();
    _ = record.GetPayload();
    _ = NdefRecord.CreateTextRecord("en", "text");
    _ = NdefRecord.CreateUri("https://example.org");
    _ = NdefRecord.CreateMime("application/octet-stream", data);
    _ = NdefRecord.CreateExternal("example.org", "record", data);
    _ = NdefRecord.CreateApplicationRecord("org.example.app");
    _ = record.ToMimeType();
    _ = record.ToUri();
  }

  /// <summary>
  ///   Checks tag metadata, connection, raw transport, NDEF and MIFARE method families against the selected binding.
  ///   This signature probe contains destructive operations and is never a runnable technology workflow.
  /// </summary>
  /// <param name="bindings">
  ///   The grouped native binding objects and placeholder bytes used solely for compile-time type checking.
  ///   The probe does not execute these references as a hardware workflow.
  /// </param>
  private static void Technologies(TechnologyBindings bindings) {
    var tag = bindings.Tag;
    var ndef = bindings.Ndef;
    var formatable = bindings.Formatable;
    var message = bindings.Message;
    var isoDep = bindings.IsoDep;
    var a = bindings.NfcA;
    var b = bindings.NfcB;
    var f = bindings.NfcF;
    var v = bindings.NfcV;
    var classic = bindings.MifareClassic;
    var ultralight = bindings.MifareUltralight;
    var barcode = bindings.Barcode;
    var data = bindings.Data;
    _ = tag.GetId();
    _ = tag.GetTechList();
    ITagTechnology technology = isoDep;
    technology.Connect();
    _ = technology.IsConnected;
    _ = technology.Tag;
    technology.Close();
    _ = Ndef.Get(tag);
    _ = ndef.CachedNdefMessage;
    _ = ndef.NdefMessage;
    _ = ndef.IsWritable;
    _ = ndef.MaxSize;
    _ = ndef.Type;
    ndef.WriteNdefMessage(message);
    _ = ndef.CanMakeReadOnly();
    _ = ndef.MakeReadOnly();
    _ = NdefFormatable.Get(tag);
    formatable.Format(message);
    formatable.FormatReadOnly(message);
    _ = IsoDep.Get(tag);
    _ = isoDep.GetHistoricalBytes();
    _ = isoDep.GetHiLayerResponse();
    _ = isoDep.IsExtendedLengthApduSupported;
    _ = isoDep.MaxTransceiveLength;
    var isoDepTimeout = isoDep.Timeout;
    isoDep.Timeout = isoDepTimeout;
    _ = isoDep.Transceive(data);
    _ = NfcA.Get(tag);
    _ = a.GetAtqa();
    _ = a.Sak;
    _ = a.MaxTransceiveLength;
    var nfcATimeout = a.Timeout;
    a.Timeout = nfcATimeout;
    _ = a.Transceive(data);
    _ = NfcB.Get(tag);
    _ = b.GetApplicationData();
    _ = b.GetProtocolInfo();
    _ = b.MaxTransceiveLength;
    _ = b.Transceive(data);
    _ = NfcF.Get(tag);
    _ = f.GetManufacturer();
    _ = f.GetSystemCode();
    _ = f.MaxTransceiveLength;
    var nfcFTimeout = f.Timeout;
    f.Timeout = nfcFTimeout;
    _ = f.Transceive(data);
    _ = NfcV.Get(tag);
    _ = v.DsfId;
    _ = v.ResponseFlags;
    _ = v.MaxTransceiveLength;
    _ = v.Transceive(data);
    _ = MifareClassic.Get(tag);
    _ = classic.Type;
    _ = classic.Size;
    _ = classic.BlockCount;
    _ = classic.SectorCount;
    _ = classic.BlockToSector(0);
    _ = classic.SectorToBlock(0);
    _ = classic.GetBlockCountInSector(0);
    _ = classic.AuthenticateSectorWithKeyA(0, data);
    _ = classic.AuthenticateSectorWithKeyB(0, data);
    _ = classic.ReadBlock(0);
    classic.WriteBlock(0, data);
    classic.Increment(0, 1);
    classic.Decrement(0, 1);
    classic.Restore(0);
    classic.Transfer(0);
    var classicTimeout = classic.Timeout;
    classic.Timeout = classicTimeout;
    _ = classic.MaxTransceiveLength;
    _ = classic.Transceive(data);
    _ = MifareUltralight.Get(tag);
    _ = ultralight.Type;
    _ = ultralight.ReadPages(0);
    ultralight.WritePage(0, data);
    var ultralightTimeout = ultralight.Timeout;
    ultralight.Timeout = ultralightTimeout;
    _ = ultralight.MaxTransceiveLength;
    _ = ultralight.Transceive(data);
    _ = NfcBarcode.Get(tag);
    _ = barcode.Type;
    _ = barcode.GetBarcode();
  }

  /// <summary>Checks reader-mode, foreground-dispatch and ignore/removal signatures available at the baseline API level.</summary>
  /// <param name="adapter">The native NFC adapter whose discovery signatures are checked.</param>
  /// <param name="activity">The activity argument required by reader mode and foreground dispatch.</param>
  /// <param name="pendingIntent">The pending intent argument required by foreground dispatch.</param>
  /// <param name="callback">The retained reader callback argument accepted by reader mode.</param>
  /// <param name="tag">The native tag argument accepted by ignore/debounce.</param>
  /// <param name="listener">The removal-listener argument accepted by ignore/debounce.</param>
  public static void Discovery(NfcAdapter adapter, Activity activity, PendingIntent pendingIntent,
    NfcAdapter.IReaderCallback callback, Tag tag, NfcAdapter.IOnTagRemovedListener listener) {
    _ = NfcAdapter.GetDefaultAdapter(activity);
    _ = adapter.IsEnabled;
    adapter.EnableReaderMode(activity, callback,
      NfcReaderFlags.NfcA | NfcReaderFlags.NfcB | NfcReaderFlags.NfcF | NfcReaderFlags.NfcV, null);
    adapter.DisableReaderMode(activity);
    adapter.EnableForegroundDispatch(activity, pendingIntent, [], []);
    adapter.DisableForegroundDispatch(activity);
    _ = adapter.Ignore(tag, 250, listener, null);
    _ = NfcAdapter.ExtraReaderPresenceCheckDelay;
  }

  /// <summary>Checks API 34 antenna information and antenna-coordinate property signatures.</summary>
  /// <param name="adapter">The adapter used to compile optional antenna metadata access.</param>
  [SupportedOSPlatform("android34.0")]
  public static void Antenna(NfcAdapter adapter) {
    var info = adapter.NfcAntennaInfo;
    if (info is not null) {
      _ = info.DeviceWidth;
      _ = info.DeviceHeight;
      _ = info.IsDeviceFoldable;
      foreach (var antenna in info.AvailableNfcAntennas) {
        _ = antenna.LocationX;
        _ = antenna.LocationY;
      }
    }
  }

  /// <summary>Checks API 35 reader-option, observe-mode and discovery-technology signatures without claiming runtime permission.</summary>
  /// <param name="adapter">The adapter exposing the versioned state and controller APIs.</param>
  /// <param name="activity">The activity argument required for discovery-technology changes.</param>
  [SupportedOSPlatform("android35.0")]
  public static void Versioned(NfcAdapter adapter, Activity activity) {
    _ = adapter.IsReaderOptionSupported;
    _ = adapter.IsReaderOptionEnabled;
    _ = adapter.IsObserveModeSupported;
    _ = adapter.IsObserveModeEnabled;
    _ = adapter.SetObserveModeEnabled(false);
    adapter.SetDiscoveryTechnology(activity, NfcReaderFlags.NfcA, NfcListenFlags.NfcPassiveA);
    adapter.ResetDiscoveryTechnology(activity);
  }

  /// <summary>Checks API 36 intent-preference and privileged radio-control
  ///   bindings; availability does not grant ordinary-app access.</summary>
  /// <param name="adapter">The adapter exposing user intent preferences and restricted enable/disable methods.</param>
  [SupportedOSPlatform("android36.0")]
  public static void IntentPreferencesAndPrivilegedRadioControl(NfcAdapter adapter) {
    _ = adapter.IsTagIntentAppPreferenceSupported;
    _ = adapter.IsTagIntentAllowed;
    _ = NfcAdapter.ActionChangeTagIntentPreference;
    _ = adapter.Enable();
    _ = adapter.Disable();
  }

  /// <summary>Checks API 29 secure-NFC support and enabled-state information without changing configuration.</summary>
  /// <param name="adapter">The adapter exposing secure-NFC diagnostic properties.</param>
  [SupportedOSPlatform("android29.0")]
  public static void SecureNfcInformation(NfcAdapter adapter) {
    _ = adapter.IsSecureNfcSupported;
    _ = adapter.IsSecureNfcEnabled;
  }

  /// <summary>Checks the API 31 mutable pending-intent flag used by NFC fill-in delivery.</summary>
  /// <param name="activity">The activity context passed to the pending-intent factory.</param>
  /// <param name="intent">The intent used only to verify the native factory signature.</param>
  /// <returns>The native factory result if invoked; this compile-only probe does not validate intent routing.</returns>
  [SupportedOSPlatform("android31.0")]
  public static PendingIntent? MutablePendingIntent(Activity activity, Intent intent) =>
    PendingIntent.GetActivity(activity, 1, intent, PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Mutable);

  /// <summary>Checks API 33 typed tag parcelable extraction, receiver export flags and the NFC settings action.</summary>
  /// <param name="context">The context argument used to compile receiver registration.</param>
  /// <param name="intent">The intent argument used to compile typed NFC tag extraction.</param>
  /// <param name="receiver">The receiver argument used to compile explicit non-exported registration.</param>
  [SupportedOSPlatform("android33.0")]
  public static void IntentDelivery(Context context, Intent intent, BroadcastReceiver receiver) {
    _ = (Tag?)intent.GetParcelableExtra(NfcAdapter.ExtraTag, Java.Lang.Class.FromType(typeof(Tag)));
    _ = context.RegisterReceiver(receiver,
      new IntentFilter(NfcAdapter.ActionAdapterStateChanged), ReceiverFlags.NotExported);
    _ = global::Android.Provider.Settings.ActionNfcSettings;
  }
}
