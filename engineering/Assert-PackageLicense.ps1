<#
.SYNOPSIS
Fails when a NuGet archive does not carry the single authoritative license of the repository.
.DESCRIPTION
Each .nupkg must declare the MIT license expression in its .nuspec and contain a LICENSE entry
that is identical to the LICENSE file at the repository root. The script only reads the archives.
.PARAMETER PackageDirectory
The directory containing the .nupkg archives to inspect.
.PARAMETER LicensePath
The authoritative license file. Defaults to LICENSE at the repository root.
#>
[CmdletBinding()]
param(
  [Parameter(Mandatory)][string] $PackageDirectory,
  [string] $LicensePath = (Join-Path (Split-Path $PSScriptRoot -Parent) 'LICENSE')
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Read-Normalized([string] $text) { ($text -replace "`r`n", "`n").TrimEnd() }

$expected = Read-Normalized ([System.IO.File]::ReadAllText($LicensePath))
$archives = @(Get-ChildItem -LiteralPath $PackageDirectory -Filter '*.nupkg' -File |
  Where-Object { $_.Name -notlike '*.symbols.nupkg' })
if ($archives.Count -eq 0) { throw "No .nupkg archive found in $PackageDirectory." }

$failures = @()
foreach ($archive in $archives) {
  $zip = [System.IO.Compression.ZipFile]::OpenRead($archive.FullName)
  try {
    $nuspec = $zip.Entries | Where-Object { $_.FullName -like '*.nuspec' -and $_.FullName -notlike '*/*' } | Select-Object -First 1
    if ($null -eq $nuspec) { $failures += "$($archive.Name): the .nuspec is missing."; continue }
    $reader = [System.IO.StreamReader]::new($nuspec.Open())
    try { $metadata = $reader.ReadToEnd() } finally { $reader.Dispose() }
    if ($metadata -notmatch '<license\s+type="expression">\s*MIT\s*</license>') {
      $failures += "$($archive.Name): the package must declare the MIT license expression."
    }

    $entry = $zip.GetEntry('LICENSE')
    if ($null -eq $entry) { $failures += "$($archive.Name): LICENSE is missing."; continue }
    $reader = [System.IO.StreamReader]::new($entry.Open())
    try { $packed = $reader.ReadToEnd() } finally { $reader.Dispose() }
    if ((Read-Normalized $packed) -ne $expected) {
      $failures += "$($archive.Name): the packed LICENSE differs from the root LICENSE."
    }
  }
  finally { $zip.Dispose() }
}
if ($failures.Count) {
  throw ("The packed license must match the root LICENSE:`n" + (($failures | Select-Object -Unique) -join "`n"))
}
Write-Host "PASS: $($archives.Count) package(s) declare MIT and contain the root LICENSE."
