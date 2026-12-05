# Nementis.Maui.NFC documentation

**Purpose:** find the right document for what you need to do. **Platforms:** Android, iOS. **Status:** stable.

The documentation follows [Diátaxis](https://diataxis.fr/): learn with a tutorial, solve a task with a how-to
guide, look up facts in the reference, and understand the design in the explanations. The repository
[README](../README.md) is the quick integration summary. The documentation site is published at
[mauinfc.nementis.eu](https://mauinfc.nementis.eu).

## Tutorials: learn by doing

- [Your first NDEF scan on Android and iOS](tutorials/First-NDEF-Scan.md)

## How-to guides: solve a task

- [Write an NDEF message and verify it](how-to/Write-NDEF-With-Verification.md)
- [Exchange ISO 7816 APDUs](how-to/Exchange-ISO-7816-APDUs.md)
- [Configure the Android manifest and iOS entitlements](how-to/Configure-Host-Manifest-and-Entitlements.md)
- [Launch your app from an NFC tag](how-to/Launch-From-Tag.md)

## Reference: look it up

- [Contracts](reference/Contracts.md)
- [Capabilities](reference/Capabilities.md)
- [Reason codes](reference/Reason-Codes.md)
- [Capability matrix](reference/Capability-Matrix.md) (generated from the providers)
- [Device validation](reference/Device-Validation.md): physical-device results per scenario and device
- API reference: the XML documentation of every public type and member, shipped with the NuGet packages and shown by IntelliSense.

## Explanation: understand the design

- [Overview](explanation/Overview.md)
- [Ownership](explanation/Ownership.md)
- [Quarantine](explanation/Quarantine.md)
- [Cancellation](explanation/Cancellation.md)
- [Design choices](explanation/Design-Choices.md)

## Contributors

- [CONTRIBUTING.md](../CONTRIBUTING.md): build, test and documentation rules.
- [Toolchain and release validation](Toolchain-and-Release-Validation.md): SDK and workload pins, release
  validation and CI.
- [Physical device testing](Physical-Device-Testing.md): device setup, the build Mac and the remote iOS build.
- Internal links are checked by `engineering/Test-DocumentationLinks.ps1`, which CI runs on every pull request.
