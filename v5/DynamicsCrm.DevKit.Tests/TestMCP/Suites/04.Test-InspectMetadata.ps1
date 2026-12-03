param([string]$WorkDir = (Split-Path $PSScriptRoot -Parent))
$ErrorActionPreference = "Stop"
. (Join-Path $WorkDir "TestHarness.ps1")

Initialize-LiveSuite "04" "inspect_metadata (tables, solution_components, component_layers, custom_controls, dependencies, pages, impact, env_diff)"
$session = [McpStdioSession]::new()
try {
    $session.Start($WorkDir, @("devkit-live-04"))
    $null = $session.Initialize($true)
    Register-LiveSession $session

    Invoke-LiveCase "04.01" "tables: list (table_type filter), compact, standard, full on account + tableType check" {
        $list = Assert-ToolOk ($session.CallTool("inspect_metadata", @{ resource = "tables"; max_records = 20; env = "mcp-0" }, 60)) "tables list"
        $firstTbl = @($list.tables) | Select-Object -First 1
        if (-not $firstTbl.tableType) { throw "Expected tableType on list item" }
        $null = Assert-ToolOk ($session.CallTool("inspect_metadata", @{ resource = "tables"; max_records = 10; env = "mcp-0"; options = @{ table_type = "activity" } }, 60)) "tables activity"
        $null = Assert-ToolOk ($session.CallTool("inspect_metadata", @{ resource = "tables"; max_records = 10; env = "mcp-0"; options = @{ table_type = "virtual" } }, 60)) "tables virtual"
        $comp = Assert-ToolOk ($session.CallTool("inspect_metadata", @{ resource = "tables"; name = "account"; detail_level = "compact"; env = "mcp-0" }, 60)) "compact"
        if ($comp.table.tableType -ne "Standard") { throw "Expected account tableType=Standard, got $($comp.table.tableType)" }
        $null = Assert-ToolOk ($session.CallTool("inspect_metadata", @{ resource = "tables"; name = "account"; detail_level = "standard"; env = "mcp-0" }, 60)) "standard"
        $null = Assert-ToolOk ($session.CallTool("inspect_metadata", @{ resource = "tables"; name = "account"; detail_level = "full"; env = "mcp-0" }, 60)) "full"
        return "list (table_type=activity/virtual) + compact/standard/full (tableType=$($comp.table.tableType)) OK"
    }

    Invoke-LiveCase "04.02" "solution_components: list Active/Default solution components" {
        $sols = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "solution"; action = "list"; env = "mcp-1"; payload = @{ max_records = 5 } }, 60)) "sol list"
        $solName = ($sols.solutions | Select-Object -First 1).uniqueName
        if (-not $solName) { $solName = "Default" }
        $null = Assert-ToolOk ($session.CallTool("inspect_metadata", @{ resource = "solution_components"; name = $solName; env = "mcp-1" }, 60)) "sol_comps"
        return "solution='$solName' inspected"
    }

    Invoke-LiveCase "04.03" "custom_controls: discover installed PCF controls (mcp-0)" {
        $null = Assert-ToolOk ($session.CallTool("inspect_metadata", @{ resource = "custom_controls"; name = "PowerAppsOneGrid"; env = "mcp-0" }, 60)) "custom_controls"
        return "PowerAppsOneGrid discovered"
    }

    Invoke-LiveCase "04.04" "component_layers & dependencies (for_delete, dependent, required) on Account Main Form" {
        $forms = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "form"; action = "list"; entity_name = "account"; env = "mcp-0" }, 60)) "form list"
        $fid = ($forms.forms | Select-Object -First 1).formId
        $null = Assert-ToolOk ($session.CallTool("inspect_metadata", @{
            resource = "component_layers"; env = "mcp-0"; options = @{ component_type = 60; object_id = $fid }
        }, 60)) "component_layers"
        foreach ($mode in @("for_delete", "dependent", "required")) {
            $null = Assert-ToolOk ($session.CallTool("inspect_metadata", @{
                resource = "dependencies"; env = "mcp-0"; options = @{ component_type = 60; object_id = $fid; mode = $mode }
            }, 60)) "dependencies $mode"
        }
        return "layers + dependencies (for_delete/dependent/required) OK on form $fid"
    }

    Invoke-LiveCase "04.05" "pages: canvasapp discovery (mcp-1)" {
        $null = Assert-ToolOk ($session.CallTool("inspect_metadata", @{ resource = "pages"; env = "mcp-1"; options = @{ kind = "all" } }, 60)) "pages"
        return "pages discovery OK"
    }

    Invoke-LiveCase "04.06" "impact: table-level and column-level on account (mcp-1)" {
        $t = Assert-ToolOk ($session.CallTool("inspect_metadata", @{ resource = "impact"; name = "account"; env = "mcp-1" }, 90)) "table impact"
        $c = Assert-ToolOk ($session.CallTool("inspect_metadata", @{ resource = "impact"; name = "account"; filter = "name"; env = "mcp-1" }, 90)) "col impact"
        return "tableRefs=$($t.riskSummary.totalReferences), colRefs=$($c.riskSummary.totalReferences)"
    }

    Invoke-LiveCase "04.07" "env_diff: table, env_vars, roles, and solution across mcp-0 / mcp-1 / mcp-2" {
        $null = Assert-ToolOk ($session.CallTool("inspect_metadata", @{ resource = "env_diff"; name = "account"; env = "mcp-0"; options = @{ compare_env = "mcp-1"; scope = "table" } }, 90)) "diff table"
        $null = Assert-ToolOk ($session.CallTool("inspect_metadata", @{ resource = "env_diff"; env = "mcp-1"; options = @{ compare_env = "mcp-2"; scope = "env_vars" } }, 90)) "diff env_vars"
        $null = Assert-ToolOk ($session.CallTool("inspect_metadata", @{ resource = "env_diff"; name = "System Customizer"; env = "mcp-0"; options = @{ compare_env = "mcp-1"; scope = "roles" } }, 90)) "diff roles"
        $null = Assert-ToolOk ($session.CallTool("inspect_metadata", @{ resource = "env_diff"; name = "Active"; env = "mcp-0"; options = @{ compare_env = "mcp-1"; scope = "solution" } }, 90)) "diff solution"
        return "table + env_vars + roles + solution cross-env diff OK"
    }

    Invoke-LiveCase "04.08" "Negative: invalid resource & same-env env_diff" {
        $null = Assert-ToolErr ($session.CallTool("inspect_metadata", @{ resource = "bogus" }, 30)) "bad resource"
        $null = Assert-ToolErr ($session.CallTool("inspect_metadata", @{ resource = "env_diff"; env = "mcp-0"; options = @{ compare_env = "mcp-0"; scope = "env_vars" } }, 30)) "same env"
        return "Negative validations OK"
    }
}
finally { $session.Stop() }
Complete-LiveSuite $WorkDir
exit 0
