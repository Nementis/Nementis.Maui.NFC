# Nementis.Maui.NFC.ReferenceApp

The comprehensive .NET 10 MAUI **Android/iOS** consumer of the library. This is a
developer workbench for authorized disposable tags, not a credential-reading
product or an assertion that all phones support every native technology.

## Architecture

`MauiProgram` registers the library once, the completion observer before its
execution engine resolves, window-local view models, native option factories
and a Shell consent boundary. `AppShell` provides named `diagnostics` and
`workbench` routes and defers navigation until the previous scan/lease release
finishes. Window destruction drains the same ownership.

`WorkbenchViewModel` uses CommunityToolkit.Mvvm `ObservableObject`,
`AsyncRelayCommand` and `RelayCommand`. It has no MAUI dependency and can be
executed by the pure test host. The views contain compiled bindings and no NFC
operation logic. `PortableOperations` is a contract-only operation catalog;
`AndroidOperations` uses only the Android target's public extension surface.
`ScanConfiguration` builds immutable requests; it never mutates active native
configuration behind the user. Source-linked helpers from SimpleApp only
format results, parse inputs and track asynchronous ownership; its pages and
executable are not referenced.

Shell, page and window event handlers are synchronous and run their work with
`Examples/Shared/SampleEvents.cs`, which reports an unexpected exception (alert,
launch log or debug log) instead of letting an `async void` method terminate the
app. `VSTHRD100` and `VSTHRD101` are build errors in this project.

## First workflow

1. Inspect **Diagnostics** without scanning. Read implementation, availability,
   cancellation, configuration and experimental-evidence limitations separately.
2. Open **Workbench**, keep Tag mode and broad polling, select **NDEF / Live
   read**, enable **Run once on discovery**, then start. No write occurs.
3. For an explicit write, select text/UTF-16/URI/full-message input, supply the
   exact fields and `yes`/`no` verification policy. Confirm replacement before
   the reader/sheet opens. Hold one disposable tag in range until completion.

The same portable NDEF operations execute on both platforms. On iOS keep
**Run once on discovery** enabled: all parameters and mutation consent must be
ready before Core NFC presents its sheet. Choose `IosNdefSession` with Ndef
intent for NDEF-only presentation, or `IosTagSession` for tag/protocol discovery.
ISO 7816 requires your permitted AIDs in the host Info.plist. The repo deliberately
provides no arbitrary AID/system-code list, native command or production key.
FeliCa polling also requires host system codes even though its portable iOS
command mapping is not implemented. Missing configuration remains actionable,
not silently broadened. Reconfiguration on iOS requires Stop and a new user start.

On Android, disable **Run once on discovery** for manual exploration. Start,
discover a tag, then explicitly run selected operations. Each workflow
releases its leases before the next button action; Classic authentication and
APDU selection are retained **within** their selected multi-command workflow.
They are not retained across arbitrary button clicks.

**Completion events** selects outcome consumption, not an additional operation.
Session submission exposes early correlation through `INfcOperationSubmitter`
where available. The operation task is still awaited for lifetime and faults.
The observer receives the original result, correlated by operation ID and
reference identity before presentation; other windows' outcomes are not shown.
Both styles retain data provenance, error codes, mutation, verification and
cleanup independently. Native release exceptions block further acquisition.

## Feature workbench

| Area | Workflows |
|---|---|
| Discovery | Ndef/Tag/Technology; incompatible-tag policy; exact any-of protocols; actual effective/backend/state reports; start, cancellation, stop, explicit reconfigure and tag invalidation. |
| Android transport | Reader versus foreground dispatch; A/B/F/V/Barcode polling; skip-NDEF, sound, presence delay; independent MIME/URI alternatives and OR-of-AND technology groups. |
| Entry | Explicit initial-intent buffering and subscribed dispatch drain; library-managed OnNewIntent/lifecycle, never background scanning. |
| NDEF | Cached snapshot versus live read; status; UTF-8/UTF-16 text, URI, full binary/multi-record/TNF/type/ID message writes; optional verification; separate permanent read-only request. |
| ISO 7816 | Exact command/limit query, one-shot APDU and retained two-command workflow, second command only on an explicit first status word. No 61xx/6Cxx replay. |
| ISO 15693 | Exact limits; addressed single-block read/write and manufacturer custom command; flags/errors/data preserved. |
| FeliCa | Exact limits; ordered multi-service/multi-block read/write without encryption; both native status flags preserved. Enter semantic service codes, not little-endian wire bytes. |
| Portable MIFARE | Exact limits, four-page Ultralight read and separately confirmed single-page write. No portable Classic claim. |
| Android raw/native | Select an exact ISO-DEP/A/B/F/V/Classic/Ultralight transport; metadata/limits/native timeout, independent software deadline, raw exchange, scoped native command and explicit close/disposal. A separate Ndef lease shows native-only type and connected/cached metadata without escaping the binding. |
| Android Classic | Geometry/address mappings; explicit key A/B authentication; block read/write; increment/decrement/restore plus explicitly selected transfer destination on the same lease. |
| Android Ultralight/Barcode | Native type hint, read-pages/write-page; barcode type/bytes remain discovery-only metadata. |
| Destructive/management | Separate format, format-and-lock, read-only and ignore/removal; guarded adapter/antenna/security/reader/observe/intent-preference metadata, state events, settings and explicit privileged-radio Unsupported results. |
| iOS presentation | Exact NDEF/tag backend, polling, alert/connected/multiple-tag messages, configured protocols, whole-session timeout/cancellation consequences. |

