# Contributing

Thank you for helping improve Nementis.Maui.NFC. Read [the README](README.md) and the [documentation](Documentation/README.md) before proposing changes.

## Requirements

- .NET SDK **10.0.115**, pinned in `global.json`. Do not change the pin without a maintainer decision. The workload pins, the CI toolchain and the release validation are described in [toolchain and release validation](Documentation/Toolchain-and-Release-Validation.md).
- Android: API 26 or later for the sample. Library floor is set in the project files.
- iOS: iOS 15 or later for the sample, library floor 13. Physical-device testing is described in `Documentation/Physical-Device-Testing.md`.
- Solution: `Nementis.Maui.NFC.Full.sln`.

## Build and test

Run framework-specific commands **serially**. The net10.0 and Android restores share the library's assets file, and concurrent restores overwrite each other's targets.

```powershell
# Unit tests (net10.0)
dotnet test .\Nementis.Maui.NFC.UnitTests\Nementis.Maui.NFC.UnitTests.csproj -p:TargetFrameworks=net10.0 -p:GeneratePackageOnBuild=false --configuration Release

# Sample app tests
dotnet test .\Examples\Nementis.Maui.NFC.SimpleApp.Tests\Nementis.Maui.NFC.SimpleApp.Tests.csproj

# Android contract tests (build)
dotnet build .\Nementis.Maui.NFC.Android.ContractTests\Nementis.Maui.NFC.Android.ContractTests.csproj -p:TargetFrameworks=net10.0-android -p:GeneratePackageOnBuild=false

# Full release validation (tests, packages, Android, iOS builds, AOT and trimming)
.\engineering\Validate-Release.ps1

# Package validation (pack and PackageConsumer build)
.\engineering\Validate-Packages.ps1

# Android instrumentation
.\engineering\Run-AndroidInstrumentation.ps1
```

Physical-device tests need an NFC-capable Android device and, for iOS, an iPhone and a build Mac, set up as described in `Documentation/Physical-Device-Testing.md`. Do not store credentials or device identifiers in the repository.

### Production code in the unit tests

`Nementis.Maui.NFC.UnitTests` compiles every file under `Nementis.Maui.NFC/Platforms` automatically, except the files that call native Android/iOS APIs and are listed under `NativeOnlyProduction` in its `.csproj`. Code outside `Platforms` reaches the tests through the `net10.0` project reference. A new `Platforms` file therefore needs no `.csproj` edit; if it uses native APIs, the build fails until you add it to `NativeOnlyProduction`. `ProductionReferenceTests` fails on stale or inconsistent entries.

To collect coverage locally, add `--collect "XPlat Code Coverage" --settings .\Nementis.Maui.NFC.UnitTests\coverage.runsettings` to the unit-test command. `Validate-Release.ps1` does this and turns the result into an HTML report with the pinned ReportGenerator local tool (`dotnet tool restore`, then `dotnet reportgenerator`); CI publishes `coverage.cobertura.xml` and the `coverage/` report in the `release-evidence-*` artifacts.

### CI workflows

Pin every action to a full commit SHA with a `# vX.Y.Z` comment (`# vX.Y` when the action only publishes two-part
release tags). Keep repository permissions read-only; grant `id-token: write` only to jobs that need OIDC.
Only `publish-nuget.yml` may publish NuGet packages, after release validation. Its publishing job runs in the
`nuget` deployment environment and waits for a maintainer's approval; obtain the maintainer's explicit release
approval before pushing a version tag as well.
Run `.\engineering\Assert-WorkflowSecurity.ps1` after changing a workflow; `Validate-Release.ps1` runs it too.

The `SonarQube` workflow analyzes pushes to `develop` and pull requests from branches of this repository on SonarQube Cloud (project `Nementis_Nementis.Maui.NFC`). It authenticates with GitHub OIDC, so no Sonar secret is stored, and uses the SonarScanner pinned in `dotnet-tools.json`. Pull requests from forks are not analyzed because they receive no OIDC token.

## Code style and XML documentation

- Follow the conventions of the surrounding code and keep changes surgical.
- The root `.editorconfig` defines the code style: 2-space indentation, braces on the same line, no spaces inside parentheses and at most 140 characters per line. Run `dotnet format Nementis.Maui.NFC.Full.sln --exclude-diagnostics VSTHRD003` before committing; the `Code format` workflow fails when `dotnet format --verify-no-changes` would change a file. `dotnet format` does not wrap long lines, so wrap them by hand.
- Every public type and member must have XML documentation. The build treats missing XML documentation (CS1591) as an error (`engineering/Package.props`).
- Document untrusted input explicitly. For launch entries and tag payloads, the documentation must state that the data is untrusted.
- Comment only code that needs clarification. Do not add comments that restate the code.
- Do not add public API without an issue that a maintainer has accepted.

## Documentation

