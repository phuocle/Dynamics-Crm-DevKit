# Shared Live Test Automation Harness for LiveMcpTest (Step 1: ~90% Automated Pass)
# Upgraded from TestMCP/TestHarness.ps1:
#   - Uses LiveMcpTest/.env ("live-test" & "dry-test")
#   - Persists cross-suite Mini App IDs in results/<RUN_ID>/run-state.json
#   - Exports verbatim Markdown captures in TestAllMcpCall3 / Measure-LiveTestTokens.ps1 format
#   - Supports PASS, FAIL, and EXPECTED_LIMIT statuses
#   - Initializes results/<RUN_ID>/LiveTestReport.md and CatalogChecklist.checked.md automatically

. (Join-Path $PSScriptRoot "McpStdioClient.ps1")

$script:LiveResults = [System.Collections.Generic.List[object]]::new()
$script:SuiteName = ""
$script:SuiteCode = ""
$script:SuiteFileName = ""
$script:SuiteSw = $null
$script:ActiveSession = $null
$script:LiveMcpRoot = Split-Path $PSScriptRoot -Parent
$script:RunId = ""
$script:ResultsDir = ""
$script:StatePath = ""
$script:StopOnFail = $false

$script:SuiteCaptureMap = @{
    "00" = "00.preflight.md"
    "01" = "01.schema.md"
    "02" = "02.ui-commanding.md"
    "03" = "03.data-sharing.md"
    "04" = "04.logic.md"
    "05" = "05.admin.md"
    "06" = "06.assets-cleanup.md"
}

function Initialize-LiveRun {
    param(
        [string]$RunId = "",
        [string]$WorkspaceRoot = (Split-Path $PSScriptRoot -Parent)
    )
    $script:LiveMcpRoot = $WorkspaceRoot
    if ([string]::IsNullOrWhiteSpace($RunId)) {
        $RunId = (Get-Date).ToString("HHmmss")
    }
    $script:RunId = $RunId
    $script:ResultsDir = Join-Path (Join-Path $WorkspaceRoot "results") $RunId
    $script:StatePath = Join-Path $script:ResultsDir "run-state.json"

    if (-not (Test-Path $script:ResultsDir)) {
        New-Item -ItemType Directory -Path $script:ResultsDir -Force | Out-Null
    }
    $exportsDir = Join-Path $script:ResultsDir "exports"
    if (-not (Test-Path $exportsDir)) {
        New-Item -ItemType Directory -Path $exportsDir -Force | Out-Null
    }

    # Copy templates on first suite of a RunId
    $suitesTemplatesDir = Join-Path $WorkspaceRoot "suites"
    $reportDst = Join-Path $script:ResultsDir "LiveTestReport.md"
    if (-not (Test-Path $reportDst)) {
        $reportSrc = Join-Path $suitesTemplatesDir "LiveTestReport.md"
        if (Test-Path $reportSrc) { Copy-Item $reportSrc $reportDst -Force }
    }
    $checkDst = Join-Path $script:ResultsDir "CatalogChecklist.checked.md"
    if (-not (Test-Path $checkDst)) {
        $checkSrc = Join-Path $suitesTemplatesDir "CatalogChecklist.md"
        if (Test-Path $checkSrc) { Copy-Item $checkSrc $checkDst -Force }
    }

    return $script:RunId
}

function Get-RunState {
    if ([string]::IsNullOrWhiteSpace($script:StatePath) -or -not (Test-Path $script:StatePath)) {
        return @{
            runId             = $script:RunId
            prefix            = "dkt"
            publisherUnique   = "dkt_pub_$($script:RunId)"
            solutionUnique    = "DevKitMiniApp_$($script:RunId)"
            projectTable      = "dkt_project_$($script:RunId)"
            expenseTable      = "dkt_expense_$($script:RunId)"
            globalChoice      = "dkt_projectstatus_$($script:RunId)"
            relAccountProject = "dkt_account_dkt_project_$($script:RunId)"
            relProjectExpense = "dkt_project_dkt_expense_$($script:RunId)"
            relProjectContact = "dkt_project_contact_$($script:RunId)"
            appUnique         = "dkt_tracker_$($script:RunId)"
            wrFormJs          = "dkt_/scripts/project_form_$($script:RunId).js"
            customApiName     = "dkt_ApproveProject_$($script:RunId)"
            connRefName       = "dkt_dataverse_ref_$($script:RunId)"
            fspName           = "Finance Auditors $($script:RunId)"
            teamName          = "Project Auditors $($script:RunId)"
            queueName         = "Project Approval Queue $($script:RunId)"
            projectIds        = @()
            expenseIds        = @()
            accountIds        = @()
        }
    }
    $raw = Get-Content -Path $script:StatePath -Raw -Encoding UTF8 | ConvertFrom-Json
    $ht = @{}
    foreach ($p in $raw.PSObject.Properties) {
        $ht[$p.Name] = $p.Value
    }
    return $ht
}

