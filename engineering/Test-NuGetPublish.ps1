#Requires -Version 7.0
<#
.SYNOPSIS
Exercises the workflow's actual push block with a recording dotnet stub; never contacts a feed.
.DESCRIPTION
Checks native absolute paths (including spaces), dependency order, missing archives
and native-command failures. Run on Windows or Linux; no SDK or credentials are required.
#>
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$workflow = Get-Content (Join-Path $PSScriptRoot '..\.github\workflows\publish-nuget.yml') -Raw
$pattern = '(?m)^      - name: Publish contracts, library and their symbols\r?\n' +
  '(?:^        .*\r?\n)*?^        run: \|\r?\n(?<body>(?:^          .*(?:\r?\n|$))+)'
$match = [regex]::Match($workflow, $pattern)
if (!$match.Success) { throw 'Cannot find the publishing step; update this regression harness with the workflow.' }
$push = [scriptblock]::Create([regex]::Replace($match.Groups['body'].Value, '(?m)^ {10}', ''))
$fixture = [System.IO.Directory]::CreateTempSubdirectory('nfc publish ').FullName
$oldVersion = $env:PACKAGE_VERSION
$script:calls = [System.Collections.Generic.List[object]]::new()
$script:exitCode = 0
function dotnet {
  $script:calls.Add(@($args))
  $global:LASTEXITCODE = $script:exitCode
}
Push-Location $fixture
try {
  $env:PACKAGE_VERSION = '0.0.0-publish.test'
  $packages = New-Item -ItemType Directory -Path .\artifacts\nuget
  $ids = @('Nementis.Maui.NFC.Contracts', 'Nementis.Maui.NFC')
  foreach ($id in $ids) {
    New-Item -ItemType File -Path (Join-Path $packages.FullName "$id.$env:PACKAGE_VERSION.nupkg") | Out-Null
  }
  & $push
  if ($script:calls.Count -ne 2) { throw 'Expected exactly two package pushes.' }
  for ($index = 0; $index -lt $ids.Count; $index++) {
    $arguments = $script:calls[$index]
    $expected = Join-Path $packages.FullName "$($ids[$index]).$env:PACKAGE_VERSION.nupkg"
    if ($arguments[0] -ne 'nuget' -or $arguments[1] -ne 'push' -or $arguments[2] -cne $expected -or
        ![System.IO.Path]::IsPathFullyQualified($arguments[2]) -or !(Test-Path -LiteralPath $arguments[2] -PathType Leaf)) {
      throw 'Push must receive each existing archive as one native absolute path, contracts first.'
    }
  }

  $script:calls.Clear()
  $script:exitCode = 17
  $failure = $null
  try { & $push } catch { $failure = $_ }
  if ($null -eq $failure -or $failure.Exception.Message -notlike 'NuGet publication failed:*' -or $script:calls.Count -ne 1) {
    throw 'A failed contracts push must fail the step without pushing the library.'
  }

  $script:calls.Clear()
  $script:exitCode = 0
  Remove-Item -LiteralPath (Join-Path $packages.FullName "$($ids[0]).$env:PACKAGE_VERSION.nupkg")
  $failure = $null
  try { & $push } catch { $failure = $_ }
  if ($null -eq $failure -or $script:calls.Count -ne 0) {
    throw 'A missing archive must fail before invoking dotnet.'
  }
  Write-Output 'PASS: native paths with spaces, dependency order, native failure and missing archive.'
}
finally {
  Pop-Location
  $env:PACKAGE_VERSION = $oldVersion
  Remove-Item -LiteralPath $fixture -Recurse -Force
  # The recording stub sets the native exit code; GitHub Actions' pwsh shell exits with it.
  $global:LASTEXITCODE = 0
}
