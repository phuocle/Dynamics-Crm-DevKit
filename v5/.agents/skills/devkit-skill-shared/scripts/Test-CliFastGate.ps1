# Run DynamicsCrm.DevKit.Cli.UnitTests (Fast suite) with a non-flaky TRX duration warning gate.
#
# Warns (does not hard-fail) if any test method exceeds -MethodWarnMs (default 500ms)
# or total wall-clock execution exceeds -TotalWarnSec (default 20s), and prints the
# top slowest tests to consider moving into DynamicsCrm.DevKit.Cli.UnitTests.Slow.
#
# Usage:
#   & ".\.agents\skills\devkit-skill-shared\scripts\Test-CliFastGate.ps1"
#   & ".\.agents\skills\devkit-skill-shared\scripts\Test-CliFastGate.ps1" -NoBuild -MethodWarnMs 500 -TotalWarnSec 20

param(
    [switch]$NoBuild = $false,
    [int]$MethodWarnMs = 500,
    [int]$TotalWarnSec = 20,
    [int]$TopCount = 15
)

$root = (Resolve-Path "$PSScriptRoot\..\..\..\..").Path
$csproj = Join-Path $root "DynamicsCrm.DevKit.Cli.UnitTests\DynamicsCrm.DevKit.Cli.UnitTests.csproj"
$trxDir = Join-Path $root "DynamicsCrm.DevKit.Cli.UnitTests\TestResults"
$trxName = "fast_gate.trx"
$trxPath = Join-Path $trxDir $trxName

if (Test-Path $trxPath) { Remove-Item $trxPath -Force }

$argsList = @("test", $csproj, "--results-directory", $trxDir, "--logger", "trx;LogFileName=$trxName", "-v:m", "--nologo")
if ($NoBuild) { $argsList += "--no-build" }

$sw = [System.Diagnostics.Stopwatch]::StartNew()
& dotnet @argsList
$testExit = $LASTEXITCODE
$sw.Stop()

Write-Host ""
Write-Host ("Fast suite elapsed: {0:N2} s (exit={1})" -f $sw.Elapsed.TotalSeconds, $testExit) -ForegroundColor Cyan

if (Test-Path $trxPath) {
    [xml]$trx = Get-Content $trxPath
    $ns = New-Object System.Xml.XmlNamespaceManager($trx.NameTable)
    $ns.AddNamespace("t", "http://microsoft.com/schemas/VisualStudio/TeamTest/2010")

    $classMap = @{}
    foreach ($ut in $trx.SelectNodes("//t:UnitTest", $ns)) {
        $classMap[$ut.id] = $ut.SelectSingleNode("t:TestMethod", $ns).className
    }

    $slowMethods = @()
    foreach ($r in $trx.SelectNodes("//t:UnitTestResult", $ns)) {
        if (-not $r.duration) { continue }
        $ms = ([TimeSpan]::Parse($r.duration)).TotalMilliseconds
        if ($ms -gt $MethodWarnMs) {
            $slowMethods += [PSCustomObject]@{
                DurationMs = [math]::Round($ms, 1)
                ClassName  = $classMap[$r.testId]
                TestName   = $r.testName
            }
        }
    }

    $hasDurationWarning = ($sw.Elapsed.TotalSeconds -gt $TotalWarnSec) -or ($slowMethods.Count -gt 0)
    if ($hasDurationWarning) {
        Write-Host ""
        Write-Host "[DURATION GATE WARNING] Fast suite exceeded recommended budget:" -ForegroundColor Yellow
        if ($sw.Elapsed.TotalSeconds -gt $TotalWarnSec) {
            Write-Host ("  - Total elapsed {0:N2}s > {1}s budget" -f $sw.Elapsed.TotalSeconds, $TotalWarnSec) -ForegroundColor Yellow
        }
        if ($slowMethods.Count -gt 0) {
            Write-Host ("  - {0} test method(s) exceeded {1}ms (consider moving to DynamicsCrm.DevKit.Cli.UnitTests.Slow):" -f $slowMethods.Count, $MethodWarnMs) -ForegroundColor Yellow
            $slowMethods | Sort-Object DurationMs -Descending | Select-Object -First $TopCount | Format-Table -AutoSize
        }
    } else {
        Write-Host ("[DURATION GATE OK] Total {0:N2}s <= {1}s and 0 methods > {2}ms." -f $sw.Elapsed.TotalSeconds, $TotalWarnSec, $MethodWarnMs) -ForegroundColor Green
    }
}

exit $testExit