function Save-RunState {
    param([hashtable]$State)
    if ([string]::IsNullOrWhiteSpace($script:StatePath)) { return }
    $json = $State | ConvertTo-Json -Depth 15
    [System.IO.File]::WriteAllText($script:StatePath, $json, [System.Text.UTF8Encoding]::new($false))
}

function Initialize-LiveSuite {
    param(
        [string]$Code,
        [string]$Name,
        [string]$RunId = "",
        [string]$WorkspaceRoot = (Split-Path $PSScriptRoot -Parent),
        [bool]$StopOnFail = $false
    )
    $null = Initialize-LiveRun -RunId $RunId -WorkspaceRoot $WorkspaceRoot
    $script:LiveResults = [System.Collections.Generic.List[object]]::new()
    $script:SuiteCode = $Code
    $script:SuiteName = $Name
    $script:SuiteFileName = if ($script:SuiteCaptureMap.ContainsKey($Code)) { $script:SuiteCaptureMap[$Code] } else { "$Code.suite.md" }
    $script:SuiteSw = [System.Diagnostics.Stopwatch]::StartNew()
    $script:ActiveSession = $null
    $script:StopOnFail = $StopOnFail
    Write-Host "`n======================================================================" -ForegroundColor Cyan
    Write-Host ("=== [Suite {0}] {1} (RUN_ID={2}) ===" -f $Code, $Name, $script:RunId) -ForegroundColor Cyan
    Write-Host "======================================================================" -ForegroundColor Cyan
}

function Register-LiveSession {
    param([McpStdioSession]$Session)
    $script:ActiveSession = $Session
}

function Invoke-LiveCase {
    param([string]$Id, [string]$Name, [scriptblock]$Body)
    $startIdx = if ($null -ne $script:ActiveSession) { $script:ActiveSession.CallLog.Count } else { 0 }
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    try {
        $detail = & $Body
        $sw.Stop()
        $calls = @()
        if ($null -ne $script:ActiveSession -and $script:ActiveSession.CallLog.Count -gt $startIdx) {
            for ($i = $startIdx; $i -lt $script:ActiveSession.CallLog.Count; $i++) {
                $calls += $script:ActiveSession.CallLog[$i]
            }
        }
        $detailStr = "$detail"
        $status = if ($detailStr -like "EXPECTED_LIMIT:*") { "EXPECTED_LIMIT" } else { "PASS" }
        $color = if ($status -eq "EXPECTED_LIMIT") { "Yellow" } else { "Green" }
        Write-Host ("  [{0,-14}] {1,-6} {2,-56} ({3}ms) {4}" -f $status, $Id, $Name, $sw.ElapsedMilliseconds, $detailStr) -ForegroundColor $color
        $script:LiveResults.Add([pscustomobject]@{
            Id     = $Id
            Name   = $Name
            Status = $status
            Ms     = $sw.ElapsedMilliseconds
            Detail = $detailStr
            Calls  = $calls
        })
    } catch {
        $sw.Stop()
        $calls = @()
        if ($null -ne $script:ActiveSession -and $script:ActiveSession.CallLog.Count -gt $startIdx) {
            for ($i = $startIdx; $i -lt $script:ActiveSession.CallLog.Count; $i++) {
                $calls += $script:ActiveSession.CallLog[$i]
            }
        }
        Write-Host ("  [FAIL          ] {0,-6} {1,-56} ({2}ms) {3}" -f $Id, $Name, $sw.ElapsedMilliseconds, $_.Exception.Message) -ForegroundColor Red
        $script:LiveResults.Add([pscustomobject]@{
            Id     = $Id
            Name   = $Name
            Status = "FAIL"
            Ms     = $sw.ElapsedMilliseconds
            Detail = $_.Exception.Message
            Calls  = $calls
        })
        if ($script:StopOnFail) {
            throw
        }
    }
}

function Get-ToolText($res) {
    if ($null -eq $res -or $null -eq $res.content) { return "" }
    return (($res.content | ForEach-Object { $_.text }) -join "`n")
}

function Assert-ToolOk($res, [string]$label) {
    if ($null -eq $res) { throw "${label}: null result" }
    if ($res.isError -eq $true) {
        $txt = Get-ToolText $res
        throw "${label} failed: $txt"
    }
    return $res.structuredContent
}

function Assert-ToolErr($res, [string]$label, [string]$contains = "") {
    if ($null -eq $res) { throw "${label}: null result" }
    $txt = Get-ToolText $res
    if ($res.isError -ne $true) {
        throw "${label} expected isError=true but succeeded: $txt"
    }
    if ($contains -and ($txt -notlike "*$contains*")) {
        throw "${label} error did not contain '$contains'. Actual: $txt"
    }
    return $txt
}

function Assert-DryRunBlocked($res, [string]$label) {
    if ($null -eq $res) { throw "${label}: null result" }
    $txt = Get-ToolText $res
    $sc = $res.structuredContent
    $isBlocked = ($res.isError -eq $true) -or
                 ($txt -match "not_executed|dry[- ]?run|mutations? blocked|DRY_RUN") -or
                 ($null -ne $sc -and ($sc.status -eq "not_executed" -or $sc.dryRun -eq $true))
    if (-not $isBlocked) {
        throw "${label} expected dry-run block/not_executed, got: $txt"
    }
    return $txt
}

