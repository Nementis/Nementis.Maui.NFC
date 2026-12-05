# Changelog

All notable changes to this project are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [2.0.0] - 2026-12-05

First stable release, superseding `2.0.0-preview.1`. The public API and the runtime behaviour of both packages are
unchanged from the preview; this release changes packaging, publication and contributor documentation only.
Features without physical-device results keep the status listed under [Known limitations](#known-limitations).

### Changed

- Pack release NuGet archives once, validate those same archives and transfer them unchanged to publication,
  retaining all native Release/AOT/trimming checks. Reuse the built Contracts assembly during library packing
  and map package-only checks to the local feed even when the version already exists on nuget.org.
- Run the NuGet publishing job in the `nuget` GitHub deployment environment, so each publication waits for a
  maintainer's approval, and document a Trusted Publishing policy that requires that environment.
- Contributor documentation describes the release setup of the public repository and no longer refers to
  tooling that is not available to contributors.

### Fixed

- Resolve NuGet archive paths to native absolute paths before pushing on Linux, avoiding a file-not-found
  failure after successful archive checks and OIDC login.

### Known limitations

- ISO 15693 and FeliCa views remain experimental on both platforms (`protocol.experimental`) until they have
  physical-device results.
- ISO 7816 APDUs (both platforms) and NDEF formatting (Android) have no physical-device results yet and are not
  validated on a device; see [device validation](Documentation/reference/Device-Validation.md).
- iOS does not support NDEF formatting, raw technologies, MIFARE Classic or adapter management; these features
  are reported as `UnsupportedByPlatform`.
- `IosNdefSession` cannot identify Type 2 tags and reports the native NDEF capacity.

## [2.0.0-preview.1] - 2026-11-30

First public preview. Versions start at 2 because the library evolves an internal first version that was never
released.

### Added

- Tag-triggered Release publication of both NuGet packages and symbols using organization-owned NuGet.org
  Trusted Publishing, with isolated OIDC credentials and documented maintainer setup.
- Portable, MAUI-free contracts (`Nementis.Maui.NFC.Contracts`): typed `NfcResult` outcomes with stable reason
  codes, separate mutation, verification and cleanup effects, immutable tag and NDEF snapshots, strict NDEF
  parsing and serialization, and Text/URI RTD codecs.
- Headless registration with `UseNfc`/`AddNfc` and one coordinator that owns sessions, tags and connections,
  dispatches notifications in order and quarantines resources whose cleanup cannot be confirmed.
- `INfcService.ScanOnceAsync` for "one tap, one operation", with the same cancellation, timeout and cleanup
  outcomes on Android and iOS, and `INfcCompletableSession` to close the session with a final message.
- Shared capability reports (`Capabilities`, `CapabilitiesChanged`) with implementation support, availability,
  cancellation mechanism and configuration diagnostics, and a [capability matrix](Documentation/reference/Capability-Matrix.md)
  generated from the providers.
- Android: reader mode and foreground dispatch under one owner, opt-in intent entry, live NDEF operations with
  verification, read-only conversion, formatting, exact raw technologies, MIFARE Classic and Ultralight,
  barcode metadata, ignore and adapter management.
- iOS: Core NFC NDEF and tag sessions with NDEF read, write with verification and read-only conversion, ISO 7816
  APDUs, and ISO 15693, FeliCa and MIFARE Ultralight views.
- Launch from a tag on Android and iOS: `NfcIntegrationOptions.LaunchEntry` and `INfcLaunchEntryService`
  (`TakePendingAsync`, `EntryAvailable`, `ContinueWithTagAsync`), MSBuild generation and validation of the
  Android intent filters and iOS Associated Domains (`NFC1700`-`NFC1703`), and diagnostics that link to the
  [launch-from-tag guide](Documentation/how-to/Launch-From-Tag.md).
- Documentation organized as tutorials, how-to guides, reference and explanations, with compiled C# samples, and
  the [device validation](Documentation/reference/Device-Validation.md) results.
- Samples: SimpleApp (focused pages, optional package reference) and the reference app (MVVM workbench).
- Library logo (`Assets/logo.svg`, `Assets/icon.png`) used as the NuGet package icon and in the README, and links
  to the documentation site at [mauinfc.nementis.eu](https://mauinfc.nementis.eu).

### Known limitations

- ISO 15693 and FeliCa views are experimental on both platforms until they have physical-device results.
- iOS does not support NDEF formatting, raw technologies, MIFARE Classic or adapter management; these features
  are reported as `UnsupportedByPlatform`.
- `IosNdefSession` cannot identify Type 2 tags and reports the native NDEF capacity.
