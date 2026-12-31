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

    Invoke-LiveCase "05.04" "export (csv + import_json) & round-trip GUID preservation via manage_data bulk upsert" {
        $stamp = (Get-Date).ToString("HHmmss")
        $acc = Assert-ToolOk ($session.CallTool("manage_data", @{
            resource = "record"; action = "create"; entity_name = "account"; env = "mcp-0"
            payload  = @{ fields_json = "{`"name`":`"Export RoundTrip $stamp`",`"telephone1`":`"555-0199`"}" }
        }, 60)) "create acc"
        $accId = if ($acc.id) { $acc.id } else { $acc.recordId }
        $csvPath = $null
        $impPath = $null
        try {
            $fetch = "<fetch><entity name='account'><attribute name='accountid'/><attribute name='name'/><attribute name='telephone1'/><filter><condition attribute='accountid' operator='eq' value='$accId'/></filter></entity></fetch>"
            $csvRes = Assert-ToolOk ($session.CallTool("query_data", @{ mode = "fetchxml"; query = $fetch; export_format = "csv"; include_id = $true; env = "mcp-0" }, 60)) "export csv"
            $csvPath = $csvRes.exportPath
            if (-not $csvPath -or -not (Test-Path $csvPath)) { throw "CSV export file missing" }

            $impRes = Assert-ToolOk ($session.CallTool("query_data", @{ mode = "fetchxml"; query = $fetch; export_format = "import_json"; include_id = $true; env = "mcp-0" }, 60)) "export import_json"
            $impPath = $impRes.exportPath
            if (-not $impPath -or -not (Test-Path $impPath)) { throw "import_json export file missing" }

            # Delete original account, then round-trip import from exported file and verify exact GUID preserved!
            $null = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "record"; action = "delete"; entity_name = "account"; record_id = $accId; env = "mcp-0" }, 60)) "del orig"
            $upRes = Assert-ToolOk ($session.CallTool("manage_data", @{
                resource = "bulk"; action = "upsert"; entity_name = "account"; env = "mcp-0"
                payload  = @{ records_json = $impPath }
            }, 90)) "bulk upsert from export"
            if ($upRes.succeeded -lt 1) { throw "Expected >=1 succeeded on round-trip upsert" }

            $readBack = Assert-ToolOk ($session.CallTool("manage_data", @{
                resource = "record"; action = "read"; entity_name = "account"; record_id = $accId; env = "mcp-0"
                payload  = @{ columns = "name,telephone1" }
            }, 60)) "read back preserved guid"
        } finally {
            try { $null = $session.CallTool("manage_data", @{ resource = "record"; action = "delete"; entity_name = "account"; record_id = $accId; env = "mcp-0" }, 60) } catch { }
            if ($csvPath -and (Test-Path $csvPath)) { Remove-Item $csvPath -Force -ErrorAction SilentlyContinue }
            if ($impPath -and (Test-Path $impPath)) { Remove-Item $impPath -Force -ErrorAction SilentlyContinue }
        }
        return "CSV + import_json export & round-trip GUID ($accId) preserved OK"
    }

    Invoke-LiveCase "05.05" "Negative: invalid fetchxml & invalid SQL & invalid mode & invalid export_format" {
        $null = Assert-ToolErr ($session.CallTool("query_data", @{ mode = "fetchxml"; query = "<badxml>"; env = "mcp-0" }, 30)) "bad fetchxml"
        $null = Assert-ToolErr ($session.CallTool("query_data", @{ mode = "sql"; query = "DELETE FROM account"; env = "mcp-0" }, 30)) "sql write blocked"
        $null = Assert-ToolErr ($session.CallTool("query_data", @{ mode = "bogus"; query = "x" }, 30)) "bad mode"
        $null = Assert-ToolErr ($session.CallTool("query_data", @{ mode = "fetchxml"; query = "<fetch><entity name='account'/></fetch>"; export_format = "xlsx"; env = "mcp-0" }, 30)) "bad export_format"
        return "All negative query checks rejected cleanly"
    }
}
finally { $session.Stop() }
Complete-LiveSuite $WorkDir
exit 0
