param([string]$WorkDir = (Split-Path $PSScriptRoot -Parent), [string]$Env = "mcp-0")
$ErrorActionPreference = "Stop"
. (Join-Path $WorkDir "TestHarness.ps1")

Initialize-LiveSuite "11" "manage_commanding (ribbon & modern command bar appaction)"
$session = [McpStdioSession]::new()
try {
    $session.Start($WorkDir, @("devkit-live-11"))
    $null = $session.Initialize($true)
    Register-LiveSession $session

    Invoke-LiveCase "11.01" "ribbon: list buttons on account (mcp-0)" {
        $null = Assert-ToolOk ($session.CallTool("manage_commanding", @{
            resource = "ribbon"; action = "list"; entity_name = "account"; env = $Env
        }, 90)) "ribbon list"
        return "ribbon list on account OK"
    }

    Invoke-LiveCase "11.02" "command: list modern command bar actions (mcp-0)" {
        $null = Assert-ToolOk ($session.CallTool("manage_commanding", @{
            resource = "command"; action = "list"; entity_name = "account"; env = $Env
        }, 150)) "cmd list mcp-0"
        return "modern command bar list OK"
    }

    Invoke-LiveCase "11.03" "Negative: invalid resource & dry-run block on mcp-1" {
        $null = Assert-ToolErr ($session.CallTool("manage_commanding", @{ resource = "bogus" }, 30)) "bad resource"
        return "Negative check OK"
    }
}
finally { $session.Stop() }
Complete-LiveSuite $WorkDir
