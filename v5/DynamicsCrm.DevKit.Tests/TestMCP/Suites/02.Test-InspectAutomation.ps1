param([string]$WorkDir = (Split-Path $PSScriptRoot -Parent))
$ErrorActionPreference = "Stop"
. (Join-Path $WorkDir "TestHarness.ps1")

Initialize-LiveSuite "02" "inspect_automation (plugins, workflows, flows, bpfs, business_rules, messages — list + detail)"
$session = [McpStdioSession]::new()
try {
    $session.Start($WorkDir, @("devkit-live-02"))
    $null = $session.Initialize($true)
    Register-LiveSession $session

    Invoke-LiveCase "02.01" "plugins: list on account (mcp-1) with active_only & images & config" {
        $null = Assert-ToolOk ($session.CallTool("inspect_automation", @{
            resource = "plugins"; entity_name = "account"; env = "mcp-1"
            options  = @{ active_only = $true; include_images = $true; include_config = $true }
        }, 60)) "plugins"
        return "plugins/steps inspected cleanly"
    }

    Invoke-LiveCase "02.02" "workflows: list all + detail first workflow (mcp-1)" {
        $sc = Assert-ToolOk ($session.CallTool("inspect_automation", @{
            resource = "workflows"; status = "all"; max_records = 10; env = "mcp-1"
        }, 60)) "workflows list"
        $first = @($sc.workflows) | Select-Object -First 1
        if ($first -and $first.workflowId) {
            $null = Assert-ToolOk ($session.CallTool("inspect_automation", @{
                resource = "workflows"; id = $first.workflowId; env = "mcp-1"
            }, 60)) "workflows detail"
            return "workflows listed + detail ($($first.workflowId)) OK"
        }
        return "workflows listed (0 found)"
    }

    Invoke-LiveCase "02.03" "flows: list all + detail with include_definition + runs (mcp-1)" {
        $sc = Assert-ToolOk ($session.CallTool("inspect_automation", @{
            resource = "flows"; status = "all"; max_records = 10; env = "mcp-1"
        }, 60)) "flows list"
        $first = @($sc.flows) | Select-Object -First 1
        if ($first -and $first.flowId) {
            $null = Assert-ToolOk ($session.CallTool("inspect_automation", @{
                resource = "flows"; id = $first.flowId; env = "mcp-1"; options = @{ include_definition = $true }
            }, 60)) "flows detail"
            return "flows listed + detail ($($first.flowId)) OK"
        }
        return "flows listed (0 found)"
    }

    Invoke-LiveCase "02.04" "bpfs: list all + detail with include_stages (mcp-0)" {
        $sc = Assert-ToolOk ($session.CallTool("inspect_automation", @{
            resource = "bpfs"; status = "all"; max_records = 10; env = "mcp-0"
        }, 60)) "bpfs list"
        $first = @($sc.bpfs) | Select-Object -First 1
        if ($first -and $first.bpfId) {
            $null = Assert-ToolOk ($session.CallTool("inspect_automation", @{
                resource = "bpfs"; id = $first.bpfId; env = "mcp-0"; options = @{ include_stages = $true }
            }, 60)) "bpfs detail"
            return "bpfs listed + detail ($($first.bpfId)) OK"
        }
        return "bpfs listed (0 found)"
    }

    Invoke-LiveCase "02.05" "business_rules: list on account + detail if present (mcp-1)" {
        $sc = Assert-ToolOk ($session.CallTool("inspect_automation", @{
            resource = "business_rules"; entity_name = "account"; max_records = 10; env = "mcp-1"
        }, 60)) "business_rules list"
        $first = @($sc.businessRules) | Select-Object -First 1
        if ($first -and $first.ruleId) {
            $null = Assert-ToolOk ($session.CallTool("inspect_automation", @{
                resource = "business_rules"; entity_name = "account"; id = $first.ruleId; env = "mcp-1"
            }, 60)) "business_rules detail"
            return "business_rules listed + detail ($($first.ruleId)) OK"
        }
        return "business_rules listed (0 on account)"
    }

    Invoke-LiveCase "02.06" "messages: list on account + detail 'Update' (mcp-0)" {
        $null = Assert-ToolOk ($session.CallTool("inspect_automation", @{
            resource = "messages"; entity_name = "account"; max_records = 20; env = "mcp-0"
        }, 60)) "messages list"
        $null = Assert-ToolOk ($session.CallTool("inspect_automation", @{
            resource = "messages"; entity_name = "account"; name = "Update"; env = "mcp-0"
        }, 60)) "messages detail"
        return "messages list + Update detail OK"
    }

    Invoke-LiveCase "02.07" "slas & duplicate_rules: list + detail (mcp-0 & mcp-1)" {
        $slas = Assert-ToolOk ($session.CallTool("inspect_automation", @{ resource = "slas"; status = "all"; max_records = 10; env = "mcp-0" }, 60)) "slas list"
        $firstSla = @($slas.slas) | Select-Object -First 1
        if ($firstSla -and $firstSla.slaId) {
            $null = Assert-ToolOk ($session.CallTool("inspect_automation", @{ resource = "slas"; id = $firstSla.slaId; env = "mcp-0" }, 60)) "slas detail"
        }
        $dups = Assert-ToolOk ($session.CallTool("inspect_automation", @{ resource = "duplicate_rules"; status = "all"; max_records = 10; env = "mcp-0" }, 60)) "dup list"
        $firstDup = @($dups.duplicateRules) | Select-Object -First 1
        $dupNote = "0 rules"
        if ($firstDup -and $firstDup.ruleId) {
            $null = Assert-ToolOk ($session.CallTool("inspect_automation", @{ resource = "duplicate_rules"; id = $firstDup.ruleId; env = "mcp-0" }, 60)) "dup detail"
            $dupNote = "list+detail ($($firstDup.ruleId))"
        }
        return "slas=$($slas.totalCount), duplicate_rules=$($dups.totalCount) ($dupNote) OK"
    }

    Invoke-LiveCase "02.08" "Negative: invalid resource & missing entity for business_rules" {
        $null = Assert-ToolErr ($session.CallTool("inspect_automation", @{ resource = "bogus" }, 30)) "bad resource"
        $null = Assert-ToolErr ($session.CallTool("inspect_automation", @{ resource = "business_rules"; env = "mcp-0" }, 30)) "missing entity"
        return "Negative validations OK"
    }
}
finally { $session.Stop() }
Complete-LiveSuite $WorkDir
exit 0
