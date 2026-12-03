# Shared Live Test Harness for all 14 DevKit MCP Router Tool Suites
# Automatically exports verbatim Markdown captures to DynamicsCrm.DevKit.Docs\TestAllMcpCall3\
. (Join-Path $PSScriptRoot "McpStdioClient.ps1")

$script:LiveResults = [System.Collections.Generic.List[object]]::new()
$script:SuiteName = ""
$script:SuiteCode = ""
$script:SuiteSw = $null
$script:ActiveSession = $null
$script:CaptureDir = Join-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) "DynamicsCrm.DevKit.Docs\TestAllMcpCall3"

$script:ToolFileMap = @{
    "01" = "1.get_context.md"
    "02" = "2.inspect_automation.md"
    "03" = "3.inspect_diagnostics.md"
    "04" = "4.inspect_metadata.md"
    "05" = "5.query_data.md"
    "06" = "6.read_instruction.md"
    "07" = "7.execute_webapi.md"
    "08" = "8.manage_data.md"
    "09" = "9.manage_schema.md"
    "10" = "10.manage_ui.md"
    "11" = "11.manage_commanding.md"
    "12" = "12.manage_logic.md"
    "13" = "13.manage_assets.md"
    "14" = "14.manage_admin.md"
}

function Initialize-LiveSuite {
    param([string]$Code, [string]$Name)
    $script:LiveResults = [System.Collections.Generic.List[object]]::new()
    $script:SuiteCode = $Code
    $script:SuiteName = $Name
    $script:SuiteSw = [System.Diagnostics.Stopwatch]::StartNew()
    $script:ActiveSession = $null
    Write-Host "`n=== [$Code] $Name ===" -ForegroundColor Cyan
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
        Write-Host ("  [PASS] {0,-6} {1,-58} ({2}ms) {3}" -f $Id, $Name, $sw.ElapsedMilliseconds, $detail) -ForegroundColor Green
        $script:LiveResults.Add([pscustomobject]@{ Id = $Id; Name = $Name; Status = "PASS"; Ms = $sw.ElapsedMilliseconds; Detail = "$detail"; Calls = $calls })
    } catch {
        $sw.Stop()
        $calls = @()
        if ($null -ne $script:ActiveSession -and $script:ActiveSession.CallLog.Count -gt $startIdx) {
            for ($i = $startIdx; $i -lt $script:ActiveSession.CallLog.Count; $i++) {
                $calls += $script:ActiveSession.CallLog[$i]
            }
        }
        Write-Host ("  [FAIL] {0,-6} {1,-58} ({2}ms) {3}" -f $Id, $Name, $sw.ElapsedMilliseconds, $_.Exception.Message) -ForegroundColor Red
        $script:LiveResults.Add([pscustomobject]@{ Id = $Id; Name = $Name; Status = "FAIL"; Ms = $sw.ElapsedMilliseconds; Detail = $_.Exception.Message; Calls = $calls })
    }
}

function Assert-ToolOk($res, [string]$label) {
    if ($null -eq $res) { throw "${label}: null result" }
    if ($res.isError -eq $true) {
        $txt = ($res.content | ForEach-Object { $_.text }) -join " "
        throw "${label} failed: $txt"
    }
    return $res.structuredContent
}

function Assert-ToolErr($res, [string]$label, [string]$contains = "") {
    if ($null -eq $res) { throw "${label}: null result" }
    $txt = ($res.content | ForEach-Object { $_.text }) -join " "
    if ($res.isError -ne $true) {
        throw "${label} expected isError=true but succeeded: $txt"
    }
    if ($contains -and ($txt -notlike "*$contains*")) {
        throw "${label} error did not contain '$contains'. Actual: $txt"
    }
    return $txt
}

