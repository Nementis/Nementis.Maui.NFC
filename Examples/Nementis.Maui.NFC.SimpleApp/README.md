# NFC Simple App

A small multi-page .NET 10 MAUI example targeting **Android and iOS only**.
The portable example uses the same `INfcService`, scan options, events,
snapshots and NDEF codecs on both targets. A separate Android-only page
demonstrates raw technologies and exclusive native borrowing.
A third focused Android page demonstrates typed MIFARE workflows and
metadata-only barcode discovery.
A fourth Android page demonstrates explicitly confirmed destructive
operations, native ignore/removal and public adapter management.
A portable protocol page demonstrates structured retained APDUs, addressed
ISO 15693 commands, FeliCa without encryption and Ultralight page operations.
The iOS page prepares NDEF/status/write-verification, confirmed
permanent read-only conversion or configured-AID APDU operations before opening the system sheet, then executes from discovery.
The idle menu shows a shared initialization diagnostics report, and every scan
page shows a separate current-tag capability report.
The project references the library source by default so it evolves with the
library. It also supports an exact `NfcPackageVersion` to use only the
locally built NuGet package; no library ProjectReference remains in that mode.
The idle menu shows the loaded library version and actual dependency mode,
with independent Android and cross-platform hardware sign-off gates explicitly
open. It does not infer RF validation from capabilities or build success.
See [toolchain and release validation](../../Documentation/Toolchain-and-Release-Validation.md) for clean-package
commands, AOT/trimming builds and CI, and [device validation](../../Documentation/reference/Device-Validation.md)
for physical-device results.
Its assembly name is `Nementis.Maui.NFC.SimpleApp`.

The basic workflows include an optional **completion observer** for the
portable live read. The checkbox changes presentation only:
one `ReadAsync` is submitted and awaited, its original result is forwarded by
the registered observer, and the scoped handler is removed in `finally`.
For configurable discovery backends, initial intent entry, reconfiguration,
full binary/multi-record input and a Shell/CommunityToolkit.Mvvm architecture,
use the separate [Nementis.Maui.NFC.ReferenceApp](../Nementis.Maui.NFC.ReferenceApp/README.md).

## Start here

- `MauiProgram.cs`: register the library once with `builder.UseNfc()` and inject
  `INfcService` into the page. The library owns native lifecycle integration.
- `MainPage.xaml.cs`: an idle menu; open one focused example using standard
  `NavigationPage` navigation. Await the previous example's cleanup before
  opening another page. Inspect the same shared capabilities on Android/iOS
  without platform casts or native presentation; subscribe only while visible.
- `NfcScanPage.xaml.cs`: shared capabilities/discovery presentation, owned
  session subscriptions, current-tag invalidation and deterministic departure.
- `NdefPage.xaml.cs`: the portable example, with no Android imports. Query
  status, read live data and explicitly confirm a text write with verification.
- `ProtocolPage.xaml.cs`: portable semantic commands and exact support/limits,
  retained APDU selection across an explicitly supplied sequence, and separately
  confirmed writes/custom commands. No native types or raw-frame input.
- `ProtocolDisplay.cs`: semantic input validation and exact tag status/limit
  presentation, independently tested without UI or hardware.
- `IosSessionPage.xaml.cs`: preselect and confirm an operation before the system
  sheet covers app controls. Native discovery runs it once, then closes the
  sheet after completion. No AID, command or write data is prefilled.
- `IosSessionRequest.cs`: immutable pre-presentation input and consent policy,
  tested independently of UI and hardware.
- `AndroidRawPage.xaml.cs`: exact native technology selection, copied metadata,
  native/software timeout controls, confirmed raw frames and synchronous
  native borrowing through the same library connection gate.
- `AndroidMifarePage.xaml.cs`: explicit A/B authentication, native Classic
  geometry, block/value/transfer workflows, Ultralight multi-page reads and
  confirmed page writes. Barcode discovery bytes remain metadata-only.
- `MifareSampleInput.cs`: validate explicit native addresses, amounts and exact
  credential/block/page byte counts without choosing hidden defaults.
- `AndroidManagementPage.xaml.cs`: separately confirmed read-only, formatting
  and format-and-lock requests, native ignore/removal, guarded metadata and
  user settings navigation. No global raw adapter or privileged radio change.
- `AndroidManagementDisplay.cs`: exact feature gating, explicit debounce input
  and nullable versioned metadata presentation.
- `SampleWorkflow.cs`: a small UI-context ownership helper. Cancellation does
  not finish navigation until the workflow's asynchronous cleanup completes.
