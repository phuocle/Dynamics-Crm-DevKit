<#
.SYNOPSIS
    STEP 1 — Automated PowerShell Live Test Runner (~90% coverage, 0 LLM tokens).
    Runs Suites 00..06 against LiveMcpTest/.env ("live-test" & "dry-test"), saves verbatim captures
    and token-summary.txt into results/<RunId>/, and stops at Checkpoint 6A so you can open the
    live Mini App and run STEP 2 (Real MCP in Antigravity for the remaining ~10%).
.EXAMPLE
    # Full Step 1 (~90% automated, stops at S6-06 Review Pause — keeps Mini App alive)
    .\automation\Run-Step1-Automation.ps1

    # Re-run a specific suite on an existing RunId
    .\automation\Run-Step1-Automation.ps1 -RunId "171500" -Suites 3,4

    # Run Step 6B Teardown Cleanup after Step 2 review is finished
    .\automation\Run-Step1-Automation.ps1 -RunId "171500" -Suites 6 -IncludeTeardown
#>
param(
    [string]$RunId = "",
    [int[]]$Suites = @(0, 1, 2, 3, 4, 5, 6),
    [string]$Env = "live-test",
    [string]$DryEnv = "dry-test",
    [switch]$VerifyFirst,
    [switch]$IncludeTeardown,
    [switch]$StopOnFail
)

$ErrorActionPreference = "Stop"
$workspaceRoot = Split-Path $PSScriptRoot -Parent
$suitesDir = Join-Path $PSScriptRoot "Suites"

if ([string]::IsNullOrWhiteSpace($RunId)) {
    $RunId = (Get-Date).ToString("HHmmss")
}

Write-Host "======================================================================" -ForegroundColor Cyan
Write-Host "  DevKit MCP LiveMcpTest — STEP 1 AUTOMATION (~90% Coverage, 0 LLM)" -ForegroundColor Cyan
Write-Host "  RunId     : $RunId" -ForegroundColor Cyan
Write-Host "  Workspace : $workspaceRoot" -ForegroundColor Cyan
Write-Host "  Envs      : live='$Env', dry='$DryEnv'" -ForegroundColor Cyan
Write-Host "  Suites    : $($Suites -join ', ') | Teardown=$($IncludeTeardown.IsPresent)" -ForegroundColor Cyan
Write-Host "======================================================================" -ForegroundColor Cyan

if ($VerifyFirst) {
    Write-Host "`n[Pre-check] Verifying .env environments..." -ForegroundColor Yellow
    & (Join-Path $PSScriptRoot "Verify-McpEnvironments.ps1") -WorkspaceRoot $workspaceRoot
    if ($LASTEXITCODE -ne 0) {
        Write-Host "[ABORT] Environment verification failed." -ForegroundColor Red
        exit 1
    }
}

$suiteScripts = @{
    0 = "00.Preflight-ReadOnly.ps1"
    1 = "01.Alm-Schema.ps1"
    2 = "02.Ui-Commanding.ps1"
    3 = "03.Data-Bulk-Sharing.ps1"
    4 = "04.Logic-Automation.ps1"
    5 = "05.Admin-Security-Diagnostics.ps1"
    6 = "06.Assets-Upgrade-Cleanup.ps1"
}

$overallSw = [System.Diagnostics.Stopwatch]::StartNew()
$failedSuites = 0

foreach ($num in $Suites) {
    if (-not $suiteScripts.ContainsKey($num)) {
        Write-Host "[WARN] Unknown suite number '$num' — skipping." -ForegroundColor Yellow
        continue
    }
    $scriptPath = Join-Path $suitesDir $suiteScripts[$num]
    $global:LASTEXITCODE = 0

    $invokeParams = @{
        WorkspaceRoot = $workspaceRoot
        RunId         = $RunId
        Env           = $Env
        DryEnv        = $DryEnv
    }
    if ($StopOnFail) { $invokeParams["StopOnFail"] = $true }
    if ($num -eq 6 -and $IncludeTeardown) { $invokeParams["IncludeTeardown"] = $true }

    & $scriptPath @invokeParams
    if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) {
        $failedSuites++
        if ($StopOnFail) {
            Write-Host "`n[STOP-ON-FAIL] Stopping after Suite $num failure." -ForegroundColor Red
            break
        }
    }
}
$overallSw.Stop()

# Run token measurement on results/<RunId>
$resultsDir = Join-Path (Join-Path $workspaceRoot "results") $RunId
$measureScript = Join-Path (Join-Path $workspaceRoot "suites") "Measure-LiveTestTokens.ps1"
if (Test-Path $measureScript) {
    Write-Host "`n[Token Audit] Running Measure-LiveTestTokens.ps1 -RunId $RunId ..." -ForegroundColor Cyan
    & $measureScript -RunId $RunId
}

# Update LiveTestReport.md, bugs-to-fix.txt & compute final CatalogChecklist.checked.md counts
. (Join-Path $PSScriptRoot "TestHarness.ps1")
Update-LiveTestReport -RunId $RunId -ResultsDirPath $resultsDir
$bugInfo = Write-BugsPromptFile -RunId $RunId -ResultsDirPath $resultsDir
$ck = Get-CatalogChecklistStats -ResultsDirPath $resultsDir

