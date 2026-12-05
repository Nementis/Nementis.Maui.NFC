<#
.SYNOPSIS
Runs the five production-boundary instrumentation suites on a selected Android emulator/device.
.DESCRIPTION
Requests raw Android instrumentation output and asserts its result code and PASS
marker, not adb's exit code alone. These tests use recording RF facades: they establish native lifecycle,
bindings and manifest wiring, never physical NFC behavior.
.PARAMETER ApkDirectory
Directory containing exactly one signed NFC instrumentation APK.
.PARAMETER OutputDirectory
Directory receiving per-suite adb result logs.
.PARAMETER Serial
Required adb emulator/device serial, preventing accidental selection of another connected device.
#>
[CmdletBinding()]
param(
  [Parameter(Mandatory)][string] $ApkDirectory,
  [Parameter(Mandatory)][string] $OutputDirectory,
  [Parameter(Mandatory)][string] $Serial
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$apks = @(Get-ChildItem $ApkDirectory -Filter '*-Signed.apk' -File)
if ($apks.Count -ne 1) { throw 'Supply a directory containing exactly one signed instrumentation APK.' }
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
& adb -s $Serial install -r $apks[0].FullName
if ($LASTEXITCODE) { throw "Instrumentation APK installation failed ($LASTEXITCODE)." }
foreach ($suite in @('ReaderMode', 'Dispatch', 'Connection', 'Ndef', 'Management')) {
  $result = & adb -s $Serial shell am instrument -w -r `
    "org.nementis.nfc.devicetests/org.nementis.nfc.devicetests.${suite}Instrumentation" 2>&1
  $exit = $LASTEXITCODE
  $result | Tee-Object -FilePath (Join-Path $OutputDirectory "$suite.txt")
  $text = $result -join "`n"
  if ($exit -ne 0 -or $text -notmatch '(?m)^INSTRUMENTATION_CODE: -1\s*$' -or
      $text -notmatch 'PASS:' -or $text -match 'FAIL:|INSTRUMENTATION_FAILED|Process crashed') {
    throw "$suite Android instrumentation did not pass; inspect its result log."
  }
}