- `NfcDisplay.cs`: presentation only; decode Text/URI records using
  `NfcNdefRtd` and display other payloads as hex rather than assuming text.
- `AndroidRawDisplay.cs`: validate hexadecimal command/timeout input and
  display every implemented technology's metadata without inventing commands.

## Why separate pages?

Portable NDEF and Android raw/native access teach different contracts and have
different safety boundaries. Separate pages keep the portable workflow readable
without Android conditionals, and make the raw frame/native-object warnings
visible only where they apply. A shared scan page avoids duplicating lifecycle
code; no MVVM framework, Shell routes or second application NFC service is needed.
The library still owns the only NFC coordinator.

Choose an example, tap **Start scanning**, hold a tag near the device, then tap
**Stop scanning**. Go back to choose another example. The menu never scans.
Page departure cancels and awaits both the scan and any operation's cleanup;
opening another example also awaits that departure. No operational tag or
native connection is transferred between pages: discover a tag again there.

Event handlers are never `async void`: an exception escaping one terminates the
app, and this code is meant to be copied. Each handler stays synchronous and
passes its work to `RunHandler`, which uses `Examples/Shared/SampleEvents.cs`
to await it and show any unexpected exception on the page. The project treats
the analyzer rules `VSTHRD100` (async void method) and `VSTHRD101` (async
lambda for a void delegate) as build errors.

## Shared capability diagnostics

The menu's initialization report separates implementation support from current
availability, includes the actual cancellation mechanism, and lists default
backends, exact protocol filtering, system UI and discovery NDEF provenance.
During scanning, the page report reflects effective options (including skipped
NDEF inspection) and includes stable limitation codes. The current-tag report
is separate: support does not change just because the tag is absent, read-only,
busy or invalidated. Capacities and native command limits remain per operation,
not global radio guarantees.

`ConfigurationRequired` names known missing or malformed host configuration;
`RequiresValidation` does **not** certify native authorization. On iOS, declaring
TAG in the options does not verify signed entitlements/provisioning. Experimental
Android protocol sets are explicitly marked as needing validation. Diagnostics
and feature reasons are stable codes for host localization.

Correct reported configuration or radio problems before using **Retry
scanning after correcting configuration**. A retry is an explicit user request
through the same operation engine, not automatic native presentation or radio
enablement. Expected failures remain visible; unresolved cleanup still blocks
new acquisition. Menu/page subscriptions are removed on departure, and reports
never acquire a connection. Equal semantic refreshes do not produce new events.

## Portable NDEF workflow

The example uses `NfcDiscoveryMode.Tag` so non-NDEF tags are shown too.
NDEF inspection remains enabled by default. The screen shows the effective
backend/policy, lifecycle state, UID (when supplied), technologies, protocols,
NDEF support/capacity/writability, data provenance and records. URLs are displayed,
not automatically opened. Expected failures show their category, the portable
reason code and, when different, the detailed platform reason code, for example
`CapacityExceeded / portable.operation.capacityExceeded (ndef.write.capacity)`;
the same format is used for verification, cleanup, session-end errors and
capability reasons.

With an NDEF tag still in range, use **Query NDEF status** or **Read live NDEF**.
The discovery records remain visible separately from the live-read result.
Android status getters report **Cached** provenance even while connected;
their capacity and writability are not a guaranteed fresh RF preflight.
A live read reports **Live** provenance, including when no message is returned.
It never falls back to discovery data.

To demonstrate writing, use a **disposable tag**, edit the text and tap
**Write text...**. Confirm that replacing the entire message is intentional:
all existing records are replaced by one English Text RTD record. Verification
is enabled by default and can be disabled explicitly. The result shows mutation
disposition, verification and cleanup separately. A failed verification can
still mean **Mutation: Completed**. An **OutcomeUnknown** write may have changed
the tag; do not automatically retry. The portable page never formats or locks tags.
**Cancel NDEF operation** requests independent-close cancellation; stopping
scanning or leaving the page also ends the owned operations.

The session stays owned until Stop, page departure or session invalidation.
Startup can be cancelled with Stop. Background suspension and resumption are
handled by the library; old tag handles are not reused. The last immutable
snapshot stays visible after the session ends. A cleanup failure is reported
and further scans are disabled until the app restarts.

## Portable protocol page

