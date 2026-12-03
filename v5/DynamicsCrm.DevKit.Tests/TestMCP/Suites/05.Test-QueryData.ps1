param([string]$WorkDir = (Split-Path $PSScriptRoot -Parent))
$ErrorActionPreference = "Stop"
. (Join-Path $WorkDir "TestHarness.ps1")

Initialize-LiveSuite "05" "query_data (fetchxml, sql, search, search_status)"
$session = [McpStdioSession]::new()
try {
    $session.Start($WorkDir, @("devkit-live-05"))
    $null = $session.Initialize($true)
    Register-LiveSession $session

    Invoke-LiveCase "05.01" "fetchxml: basic query + aggregate count on systemuser (mcp-0)" {
        $r1 = Assert-ToolOk ($session.CallTool("query_data", @{
            mode = "fetchxml"; max_records = 5; env = "mcp-0"
            query = "<fetch><entity name='systemuser'><attribute name='systemuserid' /><attribute name='fullname' /></entity></fetch>"
        }, 60)) "fetch basic"
        $null = Assert-ToolOk ($session.CallTool("query_data", @{
            mode = "fetchxml"; env = "mcp-0"
            query = "<fetch aggregate='true'><entity name='systemuser'><attribute name='systemuserid' alias='cnt' aggregate='count' /></entity></fetch>"
        }, 60)) "fetch agg"
        return "basicRows=$(@($r1.records).Count), agg OK"
    }

    Invoke-LiveCase "05.02" "sql: SELECT TOP + GROUP BY on role (mcp-0)" {
        $null = Assert-ToolOk ($session.CallTool("query_data", @{
            mode = "sql"; env = "mcp-0"
            query = "SELECT TOP 5 roleid, name FROM role ORDER BY name ASC"
        }, 60)) "sql top"
        $null = Assert-ToolOk ($session.CallTool("query_data", @{
            mode = "sql"; env = "mcp-0"
            query = "SELECT ismanaged, COUNT(*) AS cnt FROM role GROUP BY ismanaged"
        }, 60)) "sql group"
        return "top & group by SQL OK"
    }

    Invoke-LiveCase "05.03" "search_status & search on mcp-0 and mcp-1" {
        $s0 = Assert-ToolOk ($session.CallTool("query_data", @{ mode = "search_status"; env = "mcp-0" }, 60)) "search_status mcp-0"
        $s1 = Assert-ToolOk ($session.CallTool("query_data", @{ mode = "search_status"; env = "mcp-1" }, 60)) "search_status mcp-1"
        $searchNote = "search disabled on both"
        foreach ($pair in @(@{ env = "mcp-0"; st = $s0 }, @{ env = "mcp-1"; st = $s1 })) {
            if ($pair.st.searchEnabled -eq $true -or $pair.st.isEnabled -eq $true) {
                $null = Assert-ToolOk ($session.CallTool("query_data", @{ mode = "search"; query = "account"; max_records = 5; env = $pair.env }, 60)) "search $($pair.env)"
                $searchNote = "live search executed on $($pair.env)"
                break
            }
        }
        return "search_status OK ($searchNote)"
    }

    Invoke-LiveCase "05.04" "Negative: invalid fetchxml & invalid SQL & invalid mode" {
        $null = Assert-ToolErr ($session.CallTool("query_data", @{ mode = "fetchxml"; query = "<badxml>"; env = "mcp-0" }, 30)) "bad fetchxml"
        $null = Assert-ToolErr ($session.CallTool("query_data", @{ mode = "sql"; query = "DELETE FROM account"; env = "mcp-0" }, 30)) "sql write blocked"
        $null = Assert-ToolErr ($session.CallTool("query_data", @{ mode = "bogus"; query = "x" }, 30)) "bad mode"
        return "All negative query checks rejected cleanly"
    }
}
finally { $session.Stop() }
Complete-LiveSuite $WorkDir
exit 0