function Write-LiveSuiteCaptureMarkdown {
    param([int]$Pass, [int]$Fail, [int]$ExpectedLimit, [int]$Total, [double]$Elapsed)
    $outPath = Join-Path $script:ResultsDir $script:SuiteFileName
    $sb = [System.Text.StringBuilder]::new()
    [void]$sb.AppendLine("# Suite $($script:SuiteCode) — $($script:SuiteName) (Step 1 Automation)")
    [void]$sb.AppendLine("")
    [void]$sb.AppendLine("- **Run ID:** ``$($script:RunId)``")
    [void]$sb.AppendLine("- **Date:** $((Get-Date).ToString('yyyy-MM-dd HH:mm:ss'))")
    [void]$sb.AppendLine("- **Mode:** Step 1 PowerShell Automation (``McpStdioClient.ps1``)")
    [void]$sb.AppendLine("- **Result:** **$Pass PASS / $Fail FAIL / $ExpectedLimit EXPECTED_LIMIT** (Total $Total cases, ${Elapsed}s)")
    [void]$sb.AppendLine("")
    [void]$sb.AppendLine("---")
    [void]$sb.AppendLine("")

    foreach ($c in $script:LiveResults) {
        [void]$sb.AppendLine("## Test $($c.Id): $($c.Name) — [$($c.Status)] ($($c.Ms)ms)")
        [void]$sb.AppendLine("")
        [void]$sb.AppendLine("**Summary:** $($c.Detail)")
        [void]$sb.AppendLine("")
        if ($c.Calls -and $c.Calls.Count -gt 0) {
            $callIdx = 1
            foreach ($call in $c.Calls) {
                [void]$sb.AppendLine("### Call $callIdx — ``$($call.Tool)`` (``isError: $($call.IsError.ToString().ToLowerInvariant())``)")
                [void]$sb.AppendLine("")
                [void]$sb.AppendLine("``````json")
                [void]$sb.AppendLine($call.Arguments)
                [void]$sb.AppendLine("``````")
                [void]$sb.AppendLine("")
                $respText = $call.Response
                if ($respText.Length -gt 24000) {
                    $respText = $respText.Substring(0, 24000) + "`n... [truncated $($respText.Length - 24000) chars]"
                }
                [void]$sb.AppendLine("``````text")
                [void]$sb.AppendLine($respText)
                [void]$sb.AppendLine("``````")
                [void]$sb.AppendLine("")
                $callIdx++
            }
        }
        [void]$sb.AppendLine("---")
        [void]$sb.AppendLine("")
    }

    [System.IO.File]::WriteAllText($outPath, $sb.ToString(), [System.Text.UTF8Encoding]::new($false))
    return $outPath
}

function Get-EstTokens([int]$Chars) {
    if ($Chars -le 0) { return 0 }
    return [int][Math]::Ceiling($Chars / 4.0)
}

function Add-ToolCallKeys {
    param(
        [hashtable]$Map,
        [string]$ToolName,
        [object]$ArgumentsObj
    )
    if ([string]::IsNullOrWhiteSpace($ToolName) -or $null -eq $ArgumentsObj) { return }
    if (-not $Map.ContainsKey($ToolName)) {
        $Map[$ToolName] = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    }
    $set = $Map[$ToolName]
    if ($ArgumentsObj -is [System.Collections.IDictionary]) {
        foreach ($topKey in $ArgumentsObj.Keys) {
            $tk = [string]$topKey
            if ($tk -in @("env", "options", "payload")) { continue }
            $null = $set.Add($tk)
        }
        foreach ($bucketName in @("options", "payload")) {
            if ($ArgumentsObj.ContainsKey($bucketName) -and $ArgumentsObj[$bucketName] -is [System.Collections.IDictionary]) {
                foreach ($k in $ArgumentsObj[$bucketName].Keys) {
                    $null = $set.Add([string]$k)
                }
            }
        }
    }
}

