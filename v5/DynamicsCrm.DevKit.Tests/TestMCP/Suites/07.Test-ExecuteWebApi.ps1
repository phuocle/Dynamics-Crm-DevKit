param([string]$WorkDir = (Split-Path $PSScriptRoot -Parent))
$ErrorActionPreference = "Stop"
. (Join-Path $WorkDir "TestHarness.ps1")

Initialize-LiveSuite "07" "execute_webapi (GET, POST/PATCH/DELETE live, redirect guards, dry-run block)"
$session = [McpStdioSession]::new()
try {
    $session.Start($WorkDir, @("devkit-live-07"))
    $null = $session.Initialize($true)
    Register-LiveSession $session

    Invoke-LiveCase "07.01" "GET organizations & systemusers top 2 (mcp-0)" {
        $null = Assert-ToolOk ($session.CallTool("execute_webapi", @{ method = "GET"; url = "organizations?`$select=name&`$top=1"; env = "mcp-0" }, 60)) "organizations"
        $null = Assert-ToolOk ($session.CallTool("execute_webapi", @{ method = "GET"; url = "systemusers?`$select=fullname&`$top=2"; env = "mcp-0" }, 60)) "systemusers"
        return "GET organizations + systemusers OK"
    }

    Invoke-LiveCase "07.02" "POST -> PATCH -> DELETE live account on mcp-0" {
        $cr = Assert-ToolOk ($session.CallTool("execute_webapi", @{
            method = "POST"; url = "accounts"; body = '{"name":"WebApi Smoke Test"}'; env = "mcp-0"
        }, 60)) "POST account"
        $q = Assert-ToolOk ($session.CallTool("query_data", @{
            mode = "fetchxml"; max_records = 1; env = "mcp-0"
            query = "<fetch><entity name='account'><attribute name='accountid' /><filter><condition attribute='name' operator='eq' value='WebApi Smoke Test' /></filter></entity></fetch>"
        }, 60)) "find created"
        $id = $q.records[0].accountid
        if (-not $id) { throw "Could not find POSTed account" }
        try {
            $null = Assert-ToolOk ($session.CallTool("execute_webapi", @{
                method = "PATCH"; url = "accounts($id)"; body = '{"telephone1":"555-0199"}'; env = "mcp-0"
            }, 60)) "PATCH account"
        } finally {
            $null = Assert-ToolOk ($session.CallTool("execute_webapi", @{
                method = "DELETE"; url = "accounts($id)"; env = "mcp-0"
            }, 60)) "DELETE account"
        }
        return "POST/PATCH/DELETE account $id OK"
    }

    Invoke-LiveCase "07.03" "Redirect guard: EntityDefinitions blocked with inspect_metadata hint" {
        $null = Assert-ToolErr ($session.CallTool("execute_webapi", @{ method = "GET"; url = "EntityDefinitions"; env = "mcp-0" }, 30)) "EntityDefinitions guard" "inspect_metadata"
        return "EntityDefinitions redirect guard OK"
    }

    Invoke-LiveCase "07.04" "Dry-Run Guard: POST on mcp-1 (dryRun=True) blocked" {
        $res = $session.CallTool("execute_webapi", @{ method = "POST"; url = "accounts"; body = '{"name":"Blocked"}'; env = "mcp-1" }, 30)
        $txt = ($res.content | ForEach-Object { $_.text }) -join " "
        $blocked = ($res.isError -eq $true) -or ($txt -like "*[DryRun]*") -or ($res.structuredContent.dryRun -eq $true)
        if (-not $blocked) { throw "Expected dry-run guard on mcp-1" }
        return "Blocked cleanly on mcp-1 ([DryRun])"
    }
}
finally { $session.Stop() }
Complete-LiveSuite $WorkDir
