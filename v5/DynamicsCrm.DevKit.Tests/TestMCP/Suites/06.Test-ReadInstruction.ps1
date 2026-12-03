param([string]$WorkDir = (Split-Path $PSScriptRoot -Parent))
$ErrorActionPreference = "Stop"
. (Join-Path $WorkDir "TestHarness.ps1")

Initialize-LiveSuite "06" "read_instruction (catalog, Auto-TOC, section filters, full 100% resource sweep)"
$session = [McpStdioSession]::new()
try {
    $session.Start($WorkDir, @("devkit-live-06"))
    $null = $session.Initialize($true)
    Register-LiveSession $session

    $script:catalog = $null
    Invoke-LiveCase "06.01" "Empty name returns full instruction & schema catalog" {
        $cat = Assert-ToolOk ($session.CallTool("read_instruction", @{}, 30)) "catalog"
        $script:catalog = $cat
        $total = @($cat.instructions).Count + @($cat.schemas).Count
        if ($total -lt 10) { throw "Expected >=10 catalog entries, got $total" }
        return "instructions=$(@($cat.instructions).Count), schemas=$(@($cat.schemas).Count)"
    }

    Invoke-LiveCase "06.02" "Large guide Auto-TOC + section filter + section='all'" {
        $toc = Assert-ToolOk ($session.CallTool("read_instruction", @{ name = "schema_tools_guide" }, 30)) "auto-toc"
        if ($toc.mode -ne "toc") { throw "Expected mode=toc, got $($toc.mode)" }
        $sec = Assert-ToolOk ($session.CallTool("read_instruction", @{ name = "schema_tools_guide"; section = "table,dependencies" }, 30)) "section"
        $all = Assert-ToolOk ($session.CallTool("read_instruction", @{ name = "schema_tools_guide"; section = "all" }, 30)) "all"
        return "toc->section($($sec.mode))->all($($all.mode)) OK"
    }

    Invoke-LiveCase "06.03" "Sweep 100% of catalog docs:// and schema:// resources" {
        $count = 0
        foreach ($inst in @($script:catalog.instructions)) {
            $n = if ($inst.name) { $inst.name } elseif ($inst.uri) { $inst.uri } else { "$inst" }
            $null = Assert-ToolOk ($session.CallTool("read_instruction", @{ name = $n }, 30)) "doc $n"
            $count++
        }
        foreach ($sch in @($script:catalog.schemas)) {
            $n = if ($sch.uri) { $sch.uri } elseif ($sch.name) { $sch.name } else { "$sch" }
            $null = Assert-ToolOk ($session.CallTool("read_instruction", @{ name = $n }, 30)) "schema $n"
            $count++
        }
        return "Swept all $count/$count catalog docs & schemas cleanly"
    }

    Invoke-LiveCase "06.04" "Negative: unknown resource name" {
        $null = Assert-ToolErr ($session.CallTool("read_instruction", @{ name = "does_not_exist_xyz" }, 30)) "unknown"
        return "Unknown resource rejected cleanly"
    }
}
finally { $session.Stop() }
Complete-LiveSuite $WorkDir
exit 0