function Update-CatalogChecklistFromResults {
    $checkPath = Join-Path $script:ResultsDir "CatalogChecklist.checked.md"
    if (-not (Test-Path $checkPath)) { return }

    # Group verified [x] and expected-limit [~] keys STRICTLY by tool name
    # so shared keys (e.g. publish, max_records, description) never cross-tick other tools.
    $verifiedByTool = @{}
    $expectedLimitByTool = @{}

    foreach ($case in $script:LiveResults) {
        if (-not $case.Calls) { continue }
        foreach ($call in $case.Calls) {
            if ($null -eq $call.ArgumentsObj) { continue }
            if ($case.Status -eq "EXPECTED_LIMIT") {
                Add-ToolCallKeys -Map $expectedLimitByTool -ToolName $call.Tool -ArgumentsObj $call.ArgumentsObj
            } elseif (-not $call.IsError) {
                Add-ToolCallKeys -Map $verifiedByTool -ToolName $call.Tool -ArgumentsObj $call.ArgumentsObj
            }
        }
    }

    if ($verifiedByTool.Count -eq 0 -and $expectedLimitByTool.Count -eq 0) { return }

    $content = Get-Content -Path $checkPath -Raw -Encoding UTF8
    # Split into header + per-tool sections starting with "## N. `<tool>`"
    $sections = [regex]::Split($content, '(?m)(?=^##\s+\d+\.\s+`[^`]+`)')
    for ($i = 0; $i -lt $sections.Count; $i++) {
        $sec = $sections[$i]
        if ($sec -match '^##\s+\d+\.\s+`([^`]+)`') {
            $toolName = $Matches[1]
            if ($verifiedByTool.ContainsKey($toolName)) {
                foreach ($k in $verifiedByTool[$toolName]) {
                    $escaped = [regex]::Escape($k)
                    $sec = [regex]::Replace($sec, "\[\s\]\s+``$escaped``", "[x] ``$k``")
                    $sec = [regex]::Replace($sec, "\[~\]\s+``$escaped``", "[x] ``$k``")
                }
            }
            if ($expectedLimitByTool.ContainsKey($toolName)) {
                foreach ($k in $expectedLimitByTool[$toolName]) {
                    $escaped = [regex]::Escape($k)
                    $sec = [regex]::Replace($sec, "\[\s\]\s+``$escaped``", "[~] ``$k``")
                }
            }
            $sections[$i] = $sec
        }
    }

    $updated = $sections -join ""
    [System.IO.File]::WriteAllText($checkPath, $updated, [System.Text.UTF8Encoding]::new($false))
}

function Get-CatalogChecklistStats {
    param([string]$ResultsDirPath = $script:ResultsDir)
    $checkPath = Join-Path $ResultsDirPath "CatalogChecklist.checked.md"
    if (-not (Test-Path $checkPath)) {
        return [pscustomobject]@{ Checked = 0; ExpectedLimit = 0; Unchecked = 0; Total = 0; Percent = 0.0 }
    }
    $raw = Get-Content -Path $checkPath -Raw -Encoding UTF8
    $checked = [regex]::Matches($raw, '\[x\]\s+`[^`]+`').Count
    $expLim = [regex]::Matches($raw, '\[~\]\s+`[^`]+`').Count
    $unchecked = [regex]::Matches($raw, '\[ \]\s+`[^`]+`').Count
    $total = $checked + $expLim + $unchecked
    $pct = if ($total -gt 0) { [Math]::Round((($checked + $expLim) * 100.0) / $total, 1) } else { 0.0 }
    return [pscustomobject]@{
        Checked       = $checked
        ExpectedLimit = $expLim
        Unchecked     = $unchecked
        Total         = $total
        Percent       = $pct
    }
}

