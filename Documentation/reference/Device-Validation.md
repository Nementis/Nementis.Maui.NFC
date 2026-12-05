# Device validation

**Purpose:** list the physical-device results behind the library's stable and experimental features.
**Platforms:** Android, iOS. **Status:** stable.

CI, emulators and unit tests cannot prove RF behaviour or signed Core NFC authorization. The features marked
stable in the [capability matrix](Capability-Matrix.md) were therefore run by the maintainers on physical
devices and tags. This page publishes one result per scenario and device. The detailed run records contain device
and host identifiers and are kept by the maintainers.

| Result | Meaning |
|---|---|
| Passed | The scenario behaved as documented on that device. |
| NotRun | The scenario was not executed; the related feature stays experimental. |
| NotAvailable | The device or tag needed for the scenario was not available. |

## Release status

Status of release 2.0.0:

| Area | Status |
|---|---|
| NDEF read, write with verification, capacity and read-only (NTAG21x) | Passed on Android API 30, Android API 36 and iPhone 12 |
| MIFARE Ultralight commands | Passed on both platforms; no longer experimental |
| Permanent lock (`MakeReadOnlyAsync`) | Passed on both platforms; no longer experimental |
| NDEF formatting (Android only) | NotAvailable: no unformatted tag was available; not validated on a device |
| ISO 7816 APDUs | NotRun; not validated on a device |
| ISO 15693 and FeliCa views | NotRun; these views stay experimental |
| Launch from a tag | Passed on Android API 30, Android API 36 and iPhone 12; signed off 2026-11-08 |

## Devices

| Device | Operating system | Toolchain |
|---|---|---|
| Samsung SM-A505FN | Android 11 / API 30 | .NET SDK 10.0.114, workload set 10.0.105 |
| Samsung SM-A546B | Android 16 / API 36 | .NET SDK 10.0.114, workload set 10.0.105 |
| iPhone 12 | iOS 27.0.1 | .NET SDK 10.0.114, iOS workload 26.2.10217, Xcode 26.2, development provisioning |

The apps under test were the [reference app](../../Examples/Nementis.Maui.NFC.ReferenceApp/README.md) built from
source.

## Reader and writer

Tags (all NTAG213; no tag without an NDEF format was available):

| Tag | Role |
|---|---|
| Factory | Factory state, NDEF-formatted and empty; reset to the factory layout before reuse |
| Writable | Disposable, writable; may already contain a message |
| Second | Second tag, for the multiple-tag scenarios |
| Lock | Disposable, writable; locked permanently by the lock scenario |

### Android

| Scenario | API 30 | API 36 |
|---|---|---|
| NFC off and on: `Disabled` reported, discovery resumes | Passed | Passed |
| NDEF status, text/URI/binary writes with verification, exact capacity, read-only | Passed | Passed |
| Cached snapshot versus live read | Passed | Passed |
| Two tags together | Passed (the controller isolates them) | Passed (the controller isolates them) |
| Home and resume, screen off and on, NFC toggle, multi-window | Passed | Passed |
| Tag removal or cancellation during a long write | Passed | Passed (`TagLost` / `android.tag.outOfDate`) |
| Initial intent delivered once; same-tag rediscovery | Passed | Passed |
| ISO 7816 APDU | NotRun | NotRun |
| ISO 15693 view | NotRun | NotRun |
| MIFARE Ultralight ACK/NAK | Passed | Passed |
| FeliCa view | NotRun | NotRun |
| Factory tag: live read empty, first verified write `Completed` + `Matched` | Passed | Passed |
| Tag without NDEF view; optional formatting | NotAvailable | NotAvailable |
| Permanent lock | Passed | Passed |
| Android-only metadata workflows | Passed | Passed |

### iOS

| Scenario | iPhone 12, iOS 27.0.1 |
|---|---|
| User-initiated sessions, discovery `Ready` | Passed |
| NDEF status, writes with verification, exact capacity, read-only | Passed (exact capacity `Completed` + `Matched`; one byte more `CapacityExceeded`, `NotAttempted`) |
| Two tags together | Passed |
| Cancel, native timeout, deadline, interrupted write, stop | Passed |
| ISO 7816 APDUs to a configured AID | NotRun |
| Configuration diagnostics (MIFARE with `Iso15693` polling) | Passed |
| Home and resume; Android-only workflows unavailable | Passed |
| ISO 15693 view | NotRun |
| MIFARE Ultralight ACK/NAK | Passed |
| Factory tag: live read empty, first verified write | Passed |
| Tag without NDEF view | NotAvailable |
| FeliCa view | NotRun |
| Permanent lock; a second lock reports `ReadOnly` / `ndef.readOnly.alreadyReadOnly` | Passed |

Known limitation: `IosNdefSession` cannot identify Type 2 tags and reports the native NDEF capacity. Use the tag
session when the exact capacity matters.

## Launch from a tag

Tags (NTAG216, no UID or payload recorded):

| Tag | Content | Used for |
|---|---|---|
| URI + AAR | NDEF `https` URI of the test domain plus an Android Application Record | Android launch and AAR, iOS universal link |
| URI | Same URI, without the AAR | Android App Links verified and not verified, iOS |
| MIME | NDEF `text/plain` record | Android MIME launch |

The scenarios are described in the [launch-from-tag guide](../how-to/Launch-From-Tag.md#testing). Android API
31-32 and 33-35 are NotAvailable: no device of those bands was available, and the oldest and newest bands were
tested.

### Android

| Scenario | API 30 | API 36 |
|---|---|---|
| Cold launch | Passed | Passed |
| Warm launch from background | Passed | Passed |
| Foreground entry without a session | Passed | Passed |
| Entry during an active session (must not happen) | Passed | Passed |
| Locked device | Passed | Passed |
| App not installed (AAR, Play Store) | Passed | Passed |
| App Links verified | Passed | Passed |
| App Links not verified | Passed | Passed |
| `ContinueWithTagAsync`, tag in the field | Passed | Passed |
| `ContinueWithTagAsync`, tag removed | Passed | Passed |
| Cold launch from the MIME tag | Passed | Passed |

The Android instrumentation suites (dispatch, launch projection, launch details, management and reader mode) also
passed on both devices; they use mock tags and do not replace the rows above.

### iOS

| Scenario | iPhone 12, iOS 27.0.1 |
|---|---|
| Cold launch | Passed |
| Warm launch from background | Passed |
| Warm entry in foreground without a session | Passed |
| Entry during an active session (must not happen) | Passed |
| Locked device | Passed |
| App not installed (Safari fallback page) | Passed |
| Duplicate delivery | Passed |
| Opt-out | Passed |
| `ContinueWithTagAsync`, tag in the field | Passed |
| `ContinueWithTagAsync`, tag removed | Passed |
| Ordinary deep link ignored | Passed |

## How results are recorded

Maintainers record one result per scenario and device, never a blanket "phone tested" statement:

| Field | Content |
|---|---|
| Identity | Scenario, date, source commit and package version |
| Environment | Device model, OS version or API level, .NET SDK and workload, Xcode and signing where relevant |
| Tag | Family, layout and relevant capacity or read-only properties; no UID, key or payload |
| Expected / actual | The documented behaviour and what was observed |
| Data effect and cleanup | Mutation and verification effects, and whether the connection was released |
| Result | Passed, Failed, NotRun or NotAvailable, with the reason for anything other than Passed |

A feature stays experimental until it has a Passed result on both platforms. Contributors can run the same
scenarios as described in [physical device testing](../Physical-Device-Testing.md).
