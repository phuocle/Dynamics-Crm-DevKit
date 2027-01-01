# Run Unit Tests with Code Coverage for all four DevKit components
# (Cli, Vsix, Analyzers, 2019) and generate a per-component HTML
# report under <component project>\CoverageReport\.
#
# net10.0 suites collect through the coverlet.collector ("XPlat Code
# Coverage"); .NET Framework suites (net48/net472) are wrapped in
# `dotnet-coverage collect` because coverlet.collector silently produces
# no coverage there (it exits green but writes nothing).
#
# Usage:
#   & ".\.agents\skills\devkit-skill-shared\scripts\Run-Coverage.ps1"                       # all four
#   & ".\.agents\skills\devkit-skill-shared\scripts\Run-Coverage.ps1" -Components Cli,Vsix  # subset
#   & ".\.agents\skills\devkit-skill-shared\scripts\Run-Coverage.ps1" -OpenReport           # open reports

param(
    [string[]]$Components = @("Cli", "Vsix", "Analyzers", "2019"),
    [switch]$OpenReport = $false,
    [string]$VSMSBuild = ""
)

$ColorTitle = "Cyan"
$ColorSuccess = "Green"
$ColorWarning = "Yellow"
$ColorError = "Red"
$ColorInfo = "White"

function Write-Header {
    param([string]$Title)
    Write-Host ""
    Write-Host "============================================" -ForegroundColor $ColorTitle
    Write-Host $Title -ForegroundColor $ColorTitle
    Write-Host "============================================" -ForegroundColor $ColorTitle
    Write-Host ""
}

function Write-AtomicText {
    param([string]$Path, [string]$Text)
    $temp = "$Path.$([guid]::NewGuid().ToString('N')).tmp"
    $backup = "$temp.bak"
    try {
        [System.IO.File]::WriteAllText($temp, $Text, [System.Text.UTF8Encoding]::new($false))
        if ([System.IO.File]::Exists($Path)) {
            [System.IO.File]::Replace($temp, $Path, $backup)
        } else {
            [System.IO.File]::Move($temp, $Path)
        }
    } finally {
        if ([System.IO.File]::Exists($temp)) { [System.IO.File]::Delete($temp) }
        if ([System.IO.File]::Exists($backup)) { [System.IO.File]::Delete($backup) }
    }
}

function Ensure-DotnetTool {
    param([string]$Name, [string]$PackageId)
    $toolList = dotnet tool list --global 2>&1
    if ($toolList -match $Name) {
        Write-Host "  $Name found" -ForegroundColor $ColorSuccess
        return $true
    }
    Write-Host "  $Name not found. Installing..." -ForegroundColor $ColorWarning
    dotnet tool install --global $PackageId 2>&1 | Out-Null
    if ($LASTEXITCODE -eq 0) {
        Write-Host "  $Name installed" -ForegroundColor $ColorSuccess
        return $true
    }
    Write-Host "  Failed to install $Name" -ForegroundColor $ColorError
    return $false
}

# Component definitions. Mode:
#   coverlet-runsettings  -> dotnet test with the project's coverlet.runsettings (net10.0)
#   coverlet-collect      -> dotnet test --collect:"XPlat Code Coverage" (net10.0)
#   dotnet-coverage       -> dotnet-coverage collect around dotnet test (net48)
#   dotnet-coverage-vstest-> dotnet-coverage collect around vstest.console (net472, non-SDK)
$allComponents = @(
    @{
        Key = "Cli"; Project = "DynamicsCrm.DevKit.Cli.UnitTests"; AdditionalProjects = @("DynamicsCrm.DevKit.Cli.UnitTests.Slow"); ReportDir = "DynamicsCrm.DevKit.Cli"
        Mode = "dotnet-coverage"; Filter = "+DynamicsCrm.DevKit.Cli"
    },
    @{
        Key = "Vsix"; Project = "DynamicsCrm.DevKit.Vsix.UnitTests"; ReportDir = "DynamicsCrm.DevKit.Vsix.UnitTests"
        Mode = "dotnet-coverage"; Filter = "+DynamicsCrm.DevKit.Vsix.UnitTests"
    },
    @{
        Key = "Analyzers"; Project = "DynamicsCrm.DevKit.Analyzers.UnitTests"; ReportDir = "DynamicsCrm.DevKit.Analyzers"
        Mode = "dotnet-coverage"; Filter = "+DynamicsCrm.DevKit.Analyzers"
    },
    @{
        Key = "2019"; Project = "DynamicsCrm.DevKit.Vsix.2019.UnitTests"; ReportDir = "DynamicsCrm.DevKit.Vsix.2019.UnitTests"
        Mode = "dotnet-coverage-vstest"; Filter = "+DynamicsCrm.DevKit.2019*"
    }
)