function Update-LiveTestReport {
    param(
        [string]$RunId = $script:RunId,
        [string]$ResultsDirPath = $script:ResultsDir
    )
    if ([string]::IsNullOrWhiteSpace($ResultsDirPath) -or -not (Test-Path $ResultsDirPath)) { return }

    $stateFile = Join-Path $ResultsDirPath "run-state.json"
    $st = if (Test-Path $stateFile) { Get-Content -Path $stateFile -Raw -Encoding UTF8 | ConvertFrom-Json } else { $null }

    $summaries = @{}
    $allCases = @{}
    $failedCases = [System.Collections.Generic.List[object]]::new()
    foreach ($jf in (Get-ChildItem -Path $ResultsDirPath -Filter "suite-*.summary.json" -ErrorAction SilentlyContinue | Sort-Object Name)) {
        $s = Get-Content -Path $jf.FullName -Raw -Encoding UTF8 | ConvertFrom-Json
        $summaries[[string]$s.code] = $s
        foreach ($c in @($s.cases)) {
            $allCases[[string]$c.Id] = $c
            if ($c.Status -eq "FAIL") {
                $failedCases.Add([pscustomobject]@{ Suite = $s.code; Id = $c.Id; Name = $c.Name; Detail = $c.Detail })
            }
        }
    }

    $cliVer = "(unknown)"
    try {
        $vOut = (& devkit --version 2>$null) -join " "
        if (-not [string]::IsNullOrWhiteSpace($vOut)) { $cliVer = $vOut.Trim() }
    } catch { }

    $orgUrl = if ($st -and $st.environmentUrl) { [string]$st.environmentUrl } else { "*(chưa chạy S0-01)*" }
    $dvVer = if ($st -and $st.orgVersion) { [string]$st.orgVersion } else { "*(chưa chạy S0-01)*" }
    $appUrl = if ($st -and $st.appUrl) { [string]$st.appUrl } else { "*(chưa chạy S2-07)*" }

    $suiteMeta = @(
        @{ code = "00"; label = "[Pre-flight & Read-Only](../../suites/suite-00-preflight-readonly.md)"; planned = 10; file = "00.preflight.md" },
        @{ code = "01"; label = "[Mini App Schema & ALM](../../suites/suite-01-alm-schema.md)"; planned = 13; file = "01.schema.md" },
        @{ code = "02"; label = "[Mini App UI & Commanding](../../suites/suite-02-ui-commanding.md)"; planned = 11; file = "02.ui-commanding.md" },
        @{ code = "03"; label = "[Mini App Data, Bulk & Sharing](../../suites/suite-03-data-bulk-sharing.md)"; planned = 12; file = "03.data-sharing.md" },
        @{ code = "04"; label = "[Mini App Logic & Automation](../../suites/suite-04-logic-automation.md)"; planned = 8; file = "04.logic.md" },
        @{ code = "05"; label = "[Admin, Security & Diagnostics](../../suites/suite-05-admin-security-diagnostics.md)"; planned = 14; file = "05.admin.md" },
        @{ code = "06"; label = "[Assets, Export & Cleanup](../../suites/suite-06-assets-upgrade-cleanup.md)"; planned = 9; file = "06.assets-cleanup.md" }
    )

    $sb = [System.Text.StringBuilder]::new()
    [void]$sb.AppendLine("# DynamicsCrm.DevKit MCP — End-to-End Live Test Report (Mini App)")
    [void]$sb.AppendLine("")
    [void]$sb.AppendLine("> **Template nguồn (Folder đọc):** ``suites/LiveTestReport.md``  ")
    [void]$sb.AppendLine("> **Bản kết quả thực tế (Folder result):** ``results/$RunId/LiveTestReport.md``")
    [void]$sb.AppendLine("")
    [void]$sb.AppendLine("- **Mini App:** ``DevKit Project & Expense Tracker`` (``DevKitMiniApp_$RunId``)")
    [void]$sb.AppendLine("- **Run ID (``HHmmss``):** ``$RunId``")
    [void]$sb.AppendLine("- **Generated / Updated:** $((Get-Date).ToString('yyyy-MM-dd HH:mm:ss'))")
    [void]$sb.AppendLine("- **Environments:** ``live-test`` *(Fresh Sandbox Live)*, ``dry-test`` *(Dry-Run)*")
    [void]$sb.AppendLine("- **Target Org URL:** $orgUrl")
    [void]$sb.AppendLine("- **Dataverse Version:** $dvVer")
    [void]$sb.AppendLine("- **DevKit CLI Version:** ``$cliVer``")
    [void]$sb.AppendLine("- **Model-Driven App URL (để anh Phước mở duyệt xem):** $appUrl")
    [void]$sb.AppendLine("")
    [void]$sb.AppendLine("---")
    [void]$sb.AppendLine("")
    [void]$sb.AppendLine("## Tổng quan 7 Suites")
    [void]$sb.AppendLine("")
    [void]$sb.AppendLine("| # | Suite (Folder đọc) | PASS | FAIL | EXPECTED_LIMIT | Total | Calls | Est. Tokens (In/Out) | Max Call (tok) | Bloat (>6k) | Time (s) | Capture (Folder result) |")
    [void]$sb.AppendLine("|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|")

    $totPass = 0; $totFail = 0; $totExp = 0; $totCases = 0; $totCalls = 0
    $totInTok = 0; $totOutTok = 0; $maxCallAll = 0; $totBloat = 0; $totSec = 0.0

    foreach ($m in $suiteMeta) {
        $code = $m.code
        if ($summaries.ContainsKey($code)) {
            $s = $summaries[$code]
            $p = [int]$s.pass; $f = [int]$s.fail; $e = [int]$s.expectedLimit; $t = [int]$s.total
            $calls = [int]$s.calls
            $inT = if ($null -ne $s.inTokens) { [int]$s.inTokens } else { 0 }
            $outT = if ($null -ne $s.outTokens) { [int]$s.outTokens } else { 0 }
            $maxC = if ($null -ne $s.maxCallTokens) { [int]$s.maxCallTokens } else { 0 }
            $bloat = if ($null -ne $s.bloatCount) { [int]$s.bloatCount } else { 0 }
            $sec = [double]$s.seconds
            $badge = if ($f -eq 0) { "PASS" } else { "FAIL" }

            $totPass += $p; $totFail += $f; $totExp += $e; $totCases += $t; $totCalls += $calls
            $totInTok += $inT; $totOutTok += $outT; $totBloat += $bloat; $totSec += $sec
            if ($maxC -gt $maxCallAll) { $maxCallAll = $maxC }

            [void]$sb.AppendLine("| $code | **$($m.label)** | $p | $f | $e | $t | $calls | $inT / $outT | $maxC | $bloat | $([Math]::Round($sec, 1)) | [$($m.file)]($($m.file)) *($badge)* |")
        } else {
            $totCases += $m.planned
            [void]$sb.AppendLine("| $code | **$($m.label)** | 0 | 0 | 0 | $($m.planned) | 0 | 0 / 0 | 0 | 0 | 0.0 | [$($m.file)]($($m.file)) *(PENDING)* |")
        }
    }
    [void]$sb.AppendLine("| **ALL** | **TOTAL** | **$totPass** | **$totFail** | **$totExp** | **$totCases** | **$totCalls** | **$totInTok / $totOutTok** | **$maxCallAll** | **$totBloat** | **$([Math]::Round($totSec, 1))** | [token-summary.txt](token-summary.txt) |")
    [void]$sb.AppendLine("")
    [void]$sb.AppendLine("> **Ngưỡng Token / 1 MCP Call** *(chạy ``.\suites\Measure-LiveTestTokens.ps1 -RunId `"$RunId`"`)*:")
    [void]$sb.AppendLine("> 🟢 **OK:** ``< 2,000`` tok (``< 8 KB``) · 🟡 **WATCH:** ``2,000 – 6,000`` tok (``8–24 KB``) · 🔴 **BLOAT:** ``>= 6,000`` tok (``>= 24 KB``).")
    [void]$sb.AppendLine("")
    [void]$sb.AppendLine("---")
    [void]$sb.AppendLine("")

    $ck = Get-CatalogChecklistStats -ResultsDirPath $ResultsDirPath
    [void]$sb.AppendLine("## Tiến độ CatalogChecklist (``CatalogChecklist.checked.md``)")
    [void]$sb.AppendLine("")
    [void]$sb.AppendLine("- **Đã xác minh ``[x]``:** $($ck.Checked) · **Giới hạn môi trường ``[~]``:** $($ck.ExpectedLimit) · **Chưa chạy ``[ ]``:** $($ck.Unchecked) · **Tổng keys:** $($ck.Total) (**$($ck.Percent)%**)")
    [void]$sb.AppendLine("")
    [void]$sb.AppendLine("---")
    [void]$sb.AppendLine("")
    [void]$sb.AppendLine("## 7 Mốc Xác Minh Trọng Điểm (End-to-End Checkpoints)")
    [void]$sb.AppendLine("")
    [void]$sb.AppendLine("| Checkpoint | Case ID | Trạng thái | Ghi chú kết quả live |")
    [void]$sb.AppendLine("|---|---|---|---|")

    $checkpoints = @(
        @{ id = "S0-07"; desc = 'FetchXML `continuation_token` phân trang 2+ trang' },
        @{ id = "S1-05"; desc = '`GetAutoNumberSeed` đọc đúng seed `1000` của `dkt_project.dkt_code`' },
        @{ id = "S3-02"; desc = 'Rollup `dkt_totalspent` + Power Fx Formula tính đúng từ 10 khoản chi' },
        @{ id = "S3-04"; desc = '`set_share` thu hẹp quyền trực tiếp (`ModifyAccessRequest`)' },
        @{ id = "S4-06"; desc = '**`DEVKIT-RUNS-001` chốt live `flowrun` vs `flowsession` trên Cloud Flow thật**' },
        @{ id = "S5-04"; desc = '**`field_security` delete + undo giữ nguyên `canReadUnmasked=3`**' },
        @{ id = "S6-06"; desc = 'Anh Phước mở Model-Driven App `DevKit Project Tracker` kiểm tra thực tế (trước 6B Teardown)' }
    )
    foreach ($cp in $checkpoints) {
        if ($allCases.ContainsKey($cp.id)) {
            $c = $allCases[$cp.id]
            $note = ([string]$c.Detail) -replace '\|', '\|' -replace "`r?`n", ' '
            [void]$sb.AppendLine("| $($cp.desc) | ``$($cp.id)`` | **$($c.Status)** | $note |")
        } else {
            [void]$sb.AppendLine("| $($cp.desc) | ``$($cp.id)`` | PENDING | |")
        }
    }

    [void]$sb.AppendLine("")
    [void]$sb.AppendLine("---")
    [void]$sb.AppendLine("")
    [void]$sb.AppendLine("## Danh sách Bug phát hiện & Trạng thái Fix")
    [void]$sb.AppendLine("")
    [void]$sb.AppendLine("| # | Case ID | Tool / Suite | Mô tả lỗi | Commit Fix | Re-test PASS? |")
    [void]$sb.AppendLine("|---|---|---|---|---|---|")
    if ($failedCases.Count -eq 0) {
        [void]$sb.AppendLine("| — | — | — | *(chưa có)* | | |")
    } else {
        $idx = 1
        foreach ($fc in $failedCases) {
            $msg = ([string]$fc.Detail) -replace '\|', '\|' -replace "`r?`n", ' '
            if ($msg.Length -gt 240) { $msg = $msg.Substring(0, 240) + "..." }
            [void]$sb.AppendLine("| $idx | ``$($fc.Id)`` | Suite $($fc.Suite) | $msg | | |")
            $idx++
        }
    }

    $reportPath = Join-Path $ResultsDirPath "LiveTestReport.md"
    [System.IO.File]::WriteAllText($reportPath, $sb.ToString(), [System.Text.UTF8Encoding]::new($false))
}