function Write-TestAllMcpCall3Markdown {
    param([int]$Pass, [int]$Fail, [int]$Total, [double]$Elapsed)
    if (-not $script:ToolFileMap.ContainsKey($script:SuiteCode)) { return }
    if (-not (Test-Path $script:CaptureDir)) { New-Item -ItemType Directory -Path $script:CaptureDir -Force | Out-Null }

    $fileName = $script:ToolFileMap[$script:SuiteCode]
    $outPath = Join-Path $script:CaptureDir $fileName
    $sb = [System.Text.StringBuilder]::new()
    [void]$sb.AppendLine("# ``$($script:SuiteName)`` — Live MCP Test Capture (TestAllMcpCall3)")
    [void]$sb.AppendLine("")
    [void]$sb.AppendLine("- **Date:** $((Get-Date).ToString('yyyy-MM-dd HH:mm:ss'))")
    [void]$sb.AppendLine("- **Environments:** ``mcp-0`` (Fresh Live), ``mcp-1`` / ``mcp-2`` (Dry-Run)")
    [void]$sb.AppendLine("- **Result:** **$Pass PASS / $Fail FAIL** (Total $Total cases, ${Elapsed}s)")
    [void]$sb.AppendLine("")
    [void]$sb.AppendLine("---")
    [void]$sb.AppendLine("")

    foreach ($c in $script:LiveResults) {
        $badge = if ($c.Status -eq "PASS") { "PASS" } else { "FAIL" }
        [void]$sb.AppendLine("## Test $($c.Id): $($c.Name) — [$badge] ($($c.Ms)ms)")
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
                if ($respText.Length -gt 6000) {
                    $respText = $respText.Substring(0, 6000) + "`n... [truncated $(($respText.Length - 6000)) chars for readability]"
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
}

function Complete-LiveSuite {
    param([string]$RootDir = $PSScriptRoot)
    if ($null -ne $script:SuiteSw) { $script:SuiteSw.Stop() }
    $pass = @($script:LiveResults | Where-Object Status -eq "PASS").Count
    $fail = @($script:LiveResults | Where-Object Status -eq "FAIL").Count
    $total = $script:LiveResults.Count
    $elapsed = if ($script:SuiteSw) { [Math]::Round($script:SuiteSw.Elapsed.TotalSeconds, 1) } else { 0 }

    $resultsDir = Join-Path $RootDir "Results"
    if (-not (Test-Path $resultsDir)) { New-Item -ItemType Directory -Path $resultsDir -Force | Out-Null }
    $summaryObj = [ordered]@{
        code      = $script:SuiteCode
        name      = $script:SuiteName
        pass      = $pass
        fail      = $fail
        total     = $total
        seconds   = $elapsed
        timestamp = (Get-Date).ToString("yyyy-MM-dd HH:mm:ss")
        cases     = @($script:LiveResults | ForEach-Object { [ordered]@{ Id = $_.Id; Name = $_.Name; Status = $_.Status; Ms = $_.Ms; Detail = $_.Detail } })
    }
    $summaryObj | ConvertTo-Json -Depth 6 | Set-Content -Path (Join-Path $resultsDir "$($script:SuiteCode).json") -Encoding UTF8

    Write-TestAllMcpCall3Markdown -Pass $pass -Fail $fail -Total $total -Elapsed $elapsed

    Write-Host ("=== [{0}] RESULT: {1} PASS / {2} FAIL (Total {3}, {4}s) ===" -f $script:SuiteCode, $pass, $fail, $total, $elapsed) -ForegroundColor $(if ($fail -eq 0) { "Green" } else { "Red" })
    if ($fail -gt 0) { exit 1 } else { exit 0 }
}

function Ensure-SmokePublisher {
    param([McpStdioSession]$Session, [string]$Env, [string]$Prefix = "dks")
    $list = Assert-ToolOk ($Session.CallTool("manage_admin", @{ resource = "publisher"; action = "list"; env = $Env }, 60)) "pub list"
    $existing = $list.publishers | Where-Object { $_.prefix -eq $Prefix } | Select-Object -First 1
    if ($existing) { return $existing.uniqueName }
    $uniq = "dksmoke" + (Get-Date).ToString("HHmmss")
    $null = Assert-ToolOk ($Session.CallTool("manage_admin", @{
        resource = "publisher"; action = "create"; env = $Env
        payload  = @{ unique_name = $uniq; display_name = "DevKit Smoke"; prefix = $Prefix; dry_run = $false }
    }, 60)) "pub create"
    return $uniq
}