Discover a tag, then query supported commands/native limits. Only actual
protocol views enable their buttons. APDUs require a four-byte CLA/INS/P1/P2
header, optional hex data and optional decimal semantic Le (1-65536, empty
means absent). An optional second four-byte header is a separate, explicitly
requested command sent on the same retained lease after the first transport
completes. Interpret the first status yourself before supplying a sequence;
the example never generates GET RESPONSE or a corrected-Le replay. Use the API
directly for application-controlled conditional sequences and full second-APDU
data/Le. All response data and SW1/SW2 are displayed unchanged.

ISO 15693 uses addressed high-rate single-subcarrier legacy blocks 0-255.
Supply a known tag-appropriate complete block (1-32 bytes) for writes, or a
manufacturer command A0-DF, assigned nonzero manufacturer and custom parameters.
No option/EOF, inventory or raw-frame fallback is performed. FeliCa demonstrates
one semantic service code (e.g. `090F`, not its wire byte order `0F09`) and one
block 0-65535; writes require sixteen bytes. The API also accepts ordered
multi-service/block lists. Both FeliCa status flags and ISO 15693 flags/error/data
remain separate from transport success. Ultralight reads four pages and writes
one four-byte page; the UI cannot certify that any page address is safe.

Every mutation/APDU sequence requires explicit consent and revalidates discovery
identity after the dialog. Commands and write data are never prefilled. All
non-APDU sets are **experimental pending device/platform evidence**. This page
uses portable contracts. On iOS, use the dedicated Core NFC page to queue an
operation before system presentation; NDEF and ISO 7816 are implemented, while
the other portable command sets remain unimplemented there.
Cancel, Stop and Back use the same shared ownership and cleanup as NDEF.
See [How to exchange ISO 7816 APDUs](../../Documentation/how-to/Exchange-ISO-7816-APDUs.md)
and the [capability reference](../../Documentation/reference/Capabilities.md) for command
semantics and limits.

## Android raw/native page

Select an **exact** technology from the tag's displayed native technology list:
ISO-DEP, NFC-A/B/F/V, or optional MIFARE Classic/Ultralight. No technology is
preselected and no arbitrary first-technology fallback occurs. Missing optional
technologies report Unsupported. Barcode and unknown technology names remain
discovery metadata rather than fabricated transports.

**Query raw technology metadata** opens the selected lease, optionally configures
its native timeout, reads immutable typed metadata and releases it. Metadata
includes the native maximum request length and actual timeout, plus activation
bytes/flags where supplied. NFC-B/V have no configurable native timeout; leave
that field blank, or observe the explicit Unsupported result. The software
deadline is independent and applies to each acquisition/request, not the whole
workflow. Activation metadata is not a live RF query or a presence guarantee.

To exchange data, enter a tag-specific hexadecimal command and use **Send raw
frame...**. There is no prefilled command or key. Confirmation is required because
even a raw command can change data/authentication/lock state. One lease covers
timeout configuration, metadata and the single exchange, then is explicitly
closed and asynchronously disposed. Each button action releases its lease;
the sample does not retain authenticated state between button clicks.

Frames are never interpreted as portable commands, retried, split or rewritten.
ISO-DEP payloads (such as caller-built APDUs) are not NFC-A/B frames. Native
ISO-DEP fragmentation is distinct from library application-level fragmentation.
All protocol status bytes, including APDU failure statuses, remain intact.
The result shows mutation and cleanup separately; Completed means the native
call returned, not protocol acceptance or durable storage. Never automatically
retry an OutcomeUnknown command.

**Probe exclusive native lease** acquires the exact native binding and borrows
it only inside `ExecuteNativeAsync(native => native.IsConnected, ...)`.
It does not apply the optional native-timeout field or transmit a command.
The borrowed object must not be retained, used asynchronously, closed or
reconfigured outside the library. This is advanced access, not safe by
construction. `IsConnected` does not guarantee continued RF presence.

Use **Cancel raw/native operation**, Stop, or Back to request interruption and
wait for release. Raw, NDEF and native acquisition all use the library's same
exclusive gate.

## Android typed MIFARE page

Discover a tag exposing the exact native Classic or Ultralight technology.
Only that family's buttons are enabled; optional controller support is not
inferred from NFC-A. Discovery itself never authenticates or writes.

For Classic, enter an explicit block, select key A or B, and supply your own
six-byte hexadecimal key. No key is prefilled, guessed or logged. The password
entry clears before execution and on discovery/lifetime changes. The sample's
credential byte buffer is cleared after the workflow; this is not a secure
credential vault or a guarantee about immutable UI/runtime copies.
**Authenticate and read block** queries native metadata, demonstrates all
three block/sector mapping methods, authenticates the actual containing sector,
then reads sixteen bytes on the same retained lease.

