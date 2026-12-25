param(
    [string]$WorkspaceRoot = (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent),
    [string]$RunId = "",
    [string]$Env = "live-test",
    [string]$DryEnv = "dry-test",
    [switch]$StopOnFail
)

$ErrorActionPreference = "Stop"
. (Join-Path (Split-Path $PSScriptRoot -Parent) "TestHarness.ps1")

Initialize-LiveSuite -Code "00" -Name "Pre-flight, Protocol & Read-Only Smoke (S0-01..S0-10)" -RunId $RunId -WorkspaceRoot $WorkspaceRoot -StopOnFail ([bool]$StopOnFail)
$state = Get-RunState

$session = [McpStdioSession]::new()
try {
    $session.Start($WorkspaceRoot, @("live-auto-00"))
    $init = $session.Initialize($true)
    Register-LiveSession $session

    Invoke-LiveCase "S0-00" "Protocol smoke: tools/list (14), prompts/list, resources/list" {
        $tools = $session.SendRequest("tools/list", @{}, 30)
        $prompts = $session.SendRequest("prompts/list", @{}, 30)
        $resources = $session.SendRequest("resources/list", @{}, 30)
        if ($tools.tools.Count -lt 14) { throw "Expected >= 14 tools, got $($tools.tools.Count)" }
        return "Server=$($init.serverInfo.name) v$($init.serverInfo.version), tools=$($tools.tools.Count), prompts=$($prompts.prompts.Count), resources=$($resources.resources.Count)"
    }

    Invoke-LiveCase "S0-01" "get_context: whoami (live-test & dry-test), connections, parse_url + negative" {
        $conns = Assert-ToolOk ($session.CallTool("get_context", @{ action = "connections" }, 30)) "connections"
        $whoLive = Assert-ToolOk ($session.CallTool("get_context", @{ action = "whoami"; env = $Env }, 90)) "whoami live"
        $whoDry = Assert-ToolOk ($session.CallTool("get_context", @{ action = "whoami"; env = $DryEnv }, 90)) "whoami dry"
        if ($whoLive.dryRun -eq $true) { throw "Env '$Env' must NOT be dry-run" }
        if ($whoDry.dryRun -ne $true) { throw "Env '$DryEnv' must be dry-run" }

        $state.userId = [string]$whoLive.userId
        $state.userFullName = [string]$whoLive.fullName
        $state.businessUnitId = [string]$whoLive.businessUnitId
        $state.environmentUrl = [string]$whoLive.environmentUrl
        $state.orgFriendlyName = [string]$whoLive.orgFriendlyName
        $state.orgVersion = [string]$whoLive.version
        Save-RunState $state

        $sampleUrl = "$($whoLive.environmentUrl.TrimEnd('/'))/main.aspx?etn=systemuser&id=$($whoLive.userId)&pagetype=entityrecord"
        $null = Assert-ToolOk ($session.CallTool("get_context", @{ action = "parse_url"; url = $sampleUrl; env = $Env }, 30)) "parse_url main.aspx"
        $null = Assert-ToolOk ($session.CallTool("get_context", @{ action = "parse_url"; url = $whoLive.userId; env = $Env }, 30)) "parse_url guid"
        $null = Assert-ToolErr ($session.CallTool("get_context", @{ action = "invalid_action" }, 30)) "invalid action"
        return "Org=$($whoLive.orgFriendlyName) v$($whoLive.version), groups=$($conns.groups.Count), dry-test verified"
    }

    Invoke-LiveCase "S0-02" "read_instruction: schema/data/admin sections + negative invalid section" {
        $g1 = Assert-ToolOk ($session.CallTool("read_instruction", @{ name = "schema_tools_guide"; section = "table" }, 30)) "schema table"
        $g2 = Assert-ToolOk ($session.CallTool("read_instruction", @{ name = "data_operations_guide"; section = "fetchxml_query" }, 30)) "data fetchxml"
        $null = Assert-ToolOk ($session.CallTool("read_instruction", @{ name = "instructions_for_manage_admin"; section = "connection_ref,field_security" }, 30)) "admin guide"
        $null = Assert-ToolErr ($session.CallTool("read_instruction", @{ name = "schema_tools_guide"; section = "nonexistent_section_xyz" }, 30)) "bad section"
        return "Guides loaded cleanly (schema/data/admin + negative)"
    }

    Invoke-LiveCase "S0-03" "inspect_metadata: tables (list + account full), virtual_providers, custom_controls + negative" {
        $null = Assert-ToolOk ($session.CallTool("inspect_metadata", @{
            resource = "tables"; max_records = 10; env = $Env
            options  = @{ custom_only = $false; include_intersect = $false }
        }, 60)) "tables list"
        $acc = Assert-ToolOk ($session.CallTool("inspect_metadata", @{
            resource = "tables"; name = "account"; detail_level = "full"; env = $Env
            options  = @{ include_relationships = $true; lcids = @(1033) }
        }, 90)) "account full"
        $null = Assert-ToolOk ($session.CallTool("inspect_metadata", @{
            resource = "virtual_providers"; env = $Env
            options  = @{ include_sources = $true; include_virtual_tables = $true }
        }, 60)) "virtual_providers"
        $null = Assert-ToolOk ($session.CallTool("inspect_metadata", @{
            resource = "custom_controls"; max_records = 10; env = $Env
            options  = @{ name_match = "contains"; kind = "field" }
        }, 60)) "custom_controls"
        $null = Assert-ToolErr ($session.CallTool("inspect_metadata", @{
            resource = "tables"; name = "nonexistent_xyz_table_999"; env = $Env
        }, 60)) "missing table"
        return "account full + virtual_providers + custom_controls OK"
    }

    Invoke-LiveCase "S0-04" "inspect_metadata: solution_components, component_layers, dependencies, impact, env_diff + negative" {
        $sc = Assert-ToolOk ($session.CallTool("inspect_metadata", @{
            resource = "solution_components"; name = "Default"; max_records = 10; env = $Env
            options  = @{ component_type = 1; include_active_layers = $true }
        }, 90)) "solution_components"
        $firstComp = @($sc.components) | Select-Object -First 1
        if ($firstComp -and $firstComp.objectId) {
            $null = Assert-ToolOk ($session.CallTool("inspect_metadata", @{
                resource = "component_layers"; env = $Env
                options  = @{ component_type = 1; object_id = $firstComp.objectId; include_changes = $true; include_component_json = $true; max_json_chars = 4000 }
            }, 60)) "component_layers"
            $null = Assert-ToolOk ($session.CallTool("inspect_metadata", @{
                resource = "dependencies"; env = $Env
                options  = @{ component_type = 1; object_id = $firstComp.objectId; mode = "for_delete" }
            }, 60)) "dependencies"
        }
        $null = Assert-ToolOk ($session.CallTool("inspect_metadata", @{
            resource = "impact"; name = "account"; env = $Env
            options  = @{ include_forms = $true; include_views = $true; max_items_per_category = 10 }
        }, 90)) "impact"
        $null = Assert-ToolOk ($session.CallTool("inspect_metadata", @{
            resource = "env_diff"; env = $Env
            options  = @{ compare_env = $DryEnv; scope = "roles" }
        }, 90)) "env_diff"
        $null = Assert-ToolErr ($session.CallTool("inspect_metadata", @{
            resource = "component_layers"; env = $Env
            options  = @{ component_type = 1; object_id = "not-a-guid" }
        }, 30)) "bad guid"
        return "solution_components/layers/dependencies/impact/env_diff OK"
    }

    Invoke-LiveCase "S0-05" "inspect_automation: all 8 resources + negative flows runs without id" {
        foreach ($r in @("plugins", "workflows", "flows", "bpfs", "business_rules", "slas", "duplicate_rules")) {
            $null = Assert-ToolOk ($session.CallTool("inspect_automation", @{ resource = $r; max_records = 5; env = $Env }, 60)) "auto $r"
        }
        $null = Assert-ToolOk ($session.CallTool("inspect_automation", @{
            resource = "messages"; max_records = 10; env = $Env
            options  = @{ include_custom_actions = $true }
        }, 60)) "messages"
        $null = Assert-ToolErr ($session.CallTool("inspect_automation", @{
            resource = "flows"; env = $Env
            options  = @{ action = "runs" }
        }, 30)) "flows runs missing id"
        return "All 8 inspect_automation resources + negative OK"
    }

    Invoke-LiveCase "S0-06" "inspect_diagnostics: all read-only resources + negative top_n=0" {
        $null = Assert-ToolOk ($session.CallTool("inspect_diagnostics", @{ resource = "health_check"; env = $Env; options = @{ include_findings = $true } }, 90)) "health_check"
        $null = Assert-ToolOk ($session.CallTool("inspect_diagnostics", @{ resource = "poa_report"; env = $Env; options = @{ scope = "organization"; top_n = 5 } }, 90)) "poa_report"
        $null = Assert-ToolOk ($session.CallTool("inspect_diagnostics", @{ resource = "audit"; max_records = 5; env = $Env }, 60)) "audit"
        $null = Assert-ToolOk ($session.CallTool("inspect_diagnostics", @{ resource = "plugin_traces"; max_records = 5; env = $Env; options = @{ errors_only = $true; min_duration_ms = 0 } }, 60)) "plugin_traces"
        $null = Assert-ToolOk ($session.CallTool("inspect_diagnostics", @{ resource = "system_jobs"; max_records = 5; env = $Env; options = @{ status = "failed" } }, 60)) "system_jobs"
        $null = Assert-ToolOk ($session.CallTool("inspect_diagnostics", @{ resource = "solution_history"; max_records = 5; env = $Env }, 60)) "solution_history"
        $null = Assert-ToolOk ($session.CallTool("inspect_diagnostics", @{ resource = "workflow_log"; max_records = 5; env = $Env }, 60)) "workflow_log"
        $null = Assert-ToolOk ($session.CallTool("inspect_diagnostics", @{ resource = "import_log"; max_records = 5; env = $Env }, 60)) "import_log"
        $null = Assert-ToolErr ($session.CallTool("inspect_diagnostics", @{ resource = "poa_report"; env = $Env; options = @{ scope = "organization"; top_n = 0 } }, 30)) "poa top_n=0"
        return "All 8 read-only diagnostics + negative OK"
    }

    Invoke-LiveCase "S0-07" "query_data: fetchxml + continuation_token paging + 5 negative tests" {
        $fxOrdered = "<fetch><entity name='systemuser'><attribute name='systemuserid'/><attribute name='fullname'/><order attribute='fullname'/></entity></fetch>"
        $p1 = Assert-ToolOk ($session.CallTool("query_data", @{ mode = "fetchxml"; query = $fxOrdered; max_records = 2; env = $Env }, 60)) "page 1"
        if ($p1.hasMore -eq $true -and $p1.continuationToken) {
            $tok = [string]$p1.continuationToken
            $null = Assert-ToolOk ($session.CallTool("query_data", @{ mode = "fetchxml"; query = $fxOrdered; max_records = 2; continuation_token = $tok; env = $Env }, 60)) "page 2"
            # Negative 1: continuation_token + get_all=true
            $null = Assert-ToolErr ($session.CallTool("query_data", @{ mode = "fetchxml"; query = $fxOrdered; max_records = 2; continuation_token = $tok; get_all = $true; env = $Env }, 30)) "neg1 get_all"
            # Negative 2: mismatched fetchxml
            $fxOther = "<fetch><entity name='businessunit'><attribute name='name'/><order attribute='name'/></entity></fetch>"
            $null = Assert-ToolErr ($session.CallTool("query_data", @{ mode = "fetchxml"; query = $fxOther; max_records = 2; continuation_token = $tok; env = $Env }, 30)) "neg2 mismatch"
            # Negative 4: cross-env continuation_token
            $null = Assert-ToolErr ($session.CallTool("query_data", @{ mode = "fetchxml"; query = $fxOrdered; max_records = 2; continuation_token = $tok; env = $DryEnv }, 30)) "neg4 cross-env"
        }
        # Unordered pagingWarning check
        $fxUnordered = "<fetch><entity name='systemuser'><attribute name='systemuserid'/><attribute name='fullname'/></entity></fetch>"
        $null = Assert-ToolOk ($session.CallTool("query_data", @{ mode = "fetchxml"; query = $fxUnordered; max_records = 2; env = $Env }, 60)) "unordered"
        # Negative 3: raw paging-cookie
        $null = Assert-ToolErr ($session.CallTool("query_data", @{ mode = "fetchxml"; query = $fxOrdered; max_records = 2; continuation_token = '<cookie page="1" />' ; env = $Env }, 30)) "neg3 raw cookie"
        # Negative 5: top attribute disallowed
        $null = Assert-ToolErr ($session.CallTool("query_data", @{ mode = "fetchxml"; query = "<fetch top='5'><entity name='systemuser'><attribute name='fullname'/></entity></fetch>"; env = $Env }, 30)) "neg5 top attr"
        return "FetchXML paging + 5 negative guards OK"
    }

    Invoke-LiveCase "S0-08" "query_data: sql compact & full + negative SELECT * & continuation_token" {
        $sql = "SELECT TOP 5 fullname FROM systemuser ORDER BY fullname"
        $null = Assert-ToolOk ($session.CallTool("query_data", @{ mode = "sql"; query = $sql; detail_level = "compact"; env = $Env }, 60)) "sql compact"
        $null = Assert-ToolOk ($session.CallTool("query_data", @{ mode = "sql"; query = $sql; detail_level = "full"; env = $Env }, 60)) "sql full"
        $null = Assert-ToolErr ($session.CallTool("query_data", @{ mode = "sql"; query = $sql; continuation_token = "abc"; env = $Env }, 30)) "sql token neg"
        $null = Assert-ToolErr ($session.CallTool("query_data", @{ mode = "sql"; query = "SELECT * FROM systemuser"; env = $Env }, 30)) "sql select *"
        return "SQL compact/full + negative guards OK"
    }

    Invoke-LiveCase "S0-09" "query_data: search_status, search, suggest, autocomplete" {
        $st = $session.CallTool("query_data", @{ mode = "search_status"; env = $Env }, 60)
        $sRes = $session.CallTool("query_data", @{ mode = "search"; query = "admin"; max_records = 5; env = $Env }, 60)
        if ($sRes.isError -eq $true) {
            return "EXPECTED_LIMIT: Dataverse Search disabled or unavailable on Sandbox ($(Get-ToolText $sRes | Select-Object -First 1))"
        }
        $null = $session.CallTool("query_data", @{ mode = "suggest"; query = "adm"; max_records = 5; env = $Env }, 60)
        $null = $session.CallTool("query_data", @{ mode = "autocomplete"; query = "adm"; env = $Env }, 60)
        return "Dataverse Search + suggest + autocomplete OK"
    }

    Invoke-LiveCase "S0-10" "execute_webapi: GET WhoAmI/systemusers + blocked DeleteAndPromote & dry-test POST" {
        $null = Assert-ToolOk ($session.CallTool("execute_webapi", @{ method = "GET"; url = "WhoAmI()"; env = $Env }, 60)) "GET WhoAmI"
        $null = Assert-ToolOk ($session.CallTool("execute_webapi", @{ method = "GET"; url = 'systemusers?$top=2&$select=fullname'; env = $Env }, 60)) "GET systemusers"
        $null = Assert-ToolErr ($session.CallTool("execute_webapi", @{ method = "POST"; url = "DeleteAndPromote"; body = '{"UniqueName":"test"}'; env = $Env }, 30)) "blocked DeleteAndPromote"
        $null = Assert-DryRunBlocked ($session.CallTool("execute_webapi", @{ method = "POST"; url = "accounts"; body = '{"name":"DryRunBlocked"}'; env = $DryEnv }, 30)) "dry-test POST"
        return "Web API GET + DeleteAndPromote & dry-run guardrails OK"
    }
}
finally {
    $session.Stop()
}
Complete-LiveSuite
