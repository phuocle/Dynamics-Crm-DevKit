<#
.SYNOPSIS
    Measures estimated token usage (Input / Output / Total / Max Single Call) across
    Live Test capture files in results/<RunId>/*.md (or a custom directory)
    and optionally writes token-summary.txt into that results folder.
.EXAMPLE
    .\Measure-LiveTestTokens.ps1 -RunId "171500"
    .\Measure-LiveTestTokens.ps1 -ResultsDir "D:\github\Dynamics-Crm-DevKit\v5\DynamicsCrm.DevKit.Docs\TestAllMcpCall3"
#>
param(
    [string]$RunId = "",
    [string]$ResultsDir = "",
    [int]$WarnTokens = 2000,
    [int]$BloatTokens = 6000,
    [switch]$NoFileOutput
)

if ([string]::IsNullOrWhiteSpace($ResultsDir)) {
    if (-not [string]::IsNullOrWhiteSpace($RunId)) {
        $ResultsDir = Join-Path (Join-Path (Split-Path $PSScriptRoot -Parent) "results") $RunId
    } else {
        $resultsRoot = Join-Path (Split-Path $PSScriptRoot -Parent) "results"
        if (Test-Path $resultsRoot) {
            $latest = Get-ChildItem -Path $resultsRoot -Directory | Sort-Object LastWriteTime -Descending | Select-Object -First 1
            if ($latest) { $ResultsDir = $latest.FullName }
        }
        if ([string]::IsNullOrWhiteSpace($ResultsDir)) {
            $ResultsDir = Join-Path $PSScriptRoot "captures"
        }
    }
}

if (-not (Test-Path $ResultsDir)) {
    Write-Host "Results directory not found: $ResultsDir"
    Write-Host "Pass -RunId <RUN_ID> or -ResultsDir <path> after running at least one Live Test Suite."
    exit 0
}

$files = Get-ChildItem -Path $ResultsDir -Filter "*.md" |
    Where-Object { $_.Name -notin @("LiveTestReport.md", "CatalogChecklist.checked.md", "README.md") } |
    Sort-Object Name

if ($files.Count -eq 0) {
    Write-Host "No capture *.md files found in $ResultsDir."
    exit 0
}

function Est-Tokens([int]$chars) {
    if ($chars -le 0) { return 0 }
    return [int][Math]::Ceiling($chars / 4.0)
}

$suiteRows = @()
$allCalls = @()

foreach ($file in $files) {
    $content = Get-Content -Raw -Encoding UTF8 $file.FullName
    $callMatches = [regex]::Matches($content, '(?s)###\s+Call\s+(\d+)\s+[—-]\s+`([^`]+)`[^\r\n]*\r?\n\s*```json\r?\n(.*?)\r?\n```\s*\r?\n\s*```(?:text|json)?\r?\n(.*?)\r?\n```')
    $suiteIn = 0
    $suiteOut = 0
    $suiteMax = 0
    $suiteBloat = 0

    foreach ($m in $callMatches) {
        $callNo = $m.Groups[1].Value
        $toolName = $m.Groups[2].Value
        $inText = $m.Groups[3].Value
        $outText = $m.Groups[4].Value
        $inTok = Est-Tokens $inText.Length
        $outTok = Est-Tokens $outText.Length
        $totTok = $inTok + $outTok

        $suiteIn += $inTok
        $suiteOut += $outTok
        if ($totTok -gt $suiteMax) { $suiteMax = $totTok }
        if ($totTok -ge $BloatTokens) { $suiteBloat++ }

        $rating = if ($totTok -ge $BloatTokens) { "BLOAT" } elseif ($totTok -ge $WarnTokens) { "WATCH" } else { "OK" }
        $allCalls += [PSCustomObject]@{
            File      = $file.Name
            Call      = "Call $callNo"
            Tool      = $toolName
            InTokens  = $inTok
            OutTokens = $outTok
            TotalTok  = $totTok
            OutKB     = [Math]::Round($outText.Length / 1024.0, 1)
            Rating    = $rating
        }
    }

    $suiteRows += [PSCustomObject]@{
        Suite     = $file.Name
        Calls     = $callMatches.Count
        InTokens  = $suiteIn
        OutTokens = $suiteOut
        TotalTok  = $suiteIn + $suiteOut
        MaxCall   = $suiteMax
        BloatCnt  = $suiteBloat
    }
}

$reportLines = @()
$reportLines += "=== DEVKIT MCP LIVE TEST TOKEN SUMMARY (est. chars / 4) ==="
$reportLines += "ResultsDir: $ResultsDir"
$reportLines += "Generated:  $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')"
$reportLines += ""
$reportLines += "--- BY SUITE ---"
$reportLines += ($suiteRows | Format-Table -AutoSize | Out-String).TrimEnd()
$reportLines += ""

$grandCalls = ($suiteRows | Measure-Object -Property Calls -Sum).Sum
$grandIn    = ($suiteRows | Measure-Object -Property InTokens -Sum).Sum
$grandOut   = ($suiteRows | Measure-Object -Property OutTokens -Sum).Sum
$grandTot   = $grandIn + $grandOut
$grandBloat = ($suiteRows | Measure-Object -Property BloatCnt -Sum).Sum
$reportLines += ("GRAND TOTAL: {0} calls | In: {1:N0} tok | Out: {2:N0} tok | Total: {3:N0} tok | Bloat (>={4:N0} tok): {5}" -f $grandCalls, $grandIn, $grandOut, $grandTot, $BloatTokens, $grandBloat)
$reportLines += ""
$reportLines += "--- TOP 10 HEAVIEST MCP CALLS ---"
$reportLines += ($allCalls | Sort-Object TotalTok -Descending | Select-Object -First 10 | Format-Table -AutoSize | Out-String).TrimEnd()
$reportLines += ""
$reportLines += "--- BY TOOL ---"
$byTool = $allCalls | Group-Object Tool | ForEach-Object {
    $sumTot = ($_.Group | Measure-Object -Property TotalTok -Sum).Sum
    $avgTot = [int][Math]::Round(($_.Group | Measure-Object -Property TotalTok -Average).Average)
    $maxTot = ($_.Group | Measure-Object -Property TotalTok -Maximum).Maximum
    [PSCustomObject]@{
        Tool     = $_.Name
        Calls    = $_.Count
        TotalTok = $sumTot
        AvgTok   = $avgTot
        MaxTok   = $maxTot
    }
} | Sort-Object TotalTok -Descending
$reportLines += ($byTool | Format-Table -AutoSize | Out-String).TrimEnd()

$outputText = $reportLines -join "`n"
Write-Host $outputText

if (-not $NoFileOutput) {
    $summaryPath = Join-Path $ResultsDir "token-summary.txt"
    $outputText | Set-Content -Encoding UTF8 $summaryPath
    Write-Host "`nSaved token summary to: $summaryPath"
}


