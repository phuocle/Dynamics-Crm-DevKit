---
name: devkit-skill-unit-test
description: Run the unit tests of the four DynamicsCrm.DevKit UnitTests projects (Cli, Vsix, Analyzers, Vsix.2019), measure execution duration, and report pass/fail with timings — no coverage. Use when the user asks to run tests, "chạy test", check regressions, or verify a change passes the suite.
---

# DevKit Skill Unit Test

"Unit test" means: run the tests, measure elapsed duration, and report
pass/fail with timing per suite — no code coverage collection. When coverage
is requested, use devkit-skill-code-coverage instead.

Four UnitTests projects, one per component. Each project is single-target:
`net48` test assemblies cannot reference the net10.0 CLI, and the
template/Shared sources the VSIX tests exercise are link-compiled into the
test project.

| Project | Component tested | Target framework | Default run |
|---|---|---|---|
| `DynamicsCrm.DevKit.Cli.UnitTests` | CLI (Fast suite) | net10.0 | Yes |
| `DynamicsCrm.DevKit.Cli.UnitTests.Slow` | CLI (Slow / E2E / subprocess / Roslyn suite) | net10.0 | Only on explicit full/slow request (always included in `Run-Coverage.ps1` / release) |
| `DynamicsCrm.DevKit.Vsix.UnitTests` | VSIX | net48 | Yes |
| `DynamicsCrm.DevKit.Analyzers.UnitTests` | Analyzers | net48 | Yes |
| `DynamicsCrm.DevKit.Vsix.2019.UnitTests` | VSIX 2019 | net472 | Yes |

SDK projects — run with `dotnet test` (default skips `Cli.UnitTests.Slow` for fast verification; run `Test-CliFastGate.ps1` to also check the non-flaky TRX duration warning gate):

```powershell
dotnet test "DynamicsCrm.DevKit.Cli.UnitTests\DynamicsCrm.DevKit.Cli.UnitTests.csproj"
dotnet test "DynamicsCrm.DevKit.Vsix.UnitTests\DynamicsCrm.DevKit.Vsix.UnitTests.csproj"
dotnet test "DynamicsCrm.DevKit.Analyzers.UnitTests\DynamicsCrm.DevKit.Analyzers.UnitTests.csproj"
# Optional — run slow CLI tests only when explicitly requested:
# dotnet test "DynamicsCrm.DevKit.Cli.UnitTests.Slow\DynamicsCrm.DevKit.Cli.UnitTests.Slow.csproj"
```

`DynamicsCrm.DevKit.Vsix.2019.UnitTests` is a legacy non-SDK project;
`dotnet test` cannot build it (VSSDK BuildTools targets fail on .NET Core
MSBuild). Dynamically locate Visual Studio MSBuild and `vstest.console.exe`
(supporting any edition Enterprise, Professional, Community and installed drive):

```powershell
# Dynamically locate MSBuild and vstest.console
$vswhere = Join-Path (${env:ProgramFiles(x86)}) "Microsoft Visual Studio\Installer\vswhere.exe"
$msbuild = if (Test-Path $vswhere) {
    & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -find "MSBuild\**\Bin\MSBuild.exe" -prerelease | Select-Object -First 1
}
if (-not $msbuild -or -not (Test-Path $msbuild)) {
    $editions = @("Enterprise", "Professional", "Community", "BuildTools")
    $versions = @("18", "2026")
    $drives = @($env:ProgramFiles, "C:\Program Files", "D:\Program Files", "E:\Program Files") | Where-Object { $_ -and (Test-Path $_) } | Select-Object -Unique
    foreach ($drive in $drives) {
        foreach ($ver in $versions) {
            foreach ($ed in $editions) {
                $candidate = Join-Path $drive "Microsoft Visual Studio\$ver\$ed\MSBuild\Current\Bin\MSBuild.exe"
                if (Test-Path $candidate) { $msbuild = $candidate; break }
            }
            if ($msbuild) { break }
        }
        if ($msbuild) { break }
    }
}
$vsRoot = Split-Path (Split-Path (Split-Path (Split-Path $msbuild)))
$vstest = Join-Path $vsRoot "Common7\IDE\Extensions\TestPlatform\vstest.console.exe"

& $msbuild DynamicsCrm.DevKit.Vsix.2019.UnitTests\DynamicsCrm.DevKit.Vsix.2019.UnitTests.csproj -restore -p:Configuration=Debug -v:q -nologo
& $vstest DynamicsCrm.DevKit.Vsix.2019.UnitTests\bin\Debug\net472\win\DynamicsCrm.DevKit.Vsix.2019.UnitTests.dll
```

## Timing and reporting

Report pass/fail and elapsed execution duration for each of the four projects
(Cli, Vsix, Analyzers, and 2019), plus the total elapsed time. Capture each
suite's start and end duration while running; distinguish test execution time
from project build/restore time where applicable. Distinguish failures caused by
the current change from unrelated baseline failures. Do not collect or report
code coverage in this skill.