**All raw/APDU/custom/mutating operations require explicit consent.**
Manufacturer/trailer/value/lock page safety is your responsibility. The UI does
not certify that an address is safe. No default credentials, automatic
authentication, retry, application fragmentation, formatting fallback or
optimistic write-success notification is supplied.

For full NDEF input, enter an actual complete wire message; `D00000` represents
one explicit Empty record, not an empty list. To construct arbitrary records,
use `NfcNdefRecord`/`NfcNdefMessage` and `NfcNdefSerializer.Serialize`; the
consumer tests include a binary multi-record example with a record ID.

To try the Android workbench drain: switch **Receive entries automatically** off
on the Launch tab, let Android route a matching text/plain, HTTPS or advertised
technology tag to this app, choose foreground dispatch with manual discovery
mode, start, then tap **Deliver buffered Android entry**. Call again to see
`false` when empty. Initial data is not automatically executed. Production hosts
should narrow/remove these intentionally broad demonstration manifest filters.
Native removal notifications require the manual session to remain active;
an automatic one-shot workflow ends the session and removes the subscription.

### Launch probe tab (iOS background tag reading)

The **Launch** tab verifies the portable `NfcIntegrationOptions.LaunchEntry`
opt-in on a physical device. `MauiProgram` sets it from a persisted switch
(default on; a change applies on the next app start) with the filters of
`LaunchSetup.CreateOptions`. The tab lists every
capture with its outcome, cold/warm classification, entry id and record count,
plus the moment the first page was constructed, which proves capture preceded
the UI. It never prints the URI, payload or tag identifier. Entries are
untrusted input: a tag can be cloned or forged, so validate sensitive actions
server-side or with signed payloads.

`Services/LaunchFlow.cs` is the portable flow shown in the
[launch-from-tag guide](../../Documentation/how-to/Launch-From-Tag.md), whose C#
snippets are taken from it: `LaunchSetup` (opt-in filters),
`LaunchEntryReceiver` (takes the entry at startup from `App.OnStart` and on
`EntryAvailable`, logged as `RECEIVED`), `LaunchEntryRouting` (validates an
untrusted entry), `LaunchTagWriter` (the cross-platform launch tag layout with a capacity check and
optional lock, used by the workbench operation **NDEF / Write launch tag**) and
`LaunchContinuation` (`ContinueWithTagAsync` followed by a live read). The
**Receive entries automatically** switch stops the receiver, so entries stay
pending for **Take pending entry** or the Android workbench drain.

Android also declares an `ACTION_VIEW` `autoVerify` filter for
`https://mauitest.nementis.eu/nfc/*`; it needs `/.well-known/assetlinks.json` on that
domain to be verified. The tab's **Take pending entry** and **Continue with tag**
buttons exercise `TakePendingAsync` and `ContinueWithTagAsync` on both platforms and
log only the outcome, for launch-from-tag verification on physical devices
([results](../../Documentation/reference/Device-Validation.md)).

To test on iOS, `Platforms/iOS/Entitlements.plist` declares
`applinks:mauitest.nementis.eu?mode=developer`. That test domain serves
`/.well-known/apple-app-site-association` for
`H284LP5UHA.org.nementis.nfc.referenceapp` and paths `/nfc/*`. Sign with a
provisioning profile whose App ID has Associated Domains and NFC Tag Reading,
enable Developer Mode and **Settings > Developer > Associated Domains
Development** on the iPhone, and write an NDEF URI record
`https://mauitest.nementis.eu/nfc/test` to a disposable tag. With another Team ID
or bundle ID, replace the domain and host your own file. Then follow the
numbered steps shown on the tab (cold, warm, duplicate, opt-out, ordinary deep link,
no session started). Opening the same URL from Safari or Messages is an ordinary
deep link: the probe reports `IGNORED` and buffers no entry.

When the app is not installed, iOS opens the universal link in Safari instead of
the store (Android's AAR does not apply on iOS). Serve
`Web/nfc/index.html` at the same path to offer the App Store Smart App Banner and
the Play Store link. Replace its `APP_STORE_ID` and `ANDROID_PACKAGE` placeholders
before deploying. See [iOS simulations and limits](../../Documentation/how-to/Launch-From-Tag.md#ios-simulations-and-limits).

## Host and verification

Android permission and optional NFC hardware are declared in AndroidManifest.
The host explicitly disables cleartext network traffic, including on older
supported Android versions; NFC tag transport does not require HTTP.
The activity is exported/SingleTop and supplies separate MIME/HTTPS/technology
filters plus a native technology XML resource. `UseNfc` owns lifecycle forwarding;
do not add a competing manual OnNewIntent scanner.

iOS declares usage text, TAG entitlements and privacy-manifest reasons used by
MAUI/.NET. Configure signing and permitted protocol identifiers for your own
tags. Simulator/Windows compilation does not exercise Core NFC RF or certify
provisioning.

Run `dotnet test .\Examples\Nementis.Maui.NFC.ReferenceApp.Tests\Nementis.Maui.NFC.ReferenceApp.Tests.csproj`
from the repository root; [Build and test](../../CONTRIBUTING.md#build-and-test) lists the other commands.
The reference tests execute production option builders, portable consumers and
view-model commands, and verify the production Android manifest's explicit
cleartext-traffic prohibition. Their explicit boundary doubles are test-only, not an
unsupported-platform implementation. RF, authentication, irreversible tag
effects, actual native presentation, signed macOS/iPhone and release/package
evidence remain separate device/release gates.