function Write-BugsPromptFile {
    param(
        [string]$RunId = $script:RunId,
        [string]$ResultsDirPath = $script:ResultsDir
    )
    if ([string]::IsNullOrWhiteSpace($ResultsDirPath) -or -not (Test-Path $ResultsDirPath)) {
        return [pscustomobject]@{ Count = 0; Path = $null }
    }

    $bugsPath = Join-Path $ResultsDirPath "bugs-to-fix.txt"
    $stateFile = Join-Path $ResultsDirPath "run-state.json"
    $st = if (Test-Path $stateFile) { Get-Content -Path $stateFile -Raw -Encoding UTF8 | ConvertFrom-Json } else { $null }

    $cliVer = "(unknown)"
    try {
        $vOut = (& devkit --version 2>$null) -join " "
        if (-not [string]::IsNullOrWhiteSpace($vOut)) { $cliVer = $vOut.Trim() }
    } catch { }
    $dvVer = if ($st -and $st.orgVersion) { [string]$st.orgVersion } else { "unknown" }
    $orgUrl = if ($st -and $st.environmentUrl) { [string]$st.environmentUrl } else { "(unknown)" }

    $bugs = [System.Collections.Generic.List[object]]::new()
    foreach ($jf in (Get-ChildItem -Path $ResultsDirPath -Filter "suite-*.summary.json" -ErrorAction SilentlyContinue | Sort-Object Name)) {
        $s = Get-Content -Path $jf.FullName -Raw -Encoding UTF8 | ConvertFrom-Json
        foreach ($c in @($s.cases)) {
            if ($c.Status -eq "FAIL") {
                $bugs.Add([pscustomobject]@{
                    SuiteCode   = [string]$s.code
                    CaptureFile = [string]$s.captureFile
                    CaseId      = [string]$c.Id
                    CaseName    = [string]$c.Name
                    Detail      = [string]$c.Detail
                    Tool        = [string]$c.LastCallTool
                    Arguments   = [string]$c.LastCallArgs
                    Response    = [string]$c.LastCallResponse
                })
            }
        }
    }

    if ($bugs.Count -eq 0) {
        if (Test-Path $bugsPath) { Remove-Item $bugsPath -Force -ErrorAction SilentlyContinue }
        return [pscustomobject]@{ Count = 0; Path = $null }
    }

    $sb = [System.Text.StringBuilder]::new()
    [void]$sb.AppendLine("# DevKit MCP Live Test — Ready-to-Paste Bug Prompts (Step 1 Automation)")
    [void]$sb.AppendLine("# Run ID     : $RunId")
    [void]$sb.AppendLine("# Generated  : $((Get-Date).ToString('yyyy-MM-dd HH:mm:ss'))")
    [void]$sb.AppendLine("# Org URL    : $orgUrl")
    [void]$sb.AppendLine("# Total Bugs : $($bugs.Count)")
    [void]$sb.AppendLine("")

    $idx = 1
    foreach ($b in $bugs) {
        $toolLabel = if (-not [string]::IsNullOrWhiteSpace($b.Tool)) { $b.Tool } else { "(no tool call captured — script/setup error)" }
        $argsText = if (-not [string]::IsNullOrWhiteSpace($b.Arguments)) { $b.Arguments } else { "{}" }
        $respText = if (-not [string]::IsNullOrWhiteSpace($b.Response)) { $b.Response } else { $b.Detail }
        if ($respText.Length -gt 4000) {
            $respText = $respText.Substring(0, 4000) + "`n... [truncated; see full output in results/$RunId/$($b.CaptureFile)]"
        }

        [void]$sb.AppendLine("======================================================================")
        [void]$sb.AppendLine("BUG #$idx — Suite $($b.SuiteCode) / $($b.CaseId)")
        [void]$sb.AppendLine("======================================================================")
        [void]$sb.AppendLine("[MCP BUG / MISSING FEATURE — PROMPT TO FIX]")
        [void]$sb.AppendLine("- Suite / Case ID: Suite $($b.SuiteCode) / $($b.CaseId) — $($b.CaseName)")
        [void]$sb.AppendLine("- Run ID / Env: $RunId / live-test (Dataverse $dvVer, DevKit CLI $cliVer)")
        [void]$sb.AppendLine("- Tool & Exact Arguments:")
        [void]$sb.AppendLine("  $toolLabel")
        [void]$sb.AppendLine('  ```json')
        foreach ($line in ($argsText -split "`r?`n")) {
            [void]$sb.AppendLine("  $line")
        }
        [void]$sb.AppendLine('  ```')
        [void]$sb.AppendLine("- Exact Response / Error:")
        [void]$sb.AppendLine('  ```text')
        foreach ($line in ($respText -split "`r?`n")) {
            [void]$sb.AppendLine("  $line")
        }
        [void]$sb.AppendLine('  ```')
        [void]$sb.AppendLine("- Expected Behavior (Spec / Readback):")
        [void]$sb.AppendLine("  Case $($b.CaseId) ($($b.CaseName)) should pass. Assertion/error: $($b.Detail)")
        [void]$sb.AppendLine("  Full capture: results/$RunId/$($b.CaptureFile)")
        [void]$sb.AppendLine("- Action for AI Fixer (in v5):")
        [void]$sb.AppendLine("  1. Reproduce with an offline MSTest unit test.")
        [void]$sb.AppendLine("  2. Fix the bug, run focused tests (+ McpInputSchemaEnricherTests if schema changed).")
        [void]$sb.AppendLine("  3. Run devkit-skill-build-release-cli (Release) and verify SHA-256 + Const.cs placeholder.")
        [void]$sb.AppendLine("")
        $idx++
    }

    [System.IO.File]::WriteAllText($bugsPath, $sb.ToString(), [System.Text.UTF8Encoding]::new($false))
    return [pscustomobject]@{ Count = $bugs.Count; Path = $bugsPath }
}

