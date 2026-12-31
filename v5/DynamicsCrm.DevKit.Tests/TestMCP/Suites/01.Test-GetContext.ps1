param([string]$WorkDir = (Split-Path $PSScriptRoot -Parent))
$ErrorActionPreference = "Stop"
. (Join-Path $WorkDir "TestHarness.ps1")

Initialize-LiveSuite "01" "get_context (whoami, connections, parse_url)"
$session = [McpStdioSession]::new()
try {
    $session.Start($WorkDir, @("devkit-live-01"))
    $null = $session.Initialize($true)
    Register-LiveSession $session

    Invoke-LiveCase "01.01" "Default action='whoami' on startup env (mcp-0)" {
        $sc = Assert-ToolOk ($session.CallTool("get_context", @{}, 60)) "whoami default"
        if (-not $sc.userId -or -not $sc.orgUniqueName) { throw "Missing userId or orgUniqueName" }
        return "org=$($sc.orgFriendlyName), ver=$($sc.version), dryRun=$($sc.dryRun)"
    }

    Invoke-LiveCase "01.02" "action='connections' lists all 3 .env groups offline" {
        $sc = Assert-ToolOk ($session.CallTool("get_context", @{ action = "connections" }, 30)) "connections"
        if (@($sc.groups).Count -ne 3) { throw "Expected 3 groups, got $(@($sc.groups).Count)" }
        return "groups=$(@($sc.groups).Count), startup=$($sc.startupEnv)"
    }

    Invoke-LiveCase "01.03" "action='whoami' on mcp-1 (dryRun=True) and mcp-2 (dryRun=True)" {
        $s1 = Assert-ToolOk ($session.CallTool("get_context", @{ action = "whoami"; env = "mcp-1" }, 60)) "whoami mcp-1"
        $s2 = Assert-ToolOk ($session.CallTool("get_context", @{ action = "whoami"; env = "mcp-2" }, 60)) "whoami mcp-2"
        if (-not $s1.dryRun -or -not $s2.dryRun) { throw "Expected dryRun=true on mcp-1 and mcp-2" }
        return "mcp-1=$($s1.orgFriendlyName), mcp-2=$($s2.orgFriendlyName)"
    }

    Invoke-LiveCase "01.04" "action='parse_url' with main.aspx Dynamics 365 record URL" {
        $guid = "11111111-2222-3333-4444-555555555555"
        $sc = Assert-ToolOk ($session.CallTool("get_context", @{
            action = "parse_url"
            input  = "https://devkit-mcp.crm5.dynamics.com/main.aspx?pagetype=entityrecord&etn=account&id=$guid"
        }, 30)) "parse main.aspx"
        if ($sc.entityName -ne "account" -or $sc.recordId -ne $guid) { throw "Unexpected parse result" }
        return "entity=$($sc.entityName), id=$($sc.recordId)"
    }

    Invoke-LiveCase "01.05" "action='parse_url' with Web API URL and raw GUID" {
        $guid = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"
        $s1 = Assert-ToolOk ($session.CallTool("get_context", @{
            action = "parse_url"
            input  = "https://devkit-mcp.crm5.dynamics.com/api/data/v9.2/accounts($guid)"
        }, 30)) "parse webapi"
        $s2 = Assert-ToolOk ($session.CallTool("get_context", @{ action = "parse_url"; input = $guid }, 30)) "parse guid"
        return "webapi=$($s1.entityName)/$($s1.recordId), rawGuid=$($s2.recordId)"
    }

    Invoke-LiveCase "01.06" "Negative: invalid action & missing parse_url input" {
        $null = Assert-ToolErr ($session.CallTool("get_context", @{ action = "bogus" }, 30)) "invalid action"
        $null = Assert-ToolErr ($session.CallTool("get_context", @{ action = "parse_url" }, 30)) "missing input"
        return "Both negative cases rejected cleanly"
    }
}
finally { $session.Stop() }
Complete-LiveSuite $WorkDir