For disposable tags only, explicitly select **Write block**, **Increment then
transfer**, **Decrement then transfer**, or **Restore then transfer**. Supply
exactly sixteen write bytes or a nonnegative amount where applicable. Confirm
before execution. Value staging and transfer use the same authenticated
connection, with separate outcomes visible; no transfer follows failed staging.
The destination is the same selected block. The sample never initializes value
blocks, verifies mutations or retries. It refuses manufacturer block 0 and
sector trailers as a sample safety policy; the library itself exposes native
operations without hiding those addresses.

Ultralight **Read four native pages** returns sixteen unchanged native bytes,
including tag-defined wraparound. Its native type is only a hint, not a page
count, writable-range or authentication guarantee. **Write known disposable
data page...** requires exactly four bytes and confirmation. The sample refuses
pages 0..3, but cannot identify every variant's configuration/OTP/lock pages.
Consult your exact tag data sheet and select a known disposable application
data page; never infer safety from an enabled button.

Every button workflow closes/disposes its lease; authentication is retained
within that workflow, not across button clicks. Cancel, Stop and Back use the
same cancellation-and-cleanup ownership as the other pages. Native false
authentication, I/O loss, data effects and cleanup are shown distinctly. Barcode
native type/bytes appear when supplied, but no barcode connection/write API
is invented.

## Android destructive / management page

Use **Query adapter / versioned metadata** without starting a scan to inspect
adapter state, nullable antenna positions (API 34), secure NFC (API 29), reader/
observe support and enabled state (API 35), and tag-intent preference support/
permission (API 36). Unreported values remain unavailable, not false.
State transitions appear while the page is visible.
**Open NFC settings** and **Open tag-intent preferences** navigate only; the
user still controls any radio or preference change. The latter reports an
explicit unsupported result on older APIs/devices. No HCE/payment/secure-element
service or privileged enable/disable call is installed.

For disposable tags only, start scanning and discover a compatible tag.
**Make NDEF permanently read-only**, **Format NDEF with initial message** and
**Format initial message AND permanently lock** are separate capability-gated
actions with separate confirmations. Formatting uses the entered text as the
required initial Text RTD message; it does not silently preserve existing
records. The exact discovery is rechecked after consent. The presence of
NdefFormatable does not certify that either native formatting variant works on
the particular controller/tag. No fallback operation or retry is attempted.

Every attempted format/lock ends the old handle. Remove and rediscover before
inspecting the new status/data. Completed means native completion; OutcomeUnknown
means the tag may be partly formatted/locked, even on cancellation/failure.
Cancellation cannot undo irreversible effects. Cleanup failures remain separate.

**Ignore this tag until removal** requires an explicit nonnegative integer
debounce and confirmation. The sample retains the ignored protocol view after
the old tag handle ends, showing a removal event only if Android actually
reports one. Android tracks its current request; random/changing identifiers,
other tags and polling/timing limitations affect delivery. This is not universal
presence detection and no callback/deadline is guaranteed. Cancellation after
native submission cannot undo ignore. Leaving the page unsubscribes callbacks.

## Current backend limits

| Target | Current behavior |
|---|---|
| Android 8.0 / API 26 and later | Foreground discovery, NDEF operations, portable APDUs, experimental ISO 15693/FeliCa views and the Ultralight view, exact raw/native leases, typed MIFARE/barcode, locking/formatting, ignore/removal and public management. Optional capabilities depend on controller/tag/API. Devices without NFC can inspect capabilities and diagnostics. |
| iOS 15 and later | Native Core NFC NDEF/Tag sessions, live NDEF status/read/write/verification, permanent read-only conversion and configured-AID ISO 7816 APDUs. Use the iOS page to prepare operations before presentation. Native dismissal, cancellation and deadlines end the whole session. All Android-only menu buttons are disabled. Signed macOS/iPhone evidence remains required. |

Discovery-time NDEF content is **not** an explicit live read. NDEF actions use
`tag.GetProtocol<INfcNdefTag>()` and are enabled only for the current valid NDEF
handle. Pause, stop, tag loss or rediscovery invalidates old handles. Other
portable command sets on iOS remain explicitly unimplemented, not emulated.
Android-only native technology/management APIs remain confined to their
dedicated pages rather than mixed into the portable example.

