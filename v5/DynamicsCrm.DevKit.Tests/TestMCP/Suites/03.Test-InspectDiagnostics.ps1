param([string]$WorkDir = (Split-Path $PSScriptRoot -Parent))
$ErrorActionPreference = "Stop"
. (Join-Path $WorkDir "TestHarness.ps1")

Initialize-LiveSuite "03" "inspect_diagnostics (audit, plugin_traces, system_jobs, record_access, poa_report, health_check)"
$session = [McpStdioSession]::new()
try {
    $session.Start($WorkDir, @("devkit-live-03"))
    $null = $session.Initialize($true)
    Register-LiveSession $session

    Invoke-LiveCase "03.01" "audit: browse recent events & entity filter (mcp-1)" {
        $null = Assert-ToolOk ($session.CallTool("inspect_diagnostics", @{
            resource = "audit"; minutes_ago = 1440; max_records = 10; env = "mcp-1"
        }, 60)) "audit browse"
        $null = Assert-ToolOk ($session.CallTool("inspect_diagnostics", @{
            resource = "audit"; entity_name = "account"; minutes_ago = 1440; max_records = 5; env = "mcp-1"
        }, 60)) "audit account"
        return "audit browse & entity filter OK"
    }

    Invoke-LiveCase "03.02" "plugin_traces: list recent traces + detail if present (mcp-1)" {
        $sc = Assert-ToolOk ($session.CallTool("inspect_diagnostics", @{
            resource = "plugin_traces"; minutes_ago = 1440; max_records = 10; env = "mcp-1"
        }, 60)) "plugin_traces list"
        $first = @($sc.traces) | Select-Object -First 1
        if ($first -and $first.traceLogId) {
            $null = Assert-ToolOk ($session.CallTool("inspect_diagnostics", @{
                resource = "plugin_traces"; record_id = $first.traceLogId; env = "mcp-1"
            }, 60)) "plugin_traces detail"
            return "plugin_traces list + detail ($($first.traceLogId)) OK"
        }
        return "plugin_traces read OK (0 recent traces)"
    }

    Invoke-LiveCase "03.03" "system_jobs: list all & failed jobs (mcp-0)" {
        $null = Assert-ToolOk ($session.CallTool("inspect_diagnostics", @{
            resource = "system_jobs"; max_records = 10; env = "mcp-0"; options = @{ status = "all" }
        }, 60)) "system_jobs all"
        $null = Assert-ToolOk ($session.CallTool("inspect_diagnostics", @{
            resource = "system_jobs"; max_records = 10; env = "mcp-0"; options = @{ status = "failed" }
        }, 60)) "system_jobs failed"
        return "system_jobs all + failed read OK"
    }

    Invoke-LiveCase "03.04" "record_access: create temp account on mcp-0, inspect access, delete" {
        $who = Assert-ToolOk ($session.CallTool("get_context", @{ action = "whoami"; env = "mcp-0" }, 60)) "whoami"
        $rec = Assert-ToolOk ($session.CallTool("manage_data", @{
            resource = "record"; action = "create"; entity_name = "account"; env = "mcp-0"
            payload  = @{ fields_json = '{"name":"Diag Access Smoke"}' }
        }, 60)) "create acc"
        $accId = if ($rec.id) { $rec.id } else { $rec.recordId }
        try {
            $null = Assert-ToolOk ($session.CallTool("inspect_diagnostics", @{
                resource = "record_access"; entity_name = "account"; record_id = $accId; env = "mcp-0"
                options  = @{ user_id = $who.userId }
            }, 60)) "record_access"
        } finally {
            $null = $session.CallTool("manage_data", @{ resource = "record"; action = "delete"; entity_name = "account"; record_id = $accId; env = "mcp-0" }, 60)
        }
        return "record_access verified on temp account $accId"
    }

    Invoke-LiveCase "03.05" "poa_report: activity POA counts (mcp-0)" {
        $null = Assert-ToolOk ($session.CallTool("inspect_diagnostics", @{
            resource = "poa_report"; env = "mcp-0"
        }, 60)) "poa_report"
        return "poa_report OK"
    }

    Invoke-LiveCase "03.06" "health_check: org audit & severity_filter='warning' (mcp-1)" {
        $sc = Assert-ToolOk ($session.CallTool("inspect_diagnostics", @{
            resource = "health_check"; env = "mcp-1"; options = @{ severity_filter = "warning" }
        }, 90)) "health_check"
        return "status=$($sc.healthStatus), err=$($sc.counts.errors), warn=$($sc.counts.warnings)"
    }

    Invoke-LiveCase "03.07" "Negative: missing resource & invalid resource" {
        $null = Assert-ToolErr ($session.CallTool("inspect_diagnostics", @{}, 30)) "missing resource"
        $null = Assert-ToolErr ($session.CallTool("inspect_diagnostics", @{ resource = "bogus" }, 30)) "bad resource"
        return "Negative validations OK"
    }
}
finally { $session.Stop() }
Complete-LiveSuite $WorkDir
exit 0
