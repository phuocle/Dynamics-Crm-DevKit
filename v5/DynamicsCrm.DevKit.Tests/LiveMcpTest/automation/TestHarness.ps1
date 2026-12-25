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

function Update-CatalogChecklistFromSession {
    param([McpStdioSession]$Session)
    if ($null -eq $Session -or $Session.CallLog.Count -eq 0) { return }
    $checkPath = Join-Path $script:ResultsDir "CatalogChecklist.checked.md"
    if (-not (Test-Path $checkPath)) { return }

    # Collect actually exercised option/payload keys across successful calls
    $keysUsed = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($call in $Session.CallLog) {
        if ($call.IsError -or $null -eq $call.ArgumentsObj) { continue }
        foreach ($bucketName in @("options", "payload")) {
            if ($call.ArgumentsObj.ContainsKey($bucketName) -and $call.ArgumentsObj[$bucketName] -is [System.Collections.IDictionary]) {
                foreach ($k in $call.ArgumentsObj[$bucketName].Keys) {
                    $null = $keysUsed.Add([string]$k)
                }
            }
        }
    }
    if ($keysUsed.Count -eq 0) { return }

    $content = Get-Content -Path $checkPath -Raw -Encoding UTF8
    foreach ($k in $keysUsed) {
        $escaped = [regex]::Escape($k)
        $content = [regex]::Replace($content, "\[\s\]\s+``$escaped``", "[x] ``$k``")
    }
    [System.IO.File]::WriteAllText($checkPath, $content, [System.Text.UTF8Encoding]::new($false))
}

function Complete-LiveSuite {
    if ($null -ne $script:SuiteSw) { $script:SuiteSw.Stop() }
    $pass = @($script:LiveResults | Where-Object Status -eq "PASS").Count
    $fail = @($script:LiveResults | Where-Object Status -eq "FAIL").Count
    $expLim = @($script:LiveResults | Where-Object Status -eq "EXPECTED_LIMIT").Count
    $total = $script:LiveResults.Count
    $elapsed = if ($script:SuiteSw) { [Math]::Round($script:SuiteSw.Elapsed.TotalSeconds, 1) } else { 0 }

    $capturePath = Write-LiveSuiteCaptureMarkdown -Pass $pass -Fail $fail -ExpectedLimit $expLim -Total $total -Elapsed $elapsed
    if ($null -ne $script:ActiveSession) {
        Update-CatalogChecklistFromSession -Session $script:ActiveSession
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
        captureFile    = $script:SuiteFileName
        timestamp      = (Get-Date).ToString("yyyy-MM-dd HH:mm:ss")
        cases          = @($script:LiveResults | ForEach-Object {
            [ordered]@{ Id = $_.Id; Name = $_.Name; Status = $_.Status; Ms = $_.Ms; Detail = $_.Detail }
        })
    }
    $jsonPath = Join-Path $script:ResultsDir "suite-$($script:SuiteCode).summary.json"
    $summaryObj | ConvertTo-Json -Depth 6 | Set-Content -Path $jsonPath -Encoding UTF8

    $color = if ($fail -eq 0) { "Green" } else { "Red" }
    Write-Host ("=== [Suite {0}] RESULT: {1} PASS / {2} FAIL / {3} EXPECTED_LIMIT (Total {4}, {5}s) ===" -f $script:SuiteCode, $pass, $fail, $expLim, $total, $elapsed) -ForegroundColor $color
    Write-Host ("    Capture: {0}" -f $capturePath) -ForegroundColor DarkGray
    if ($fail -gt 0) { exit 1 } else { exit 0 }
}
