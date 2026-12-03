param([string]$WorkDir = (Split-Path $PSScriptRoot -Parent))
$ErrorActionPreference = "Stop"
. (Join-Path $WorkDir "TestHarness.ps1")

Initialize-LiveSuite "06" "read_instruction (catalog, Auto-TOC, section filters, schemas)"
$session = [McpStdioSession]::new()
try {
    $session.Start($WorkDir, @("devkit-live-06"))
    $null = $session.Initialize($true)
    Register-LiveSession $session

    Invoke-LiveCase "06.01" "Empty name returns full instruction & schema catalog" {
        $cat = Assert-ToolOk ($session.CallTool("read_instruction", @{}, 30)) "catalog"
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

    Invoke-LiveCase "06.03" "Read key docs:// and schema:// resources" {
        foreach ($r in @("instructions_for_manage_admin", "instructions_for_views", "instructions_for_formxml", "schema://fetchxml")) {
            $null = Assert-ToolOk ($session.CallTool("read_instruction", @{ name = $r }, 30)) $r
        }
        return "4 key docs & schemas read cleanly"
    }

    Invoke-LiveCase "06.04" "Negative: unknown resource name" {
        $null = Assert-ToolErr ($session.CallTool("read_instruction", @{ name = "does_not_exist_xyz" }, 30)) "unknown"
        return "Unknown resource rejected cleanly"
    }
}
finally { $session.Stop() }
Complete-LiveSuite $WorkDir
