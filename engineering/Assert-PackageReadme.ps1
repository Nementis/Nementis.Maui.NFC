<#
.SYNOPSIS
Fails when the README packed in a NuGet archive contains links that are relative to the repository.
.DESCRIPTION
nuget.org renders the packed README outside the repository, so a relative link or image
reference is broken there. Markdown inline links/images, reference definitions, autolinks
and HTML href/src attributes are inspected outside code. Absolute URLs, protocol-relative
URLs, mailto:/tel: and in-page #anchors are accepted. The script only reads the archives.
.PARAMETER PackageDirectory
The directory containing the .nupkg archives to inspect.
#>
[CmdletBinding()]
param(
  [Parameter(Mandatory)][string] $PackageDirectory
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Add-Type -AssemblyName System.IO.Compression.FileSystem

$archives = @(Get-ChildItem -LiteralPath $PackageDirectory -Filter '*.nupkg' -File |
  Where-Object { $_.Name -notlike '*.symbols.nupkg' })
if ($archives.Count -eq 0) { throw "No .nupkg archive found in $PackageDirectory." }

$failures = @()
foreach ($archive in $archives) {
  $zip = [System.IO.Compression.ZipFile]::OpenRead($archive.FullName)
  try {
    $entry = $zip.GetEntry('README.md')
    if ($null -eq $entry) { $failures += "$($archive.Name): README.md is missing."; continue }
    $reader = [System.IO.StreamReader]::new($entry.Open())
    try { $readme = $reader.ReadToEnd() } finally { $reader.Dispose() }
  }
  finally { $zip.Dispose() }

  $text = [regex]::Replace($readme, '(?ms)^[ \t]*(```|~~~).*?^[ \t]*\1[ \t]*$', '')
  $text = [regex]::Replace($text, '`[^`\r\n]*`', '')
  $targets = @()
  $targets += [regex]::Matches($text, '\]\(\s*<?([^)\s>]*)') | ForEach-Object { $_.Groups[1].Value }
  $targets += [regex]::Matches($text, '(?m)^[ \t]{0,3}\[[^\]]+\]:[ \t]*<?([^\s>]+)') | ForEach-Object { $_.Groups[1].Value }
  $targets += [regex]::Matches($text, '(?i)\b(?:href|src)\s*=\s*["'']?([^"''\s>]+)') | ForEach-Object { $_.Groups[1].Value }
  foreach ($target in $targets) {
    if ($target -eq '' -or $target.StartsWith('#') -or $target -match '^(?:[a-zA-Z][a-zA-Z0-9+.-]*:|//)') { continue }
    $failures += "$($archive.Name): README.md contains the relative link '$target'."
  }
}
if ($failures.Count) {
  throw ("The packed README must not contain relative links:`n" + (($failures | Select-Object -Unique) -join "`n"))
}
Write-Host "PASS: packed README of $($archives.Count) package(s) contains no relative links."
