#Requires -Version 7.0
<#
.SYNOPSIS
  Verifies that internal documentation links resolve.

.DESCRIPTION
  Checks every Markdown file of the repository (tracked and untracked, honoring .gitignore). A link is internal when it is relative, an in-page anchor, or a github.com URL of this
  repository (blob/tree on any branch), which is resolved against the working tree. The target file or
  directory must exist; an anchor into a Markdown file must match a GitHub heading slug or an explicit
  id/name attribute. Links inside fenced code blocks and inline code are ignored. External URLs are not
  fetched. Exits with 1 and lists every broken link when any link does not resolve.

.EXAMPLE
  pwsh -File engineering/Test-DocumentationLinks.ps1
#>
[CmdletBinding()]
param(
  [string] $Root = (Split-Path -Parent $PSScriptRoot)
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$Root = (Resolve-Path -LiteralPath $Root).Path
$repositoryUrl = '^https://github\.com/Nementis/Nementis\.Maui\.NFC/(?:blob|tree)/[^/]+/(?<path>[^?#]*)(?:\?[^#]*)?(?<anchor>#.*)?$'
$excluded = '^artifacts/|(?:^|/)(?:bin|obj|node_modules)/'
$anchorCache = @{}
$entryCache = @{}

function Get-WithoutFences([string] $text) {
  # Blank out fenced code while preserving offsets and line numbers.
  return [regex]::Replace($text, '(?ms)^[ \t]*(```|~~~).*?^[ \t]*\1[ \t]*$', { param($m) [regex]::Replace($m.Value, '[^\n]', ' ') })
}

function Get-WithoutCode([string] $text) {
  return [regex]::Replace((Get-WithoutFences $text), '`[^`\n]*`', { param($m) ' ' * $m.Value.Length })
}

function Get-Anchors([string] $file) {
  if ($anchorCache.ContainsKey($file)) { return $anchorCache[$file] }
  $text = [IO.File]::ReadAllText($file).Replace("`r`n", "`n")
  $anchors = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
  foreach ($heading in [regex]::Matches((Get-WithoutFences $text), '(?m)^#{1,6}[ \t]+(.+?)[ \t]*#*[ \t]*$')) {
    $title = [regex]::Replace($heading.Groups[1].Value, '<[^>]+>', '')
    $title = [regex]::Replace($title, '\[([^\]]*)\]\([^)]*\)', '$1')
    $slug = [regex]::Replace($title.ToLowerInvariant(), '[^\p{L}\p{Nd}\p{Mn}\s_-]', '').Replace(' ', '-')
    $unique = $slug
    for ($index = 1; -not $anchors.Add($unique); $index++) { $unique = "$slug-$index" }
  }
  foreach ($id in [regex]::Matches((Get-WithoutFences $text), '<\w+\s[^>]*\b(?:id|name)="([^"]+)"')) { [void] $anchors.Add($id.Groups[1].Value) }
  $anchorCache[$file] = $anchors
  return $anchors
}

function Test-ExactCase([string] $path) {
  # Case-insensitive file systems would hide links that break on Linux and on github.com.
  if (-not $path.StartsWith($Root, [StringComparison]::OrdinalIgnoreCase)) { return $true }
  $current = $Root
  foreach ($segment in $path.Substring($Root.Length).Split([char[]] '\/', [StringSplitOptions]::RemoveEmptyEntries)) {
    if (-not $entryCache.ContainsKey($current)) {
      $entryCache[$current] = [Collections.Generic.HashSet[string]]::new(
        [string[]] @([IO.Directory]::GetFileSystemEntries($current) | ForEach-Object { [IO.Path]::GetFileName($_) }),
        [StringComparer]::Ordinal)
    }
    if (-not $entryCache[$current].Contains($segment)) { return $false }
    $current = Join-Path $current $segment
  }
  return $true
}

function Resolve-Target([string] $source, [string] $target) {
  # Returns the absolute path and anchor of a link to check, or $null for external and non-file links.
  if ($target -match '^(?:mailto|tel|data):') { return $null }
  if ($target -match '^[a-z][a-z0-9+.-]*:') {
    $match = [regex]::Match($target, $repositoryUrl)
    if (-not $match.Success) { return $null }
    $resolved = Join-Path $Root ([Uri]::UnescapeDataString($match.Groups['path'].Value))
    $anchor = $match.Groups['anchor'].Value
  }
  else {
    $hash = $target.IndexOf('#')
    $path = if ($hash -lt 0) { $target } else { $target.Substring(0, $hash) }
    $anchor = if ($hash -lt 0) { '' } else { $target.Substring($hash) }
    $path = [Uri]::UnescapeDataString(($path -split '\?')[0])
    $resolved = if ($path.Length -eq 0) { $source } else { Join-Path (Split-Path -Parent $source) $path }
  }
  return @{ Path = [IO.Path]::GetFullPath($resolved).TrimEnd([IO.Path]::DirectorySeparatorChar); Anchor = $anchor }
}

function Test-Target([string] $source, [string] $target) {
  $link = Resolve-Target $source $target
  if ($null -eq $link) { return $null }
  $resolved = $link.Path
  if (-not (Test-Path -LiteralPath $resolved)) { return 'target does not exist' }
  if (-not (Test-ExactCase $resolved)) { return 'target exists only with different letter case' }
  if ($link.Anchor.Length -gt 1 -and $resolved.EndsWith('.md', [StringComparison]::OrdinalIgnoreCase) -and
      (Test-Path -LiteralPath $resolved -PathType Leaf)) {
    $name = [Uri]::UnescapeDataString($link.Anchor.Substring(1))
    if (-not (Get-Anchors $resolved).Contains($name)) { return "anchor '$name' not found" }
  }
  return $null
}

Push-Location $Root
try {
  $files = @(git ls-files --cached --others --exclude-standard -- '*.md' | Sort-Object -Unique |
    Where-Object { $_ -notmatch $excluded -and (Test-Path -LiteralPath $_ -PathType Leaf) })
  if ($LASTEXITCODE) { throw 'git ls-files failed.' }
}
finally { Pop-Location }

$failures = [Collections.Generic.List[string]]::new()
$checked = 0
foreach ($relative in $files) {
  $file = Join-Path $Root $relative
  $text = [IO.File]::ReadAllText($file).Replace("`r`n", "`n")
  $code = Get-WithoutCode $text
  $targets = @([regex]::Matches($code, '\]\((?<target><[^>\n]+>|[^)\s]+)(?:\s+"[^"]*")?\)')) +
    @([regex]::Matches($code, '(?m)^\s{0,3}\[[^\]]+\]:\s*(?<target>\S+)')) +
    @([regex]::Matches($code, '<a\s[^>]*href="(?<target>[^"]+)"'))
  foreach ($match in $targets) {
    $target = $match.Groups['target'].Value.Trim('<', '>')
    $checked++
    $problem = Test-Target $file $target
    if ($problem) {
      $line = ($code.Substring(0, $match.Index) -split "`n").Count
      $failures.Add("${relative}:${line}: '$target': $problem")
      if ($env:GITHUB_ACTIONS -eq 'true') { Write-Output "::error file=$relative,line=$line::Broken link '$target': $problem" }
    }
  }
}

if ($failures.Count) {
  $failures | ForEach-Object { Write-Host $_ }
  Write-Host "$($failures.Count) broken internal link(s) in $($files.Count) file(s)."
  exit 1
}
Write-Host "All $checked links in $($files.Count) file(s) resolve."
