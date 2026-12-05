# Copilot instructions for Nementis.Maui.NFC

These instructions apply to every contributor and agent working in this repository. Read
[CONTRIBUTING.md](../CONTRIBUTING.md) first: it is the authoritative source for build, test, documentation
and pull-request rules, and these instructions do not repeat it.

## Toolchain

The maintainers' build Mac runs Xcode 26.2, and the `global.json` pin (SDK 10.0.115, workload set 10.0.105,
iOS workload 26.2.10217) is the newest configuration that works with it. Never run `dotnet workload update`,
never bump `global.json`, the workload set or the iOS/MAUI workloads, and never select a newer SDK band or roll
forward to a newer iOS workload (for example 27.x, which requires a newer Xcode), even when a newer version is
installed or suggested by a tool. If the pinned SDK is missing, report it and install that exact version side by
side instead of upgrading.

## Changes

- Keep changes surgical and follow the conventions of the surrounding code and the root `.editorconfig`.
- Do not add public API without an issue that a maintainer has accepted.
- Every public type and member needs XML documentation; document untrusted tag and launch-entry data as untrusted.
- Report unsupported behaviour truthfully; do not add success stubs or skip conformance fixtures.
- Update the documentation, the generated capability matrix and `CHANGELOG.md` when behaviour or API changes,
  as described in CONTRIBUTING.md.

## Validation

- Run the smallest relevant command from CONTRIBUTING.md (unit tests, conformance suite, documentation links,
  `dotnet format`) and report only the commands that were actually executed, with their results.
- Run framework-specific builds and tests serially; concurrent restores of the library overwrite each other.

## Physical devices and secrets

Physical-device testing is described in `Documentation/Physical-Device-Testing.md`. Never commit passwords,
device serials or UDIDs, host names or addresses, signing details or tag UIDs, keys and payloads, and never
print them in logs that are shared.