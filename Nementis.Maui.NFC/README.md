# Nementis.Maui.NFC

The library project: headless portable contracts, the Android and iOS providers and capability-oriented native
extensions. There are no desktop success stubs: unsupported targets report typed Unsupported results.

| Project | Content |
|---|---|
| Nementis.Maui.NFC.Contracts | Portable, MAUI-free contracts: results, effects, immutable tag and NDEF snapshots, codecs and capability reports. |
| Nementis.Maui.NFC | Registration, the single coordinator, the Android and iOS providers and the AndroidExtensions/IosExtensions contracts. |

The [SimpleApp](../Examples/Nementis.Maui.NFC.SimpleApp/README.md) has focused pages for portable NDEF,
Android-only raw and native access, typed Android MIFARE, destructive and management operations, and the iOS
Core NFC baseline. The [reference app](../Examples/Nementis.Maui.NFC.ReferenceApp/README.md) is the complete
Android/iOS workbench.

## Headless integration

Register the single coordinator with `builder.UseNfc()` in a MAUI host, or `services.AddNfc()` in a headless
host, using `Nementis.Maui.NFC.Configuration`. Registration is idempotent and does not start scanning or require
an activity. Sessions, tags and connections have one owner at a time; see [ownership](../Documentation/explanation/Ownership.md),
[cancellation](../Documentation/explanation/Cancellation.md) and [quarantine](../Documentation/explanation/Quarantine.md).

## Platform support

| Area | Android | iOS |
|---|---|---|
| Discovery | Reader mode (default) and foreground dispatch under the same exclusive owner, with opt-in intent entry and native MIME/URI/technology filters | User-initiated Core NFC sessions with the system sheet |
| NDEF | Status, live read, write with verification, read-only conversion, formatting and format-and-lock with an initial message | Status, live read, write with verification, read-only conversion; no formatting |
| Raw technologies | ISO-DEP, NFC-A/B/F/V and optional MIFARE exchanges, typed metadata and native timeouts; no automatic replay or fragmentation | Not available |
| MIFARE | Classic A/B authentication with explicit keys (cleared after use), blocks, values and transfers; Ultralight page reads and writes; barcode metadata | Ultralight commands |
| Portable protocols | ISO 7816 APDUs; ISO 15693, FeliCa and MIFARE Ultralight views | ISO 7816 APDUs to configured AIDs; ISO 15693, FeliCa and MIFARE Ultralight views |
| Management | Adapter-state observation, settings navigation, ignore and removal; no privileged radio control | Not available |

The [generated capability matrix](../Documentation/reference/Capability-Matrix.md) is the exact, per-feature list,
including experimental status. Destructive operations are separately named and capability-gated, never write
fallbacks.

## Shared capabilities and diagnostics

The same initialization code can read `INfcService.Capabilities` and subscribe
to `CapabilitiesChanged` on either platform, without platform casts, scanning,
an activity, a system sheet or tag I/O. Each feature independently reports
implementation (`Native`, `Adapted`, `NotImplemented`, `UnsupportedByPlatform`),
availability, stable reason code and cancellation mechanism. Ordinary native
NDEF remains `Native`; ISO 15693/FeliCa framing translation is `Adapted`.
The capability matrix is generated from these reports, and CI fails when it is stale.

`NfcCapabilitySnapshot.Discovery` lists implemented backends, exact portable
filter application, system-UI requirements and discovery data/status provenance.
Before a session it describes defaults; during an owned session it reflects the
effective backend/filter/inspection policy. Android messages/status are cached
when supplied; iOS discovery status is a captured snapshot and discovery does
not implicitly read a message. Explicit NDEF reads return live provenance.

`Diagnostics` contains immutable, deduplicated, deterministically ordered
`NfcCapabilityDiagnostic` values. `Limitation` describes behavior;
`ConfigurationRequired` identifies a known missing/malformed host requirement;
`RequiresValidation` explicitly declines to certify signing or experimental
device support. Codes are stable localization keys, not localized user text.
iOS usage text, TAG declaration, AIDs and FeliCa system codes are inspectable,
but declared entitlements **never certify the signed provisioning profile**.
Native radio/security failures remain visible until an explicitly requested
reader actually activates; correcting configuration permits a new
`StartSessionAsync` attempt, not an automatic sheet restart.

