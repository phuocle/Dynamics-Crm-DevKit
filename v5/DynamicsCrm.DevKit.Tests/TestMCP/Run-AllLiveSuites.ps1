param(
    [string]$WorkDir = $PSScriptRoot
)

$ErrorActionPreference = "Stop"
$sw = [System.Diagnostics.Stopwatch]::StartNew()
$suites = @(
    @{ Name = "Suite 1 (Read-Only, Multi-Env Diff & Dry-Run Guard)"; Script = "Run-LiveSuite1-ReadOnly.ps1" },
    @{ Name = "Suite 2 (Fresh E2E: WU-01..08 & WU2-01..07)";        Script = "Run-LiveSuite2-FreshE2E.ps1" },
    @{ Name = "Suite 3 (Deep Coverage: Data, Grid, Form, Chart, Admin, Assets)"; Script = "Run-LiveSuite3-DeepCoverage.ps1" }
)

$failed = 0
foreach ($s in $suites) {
    Write-Host "`n======================================================================" -ForegroundColor Magenta
    Write-Host "RUNNING: $($s.Name)" -ForegroundColor Magenta
    Write-Host "======================================================================" -ForegroundColor Magenta
    $global:LASTEXITCODE = 0
    & (Join-Path $WorkDir $s.Script)
    if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) {
        $failed++
        Write-Host "FAILED: $($s.Name) (exit=$LASTEXITCODE)" -ForegroundColor Red
    }
}

$sw.Stop()
Write-Host "`n======================================================================" -ForegroundColor Cyan
Write-Host ("ALL LIVE SUITES COMPLETED in {0:N1}s — Failed Suites: {1}" -f $sw.Elapsed.TotalSeconds, $failed) -ForegroundColor $(if ($failed -eq 0) { "Green" } else { "Red" })
Write-Host "======================================================================" -ForegroundColor Cyan
if ($failed -gt 0) { exit 1 }