$root = (Resolve-Path "$PSScriptRoot\..\..\..\..").Path
Set-Location $root
$coverageWorkflowTimer = [System.Diagnostics.Stopwatch]::StartNew()

# Read version from release config (same source as Release-DynamicsCrm-DevKit.ps1)
$ConfigFile = Join-Path $PSScriptRoot "DevKit.ReleaseConfig.json"
if (-not (Test-Path $ConfigFile)) {
    Write-Host "Configuration file not found: $ConfigFile" -ForegroundColor $ColorError
    exit 1
}
$Config = Get-Content $ConfigFile -Raw | ConvertFrom-Json
$Version = $Config.version

Write-Header "DevKit Unit Tests with Code Coverage"
Write-Host "Workspace: $root" -ForegroundColor $ColorInfo
Write-Host "Version:    $Version" -ForegroundColor $ColorInfo
Write-Host "Components: $($Components -join ', ')" -ForegroundColor $ColorInfo
Write-Host ""

if (-not (Ensure-DotnetTool "dotnet-coverage" "dotnet-coverage")) { exit 1 }
if (-not (Ensure-DotnetTool "reportgenerator" "dotnet-reportgenerator-globaltool")) { exit 1 }

$selected = $allComponents | Where-Object { $Components -contains $_.Key }
$unknown = $Components | Where-Object { $allComponents.Key -notcontains $_ }
if ($unknown) {
    Write-Host "Unknown components: $($unknown -join ', '). Valid: $($allComponents.Key -join ', ')" -ForegroundColor $ColorError
    exit 1
}

# VS MSBuild is only needed for the legacy non-SDK 2019 suite. It is located by
# explicit parameter > vswhere discovery > known VS edition install paths.
$vstest = $null
if ($selected.Key -contains "2019") {
    if ([string]::IsNullOrWhiteSpace($VSMSBuild)) {
        $candidates = @()
        $vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"
        if (Test-Path $vswhere) {
            $installPath = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
            if ($installPath) { $candidates += (Join-Path $installPath "MSBuild\Current\Bin\MSBuild.exe") }
        }
        $editions = @("Enterprise", "Professional", "Community", "BuildTools")
        $versions = @("18", "2026")
        $drives = @($env:ProgramFiles, "C:\Program Files", "D:\Program Files", "E:\Program Files") | Where-Object { $_ -and (Test-Path $_) } | Select-Object -Unique
        foreach ($drive in $drives) {
            foreach ($ver in $versions) {
                foreach ($ed in $editions) {
                    $candidate = Join-Path $drive "Microsoft Visual Studio\$ver\$ed\MSBuild\Current\Bin\MSBuild.exe"
                    if (Test-Path $candidate) { $candidates += $candidate }
                }
            }
        }
        $VSMSBuild = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
    }
    if ([string]::IsNullOrWhiteSpace($VSMSBuild) -or -not (Test-Path $VSMSBuild)) {
        Write-Host "VS MSBuild not found (pass -VSMSBuild explicitly)" -ForegroundColor $ColorError
        exit 1
    }
    $vsRoot = Split-Path (Split-Path (Split-Path (Split-Path $VSMSBuild)))
    $vstest = Join-Path $vsRoot "Common7\IDE\Extensions\TestPlatform\vstest.console.exe"
    if (-not (Test-Path $vstest)) {
        Write-Host "vstest.console.exe not found at $vstest (check -VSMSBuild)" -ForegroundColor $ColorError
        exit 1
    }
    Write-Host "VS MSBuild: $VSMSBuild" -ForegroundColor $ColorInfo
}