Service reports do not publish capacities or command lengths as radio-wide
guarantees. Inspect `INfcTag.Capabilities` and use `QueryStatusAsync` or a
protocol view's `QueryCapabilitiesAsync` for actual per-tag/per-command limits.
`SessionRequired`, `TagRequired`, `TagUnsupported` and `TagInvalidated` do not
change implementation support. A held connection reports Busy; suspension and
cleanup quarantine remain distinct. Previously returned snapshots never mutate.
Semantic comparison includes diagnostics and discovery behavior, so equal
reconstructed collections do not produce duplicate events; a diagnostics-only
change does. Events retain committed immutable previous/current values.

Android cancellation closes the connection; iOS cancellation invalidates the
entire native session. Neither mechanism guarantees rollback of a transmitted
write. The physical-device results are listed in
[device validation](../Documentation/reference/Device-Validation.md).

## Portable NDEF data

`Nementis.Maui.NFC.Contracts` provides copied, immutable tag/message snapshots,
strict NDEF wire parsing/serialization and Text/URI RTD codecs without MAUI or
native dependencies:

```csharp
using Nementis.Maui.NFC;

var message = new NfcNdefMessage([
    NfcNdefRtd.CreateTextRecord("Hello", "en"),
    NfcNdefRtd.CreateUriRecord("https://www.example.com")
]);
int canonicalLength = NfcNdefSerializer.GetSerializedLength(message);
byte[] bytes = NfcNdefSerializer.Serialize(message);
var parsed = NfcNdefSerializer.Deserialize(bytes);
if (parsed.IsSuccess) {
    var text = NfcNdefRtd.DecodeTextRecord(parsed.Value.Records[0]);
    if (text.IsSuccess) {
        Console.WriteLine(text.Value.Text);
    }
    else {
        Console.WriteLine(text.Error!.ReasonCode);
    }
}
else {
    Console.WriteLine(parsed.Error!.ReasonCode);
}
```

Received malformed NDEF/RTD data returns a typed `InvalidData` result; invalid
creation/serialization arguments throw .NET argument exceptions. Serialization
requires at least one record: an empty list is not an implicit erase or format
request. Binary payloads remain binary. Valid chunked input becomes logical
records and serializes canonically without chunks.

The example above is shared data/codec functionality, not an RF operation.
Native providers preserve cached/live provenance, use their actual serialized
capacity limits and report mutation/verification effects independently; see
[write an NDEF message and verify it](../Documentation/how-to/Write-NDEF-With-Verification.md).

## Launch from a tag

A tag whose first record is an `https` link of your domain can open the app on
Android and iOS, cold or warm. Opt in once with `NfcIntegrationOptions.LaunchEntry`,
then read the entry in shared code with `INfcLaunchEntryService.TakePendingAsync`
at startup and on `EntryAvailable`. Most failures come from host configuration
(Associated Domains, `apple-app-site-association`, Android intent filters,
`assetlinks.json`) and are silent: the link opens in the browser. Follow the
[launch-from-tag guide](https://github.com/Nementis/Nementis.Maui.NFC/blob/main/Documentation/how-to/Launch-From-Tag.md) for the setup, tag
layout, guarantees, diagnostics reference and troubleshooting. Expected parity:

| Behavior | Android | iOS | Uniform result |
|---|---|---|---|
| Opt-in | `LaunchEntry` (or `EnableIntentLaunch`) | `LaunchEntry` | Same code |
| Cold and warm entry | Intents | `NSUserActivity` | Same `NfcLaunchEntry` and service |
| Launch by `https` URI first record | Yes | Yes (universal link) | Same, with the launch tag layout |
| Launch by MIME type | Yes (manifest) | No; content filter after URI launch | Simulated (content filter) |
| Launch by tech list / any tag | Yes | No | Android-only (extensions) |
| Custom URL scheme | Yes | No | Android-only; diagnostic on iOS |
| User confirmation | None (chooser if ambiguous) | Notification tap, unlock | Documented difference |
| Data | All messages, UID, technologies | One message | Portable: first message + URI; rest in Android details |
| Use the tag after entry | Native handle | Re-tap in a new session | Same API (`ContinueWithTagAsync`) |
| App not installed | AAR → Play Store | Safari → web fallback page | Simulated (store or web fallback) |
| Active session present | Session gets the tag | Background reading disabled | Same rule (no entry during a session) |
| Continuous background scanning | No | No | Non-goal |