The Android manifest declares the NFC permission and optional NFC hardware.
Application backup and cleartext network traffic are explicitly disabled.
Reader mode does not need intent filters, foreground-dispatch configuration or
an NFC launch activity. The iOS host includes usage text and
`Platforms\iOS\Entitlements.plist`, wired through CodesignEntitlements, and
declares the matching `TAG` entitlement format in UseNfc for both reader kinds.
The legacy `NDEF` entitlement value is deliberately omitted. Configure your own NFC-enabled
provisioning profile and signing identity. For APDUs, add your actual permitted
AIDs to `com.apple.developer.nfc.readersession.iso7816.select-identifiers` in
Info.plist; no AID is invented by the sample. FeliCa polling similarly requires
explicit system codes and polling selection, but its command views are not yet
implemented on iOS. Source entitlements and declarations do not certify signed
authorization. See [How to configure the Android manifest and iOS entitlements](../../Documentation/how-to/Configure-Host-Manifest-and-Entitlements.md#ios).

## iOS system-sheet workflow

Open **iOS Core NFC example**, choose an operation and enter all inputs before
pressing **Start scanning**. Writes, **Make NDEF permanently read-only** and
APDUs require confirmation before presentation. The lock is irreversible,
needs a supported NDEF tag (`tag.GetProtocol<INfcNdefReadOnlyTag>()`; an
already read-only tag reports `ReadOnly` / `ndef.readOnly.alreadyReadOnly`
without sending a lock),
is never retried, and keeps the handle valid but no longer writable. Read/status/write use the NDEF reader; APDUs use the tag reader
with ISO 7816 criteria. The selected operation runs once on discovery, with a
20-second per-command deadline, then ends the sheet. Multiple-tag detection
asks you to remove extras rather than choosing an arbitrary first candidate.

Native status and live read provenance, write/verification effects, APDU
data/SW1/SW2 and cleanup errors are displayed separately. APDU operations use a
retained lease; disposing it ends the whole native session to clear selection.
An unreported Core NFC command limit/extended-length capability is shown as
unknown, not inferred from Android. Cancel on the native sheet, timeout or
software cancellation ends the session and does not reopen it automatically.
Use disposable tags and known permitted applications; uncertain mutations must
not be replayed automatically.

## Build and run

Open `Nementis.Maui.NFC.Full.sln`, select this project as the startup project
and choose an Android device/emulator or an iOS device/simulator.
Use globally installed .NET SDK **10.0.115** and workload set **10.0.105**
(iOS workload 26.2.10217), selected by the repository's `global.json`. Native
iOS builds use **Xcode 26.2** on the local/paired Mac, the newest Xcode
available on Intel Macs. GitHub Actions uses its separate SDK **10.0.403**
profile (iOS workload 26.5.10318, Xcode 26.6); see the
[toolchain configuration](../../Documentation/Toolchain-and-Release-Validation.md#toolchain-configuration).

From the repository root, build only Android on Windows:

```powershell
dotnet build .\Examples\Nementis.Maui.NFC.SimpleApp\Nementis.Maui.NFC.SimpleApp.csproj -f net10.0-android -p:TargetFrameworks=net10.0-android -p:GeneratePackageOnBuild=false
```

Build iOS on a Mac with the matching Xcode/iOS workload, or with Visual Studio's
paired Mac support:

```powershell
dotnet build .\Examples\Nementis.Maui.NFC.SimpleApp\Nementis.Maui.NFC.SimpleApp.csproj -f net10.0-ios -p:TargetFrameworks=net10.0-ios -p:GeneratePackageOnBuild=false
```

The `TargetFrameworks` override limits restore/build of the multi-targeted
library to the selected mobile platform. iOS device builds require your own
signing identity and provisioning profile. An emulator/simulator can show the
UI and unavailable states, but cannot establish real NFC tag-reading behavior.

## Example unit tests

The dedicated `Examples\Nementis.Maui.NFC.SimpleApp.Tests` project owns the
sample's presentation tests, separately from the library test projects.
It targets plain `net10.0`, references only the portable contracts project,
and source-links the sample's presentation, raw-input/metadata and
`SampleWorkflow` code without a MAUI host, mobile workloads or NFC hardware.
Ownership tests exercise cancellation versus completed cleanup, competing
submissions, idempotent departure, separate scan/operation drains, subsequent
requests and exception propagation. All new code/tests have XML documentation.
The Android build also compiles the inherited XAML page composition and actual
native bindings. Neither these tests nor compilation establish physical RF
behavior; see [device validation](../../Documentation/reference/Device-Validation.md) for device sign-off.

Run it from the repository root:

```powershell
dotnet test .\Examples\Nementis.Maui.NFC.SimpleApp.Tests\Nementis.Maui.NFC.SimpleApp.Tests.csproj
```
