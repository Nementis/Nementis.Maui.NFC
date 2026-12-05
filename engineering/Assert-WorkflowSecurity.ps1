<#
.SYNOPSIS
Verifies the repository's GitHub Actions security rules.
.DESCRIPTION
Every external action must be pinned to a full commit SHA followed by a "# vX.Y.Z" or "# vX.Y" comment
(some actions, for example sonarqube-auth-action, publish two-part release tags that Dependabot copies).
Every workflow must declare top-level permissions; granted scopes must be read/none, except
id-token: write, which only requests an OIDC token and cannot modify the repository.
Only publish-nuget.yml may publish NuGet packages; other publication commands remain forbidden.
.PARAMETER WorkflowDirectory
The directory containing the workflow files; defaults to the repository's .github/workflows.
#>
[CmdletBinding()]
param(
  [string] $WorkflowDirectory = (Join-Path (Split-Path $PSScriptRoot -Parent) '.github/workflows')
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$workflows = @(Get-ChildItem -LiteralPath $WorkflowDirectory -File | Where-Object Extension -in '.yml', '.yaml')
if ($workflows.Count -eq 0) { throw "No workflows found in $WorkflowDirectory." }
$failures = [System.Collections.Generic.List[string]]::new()
foreach ($workflow in $workflows) {
  $lines = @(Get-Content -LiteralPath $workflow.FullName)
  $hasTopLevelPermissions = $false
  $permissionIndent = -1
  for ($i = 0; $i -lt $lines.Count; $i++) {
    $line = $lines[$i]
    $location = "$($workflow.Name):$($i + 1)"
    if ($line -match '^\s*#' -or $line.Trim() -eq '') { continue }
    $indent = $line.Length - $line.TrimStart().Length

    if ($line -match '^\s*(-\s+)?uses:\s*(?<ref>[^\s#]+)\s*(?<comment>#.*)?$') {
      $ref = $Matches.ref.Trim('''', '"')
      $comment = if ($Matches.ContainsKey('comment')) { $Matches.comment } else { '' }
      if ($ref -notmatch '^(\./|docker://)' -and
          ($ref -notmatch '^[\w.-]+/[\w./-]+@[0-9a-f]{40}$' -or $comment -notmatch '^#\s*v\d+\.\d+(\.\d+)?\s*$')) {
        $failures.Add("${location}: '$ref' must be pinned to a full SHA with a '# vX.Y.Z' or '# vX.Y' comment.")
      }
    }

    if ($line -match '(?i)\b(npm\s+publish|gh\s+release\s+create)\b' -or
        ($line -match '(?i)\b(nuget(\.exe)?\s+push)\b' -and $workflow.Name -cne 'publish-nuget.yml')) {
      $failures.Add("${location}: only publish-nuget.yml may publish NuGet packages; other publication is forbidden.")
    }

    if ($permissionIndent -ge 0 -and $indent -le $permissionIndent) { $permissionIndent = -1 }
    if ($line -match '^(?<indent>\s*)permissions:\s*(?<value>[^#]*?)\s*(#.*)?$') {
      if ($Matches.indent.Length -eq 0) { $hasTopLevelPermissions = $true }
      $value = $Matches.value
      if ($value -eq '') { $permissionIndent = $indent }
      elseif ($value -notin '{}', 'read-all') {
        $failures.Add("${location}: permissions '$value' are not read-only.")
      }
      continue
    }
    if ($permissionIndent -ge 0 -and $line -match '^\s*(?<scope>[\w-]+):\s*(?<access>\w+)') {
      $scope = $Matches.scope
      $access = $Matches.access
      if ($access -notin 'read', 'none' -and -not ($scope -eq 'id-token' -and $access -eq 'write')) {
        $failures.Add("${location}: permission '${scope}: $access' is not read-only.")
      }
    }
  }
  if (-not $hasTopLevelPermissions) { $failures.Add("$($workflow.Name): missing top-level permissions.") }
}
if ($failures.Count) { throw "Workflow security check failed:`n$($failures -join "`n")" }
"Workflow security check passed for $($workflows.Count) workflow(s)."