$results = @()
$cliCoverageFiles = [ordered]@{ "CLI Fast" = $null; "CLI Slow" = $null }

foreach ($c in $selected) {
    $componentTimer = [System.Diagnostics.Stopwatch]::StartNew()
    $projects = @($c.Project)
    if ($c.AdditionalProjects) { $projects += $c.AdditionalProjects }
    $projectNames = $projects -join " + "

    Write-Header "$($c.Key): $projectNames"

    # Build all projects for this component
    $buildTimer = [System.Diagnostics.Stopwatch]::StartNew()
    $buildFailed = $false
    foreach ($projName in $projects) {
        $projDir = Join-Path $root $projName
        $csproj = Join-Path $projDir "$projName.csproj"
        if ($c.Mode -eq "dotnet-coverage-vstest") {
            Write-Host "Building $projName with VS MSBuild..." -ForegroundColor $ColorWarning
            & $VSMSBuild $csproj -restore -p:Configuration=Debug -v:q -nologo | Out-Null
        }
        else {
            Write-Host "Building $projName..." -ForegroundColor $ColorWarning
            dotnet build $csproj -v:q -nologo | Out-Null
        }
        if ($LASTEXITCODE -ne 0) {
            Write-Host "Build failed for $projName!" -ForegroundColor $ColorError
            $buildFailed = $true
            break
        }
    }
    $buildTimer.Stop()
    Write-Host ("  Build elapsed: {0:N3} s" -f $buildTimer.Elapsed.TotalSeconds) -ForegroundColor $ColorInfo
    if ($buildFailed) {
        $results += @{ Key = $c.Key; Project = $projectNames; TestPassed = $false; Report = $null }
        $componentTimer.Stop()
        Write-Host ("  Component elapsed (build and test/report stages reached): {0:N3} s" -f $componentTimer.Elapsed.TotalSeconds) -ForegroundColor $ColorInfo
        continue
    }

    # Run tests + collect coverage across all projects for this component
    $testsPassed = $true
    $reportPatterns = @()
    $testTimer = [System.Diagnostics.Stopwatch]::StartNew()
    foreach ($projName in $projects) {
        $projDir = Join-Path $root $projName
        $csproj = Join-Path $projDir "$projName.csproj"
        $testResults = Join-Path $projDir "TestResults"
        if (Test-Path $testResults) { Remove-Item $testResults -Recurse -Force }
        New-Item -ItemType Directory -Force -Path $testResults | Out-Null
        $outCobertura = Join-Path $testResults "coverage.cobertura.xml"
        if ($c.Key -eq "Cli") {
            $suite = if ($projName -eq $c.Project) { "CLI Fast" } else { "CLI Slow" }
            $cliCoverageFiles[$suite] = $outCobertura
            $reportPatterns += $outCobertura
        } else {
            $reportPatterns += "$testResults\**\coverage.cobertura.xml"
        }

        Write-Host "Running tests for $projName..." -ForegroundColor $ColorInfo
        switch ($c.Mode) {
            "coverlet-runsettings" {
                dotnet test $csproj --no-build --settings (Join-Path $projDir "coverlet.runsettings") -v:q --nologo
                if ($LASTEXITCODE -ne 0) { $testsPassed = $false }
            }
            "coverlet-collect" {
                dotnet test $csproj --no-build --collect:"XPlat Code Coverage" -v:q --nologo
                if ($LASTEXITCODE -ne 0) { $testsPassed = $false }
            }
            "dotnet-coverage" {
                dotnet-coverage collect -f cobertura -o $outCobertura dotnet test $csproj --no-build -v:q --nologo
                if ($LASTEXITCODE -ne 0) { $testsPassed = $false }
            }
            "dotnet-coverage-vstest" {
                $dll = Join-Path $projDir "bin\Debug\net472\win\$projName.dll"
                dotnet-coverage collect -f cobertura -o $outCobertura $vstest $dll
                if ($LASTEXITCODE -ne 0) { $testsPassed = $false }
            }
        }
    }
    $testTimer.Stop()
    Write-Host ("  Test command + coverage collection elapsed: {0:N3} s" -f $testTimer.Elapsed.TotalSeconds) -ForegroundColor $ColorInfo

    if (-not $testsPassed) {
        Write-Host "Tests failed for $($c.Key)!" -ForegroundColor $ColorError
        $results += @{ Key = $c.Key; Project = $projectNames; TestPassed = $false; Report = $null }
        $componentTimer.Stop()
        Write-Host ("  Component elapsed (build and test stages reached): {0:N3} s" -f $componentTimer.Elapsed.TotalSeconds) -ForegroundColor $ColorInfo
        continue
    }
    Write-Host "Tests passed!" -ForegroundColor $ColorSuccess

    # Report (ReportGenerator automatically merges multiple cobertura reports separated by ';')
    $reportTimer = [System.Diagnostics.Stopwatch]::StartNew()
    $reportDir = Join-Path $root (Join-Path $c.ReportDir "CoverageReport")
    $mergedReports = $reportPatterns -join ";"
    reportgenerator -reports:$mergedReports `
        -targetdir:$reportDir `
        -reporttypes:"Html;HtmlSummary;Badges;XmlSummary" `
        -assemblyfilters:$c.Filter `
        -title:"$projectNames Code Coverage" | Out-Null
    $reportTimer.Stop()
    Write-Host ("  Report generation elapsed: {0:N3} s" -f $reportTimer.Elapsed.TotalSeconds) -ForegroundColor $ColorInfo
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path (Join-Path $reportDir "index.html"))) {
        Write-Host "ReportGenerator failed for $($c.Project)!" -ForegroundColor $ColorError
        $results += @{ Key = $c.Key; Project = $projectNames; TestPassed = $true; Report = $null }
        $componentTimer.Stop()
        Write-Host ("  Component elapsed (build, test, and report stages reached): {0:N3} s" -f $componentTimer.Elapsed.TotalSeconds) -ForegroundColor $ColorInfo
        continue
    }

    # Strip ReportGenerator footer timestamps to prevent git noise
    Get-ChildItem $reportDir -Include "*.html", "*.htm" -Recurse | ForEach-Object {
        $content = Get-Content $_.FullName -Raw
        $new = $content -replace '<div class="footer">Generated by: ReportGenerator.*?</div>', '<div class="footer">Generated by: ReportGenerator</div>'
        if ($content -ne $new) { Write-AtomicText -Path $_.FullName -Text $new }
    }

    $results += @{ Key = $c.Key; Project = $projectNames; TestPassed = $true; Report = (Join-Path $reportDir "index.html") }
    $componentTimer.Stop()
    Write-Host ("  Component elapsed (build + test/coverage + report): {0:N3} s" -f $componentTimer.Elapsed.TotalSeconds) -ForegroundColor $ColorInfo
}

