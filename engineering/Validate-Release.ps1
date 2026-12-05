<#
.SYNOPSIS
Runs deterministic, package and native Release/AOT/trimming validation without publishing.
.DESCRIPTION
Android runs on Windows or Linux with Android/MAUI workloads. Ios requires macOS,
compatible Xcode and both Android/iOS workloads so the complete NuGet archive is
verified. iOS application outputs are deliberately unsigned and are not signed
provisioning or physical-device evidence. Native instrumentation runs separately.
Uses the SDK/workload pins in the repository's active global.json and retains
that configuration with the evidence. Run from the repository root.
.PARAMETER Platform
Android validates Android application outputs; Ios also validates unsigned iOS outputs.
.PARAMETER OutputDirectory
A new directory for test results, SDK details, packages and native build outputs.
.PARAMETER PackageVersion
The exact version to pack and validate. Defaults to validation-only archives;
the publishing workflow supplies the approved version and publishes these same archives.
#>
[CmdletBinding()]
param(
  [ValidateSet('Android', 'Ios')][string] $Platform = 'Android',
  [Parameter(Mandatory)][string] $OutputDirectory,
  [ValidateNotNullOrEmpty()][string] $PackageVersion = '0.0.0-local.validation'
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ($Platform -eq 'Ios' -and -not $IsMacOS) { throw 'Real iOS compilation requires macOS and compatible Xcode.' }
$root = Split-Path $PSScriptRoot -Parent
& (Join-Path $PSScriptRoot 'Assert-WorkflowSecurity.ps1')
$profilePath = Join-Path $root 'global.json'
$sdkProfile = Get-Content -LiteralPath $profilePath -Raw | ConvertFrom-Json
$sdkVersion = ((& dotnet --version) -join "`n").Trim()
if ($LASTEXITCODE -or $sdkVersion -ne $sdkProfile.sdk.version) {
  throw "Run from the repository root with SDK $($sdkProfile.sdk.version); selected SDK: $sdkVersion."
}
$workloadVersion = ((& dotnet workload --version) -join "`n").Trim()
if ($LASTEXITCODE -or $workloadVersion -ne $sdkProfile.sdk.workloadVersion) {
  throw "Expected workload set $($sdkProfile.sdk.workloadVersion); selected set: $workloadVersion."
}
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if (Test-Path $output) { throw "Use a fresh output directory: $output" }
New-Item -ItemType Directory -Path $output | Out-Null
Copy-Item -LiteralPath $profilePath -Destination (Join-Path $output 'global.json')
$config = Join-Path $PSScriptRoot 'NuGet.Config'
& dotnet --info | Set-Content (Join-Path $output 'dotnet-info.txt')
if ($LASTEXITCODE) { throw 'The pinned .NET SDK is unavailable.' }
& dotnet workload list | Set-Content (Join-Path $output 'workloads.txt')
if ($LASTEXITCODE) { throw 'Cannot inspect installed workloads.' }
if ($IsMacOS) {
  & xcodebuild -version | Set-Content (Join-Path $output 'xcode.txt')
  if ($LASTEXITCODE) { throw 'A compatible selected Xcode is required.' }
}
$tests = @(
  'Nementis.Maui.NFC.UnitTests\Nementis.Maui.NFC.UnitTests.csproj',
  'Examples\Nementis.Maui.NFC.SimpleApp.Tests\Nementis.Maui.NFC.SimpleApp.Tests.csproj',
  'Examples\Nementis.Maui.NFC.ReferenceApp.Tests\Nementis.Maui.NFC.ReferenceApp.Tests.csproj'
)
foreach ($test in $tests) {
  $coverage = @()
  if ($test -like 'Nementis.Maui.NFC.UnitTests*') {
    $coverage = @('--collect', 'XPlat Code Coverage', '--settings',
      (Join-Path $root 'Nementis.Maui.NFC.UnitTests\coverage.runsettings'))
  }
  & dotnet test (Join-Path $root $test) -c Release '-p:TargetFrameworks=net10.0' `
    "-p:RestoreConfigFile=$config" --logger trx --results-directory (Join-Path $output 'tests') @coverage
  if ($LASTEXITCODE) { throw "Deterministic tests failed: $test ($LASTEXITCODE)." }
}
$coverageReports = @(Get-ChildItem (Join-Path $output 'tests') -Directory |
  ForEach-Object { Get-ChildItem $_.FullName -Filter 'coverage.cobertura.xml' -File })
if ($coverageReports.Count -ne 1) { throw "Expected one unit-test Cobertura report; found $($coverageReports.Count)." }
Push-Location $root
try {
  & dotnet tool restore --configfile $config
  if ($LASTEXITCODE) { throw "Cannot restore the pinned local .NET tools ($LASTEXITCODE)." }
  & dotnet tool run reportgenerator "-reports:$($coverageReports[0].FullName)" `
    "-targetdir:$(Join-Path $output 'coverage')" '-reporttypes:Html;TextSummary;MarkdownSummaryGithub'
  if ($LASTEXITCODE) { throw "Coverage report generation failed ($LASTEXITCODE)." }
}
finally { Pop-Location }
$frameworks = @('net10.0', 'net10.0-android')
if ($Platform -eq 'Ios') { $frameworks += 'net10.0-ios' }
$packageOutput = Join-Path $output 'package-validation'
$version = $PackageVersion
& (Join-Path $PSScriptRoot 'Validate-Packages.ps1') -Frameworks $frameworks -Version $version -OutputDirectory $packageOutput
$packageFeed = Join-Path $packageOutput 'packages'
& (Join-Path $PSScriptRoot 'Assert-PackageReadme.ps1') -PackageDirectory $packageFeed
& (Join-Path $PSScriptRoot 'Assert-PackageLicense.ps1') -PackageDirectory $packageFeed

& dotnet build (Join-Path $root 'Nementis.Maui.NFC.Android.ContractTests\Nementis.Maui.NFC.Android.ContractTests.csproj') `
  -c Release '-p:TargetFrameworks=net10.0-android' "-p:RestoreConfigFile=$config"
if ($LASTEXITCODE) { throw "Android native binding contract compilation failed ($LASTEXITCODE)." }
& dotnet publish (Join-Path $root 'Nementis.Maui.NFC.Android.DeviceTests\Nementis.Maui.NFC.Android.DeviceTests.csproj') `
  -c Release -f net10.0-android '-p:TargetFrameworks=net10.0-android' -r android-x64 `
  '-p:AndroidPackageFormats=apk' "-p:RestoreConfigFile=$config" `
  -o ((Join-Path $output 'native-host') + [System.IO.Path]::DirectorySeparatorChar)
if ($LASTEXITCODE) { throw "Android instrumentation host build failed ($LASTEXITCODE)." }
if (@(Get-ChildItem (Join-Path $output 'native-host') -Filter '*-Signed.apk' -File).Count -ne 1) {
  throw 'Android instrumentation publish did not produce exactly one signed APK.'
}

$cache = [System.IO.Directory]::CreateTempSubdirectory('nfc-').FullName
try {
  foreach ($app in @('Nementis.Maui.NFC.SimpleApp', 'Nementis.Maui.NFC.ReferenceApp')) {
    $project = Join-Path $root "Examples\$app\$app.csproj"
    $packageProperties = @()
    $appConfig = $config
    if ($app -eq 'Nementis.Maui.NFC.SimpleApp') {
      $appConfig = Join-Path $packageOutput 'NuGet.Config'
      $packageProperties = @("-p:NfcPackageVersion=$version", "-p:RestorePackagesPath=$cache")
    }
    & dotnet publish $project -c Release -f net10.0-android -r android-arm64 `
      '-p:TargetFrameworks=net10.0-android' '-p:RunAOTCompilation=true' '-p:PublishTrimmed=true' `
      '-p:AndroidPackageFormats=apk' "-p:RestoreConfigFile=$appConfig" @packageProperties `
      -o ((Join-Path $output "$app-android") + [System.IO.Path]::DirectorySeparatorChar)
    if ($LASTEXITCODE) { throw "Android Release/AOT/trimming failed: $app ($LASTEXITCODE)." }
    $apks = @(Get-ChildItem (Join-Path $output "$app-android") -Filter '*-Signed.apk' -File)
    if ($apks.Count -ne 1) { throw "Expected one signed Android APK for $app." }
    $archive = [System.IO.Compression.ZipFile]::OpenRead($apks[0].FullName)
    try {
      foreach ($assembly in @($app, 'Nementis.Maui.NFC', 'Nementis.Maui.NFC.Contracts')) {
        if ($null -eq $archive.GetEntry("lib/arm64-v8a/libaot-$assembly.dll.so")) {
          throw "Missing actual arm64 AOT output for $assembly in $app."
        }
      }
    }
    finally { $archive.Dispose() }
    if ($Platform -eq 'Ios') {
      & dotnet build $project -c Release -f net10.0-ios -r iossimulator-arm64 `
        '-p:TargetFrameworks=net10.0-ios' '-p:EnableCodeSigning=false' "-p:RestoreConfigFile=$appConfig" `
        @packageProperties -o ((Join-Path $output "$app-ios-simulator") + [System.IO.Path]::DirectorySeparatorChar)
      if ($LASTEXITCODE) { throw "iOS simulator compilation failed: $app ($LASTEXITCODE)." }
      & dotnet publish $project -c Release -f net10.0-ios -r ios-arm64 `
        '-p:TargetFrameworks=net10.0-ios' '-p:EnableCodeSigning=false' '-p:ArchiveOnBuild=false' `
        '-p:UseInterpreter=false' '-p:PublishTrimmed=true' "-p:RestoreConfigFile=$appConfig" `
        @packageProperties -o ((Join-Path $output "$app-ios-device") + [System.IO.Path]::DirectorySeparatorChar)
      if ($LASTEXITCODE) { throw "Unsigned iOS Release/AOT/trimming failed: $app ($LASTEXITCODE)." }
    }
  }
}
finally {
  Remove-Item -LiteralPath $cache -Recurse -Force
}
@{
  sdkVersion = $sdkVersion
  workloadVersion = $workloadVersion
  packageVersion = $version
  deterministicTests = 'Passed'
  workflowSecurity = 'Passed'
  coverageReport = 'Generated; see coverage/index.html'
  androidNativeContracts = 'Passed'
  androidInstrumentationApk = 'Passed'
  androidInstrumentationExecution = 'NotRun; separate emulator job'
  androidReleaseAotTrimming = 'Passed'
  iosUnsignedReleaseAotTrimming = $(if ($Platform -eq 'Ios') { 'Passed' } else { 'NotRun' })
  signedIosProvisioning = 'NotRun'
  androidReaderWriterHardwareSignOff = 'Open'
  crossPlatformHardwareSignOff = 'Open'
  physicalMatrix = 'NotRun; see Documentation/reference/Device-Validation.md'
  published = $false
} | ConvertTo-Json | Set-Content (Join-Path $output 'release-evidence.json')