- `Documentation/` follows Diátaxis: put new content in `tutorials/`, `how-to/`, `reference/` or `explanation/` and add it to `Documentation/README.md` and the `Documentation` solution folder. Contributor pages (`Physical-Device-Testing.md`, `Toolchain-and-Release-Validation.md`) stay at the root of `Documentation/`.
- Do not promise functionality that the generated capability matrix does not list.
- Internal links and anchors must resolve. Check them with `pwsh -File engineering/Test-DocumentationLinks.ps1`; the `Documentation links` workflow runs the same check in CI. When you move a document that external links reference, leave a redirect page at the old path.
- Start every document with a one-paragraph summary right after the title: `**Purpose:** … **Platforms:** … **Status:** stable` (or `experimental`, optionally followed by a qualifier). Prefer tables and minimal code samples to dense paragraphs.
- Every C# sample in a how-to guide must be compiled: put it in a `#region snippet: name` block (for example in `Nementis.Maui.NFC.UnitTests/Documentation/HowToGuideSnippets.cs`) and copy it verbatim after a `<!-- snippet: name -->` line in the guide. `DocumentationReadabilityTests` fails when a summary is missing, a guide has no compiled sample, or a sample differs from its region.

## Conformance tests

- The shared conformance suite must run the same fixture set on every provider. A provider must not pass by skipping a fixture.
- The suite lives in `Nementis.Maui.NFC.UnitTests/Conformance`. `NfcProviderConformanceTests<TFixture>` holds the shared scenarios. These cover the lifecycle, discovery, capability/view agreement, NDEF, ISO 7816, cancellation and the single-tap workflow (`NfcProviderConformanceTests.ScanOnce.cs`) scenarios.
- To add a provider:
  - Implement `INfcConformanceFixture` on top of the production provider, replacing only the native calls. `FailCleanup()` must make the next native resource release unconfirmable, so cleanup-error scenarios run on every provider.
  - Add a sealed subclass of `NfcProviderConformanceTests<TFixture>`.
  - Do not override or skip the inherited scenarios.
- Scenarios branch only on the capabilities that the tag declares, never on the platform. Example: in-flight cancellation follows the declared `NfcCancellationSupport`.
- `NfcConformanceSelfTests` proves that the capability/view agreement check rejects misdeclared tags. Keep it passing when you change `NfcConformance`.
- Run the suite with `dotnet test Nementis.Maui.NFC.UnitTests -c Release -p:TargetFrameworks=net10.0 --filter "FullyQualifiedName~Conformance"`.
- A behaviour change that affects platform capability must update the generated capability matrix (`Documentation/reference/Capability-Matrix.md`). `CapabilityMatrixTests` renders it from the providers' `NfcCapabilitySnapshot` reports and fails, including in CI, when the committed file differs. Regenerate it in PowerShell with `$env:NFC_UPDATE_CAPABILITY_MATRIX = '1'; dotnet test Nementis.Maui.NFC.UnitTests -p:TargetFrameworks=net10.0 --filter "FullyQualifiedName~CapabilityMatrixTests"; Remove-Item Env:NFC_UPDATE_CAPABILITY_MATRIX`, then review and commit the result. Do not edit the file by hand.
- Unsupported behaviour must be reported truthfully. Do not add success stubs.

## Pull requests

- Open or reference a GitHub issue for non-trivial changes, and link it in the description (for example `Closes #123`).
- Use the pull request template.
- Include tests and documentation updates when the change requires them.
- Check the checklist in the template, including the regenerated matrix when capabilities change.
- Maintainers may also reference their internal work items in pull requests. Contributors only need the GitHub issue.

## Versioning and releases

The version is set in `engineering/Package.props` and follows [Semantic Versioning](https://semver.org/):

- Previews are `X.Y.Z-preview.N`. Every release has a `vX.Y.Z` (or `vX.Y.Z-preview.N`) git tag on the released commit and a section in [CHANGELOG.md](CHANGELOG.md).
- Additive public API increments the minor version, changes without API impact increment the patch or minor version, and breaking changes are grouped into the next major version.

Add user-visible changes to the `[Unreleased]` section. A release renames that section to the released version, and the maintainer tags the released commit after the merge. A feature leaves experimental status only with physical-device results on both platforms, recorded in [device validation](Documentation/reference/Device-Validation.md) before the release.

Use `develop` for development and `main` for releases. Integrate the release candidate into `main` before tagging;
the publishing workflow rejects tagged commits that are not in `main` history.
Pushing the matching version tag starts Release validation and publication of both packages to nuget.org using
Trusted Publishing. Complete the [one-time publishing setup](Documentation/Toolchain-and-Release-Validation.md#publish-to-nugetorg)
before pushing the tag; a GitHub Release is not the trigger.

## Reporting security issues

Do not open a public issue for a vulnerability. See [SECURITY.md](SECURITY.md).
