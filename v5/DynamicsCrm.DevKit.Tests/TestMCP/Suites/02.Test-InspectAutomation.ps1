param([string]$WorkDir = (Split-Path $PSScriptRoot -Parent))
$ErrorActionPreference = "Stop"
. (Join-Path $WorkDir "TestHarness.ps1")

Initialize-LiveSuite "02" "inspect_automation (plugins, workflows, flows, bpfs, business_rules, messages)"
$session = [McpStdioSession]::new()
try {
    $session.Start($WorkDir, @("devkit-live-02"))
    $null = $session.Initialize($true)
    Register-LiveSession $session

    Invoke-LiveCase "02.01" "plugins: list on account (mcp-1) with active_only & images" {
        $sc = Assert-ToolOk ($session.CallTool("inspect_automation", @{
            resource = "plugins"; entity_name = "account"; env = "mcp-1"
            options  = @{ active_only = $true; include_images = $true }
        }, 60)) "plugins"
        return "plugins/steps inspected cleanly"
    }

    Invoke-LiveCase "02.02" "workflows: list active workflows (mcp-1)" {
        $sc = Assert-ToolOk ($session.CallTool("inspect_automation", @{
            resource = "workflows"; state = "all"; max_records = 10; env = "mcp-1"
        }, 60)) "workflows"
        return "workflows listed cleanly"
    }

    Invoke-LiveCase "02.03" "flows: list cloud flows (mcp-1)" {
        $sc = Assert-ToolOk ($session.CallTool("inspect_automation", @{
            resource = "flows"; state = "all"; max_records = 10; env = "mcp-1"
        }, 60)) "flows"
        return "flows listed cleanly"
    }

    Invoke-LiveCase "02.04" "bpfs: list business process flows (mcp-0)" {
        $sc = Assert-ToolOk ($session.CallTool("inspect_automation", @{
            resource = "bpfs"; state = "all"; max_records = 10; env = "mcp-0"
        }, 60)) "bpfs"
        return "bpfs listed cleanly"
    }

    Invoke-LiveCase "02.05" "business_rules: list on account (mcp-1)" {
        $sc = Assert-ToolOk ($session.CallTool("inspect_automation", @{
            resource = "business_rules"; entity_name = "account"; max_records = 10; env = "mcp-1"
        }, 60)) "business_rules"
        return "business_rules listed cleanly"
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

    Invoke-LiveCase "02.07" "Negative: invalid resource & missing entity for business_rules" {
        $null = Assert-ToolErr ($session.CallTool("inspect_automation", @{ resource = "bogus" }, 30)) "bad resource"
        $null = Assert-ToolErr ($session.CallTool("inspect_automation", @{ resource = "business_rules"; env = "mcp-0" }, 30)) "missing entity"
        return "Negative validations OK"
    }
}
finally { $session.Stop() }
Complete-LiveSuite $WorkDir
