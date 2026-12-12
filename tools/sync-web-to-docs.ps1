<#
  CapyRecorder - sync web/ to docs/ (thin forwarder)
  -------------------------------------------------
  docs/architecture.md section 11 mentions tools/sync-web-to-docs.ps1.
  The real implementation lives in packaging/deploy-pages.ps1; this file
  only forwards arguments so both documented paths work.

  ASCII-only on purpose: Windows PowerShell 5.1 reads a BOM-less script as
  ANSI, so non-ASCII characters in comments would be garbled.

  Usage:
      powershell -ExecutionPolicy Bypass -File tools\sync-web-to-docs.ps1
      powershell -ExecutionPolicy Bypass -File tools\sync-web-to-docs.ps1 -Force
#>

[CmdletBinding()]
param(
    [switch]$Force
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$script = Join-Path $repoRoot 'packaging\deploy-pages.ps1'

if (-not (Test-Path -LiteralPath $script)) {
    Write-Host "[FAIL] not found: $script" -ForegroundColor Red
    exit 1
}

$args2 = @()
if ($Force) { $args2 += '-Force' }

& $script @args2
exit $LASTEXITCODE
