<#
.SYNOPSIS
Builds NuGet archives once and verifies a clean, package-only consumer without publishing.
.DESCRIPTION
Uses only nuget.org and the local output feed, with an isolated package cache and
fresh consumer directory. No feed credentials, repository ProjectReference or
publishing command participates. Partial-platform packages are validation artifacts,
not release candidates. Run on macOS with all three frameworks for a full archive.
Run from the repository root. The active global.json is copied into the clean
consumer so its SDK resolution cannot drift to another globally installed SDK.
.PARAMETER Frameworks
The available production frameworks to pack and compile. Always includes net10.0.
.PARAMETER Version
The exact package version shared by both archives. Defaults to a validation-only
version; the publishing workflow supplies the approved release version.
.PARAMETER OutputDirectory
A new evidence directory; an existing directory is rejected to prevent stale passes.
#>
[CmdletBinding()]
param(
  [string[]] $Frameworks = @('net10.0', 'net10.0-android'),
  [string] $Version = '0.0.0-local.validation',
  [Parameter(Mandatory)][string] $OutputDirectory
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ('net10.0' -notin $Frameworks -or @($Frameworks | Select-Object -Unique).Count -ne $Frameworks.Count -or
    @($Frameworks | Where-Object { $_ -notin @('net10.0', 'net10.0-android', 'net10.0-ios') }).Count) {
  throw 'Select distinct supported frameworks, including net10.0.'
}
if ($Version -notmatch '^\d+\.\d+\.\d+(?:-[a-zA-Z0-9.-]+)?$') {
  throw 'Use an explicit X.Y.Z or X.Y.Z-prerelease package version; this script never publishes.'
}
$root = Split-Path $PSScriptRoot -Parent
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if (Test-Path $output) { throw "Use a fresh output directory: $output" }
$packages = New-Item -ItemType Directory -Path (Join-Path $output 'packages')
$consumer = [System.IO.Directory]::CreateTempSubdirectory('nfc-')
$cache = [System.IO.Directory]::CreateTempSubdirectory('nfc-').FullName
$config = Join-Path $PSScriptRoot 'NuGet.Config'
$consumerConfig = Join-Path $output 'NuGet.Config'
$targets = '-p:TargetFrameworks="' + ($Frameworks -join ';') + '"'
try {
  foreach ($id in @('Nementis.Maui.NFC.Contracts', 'Nementis.Maui.NFC')) {
    $project = Join-Path $root "$id\$id.csproj"
    $buildProperties = @()
    if ($id -eq 'Nementis.Maui.NFC') {
      $buildProperties = @('-p:BuildProjectReferences=false')
    }
    & dotnet pack $project -c Release $targets "-p:Version=$Version" @buildProperties --output $packages.FullName --configfile $config
    if ($LASTEXITCODE) { throw "Packing $id failed ($LASTEXITCODE)." }
  }
  $packageSource = [System.Security.SecurityElement]::Escape($packages.FullName)
  @"
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="local-release" value="$packageSource" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <clear />
    <packageSource key="local-release">
      <package pattern="Nementis.Maui.NFC" />
      <package pattern="Nementis.Maui.NFC.Contracts" />
    </packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
"@ | Set-Content -LiteralPath $consumerConfig
  Get-ChildItem (Join-Path $PSScriptRoot 'PackageConsumer') -File | Copy-Item -Destination $consumer.FullName
  Copy-Item -LiteralPath (Join-Path $root 'global.json') -Destination (Join-Path $consumer.FullName 'global.json')
  $consumerProject = Join-Path $consumer.FullName 'PackageConsumer.csproj'
  & dotnet restore $consumerProject $targets "-p:NfcPackageVersion=$Version" --configfile $consumerConfig --packages $cache
  if ($LASTEXITCODE) { throw "Clean package restore failed ($LASTEXITCODE)." }
  foreach ($framework in $Frameworks) {
    & dotnet build $consumerProject -c Release -f $framework $targets "-p:NfcPackageVersion=$Version" --no-restore
    if ($LASTEXITCODE) { throw "Package-only $framework consumer failed ($LASTEXITCODE)." }
  }
  & dotnet (Join-Path $consumer.FullName 'bin\Release\net10.0\PackageConsumer.dll') `
    $packages.FullName $Version ($Frameworks -join ',')
  if ($LASTEXITCODE) { throw "Package content/runtime checks failed ($LASTEXITCODE)." }
  @{
    version = $Version
    frameworks = $Frameworks
    packageChecks = 'Passed'
    androidHardware = 'NotRun'
    iosHardware = 'NotRun'
    crossPlatformProductionSignOff = 'Open'
  } | ConvertTo-Json | Set-Content (Join-Path $output 'package-evidence.json')
}
finally {
  Remove-Item -LiteralPath $cache -Recurse -Force
  Remove-Item -LiteralPath $consumer.FullName -Recurse -Force
}