function Complete-LiveSuite {
    if ($null -ne $script:SuiteSw) { $script:SuiteSw.Stop() }
    $pass = @($script:LiveResults | Where-Object Status -eq "PASS").Count
    $fail = @($script:LiveResults | Where-Object Status -eq "FAIL").Count
    $expLim = @($script:LiveResults | Where-Object Status -eq "EXPECTED_LIMIT").Count
    $total = $script:LiveResults.Count
    $elapsed = if ($script:SuiteSw) { [Math]::Round($script:SuiteSw.Elapsed.TotalSeconds, 1) } else { 0 }

    $capturePath = Write-LiveSuiteCaptureMarkdown -Pass $pass -Fail $fail -ExpectedLimit $expLim -Total $total -Elapsed $elapsed
    Update-CatalogChecklistFromResults

    # Compute token metrics for this suite (same formula as Measure-LiveTestTokens.ps1)
    $inTok = 0; $outTok = 0; $maxCallTok = 0; $bloatCnt = 0
    if ($null -ne $script:ActiveSession) {
        foreach ($call in $script:ActiveSession.CallLog) {
            $i = Get-EstTokens ([string]$call.Arguments).Length
            $o = Get-EstTokens ([string]$call.Response).Length
            $tot = $i + $o
            $inTok += $i; $outTok += $o
            if ($tot -gt $maxCallTok) { $maxCallTok = $tot }
            if ($tot -ge 6000) { $bloatCnt++ }
        }
    }

    $summaryObj = [ordered]@{
        runId          = $script:RunId
        code           = $script:SuiteCode
        name           = $script:SuiteName
        pass           = $pass
        fail           = $fail
        expectedLimit  = $expLim
        total          = $total
        seconds        = $elapsed
        elicitations   = if ($null -ne $script:ActiveSession) { $script:ActiveSession.ElicitationCount } else { 0 }
        calls          = if ($null -ne $script:ActiveSession) { $script:ActiveSession.CallLog.Count } else { 0 }
        inTokens       = $inTok
        outTokens      = $outTok
        maxCallTokens  = $maxCallTok
        bloatCount     = $bloatCnt
        captureFile    = $script:SuiteFileName
        timestamp      = (Get-Date).ToString("yyyy-MM-dd HH:mm:ss")
        cases          = @($script:LiveResults | ForEach-Object {
            $lastTool = ""; $lastArgs = ""; $lastResp = ""
            if ($_.Status -eq "FAIL" -and $_.Calls -and $_.Calls.Count -gt 0) {
                $errCall = @($_.Calls | Where-Object { $_.IsError -eq $true }) | Select-Object -Last 1
                $pick = if ($null -ne $errCall) { $errCall } else { $_.Calls[$_.Calls.Count - 1] }
                $lastTool = [string]$pick.Tool
                $lastArgs = [string]$pick.Arguments
                $lastResp = [string]$pick.Response
            }
            [ordered]@{
                Id               = $_.Id
                Name             = $_.Name
                Status           = $_.Status
                Ms               = $_.Ms
                Detail           = $_.Detail
                LastCallTool     = $lastTool
                LastCallArgs     = $lastArgs
                LastCallResponse = $lastResp
            }
        })
    }
    $jsonPath = Join-Path $script:ResultsDir "suite-$($script:SuiteCode).summary.json"
    $summaryObj | ConvertTo-Json -Depth 6 | Set-Content -Path $jsonPath -Encoding UTF8

    Update-LiveTestReport -RunId $script:RunId -ResultsDirPath $script:ResultsDir
    $bugInfo = Write-BugsPromptFile -RunId $script:RunId -ResultsDirPath $script:ResultsDir
    $ck = Get-CatalogChecklistStats -ResultsDirPath $script:ResultsDir

    $color = if ($fail -eq 0) { "Green" } else { "Red" }
    Write-Host ("=== [Suite {0}] RESULT: {1} PASS / {2} FAIL / {3} EXPECTED_LIMIT (Total {4}, {5}s) ===" -f $script:SuiteCode, $pass, $fail, $expLim, $total, $elapsed) -ForegroundColor $color
    Write-Host ("    Checklist: [x]={0} | [~]={1} | [ ]={2} ({3}%)" -f $ck.Checked, $ck.ExpectedLimit, $ck.Unchecked, $ck.Percent) -ForegroundColor Cyan
    if ($bugInfo.Count -gt 0) {
        Write-Host ("    Bugs Txt : {0} ({1} bug prompt(s) ready to copy-paste)" -f $bugInfo.Path, $bugInfo.Count) -ForegroundColor Red
    }
    Write-Host ("    Capture  : {0}" -f $capturePath) -ForegroundColor DarkGray
    if ($fail -gt 0) { exit 1 } else { exit 0 }
}
