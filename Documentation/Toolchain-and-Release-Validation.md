# Toolchain and release validation

**Purpose:** set up the pinned toolchain, validate releases and publish packages with Trusted Publishing. **Platforms:** Android,
iOS. **Status:** stable.

This page is for contributors and maintainers. The everyday build and test commands are in
[CONTRIBUTING.md](../CONTRIBUTING.md#build-and-test).

## Toolchain configuration

Local development and CI use different, exact .NET SDK pins. Both target the same `net10.0`/Android/iOS
frameworks and MAUI **10.0.20**:

| Environment | Configuration | .NET SDK | Workload set | iOS workload | Xcode |
|---|---|---|---|---|---|
| Local development | Root `global.json` | 10.0.115 | 10.0.105 | 26.2.10217 | 26.2 |
| GitHub Actions validation/analysis | `engineering/global.ci.json` | 10.0.403 | 10.0.401 | 26.5.10318 | 26.6 |
| GitHub Actions NuGet publication | Root `global.json` | 10.0.115 | 10.0.105 | 26.2.10217 | 26.2 |

The local workload set belongs to SDK feature band 10.0.100 and the CI set to 10.0.400, so never copy a
workload-set pin between bands. SDK roll-forward is disabled: another installed SDK cannot silently replace the
requested version.

- The [iOS 26.2.10217 release](https://github.com/dotnet/macios/releases/tag/dotnet-10.0.1xx-xcode26.2-10217)
  requires **Xcode 26.2** (macOS 15.6+), the newest Xcode available on Intel Macs. Later 10.0.1xx workload sets
  need a newer Xcode and cannot be used with an Intel build host.
- The [iOS 26.5.10318 release](https://github.com/dotnet/macios/releases/tag/dotnet-10.0.1xx-xcode26.5-10318)
  used by CI requires **Xcode 26.6** and macOS 26.2+. Newer workload sets can require Xcode 27; do not remove the
  workload pins or use the runner's default Xcode.
- The validation and analysis workflows copy `engineering/global.ci.json` over `global.json` in their ephemeral
  checkout before installing the SDK and workloads. NuGet publication keeps the root pins unchanged.
  Never replace the root configuration on a development machine.

Use the global .NET installation. A paired Mac must provide the same SDK and workload set as Windows, with
Xcode 26.2 selected. A Windows-only build cannot verify native iOS behaviour.

## Set up a development machine

Install SDK **10.0.115** with the official installer (`dotnet-sdk-10.0.115-win-x64.exe` on Windows,
`dotnet-sdk-10.0.115-osx-x64.pkg` on the Mac). Windows Installer keeps one patch per feature band: a newer
standalone 10.0.1xx SDK (for example from a Visual Studio update) replaces 10.0.115 and makes the 10.0.115
installer exit without installing anything. Uninstall that newer SDK first. SDKs of other bands are not affected.

From the repository root in PowerShell 7:

```powershell
dotnet --version # Must report 10.0.115.
dotnet workload install maui-android --source https://api.nuget.org/v3/index.json
# iOS development on macOS, or Windows with a paired Mac (select Xcode 26.2 on the Mac first):
dotnet workload install maui-ios --source https://api.nuget.org/v3/index.json
dotnet workload --version # Must report 10.0.105.
```

Run the same commands from a checkout on the paired Mac (or `sudo dotnet workload install maui-ios --version 10.0.105`)
so that it provides the same iOS workload **26.2.10217**.

### Pair to Mac reports a missing or corrupted iOS SDK

Visual Studio's Pair to Mac ignores the `workloadVersion` of `global.json` and uses the machine-wide default
workload set of the 10.0.100 band. If that default differs from the pin, the connection fails with "the remote iOS
SDK was not found or is corrupted". Align the default once, from an elevated prompt in a folder **without** the
repository's `global.json`:

```powershell
'{ "sdk": { "version": "10.0.115", "rollForward": "disable" } }' | Set-Content .\global.json
dotnet workload update --version 10.0.105 --source https://api.nuget.org/v3/index.json
```

Restart Visual Studio and reconnect. If the error persists, delete `~/Library/Caches/maui/PairToMac/SDKs/dotnet/` on
the Mac so that it is provisioned again.

## Run the release validation

Use a new output directory for each run; existing directories are rejected so that stale results cannot pass as
fresh ones.

```powershell
# Portable tests and package consumption only; no native workload is required.
.\engineering\Validate-Packages.ps1 -Frameworks @('net10.0') -OutputDirectory .\artifacts\portable-check

# Windows/Linux: deterministic suites, Android packages and clean consumer,
# native contract and instrumentation hosts, both MAUI Android apps.
.\engineering\Validate-Release.ps1 -Platform Android -OutputDirectory .\artifacts\android-release-check

# macOS: all of the above plus the full three-target package, both iOS simulator
# builds and unsigned ios-arm64 Release/AOT/trimming outputs.
.\engineering\Validate-Release.ps1 -Platform Ios -OutputDirectory .\artifacts\ios-release-check

# Fast workflow push regressions; recording stub only, no feed access or credentials.
.\engineering\Test-NuGetPublish.ps1
```

| Check | What it verifies |
|---|---|
| Packages | `Nementis.Maui.NFC` and `Nementis.Maui.NFC.Contracts` with the same version, XML documentation, README, MIT license identical to the root `LICENSE`, repository metadata, portable symbols and SourceLink commit mappings. |
| Package README | `engineering/Assert-PackageReadme.ps1` rejects links relative to the repository, which are broken on nuget.org; the root README therefore uses absolute links. |
| Clean consumer | A fresh project outside the repository restores only the built packages and nuget.org (`engineering/NuGet.Config`), with a fresh package cache and no project reference. |
| Android apps | Release publishes with `RunAOTCompilation` and `PublishTrimmed`; the script inspects the signed APKs for the AOT native libraries. |
| iOS apps | Device publishes with Mono AOT, `UseInterpreter=false` and trimming, unsigned because validation has no signing secrets. iOS validation is rejected off macOS. |
| Workflows | `engineering/Assert-WorkflowSecurity.ps1`: actions pinned to commit SHAs, read-only repository permissions, NuGet publishing allowed only in `publish-nuget.yml`. |

Validation defaults to `0.0.0-local.validation` and never publishes a package. `Validate-Packages.ps1 -Version`
and `Validate-Release.ps1 -PackageVersion` can instead pack and validate an exact stable or prerelease version.
Release archives must be built from the tagged, clean commit so that SourceLink identifies that exact source.
Both packages are packed once in dependency order; the library pack reuses the already-built Contracts assembly.
The clean consumer and package-mode SimpleApp use isolated caches and a generated
`package-validation/NuGet.Config` that maps the two exact package IDs to the local archives, even if the same
version already exists on nuget.org. Other dependencies still come from nuget.org.

### SimpleApp from the local package

SimpleApp uses its project reference by default. Set `NfcPackageVersion` to a locally built validation package to
replace it with a package reference only:

```powershell
dotnet publish .\Examples\Nementis.Maui.NFC.SimpleApp\Nementis.Maui.NFC.SimpleApp.csproj `
  -c Release -f net10.0-android -r android-arm64 `
  -p:TargetFrameworks=net10.0-android `
  -p:NfcPackageVersion=0.0.0-local.validation `
  -p:RestoreConfigFile="$PWD\artifacts\android-release-check\package-validation\NuGet.Config" `
  -p:RestorePackagesPath="$env:TEMP\nfc-simpleapp-check" `
  -p:RunAOTCompilation=true -p:PublishTrimmed=true
```

The app's menu shows the loaded library version and the dependency mode. It never claims a hardware test.

## Continuous integration

`.github/workflows/release-validation.yml` runs for pull requests that target `main` and on demand:

| Job | Verifies | Does not prove |
|---|---|---|
| Windows Android | Deterministic suites, packages and clean consumer, Android contracts and instrumentation APK, both Android apps with Release/AOT/trimming | NFC hardware or iOS |
| Linux Android | The same Android and package checks on Linux | Physical tags |
| macOS iOS | Full packages and clean consumers, Android checks, iOS simulator and unsigned device/AOT/trimming builds | Signed entitlements or physical iPhone behaviour |
| Android native wiring | All instrumentation suites on an API 35 emulator, with their result codes | RF behaviour; the suites use recording facades instead of tags |

Artifacts keep the test results, the coverage report, the SDK/workload/Xcode versions, the package evidence, the
NuGet and symbol archives, the APKs and the instrumentation logs.

To run the instrumentation APK yourself, pass an explicit emulator or device serial and a directory with exactly
one `*-Signed.apk`:

```powershell
.\engineering\Run-AndroidInstrumentation.ps1 `
  -ApkDirectory .\artifacts\android-release-check\native-host `
  -OutputDirectory .\artifacts\native-results -Serial emulator-5554
```

The runner checks Android's instrumentation result code as well as adb's exit code; a missing suite or a crashed
instrumentation fails. Physical-device results are recorded separately in
[device validation](reference/Device-Validation.md).

## Publish to nuget.org

`.github/workflows/publish-nuget.yml` runs only when a `v*` tag is pushed to
`Nementis/Nementis.Maui.NFC`. It rejects tags other than `vX.Y.Z` or `vX.Y.Z-preview.N` and requires an exact match
with `Version` in `engineering/Package.props`. Creating a GitHub Release does not trigger publication.
Both packages share that version; no package version or toolchain pin is changed by the workflow.
Development happens on `develop`; releases come from `main`. The tagged commit must be in the history of the
remote `main` branch, otherwise validation fails before installing workloads. If `main` does not exist yet,
create it from the approved `develop` commit.

The credential-free macOS job uses the root `global.json` (**SDK 10.0.115**, workload set **10.0.105**) and
explicitly selects **Xcode 26.2** on `macos-15-intel`. It runs `Validate-Release.ps1 -Platform Ios -PackageVersion`
with the tag's approved version, packing both projects once in **Release** with the library's full `net10.0`,
Android and iOS targets. Metadata, clean-consumer and package-mode SimpleApp checks use those exact archives.
After all validation succeeds, the archives in `artifacts/release/package-validation/packages`, including
`.snupkg` symbols, are transferred unchanged to a separate publishing job; there is no second pack.
Default validation-only archives (`0.0.0-local.validation`) are not used by the publisher.
The deterministic suites, Android contract and instrumentation host builds, and both apps' Android AOT/trimming,
iOS simulator and unsigned iOS device/AOT/trimming checks remain mandatory. Different targets and AOT outputs
still require separate compilation; this change does not skip native validation or reuse outputs from another run.
Only the publishing job requests OIDC. It runs in the `nuget` GitHub deployment environment: after a successful
build it waits until a required reviewer approves the deployment, and the NuGet policy accepts only tokens issued
for that environment. The maintainer must also explicitly approve the release before the version tag is pushed.
If the hosted image no longer provides Xcode 26.2, publication fails; provision a compatible runner rather than
upgrading the SDK or workloads. This validation does not replace the separate emulator or physical-device checks.

### One-time external setup

Maintainers must configure GitHub and NuGet.org manually. The environment and variables can be configured
through the UI or an authorized GitHub CLI/API; repository files alone do not configure either service.

1. In this GitHub repository, under **Settings > Environments**, create the environment `nuget`. Add the
   maintainers who may approve a publication as **required reviewers**, and under **Deployment branches and
   tags** allow only selected tags matching `v*`. Adding `environment: nuget` to the workflow does not by itself
   impose approval; verify the protection rules before pushing a release tag. See GitHub's
   [deployment protection rules](https://docs.github.com/en/actions/reference/workflows-and-actions/deployments-and-environments).
2. Sign in to nuget.org with an account that is an active member of the NuGet organization **Nementis**.
   Ensure **Nementis** owns both package IDs (transfer existing packages if necessary). Package metadata
   `Authors=Nementis` does not assign NuGet ownership.
3. In nuget.org **Trusted Publishing**, create a GitHub policy using these exact values:

| NuGet.org field | Value |
|---|---|
| Policy/package owner | **Nementis** (NuGet organization, not the individual account) |
| Repository owner | `Nementis` |
| Repository | `Nementis.Maui.NFC` |
| Workflow file | `publish-nuget.yml` (filename only, not `.github/workflows/` or the workflow display name) |
| Environment | `nuget` |
| Package scope | Only `Nementis.Maui.NFC` and `Nementis.Maui.NFC.Contracts` |
| Allowed operations | Push new versions |

Use the two exact package IDs if the scope selector supports them. If it only accepts a single glob or the
scope is ambiguous, review the supported policy options before publishing; do not broaden to an unrestricted `*`.
NuGet binds a policy to the GitHub repository and owner it first authenticates, so a recreated or renamed
repository needs a new policy. Delete every other policy for these packages that does not require the `nuget`
environment or names a different repository, so that it cannot bypass the approval.

4. Under **Settings > Secrets and variables > Actions > Variables**, set the repository **variable**
   `NUGET_USER` to the nuget.org **profile username of the account that created the policy** (not an email address,
   GitHub username or the organization name). That account must remain an active member of **Nementis**;
   the policy owner is still the organization. No `NUGET_API_KEY` secret is needed.
5. Restrict creation, update and deletion of `v*` tags to maintainers with a GitHub tag ruleset.
   NuGet's policy matches the workflow identity and environment, not a protected branch.
   If a policy is pending activation, perform the first publication within its displayed activation window or
   reactivate it before retrying.

See NuGet's [Trusted Publishing documentation](https://learn.microsoft.com/en-us/nuget/nuget-org/trusted-publishing)
for policy ownership and activation details.

### Release operation and recovery

Merge the release commit into `main` with the intended shared version and changelog, complete the existing device sign-off
and release checks, then explicitly approve and push its matching tag (for example `v2.0.0`).
Review the contents of packages, symbols and source metadata before approving the `nuget` deployment: publication
makes those artifacts public and a published version cannot be replaced. The workflow logs in immediately before
pushing with NuGet's short-lived key; it publishes contracts first, then the library, with their corresponding
symbol archives automatically sent by `dotnet nuget push`. Archive paths are resolved to native absolute
filesystem paths before invoking the CLI: a backslash-relative PowerShell path can pass `Test-Path` on Linux
but still be rejected by NuGet's native file handling.

Publication of the two packages is not atomic. After a partial feed/network failure, rerun the failed publishing
job while its `nuget-release` artifact is retained (7 days); the rerun waits for a new approval of the `nuget`
deployment. `--skip-duplicate` permits already-published versions;
other push errors fail the job. Verify both package versions, **Nementis** ownership and symbol availability on
nuget.org. Never move a released tag or reuse an existing version for different contents; publish a new version
for corrections.
