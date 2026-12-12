<#
  CapyRecorder - deploy web/ to docs/ (fallback for "Deploy from a branch")
  ------------------------------------------------------------------------
  Why this script exists
    GitHub Pages can serve either:
      * via GitHub Actions  -> .github/workflows/pages.yml  (preferred)
      * via "Deploy from a branch" -> branch: main, folder: / (root) or /docs
    GitHub only allows "/" (root) or "/docs" for the branch mode. If the
    account cannot publish "/web", mirror web/ into docs/ and publish /docs.

  Usage (PowerShell 5.1 or 7, from anywhere):
      powershell -ExecutionPolicy Bypass -File packaging\deploy-pages.ps1
      powershell -ExecutionPolicy Bypass -File packaging\deploy-pages.ps1 -Force
      powershell -ExecutionPolicy Bypass -File packaging\deploy-pages.ps1 -Source <dir> -Target <dir>

  Notes
    - This file is intentionally ASCII-only: Windows PowerShell 5.1 reads a
      script without a BOM as ANSI, so any non-ASCII comment would be garbled.
    - The target folder is wiped before copying. docs/ is a generated mirror;
      never put hand-written files there.
    - .nojekyll is copied as-is (it must exist in the published folder).
    - This script does not run git. Commit and push yourself.
#>

[CmdletBinding()]
param(
    [string]$Source,
    [string]$Target,
    [switch]$Force
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot

if (-not $Source) { $Source = Join-Path $repoRoot 'web' }
if (-not $Target) { $Target = Join-Path $repoRoot 'docs' }

function Fail([string]$message) {
    Write-Host "[FAIL] $message" -ForegroundColor Red
    exit 1
}

if (-not (Test-Path -LiteralPath $Source -PathType Container)) {
    Fail "source folder not found: $Source"
}
if (-not (Test-Path -LiteralPath (Join-Path $Source 'index.html'))) {
    Fail "source folder has no index.html: $Source"
}
if (-not (Test-Path -LiteralPath (Join-Path $Source '.nojekyll'))) {
    Write-Host "[WARN] .nojekyll is missing in source; GitHub Pages may run Jekyll." -ForegroundColor Yellow
}

Write-Host "source : $Source"
Write-Host "target : $Target"

if (Test-Path -LiteralPath $Target -PathType Container) {
    $existing = Get-ChildItem -LiteralPath $Target -Force
    if ($existing.Count -gt 0 -and -not $Force) {
        Write-Host ""
        Write-Host "[!] target folder is not empty; it will be WIPED and replaced." -ForegroundColor Yellow
        $answer = Read-Host "Type YES to continue"
        if ($answer -ne 'YES') {
            Fail "aborted by user"
        }
    }
    Remove-Item -LiteralPath $Target -Recurse -Force -Confirm:$false
}

New-Item -ItemType Directory -Path $Target -Force | Out-Null

Copy-Item -Path (Join-Path $Source '*') -Destination $Target -Recurse -Force
# Copy-Item '*' skips dotfiles; copy the ones Pages needs explicitly
foreach ($name in @('.nojekyll')) {
    $file = Join-Path $Source $name
    if (Test-Path -LiteralPath $file) {
        Copy-Item -LiteralPath $file -Destination (Join-Path $Target $name) -Force
    }
}

$files = Get-ChildItem -LiteralPath $Target -Recurse -File
$bytes = ($files | Measure-Object -Property Length -Sum).Sum
Write-Host ""
Write-Host "[OK] mirrored $($files.Count) files, $bytes bytes into $Target" -ForegroundColor Green
Write-Host "Next steps:"
Write-Host "  1) git add docs"
Write-Host "  2) git commit -m 'chore: mirror web to docs for Pages'"
Write-Host "  3) git push"
Write-Host "  4) Repo Settings -> Pages -> Source: Deploy from a branch -> main / docs"
Write-Host ""
Write-Host "Reminder: docs/ is generated. Do not edit it by hand."
exit 0