# CLI breakdown uses each suite's Cobertura file and the combined report.
$cliCoverageTable = @()
$cliCoverageUnavailable = $false
$cliResult = $results | Where-Object { $_.Key -eq "Cli" }
if ($cliResult) {
    $cliComponent = $selected | Where-Object { $_.Key -eq "Cli" }
    $cliCoverageFiles["Fast + Slow"] = @($cliCoverageFiles.Values)
    $cliCoverageTable += "| CLI test suite | Line | Branch | Method |"
    $cliCoverageTable += "|---|---:|---:|---:|"

    foreach ($entry in $cliCoverageFiles.GetEnumerator()) {
        $isCombined = $entry.Key -eq "Fast + Slow"
        $inputFiles = @($entry.Value)
        $availableFiles = @($inputFiles | Where-Object { $_ -and (Test-Path -LiteralPath $_ -PathType Leaf) })
        $summaryXml = $null

        if ($availableFiles.Count -gt 0 -and $availableFiles.Count -eq $inputFiles.Count -and
            (-not $isCombined -or -not $cliCoverageUnavailable)) {
            if ($isCombined -and $cliResult.Report) {
                $summaryXml = Join-Path (Split-Path $cliResult.Report) "Summary.xml"
            } else {
                $summaryDir = Join-Path (Split-Path $availableFiles[0]) "CoverageSummary\$($entry.Key)"
                $reports = $availableFiles -join ";"
                reportgenerator "-reports:$reports" "-targetdir:$summaryDir" `
                    "-reporttypes:XmlSummary" "-assemblyfilters:$($cliComponent.Filter)" | Out-Null
                if ($LASTEXITCODE -eq 0) { $summaryXml = Join-Path $summaryDir "Summary.xml" }
            }
        }

        $assembly = $null
        if ($summaryXml -and (Test-Path -LiteralPath $summaryXml -PathType Leaf)) {
            [xml]$summary = Get-Content -LiteralPath $summaryXml -Raw
            $assembly = $summary.SelectSingleNode("//Assembly[@name='DynamicsCrm.DevKit.Cli']")
        }
        if ($assembly) {
            $cliCoverageTable += "| $($entry.Key) | $($assembly.coverage)% | $($assembly.branchcoverage)% | $($assembly.methodcoverage)% |"
        } else {
            $cliCoverageTable += "| $($entry.Key) | N/A | N/A | N/A |"
            $cliCoverageUnavailable = $true
        }
    }
}

# Summary (line / branch / method per measured assembly, from XmlSummary)
Write-Header "Coverage Summary"
$allPassed = -not $cliCoverageUnavailable
foreach ($r in $results) {
    Write-Host $r.Key -ForegroundColor $ColorTitle
    if (-not $r.TestPassed) {
        Write-Host "  Tests FAILED" -ForegroundColor $ColorError
        $allPassed = $false
        continue
    }
    if (-not $r.Report) {
        Write-Host "  Tests passed, coverage/report unavailable" -ForegroundColor $ColorWarning
        $allPassed = $false
        continue
    }
    $summaryXml = Join-Path (Split-Path $r.Report) "Summary.xml"
    [xml]$x = Get-Content $summaryXml
    foreach ($a in $x.SelectNodes("//Assembly")) {
        Write-Host ("  {0}: line {1}% | branch {2}% | method {3}% (full {4}%)" -f `
            $a.name, $a.coverage, $a.branchcoverage, $a.methodcoverage, $a.fullmethodcoverage) -ForegroundColor $ColorInfo
    }
    Write-Host "  Report: $($r.Report)" -ForegroundColor $ColorSuccess
}

if ($cliCoverageTable.Count -gt 0) {
    Write-Header "CLI coverage by suite"
    $cliCoverageTable | ForEach-Object { Write-Host $_ -ForegroundColor $ColorInfo }
}

# Generate Published/<version>/CoverageReport.md from Summary.xml data
$publishedDir = Join-Path $root (Join-Path "Published" $Version)
$coverageMd = Join-Path $publishedDir "CoverageReport.md"
$mdLines = @()
$mdLines += "# Code Coverage Report"
$mdLines += ""
$mdLines += "> **Version:** ``$Version`` | **Generated:** $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')"
$mdLines += ""

# --- Summary table ---
$mdLines += "## Summary"
$mdLines += ""
$mdLines += "| # | Component | Test Project | Status | Line | Branch | Method |"
$mdLines += "|---|---|---|---|---|---|---|"

$index = 0
foreach ($r in $results) {
    $index++
    if (-not $r.TestPassed) {
        $mdLines += "| $index | $($r.Key) | $($r.Project) | ❌ Fail | N/A | N/A | N/A |"
        continue
    }
    if (-not $r.Report) {
        $mdLines += "| $index | $($r.Key) | $($r.Project) | ⚠️ No report | N/A | N/A | N/A |"
        continue
    }
    $summaryXml = Join-Path (Split-Path $r.Report) "Summary.xml"
    if (Test-Path $summaryXml) {
        [xml]$x = Get-Content $summaryXml
        $assemblies = $x.SelectNodes("//Assembly")
        $first = $true
        foreach ($a in $assemblies) {
            $num = if ($first) { "$index" } else { "" }
            $comp = if ($first) { $r.Key } else { "" }
            $proj = if ($first) { $r.Project } else { "" }
            $status = if ($first) { "✅ Pass" } else { "" }
            $mdLines += "| $num | $comp | $proj | $status | $($a.coverage)% | $($a.branchcoverage)% | $($a.methodcoverage)% |"
            $first = $false
        }
    }
}

if ($cliCoverageTable.Count -gt 0) {
    $mdLines += ""
    $mdLines += "## CLI coverage by suite"
    $mdLines += ""
    $mdLines += $cliCoverageTable
}

# --- Details table ---
$mdLines += ""
$mdLines += "## Details"
$mdLines += ""
$mdLines += "| Assembly | Lines | Branches | Methods | Classes |"
$mdLines += "|---|---|---|---|---|"

foreach ($r in $results) {
    if (-not $r.Report) { continue }
    $summaryXml = Join-Path (Split-Path $r.Report) "Summary.xml"
    if (-not (Test-Path $summaryXml)) { continue }
    [xml]$x = Get-Content $summaryXml
    foreach ($a in $x.SelectNodes("//Assembly")) {
        $lineText = "$($a.coveredlines)/$($a.coverablelines)"
        $branchText = "$($a.coveredbranches)/$($a.totalbranches)"
        $methodText = "$($a.coveredmethods)/$($a.totalmethods)"
        $mdLines += "| $($a.name) | $lineText | $branchText | $methodText | $($a.classes) |"
    }
}

$mdLines += ""
$mdLines += "---"
$mdLines += "*Generated by ``Run-Coverage.ps1``*"

New-Item -Path $publishedDir -ItemType Directory -Force | Out-Null
Write-AtomicText -Path $coverageMd -Text ($mdLines -join "`n")
Write-Header "Coverage Report (Markdown)"
Write-Host "Generated: $coverageMd" -ForegroundColor $ColorSuccess

# Delete local CoverageReport directories (single source of truth is the .md in Published/)
foreach ($r in $results) {
    if ($r.Report) {
        $localReportDir = Split-Path $r.Report
        if (Test-Path $localReportDir) {
            Remove-Item $localReportDir -Recurse -Force
            Write-Host "  Deleted local: $localReportDir" -ForegroundColor $ColorWarning
        }
    }
}

if ($OpenReport) {
    if (Test-Path $coverageMd) { Start-Process $coverageMd }
}

$coverageWorkflowTimer.Stop()
Write-Header "Coverage Timing"
Write-Host ("Total Run-Coverage.ps1 elapsed (setup, builds, test/coverage, reports, markdown): {0:N3} s" -f $coverageWorkflowTimer.Elapsed.TotalSeconds) -ForegroundColor $ColorInfo

if (-not $allPassed) { exit 1 }
Write-Host ""
Write-Host "Done!" -ForegroundColor $ColorSuccess
