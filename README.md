# Nementis.Maui.NFC

<img src="https://raw.githubusercontent.com/Nementis/Nementis.Maui.NFC/main/Assets/icon.png" alt="Nementis.Maui.NFC logo" width="128" height="128">

A .NET 10, headless MAUI NFC reader/writer library with portable NDEF and
protocol contracts, Android technology extensions, explicit scan/connection
ownership, and truthful capability reports. The public history starts at
version 2 because the library evolves an internal first version that was never
released. The physical-device results behind each feature are listed in
[device validation](https://github.com/Nementis/Nementis.Maui.NFC/blob/main/Documentation/reference/Device-Validation.md).

The [documentation](https://github.com/Nementis/Nementis.Maui.NFC/blob/main/Documentation/README.md) is organized
into tutorials, how-to guides, reference and explanations, and is published at
[mauinfc.nementis.eu](https://mauinfc.nementis.eu); start with
[your first NDEF scan](https://github.com/Nementis/Nementis.Maui.NFC/blob/main/Documentation/tutorials/First-NDEF-Scan.md).

## Consumers

| Consumer | Purpose |
|---|---|
| [SimpleApp](https://github.com/Nementis/Nementis.Maui.NFC/blob/main/Examples/Nementis.Maui.NFC.SimpleApp/README.md) | Lightweight, focused code-behind examples. Start with portable status/live read/confirmed text write; an optional observer displays the same read completion without another submission. |
| [Nementis.Maui.NFC.ReferenceApp](https://github.com/Nementis/Nementis.Maui.NFC/blob/main/Examples/Nementis.Maui.NFC.ReferenceApp/README.md) | Complete Android/iOS feature workbench using **CommunityToolkit.Mvvm**, dependency injection, compiled bindings and **Shell**. Prepared operations work before the Core NFC sheet covers app controls. |
| [Independent contract host](https://github.com/Nementis/Nementis.Maui.NFC/blob/main/Nementis.Maui.NFC.UnitTests/Consumers/NdefWorkflow.cs) | Shared read/verified-write workflow compiled without sample UI; also compiled by the Android contract host. |

Both apps reference the production library, not one another's executable or
an alternate scanner. They share only small source-linked presentation/input
helpers and a completion observer. The reference app has independent
contract-based workflows and testable view-model ownership.

The repository includes [credential-free package, Release, AOT and trimming
validation](https://github.com/Nementis/Nementis.Maui.NFC/blob/main/Documentation/Toolchain-and-Release-Validation.md).
SimpleApp can switch to the locally built NuGet package using `NfcPackageVersion`;
its idle menu shows the loaded build and dependency mode without claiming RF
verification. Validation never publishes a package.

Local development uses globally installed **.NET SDK 10.0.115** with workload
set **10.0.105** (iOS 26.2, **Xcode 26.2**, compatible with Intel Macs); GitHub Actions
uses **10.0.403** with a separate pinned workload set and **Xcode 26.6**, not
Xcode 27. See the [toolchain configuration](https://github.com/Nementis/Nementis.Maui.NFC/blob/main/Documentation/Toolchain-and-Release-Validation.md#toolchain-configuration)
for workload pins, global installation and paired-Mac requirements.

## Integrate

Reference `Nementis.Maui.NFC` and use `Nementis.Maui.NFC.Configuration`:

```csharp
builder.UseMauiApp<App>().UseNfc();
```

Inject `INfcService`. Inspect `Capabilities` without an activity or native
prompt. Start one user-owned `StartSessionAsync(new NfcScanOptions(), token)`,
check its typed result, then `await using` the returned session. Subscribe to
`TagDiscovered`, obtain `tag.GetProtocol<INfcNdefTag>()`, and explicitly await
`ReadAsync` or `WriteAsync(message, new(VerifyAfterWrite: true), token)`.
Unsubscribe in `finally`. The independent contract host above shows this
complete lifetime, including discovery cancellation and session invalidation.

For the common "one tap, one operation" case, `ScanOnceAsync`
starts the session, runs your operation on the first discovered tag and always
closes the session, with the same outcome on Android and iOS:

```csharp
var prompt = new NfcScanPrompt(Scanning: "Hold your tag near the phone.",
  Success: "Tag read.", Failure: "The tag could not be read.");
var read = await nfc.ScanOnceAsync(new NfcScanOptions { Prompt = prompt },
  (tag, token) => tag.GetProtocol<INfcNdefTag>() is { } ndef
    ? ndef.ReadAsync(token)
    : Task.FromResult(NfcResult<NfcNdefData>.Failure(
        NfcOperationContext.Create(tag.SessionId, tag.Id),
        new(NfcErrorCode.Unsupported, "app.ndef.missing"))),
  TimeSpan.FromSeconds(30), cancellationToken);
```

A write returns `NfcResult`, so map it to a value, for example
`NfcResult<bool>.Success(write.Context, true, write.Effects)` on success and
`NfcResult<bool>.Failure(write.Context, write.Error!, write.Effects)` otherwise.
Cancellation and the optional timeout end the whole workflow on both platforms
with a typed `Cancelled` or `Timeout` result (`ScanOnceAsync` reason codes
`scanOnce.cancelled` and `scanOnce.timeout`). Operation effects are always
preserved, and a cleanup failure is added as `Effects.CleanupError`. Exceptions
thrown by the operation are rethrown after the session is closed. iOS closes
the system sheet with `Prompt.Success`, or with `Prompt.Failure` using error
styling; Android raises the same text through `INfcPromptSession.PromptUpdated`
for the host to render. Keep using `StartSessionAsync` for multi-tag,
long-running or reconfigured flows, or to update the prompt between steps.
Sessions created by the library also implement `INfcCompletableSession`, so a
custom flow can close with the same final message.

Android hosts need the `android.permission.NFC` manifest permission and
appropriate hardware declaration. Reader mode needs no NFC launch filters.
Dispatch/system entry requires explicit host routing and launch mode; see
the reference host's manifest, activity and technology XML.

iOS hosts need usage text, the **TAG** entitlement, matching signing/
provisioning and a supported physical iPhone. Declare `ReaderSessionFormats =
["TAG"]` with `IosNfcIntegrationOptions`; declarations do not certify signed
authorization. Configure only your permitted ISO 7816 AIDs/FeliCa system codes
in Info.plist. Neither sample includes guessed identifiers or credentials.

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

## Behavioral guarantees and limits

Discovery intent/filtering is not operation authorization. A snapshot is not a
connection, and an identifier cannot revive an expired discovery. Android reader
mode and foreground dispatch share one owner. Retained connections preserve
authentication/selection, are exclusive, and must be asynchronously disposed.

Expected failures, including cancellation, are typed `NfcResult` outcomes.
Inspect mutation, verification and cleanup separately: a failed verification
does not undo a completed write; `OutcomeUnknown` must never be automatically
replayed. Formatting/locking are separate, explicitly confirmed operations.
An unresolved disposal failure blocks further acquisition, not fake success.

ISO 7816 preserves SW1/SW2 without hidden replay. ISO 15693 and FeliCa
commands are experimental on Android and iOS pending device evidence; portable
Ultralight commands were confirmed on Android and iOS devices and are
no longer experimental. iOS does **not** support NDEF formatting. Android raw
technology/Classic/format/ignore/settings remain platform-specific. The
[generated capability matrix](https://github.com/Nementis/Nementis.Maui.NFC/blob/main/Documentation/reference/Capability-Matrix.md)
lists the exact support per platform. Tag emulation (HCE), payments, secure
elements, privileged radio control and continuous background scanning are
outside this baseline; unsupported features are reported, never emulated.

See the
[contracts reference](https://github.com/Nementis/Nementis.Maui.NFC/blob/main/Documentation/reference/Contracts.md)
for the portable types.
