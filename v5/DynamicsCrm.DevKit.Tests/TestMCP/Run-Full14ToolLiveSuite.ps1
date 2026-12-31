param(
    [string]$WorkDir = $PSScriptRoot,
    [string]$Filter = "*"
)

$ErrorActionPreference = "Stop"
$suitesDir = Join-Path $WorkDir "Suites"
$resultsDir = Join-Path $WorkDir "Results"
$captureDir = Join-Path (Split-Path (Split-Path $WorkDir -Parent) -Parent) "DynamicsCrm.DevKit.Docs\TestAllMcpCall3"

$sw = [System.Diagnostics.Stopwatch]::StartNew()
$files = Get-ChildItem $suitesDir -Filter "*.ps1" | Where-Object { $_.Name -like $Filter } | Sort-Object Name

$failedSuites = 0
foreach ($f in $files) {
    $global:LASTEXITCODE = 0
    & $f.FullName -WorkDir $WorkDir
    if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) {
        $failedSuites++
    }
}
$sw.Stop()

# Generate consolidated README.md in TestAllMcpCall3
if (-not (Test-Path $captureDir)) { New-Item -ItemType Directory -Path $captureDir -Force | Out-Null }
$sb = [System.Text.StringBuilder]::new()
[void]$sb.AppendLine("# DynamicsCrm.DevKit MCP — Full 14-Tool Live Test Report (TestAllMcpCall3)")
[void]$sb.AppendLine("")
[void]$sb.AppendLine("- **Generated:** $((Get-Date).ToString('yyyy-MM-dd HH:mm:ss'))")
[void]$sb.AppendLine("- **Environments:** ``mcp-0`` (Fresh Live), ``mcp-1`` & ``mcp-2`` (Dry-Run)")
[void]$sb.AppendLine("- **Total Duration:** $([Math]::Round($sw.Elapsed.TotalSeconds, 1))s")
[void]$sb.AppendLine("")
[void]$sb.AppendLine("| # | Tool / Suite | PASS | FAIL | Total | Time (s) | Capture |")
[void]$sb.AppendLine("|---|---|---:|---:|---:|---:|---|")

$sumPass = 0; $sumFail = 0; $sumTotal = 0; $sumSeconds = 0.0
$toolFileMap = @{
    "01" = "1.get_context.md"; "02" = "2.inspect_automation.md"; "03" = "3.inspect_diagnostics.md"
    "04" = "4.inspect_metadata.md"; "05" = "5.query_data.md"; "06" = "6.read_instruction.md"
    "07" = "7.execute_webapi.md"; "08" = "8.manage_data.md"; "09" = "9.manage_schema.md"
    "10" = "10.manage_ui.md"; "11" = "11.manage_commanding.md"; "12" = "12.manage_logic.md"
    "13" = "13.manage_assets.md"; "14" = "14.manage_admin.md"
}
$rows = @()
foreach ($jsonFile in (Get-ChildItem $resultsDir -Filter "*.json" -ErrorAction SilentlyContinue | Sort-Object Name)) {
    $r = Get-Content $jsonFile.FullName -Raw | ConvertFrom-Json
    $sumPass += [int]$r.pass; $sumFail += [int]$r.fail; $sumTotal += [int]$r.total; $sumSeconds += [double]$r.seconds
    $mdLink = if ($toolFileMap.ContainsKey($r.code)) { "[$($toolFileMap[$r.code])](./$($toolFileMap[$r.code]))" } else { "-" }
    $statusIcon = if ($r.fail -eq 0) { "PASS" } else { "FAIL" }
    $rows += "| $($r.code) | **$($r.name)** | $($r.pass) | $($r.fail) | $($r.total) | $($r.seconds) | $mdLink ($statusIcon) |"
}
$totalRounded = [Math]::Round($sumSeconds, 1)
$sbText = $sb.ToString().Replace("- **Total Duration:** $([Math]::Round($sw.Elapsed.TotalSeconds, 1))s", "- **Total Duration (Sum of 14 Suites):** ${totalRounded}s")
$sb = [System.Text.StringBuilder]::new($sbText)
foreach ($row in $rows) { [void]$sb.AppendLine($row) }
[void]$sb.AppendLine("| **ALL** | **TOTAL** | **$sumPass** | **$sumFail** | **$sumTotal** | **$totalRounded** | — |")
[System.IO.File]::WriteAllText((Join-Path $captureDir "README.md"), $sb.ToString(), [System.Text.UTF8Encoding]::new($false))

Write-Host "`n======================================================================" -ForegroundColor Cyan
Write-Host ("FULL 14-TOOL LIVE RUN COMPLETE: {0} PASS / {1} FAIL (Total {2} cases, {3:N1}s)" -f $sumPass, $sumFail, $sumTotal, $sw.Elapsed.TotalSeconds) -ForegroundColor $(if ($sumFail -eq 0) { "Green" } else { "Red" })
Write-Host "Report saved to: $(Join-Path $captureDir 'README.md')" -ForegroundColor Cyan
Write-Host "======================================================================" -ForegroundColor Cyan
if ($sumFail -gt 0 -or $failedSuites -gt 0) { exit 1 } else { exit 0 }