# Build consolidated Step 1 summary Markdown
$sumPass = 0; $sumFail = 0; $sumExp = 0; $sumTotal = 0; $sumCalls = 0; $sumElicits = 0
$rows = @()
foreach ($jf in (Get-ChildItem -Path $resultsDir -Filter "suite-*.summary.json" -ErrorAction SilentlyContinue | Sort-Object Name)) {
    $r = Get-Content $jf.FullName -Raw -Encoding UTF8 | ConvertFrom-Json
    $sumPass += [int]$r.pass; $sumFail += [int]$r.fail; $sumExp += [int]$r.expectedLimit
    $sumTotal += [int]$r.total; $sumCalls += [int]$r.calls; $sumElicits += [int]$r.elicitations
    $rows += "| Suite $($r.code) | $($r.name) | $($r.pass) | $($r.fail) | $($r.expectedLimit) | $($r.calls) | $($r.elicitations) | $($r.seconds)s | [$($r.captureFile)](./$($r.captureFile)) |"
}

$statePath = Join-Path $resultsDir "run-state.json"
$appUrl = ""
if (Test-Path $statePath) {
    $st = Get-Content $statePath -Raw -Encoding UTF8 | ConvertFrom-Json
    $appUrl = [string]$st.appUrl
}

$sb = [System.Text.StringBuilder]::new()
[void]$sb.AppendLine("# Step 1 Automation Summary — Run ``$RunId``")
[void]$sb.AppendLine("")
[void]$sb.AppendLine("- **Generated:** $((Get-Date).ToString('yyyy-MM-dd HH:mm:ss'))")
[void]$sb.AppendLine("- **Duration:** $([Math]::Round($overallSw.Elapsed.TotalSeconds, 1))s")
[void]$sb.AppendLine("- **Totals:** **$sumPass PASS / $sumFail FAIL / $sumExp EXPECTED_LIMIT** (Total $sumTotal cases, $sumCalls MCP calls, $sumElicits Elicitations)")
[void]$sb.AppendLine("- **CatalogChecklist:** ``[x]=$($ck.Checked)`` · ``[~]=$($ck.ExpectedLimit)`` · ``[ ]=$($ck.Unchecked)`` / $($ck.Total) (**$($ck.Percent)%**)")
if ($bugInfo.Count -gt 0) { [void]$sb.AppendLine("- **Bugs Prompt File:** [bugs-to-fix.txt](./bugs-to-fix.txt) (**$($bugInfo.Count) bug(s) ready to copy-paste**)") }
if ($appUrl) { [void]$sb.AppendLine("- **Live Model-Driven App:** $appUrl") }
[void]$sb.AppendLine("- **LiveTestReport:** [LiveTestReport.md](./LiveTestReport.md)")
[void]$sb.AppendLine("- **Token Audit:** [token-summary.txt](./token-summary.txt)")
[void]$sb.AppendLine("- **Checklist:** [CatalogChecklist.checked.md](./CatalogChecklist.checked.md)")
[void]$sb.AppendLine("")
[void]$sb.AppendLine("| Suite | Name | PASS | FAIL | EXP_LIMIT | Calls | Elicits | Time | Capture |")
[void]$sb.AppendLine("|---|---|---:|---:|---:|---:|---:|---:|---|")
foreach ($row in $rows) { [void]$sb.AppendLine($row) }
[void]$sb.AppendLine("| **ALL** | **TOTAL** | **$sumPass** | **$sumFail** | **$sumExp** | **$sumCalls** | **$sumElicits** | **$([Math]::Round($overallSw.Elapsed.TotalSeconds, 1))s** | — |")

$summaryPath = Join-Path $resultsDir "step1-summary.md"
[System.IO.File]::WriteAllText($summaryPath, $sb.ToString(), [System.Text.UTF8Encoding]::new($false))

Write-Host "`n======================================================================" -ForegroundColor Cyan
Write-Host ("STEP 1 COMPLETE: {0} PASS / {1} FAIL / {2} EXPECTED_LIMIT ({3} calls, {4:N1}s)" -f $sumPass, $sumFail, $sumExp, $sumCalls, $overallSw.Elapsed.TotalSeconds) -ForegroundColor $(if ($sumFail -eq 0 -and $failedSuites -eq 0) { "Green" } else { "Red" })
Write-Host ("Checklist      : [x]={0} | [~]={1} | [ ]={2} / {3} ({4}%)" -f $ck.Checked, $ck.ExpectedLimit, $ck.Unchecked, $ck.Total, $ck.Percent) -ForegroundColor Cyan
Write-Host "Report         : $(Join-Path $resultsDir 'LiveTestReport.md')" -ForegroundColor Cyan
Write-Host "Checklist File : $(Join-Path $resultsDir 'CatalogChecklist.checked.md')" -ForegroundColor Cyan
if ($bugInfo.Count -gt 0) {
    Write-Host ("Bugs Prompt    : {0} ({1} bug(s) ready to review & copy-paste)" -f $bugInfo.Path, $bugInfo.Count) -ForegroundColor Red
}
if ($appUrl) { Write-Host "Mini App       : $appUrl" -ForegroundColor Green }
Write-Host "Next           : Open Antigravity on LiveMcpTest and run Step 2 (~10% real MCP checklist in Step2-RealMcp-Checklist.md)" -ForegroundColor Yellow
if (-not $IncludeTeardown) {
    Write-Host "Cleanup        : When done reviewing, run: .\automation\Run-Step1-Automation.ps1 -RunId `"$RunId`" -Suites 6 -IncludeTeardown" -ForegroundColor DarkGray
}
Write-Host "======================================================================" -ForegroundColor Cyan

if ($sumFail -gt 0 -or $failedSuites -gt 0) { exit 1 } else { exit 0 }
