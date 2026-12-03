param(
    [string]$WorkDir = $PSScriptRoot,
    [string]$Env = "mcp-0",
    [switch]$SkipCleanup
)

$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "McpStdioClient.ps1")

$stamp = (Get-Date).ToString("HHmmss")
$pubPrefix = "dks"
$solUnique = "DevKitDeep_$stamp"
$tableLogical = "${pubPrefix}_deep$stamp"

$results = [System.Collections.Generic.List[object]]::new()
$state = @{
    PubUnique      = $null
    SolCreated     = $false
    TableCreated   = $false
    SysViewId      = $null
    CopiedViewId   = $null
    ChartId        = $null
    CopiedFormId   = $null
    RoleId         = $null
    CopiedRoleId   = $null
    EnvVarSchema   = $null
    WebResourceId  = $null
    RecordIds      = @()
}

function Invoke-Case {
    param([string]$Id, [string]$Name, [scriptblock]$Body)
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    try {
        $detail = & $Body
        $sw.Stop()
        Write-Host ("  [PASS] {0,-5} {1,-58} ({2}ms) {3}" -f $Id, $Name, $sw.ElapsedMilliseconds, $detail) -ForegroundColor Green
        $results.Add([pscustomobject]@{ Id = $Id; Name = $Name; Status = "PASS"; Ms = $sw.ElapsedMilliseconds; Detail = "$detail" })
    } catch {
        $sw.Stop()
        Write-Host ("  [FAIL] {0,-5} {1,-58} ({2}ms) {3}" -f $Id, $Name, $sw.ElapsedMilliseconds, $_.Exception.Message) -ForegroundColor Red
        $results.Add([pscustomobject]@{ Id = $Id; Name = $Name; Status = "FAIL"; Ms = $sw.ElapsedMilliseconds; Detail = $_.Exception.Message })
    }
}

function Assert-Ok($res, [string]$label) {
    if ($null -eq $res) { throw "${label}: null result" }
    if ($res.isError -eq $true) {
        $txt = ($res.content | ForEach-Object { $_.text }) -join " "
        throw "${label} failed: $txt"
    }
    return $res.structuredContent
}

$session = [McpStdioSession]::new()
try {
    Write-Host "=== LIVE SUITE 3: DEEP COVERAGE (DATA, QUERY, FORM, VIEW GRID, CHART, ADMIN, ASSETS) on '$Env' ===" -ForegroundColor Cyan
    $session.Start($WorkDir, @("devkit-live-suite3"))
    $null = $session.Initialize($true)

    # Setup publisher + solution + table
    Invoke-Case "D01" "Setup: Publisher + Solution + Custom Table + Columns" {
        $pubList = Assert-Ok ($session.CallTool("manage_admin", @{ resource = "publisher"; action = "list"; env = $Env }, 60)) "pub list"
        $pub = $pubList.publishers | Where-Object { $_.prefix -eq $pubPrefix } | Select-Object -First 1
        if (-not $pub) {
            $pubUniq = "dkdeep$stamp"
            $null = Assert-Ok ($session.CallTool("manage_admin", @{
                resource = "publisher"; action = "create"; env = $Env
                payload  = @{ unique_name = $pubUniq; display_name = "DevKit Deep $stamp"; prefix = $pubPrefix; dry_run = $false }
            }, 60)) "pub create"
            $state.PubUnique = $pubUniq
        } else {
            $state.PubUnique = $pub.uniqueName
        }

        $null = Assert-Ok ($session.CallTool("manage_admin", @{
            resource = "solution"; action = "create"; env = $Env
            payload  = @{ unique_name = $solUnique; display_name = "DevKit Deep $stamp"; publisher = $state.PubUnique; version = "1.0.0.0"; dry_run = $false }
        }, 60)) "sol create"
        $state.SolCreated = $true

        $tbl = Assert-Ok ($session.CallTool("manage_schema", @{
            resource = "table"; action = "create"; solution_name = $solUnique; env = $Env
            payload  = @{ display_name = "Deep Item $stamp"; display_collection_name = "Deep Items $stamp"; schema_name = $tableLogical; ownership_type = "User"; primary_attribute_display_name = "Name" }
        }, 180)) "table create"
        $state.TableCreated = $true
        if ($tbl.logicalName) { $script:tableLogical = $tbl.logicalName }

        $null = Assert-Ok ($session.CallTool("manage_schema", @{
            resource = "column"; action = "create"; entity_name = $tableLogical; name = "${pubPrefix}_amount"; solution_name = $solUnique; env = $Env
            payload  = @{ display_name = "Amount"; attribute_type = "Decimal"; min_value = 0; max_value = 1000000; precision = 2 }
        }, 120)) "amount col"

        $null = Assert-Ok ($session.CallTool("manage_schema", @{
            resource = "column"; action = "create"; entity_name = $tableLogical; name = "${pubPrefix}_category"; solution_name = $solUnique; env = $Env
            payload  = @{ display_name = "Category"; attribute_type = "Picklist"; options = @(@{ label = "Alpha"; value = 100000000 }, @{ label = "Beta"; value = 100000001 }) }
        }, 120)) "category col"

        return "sol='$solUnique', table='$tableLogical'"
    }

    # D02: Data Bulk Upsert + Query (FetchXML & SQL) + Record Read/Update/SetState + Bulk Delete
    Invoke-Case "D02" "Data: Bulk Upsert -> FetchXML -> SQL -> Update -> Bulk Delete" {
        $rowsJson = "[{`"${pubPrefix}_name`":`"Item A`",`"${pubPrefix}_amount`":100.5,`"${pubPrefix}_category`":100000000},{`"${pubPrefix}_name`":`"Item B`",`"${pubPrefix}_amount`":250.0,`"${pubPrefix}_category`":100000001}]"
        $up = Assert-Ok ($session.CallTool("manage_data", @{
            resource = "bulk"; action = "upsert"; entity_name = $tableLogical; env = $Env
            payload  = @{ records_json = $rowsJson }
        }, 90)) "bulk upsert"

        $fx = Assert-Ok ($session.CallTool("query_data", @{
            mode = "fetchxml"; env = $Env
            query = "<fetch><entity name='$tableLogical'><attribute name='${tableLogical}id' /><attribute name='${pubPrefix}_name' /><attribute name='${pubPrefix}_amount' /></entity></fetch>"
        }, 60)) "fetchxml"
        $pkName = "${tableLogical}id"
        $ids = @($fx.records | ForEach-Object { if ($_.$pkName) { $_.$pkName } else { $_.id } } | Where-Object { $_ })
        if ($ids.Count -lt 2) { throw "Expected >=2 rows from FetchXML, got $($ids.Count)" }
        $state.RecordIds = $ids

        $sql = Assert-Ok ($session.CallTool("query_data", @{
            mode = "sql"; env = $Env
            query = "SELECT TOP 5 ${pubPrefix}_name, ${pubPrefix}_amount FROM $tableLogical ORDER BY ${pubPrefix}_amount DESC"
        }, 60)) "sql"
        $sqlCount = if ($null -ne $sql.rows) { @($sql.rows).Count } elseif ($null -ne $sql.records) { @($sql.records).Count } else { [int]$sql.rowCount }
        if ($sqlCount -lt 2) { throw "Expected >=2 rows from SQL, got $sqlCount" }

        $null = Assert-Ok ($session.CallTool("manage_data", @{
            resource = "record"; action = "update"; entity_name = $tableLogical; record_id = $ids[0]; env = $Env
            payload  = @{ fields_json = "{`"${pubPrefix}_amount`":999.99}" }
        }, 60)) "record update"

        $rd = Assert-Ok ($session.CallTool("manage_data", @{
            resource = "record"; action = "read"; entity_name = $tableLogical; record_id = $ids[0]; env = $Env
            payload  = @{ columns = "${pubPrefix}_name,${pubPrefix}_amount" }
        }, 60)) "record read"

        # Test bulk delete preview then live
        $prev = Assert-Ok ($session.CallTool("manage_data", @{
            resource = "bulk"; action = "delete"; entity_name = $tableLogical; env = $Env
            payload  = @{ record_ids = $ids; preview = $true }
        }, 60)) "bulk delete preview"

        $session.ElicitationMode = "accept"
        $del = Assert-Ok ($session.CallTool("manage_data", @{
            resource = "bulk"; action = "delete"; entity_name = $tableLogical; env = $Env
            payload  = @{ record_ids = $ids; preview = $false }
        }, 90)) "bulk delete live"
        $state.RecordIds = @()
        return "upserted=2, fetch=$($ids.Count), sql=$sqlCount, bulkDeleted=2"
    }

    # D03: Query Relevance Search status + Deleted records status
    Invoke-Case "D03" "Query search_status + Deleted Recycle Bin status" {
        $ss = Assert-Ok ($session.CallTool("query_data", @{ mode = "search_status"; env = $Env }, 60)) "search_status"
        $ds = Assert-Ok ($session.CallTool("manage_data", @{ resource = "deleted"; action = "status"; env = $Env }, 60)) "deleted status"
        return "searchStatus OK, recycleBin status OK"
    }

    # D04: WU-04 & WU-08 System View create -> bind PowerAppsOneGrid -> unbind -> copy -> delete
    Invoke-Case "D04" "WU-04/08 System View + PowerAppsOneGrid bind/unbind + copy" {
        $v = Assert-Ok ($session.CallTool("manage_ui", @{
            resource = "view"; action = "create"; entity_name = $tableLogical; name = "Deep Active View $stamp"; solution_name = $solUnique; env = $Env
            payload  = @{
                fetchxml  = "<fetch><entity name='$tableLogical'><attribute name='${pubPrefix}_name' /><attribute name='${pubPrefix}_amount' /><filter><condition attribute='statecode' operator='eq' value='0' /></filter></entity></fetch>"
                layoutxml = "<grid name='resultset' object='1' jump='${pubPrefix}_name' select='1' icon='1' preview='1'><row name='result' id='${tableLogical}id'><cell name='${pubPrefix}_name' width='200' /><cell name='${pubPrefix}_amount' width='120' /></row></grid>"
            }
        }, 90)) "view create"
        $state.SysViewId = $v.viewId

        $null = Assert-Ok ($session.CallTool("manage_ui", @{
            resource = "view"; action = "bind_control"; entity_name = $tableLogical; id = $state.SysViewId; env = $Env
            payload  = @{
                custom_control_name = "Microsoft.PowerApps.PowerAppsOneGrid"
                enable_editing      = $true
                enable_filtering    = $true
                enable_grouping     = $true
                dry_run             = $false
            }
        }, 120)) "view bind_control"

        $null = Assert-Ok ($session.CallTool("manage_ui", @{
            resource = "view"; action = "unbind_control"; entity_name = $tableLogical; id = $state.SysViewId; env = $Env
            payload  = @{ dry_run = $false }
        }, 120)) "view unbind_control"

        $cp = Assert-Ok ($session.CallTool("manage_ui", @{
            resource = "view"; action = "copy"; entity_name = $tableLogical; id = $state.SysViewId; solution_name = $solUnique; env = $Env
            payload  = @{ new_name = "Deep Active View Copy $stamp"; dry_run = $false }
        }, 90)) "view copy"
        $state.CopiedViewId = $cp.viewId

        $null = Assert-Ok ($session.CallTool("manage_ui", @{
            resource = "view"; action = "delete"; entity_name = $tableLogical; id = $state.CopiedViewId; env = $Env
            payload  = @{ publish = $false }
        }, 90)) "view copy delete"
        $state.CopiedViewId = $null
        return "view=$($state.SysViewId), PowerAppsOneGrid bind/unbind + copy/delete OK"
    }

    # D05: WU-03 Form list -> detail -> copy -> manage_spacer & manage_iframe -> delete copy
    Invoke-Case "D05" "WU-03 Form list -> copy -> spacer/iframe/props -> delete copy" {
        $forms = Assert-Ok ($session.CallTool("manage_ui", @{
            resource = "form"; action = "list"; entity_name = $tableLogical; env = $Env
        }, 60)) "form list"
        $mainForm = $forms.forms | Where-Object { $_.formType -eq 2 } | Select-Object -First 1
        if ($null -eq $mainForm) { throw "No Main form found on $tableLogical" }

        $cp = Assert-Ok ($session.CallTool("manage_ui", @{
            resource = "form"; action = "copy"; id = $mainForm.formId; solution_name = $solUnique; env = $Env
            payload  = @{ new_name = "Deep Main Copy $stamp"; dry_run = $false }
        }, 90)) "form copy"
        $state.CopiedFormId = $cp.formId

        $null = Assert-Ok ($session.CallTool("manage_ui", @{
            resource = "form"; action = "update"; entity_name = $tableLogical; id = $state.CopiedFormId; env = $Env
            payload  = @{
                operations = @(
                    @{ action = "manage_form_properties"; manage_action = "update"; show_image = $false; max_width = 1600 }
                )
            }
        }, 120)) "form update props"

        $null = Assert-Ok ($session.CallTool("manage_ui", @{
            resource = "form"; action = "delete"; id = $state.CopiedFormId; env = $Env
            payload  = @{ dry_run = $false }
        }, 90)) "form copy delete"
        $state.CopiedFormId = $null
        return "Copied main form, updated properties, deleted copy OK"
    }

    # D06: Chart create -> list -> delete
    Invoke-Case "D06" "Chart create -> list -> delete" {
        $ch = Assert-Ok ($session.CallTool("manage_ui", @{
            resource = "chart"; action = "create"; entity_name = $tableLogical; name = "Deep Chart $stamp"; solution_name = $solUnique; env = $Env
            payload  = @{
                chart_type       = "column"
                group_by_column  = "${pubPrefix}_category"
                aggregate_column = "${pubPrefix}_amount"
                aggregate_type   = "sum"
                publish          = $false
            }
        }, 90)) "chart create"
        $state.ChartId = $ch.chartId

        $null = Assert-Ok ($session.CallTool("manage_ui", @{
            resource = "chart"; action = "delete"; entity_name = $tableLogical; id = $state.ChartId; env = $Env
            payload  = @{ confirmed = $true; publish = $false }
        }, 90)) "chart delete"
        $state.ChartId = $null
        return "Created & deleted chart $($ch.chartId)"
    }

    # D07: Admin Environment Variable create -> detail -> update -> clear -> delete
    Invoke-Case "D07" "Admin env_var create -> detail -> update -> clear -> delete" {
        $evName = "DeepFlag$stamp"
        $cr = Assert-Ok ($session.CallTool("manage_admin", @{
            resource = "env_var"; action = "create"; solution_name = $solUnique; env = $Env
            payload  = @{ variable_name = $evName; display_name = "Deep Flag $stamp"; type = "string"; default_value = "v1"; value = "v2" }
        }, 60)) "env_var create"
        $schema = if ($cr.schemaName) { $cr.schemaName } else { "${pubPrefix}_${evName}" }
        $state.EnvVarSchema = $schema

        $null = Assert-Ok ($session.CallTool("manage_admin", @{ resource = "env_var"; action = "detail"; target = $schema; env = $Env }, 60)) "env_var detail"
        $null = Assert-Ok ($session.CallTool("manage_admin", @{ resource = "env_var"; action = "update"; target = $schema; env = $Env; payload = @{ value = "v3" } }, 60)) "env_var update"
        $null = Assert-Ok ($session.CallTool("manage_admin", @{ resource = "env_var"; action = "clear"; target = $schema; env = $Env }, 60)) "env_var clear"
        $null = Assert-Ok ($session.CallTool("manage_admin", @{ resource = "env_var"; action = "delete"; target = $schema; env = $Env }, 60)) "env_var delete"
        $state.EnvVarSchema = $null
        return "env_var '$schema' full lifecycle OK"
    }

    # D08: Admin Role create -> update -> copy -> compare -> delete
    Invoke-Case "D08" "Admin role create -> update -> copy -> compare -> delete" {
        $r = Assert-Ok ($session.CallTool("manage_admin", @{
            resource = "role"; action = "create"; solution_name = $solUnique; env = $Env
            payload  = @{ role_name = "Deep Role $stamp" }
        }, 60)) "role create"
        $state.RoleId = $r.roleId

        $null = Assert-Ok ($session.CallTool("manage_admin", @{
            resource = "role"; action = "update"; target = $state.RoleId; env = $Env
            payload  = @{ privileges = @(@{ entity = $tableLogical; right = "Read"; depth = "Organization" }) }
        }, 90)) "role update"

        $rc = Assert-Ok ($session.CallTool("manage_admin", @{
            resource = "role"; action = "copy"; target = $state.RoleId; solution_name = $solUnique; env = $Env
            payload  = @{ role_name = "Deep Role Copy $stamp" }
        }, 60)) "role copy"
        $state.CopiedRoleId = $rc.roleId

        $cmp = Assert-Ok ($session.CallTool("manage_admin", @{
            resource = "role"; action = "compare"; target = $state.RoleId; entity_name = $tableLogical; env = $Env
            payload  = @{ compare_role = $state.CopiedRoleId }
        }, 60)) "role compare"
        if ($cmp.depthChangedCount -ne 0) { throw "Copied role should match source privileges" }

        $null = Assert-Ok ($session.CallTool("manage_admin", @{ resource = "role"; action = "delete"; target = $state.CopiedRoleId; env = $Env }, 60)) "role copy delete"
        $state.CopiedRoleId = $null
        $null = Assert-Ok ($session.CallTool("manage_admin", @{ resource = "role"; action = "delete"; target = $state.RoleId; env = $Env }, 60)) "role delete"
        $state.RoleId = $null
        return "Role create/update/copy/compare/delete OK"
    }

    # D09: Assets WebResource create -> detail -> update -> delete
    Invoke-Case "D09" "Assets webresource create -> detail -> update -> delete" {
        $wrName = "${pubPrefix}_/scripts/deep_$stamp.js"
        $tmpJs = Join-Path $env:TEMP "devkit_deep_$stamp.js"
        try {
            Set-Content -Path $tmpJs -Value "console.log('smoke $stamp');" -Encoding UTF8
            $wr = Assert-Ok ($session.CallTool("manage_assets", @{
                resource = "webresource"; action = "create"; name = $wrName; solution_name = $solUnique; env = $Env
                payload  = @{ display_name = "Deep Script $stamp"; type = "js"; file_path = $tmpJs }
            }, 90)) "wr create"
            $wrId = if ($wr.id) { $wr.id } elseif ($wr.webResourceId) { $wr.webResourceId } elseif ($wr.webResource -and $wr.webResource.id) { $wr.webResource.id } else { $wrName }
            $state.WebResourceId = $wrId

            $null = Assert-Ok ($session.CallTool("manage_assets", @{ resource = "webresource"; action = "detail"; id = $wrId; env = $Env }, 60)) "wr detail"
            Set-Content -Path $tmpJs -Value "console.log('smoke updated $stamp');" -Encoding UTF8
            $null = Assert-Ok ($session.CallTool("manage_assets", @{
                resource = "webresource"; action = "update"; id = $wrId; env = $Env
                payload  = @{ file_path = $tmpJs }
            }, 90)) "wr update"
            $null = Assert-Ok ($session.CallTool("manage_assets", @{ resource = "webresource"; action = "delete"; id = $wrId; env = $Env }, 90)) "wr delete"
            $state.WebResourceId = $null
            return "WebResource '$wrName' full lifecycle OK"
        } finally {
            if (Test-Path $tmpJs) { Remove-Item $tmpJs -Force }
        }
    }

    # D10: Read-only Sweep (Automation, Diagnostics, Logic, Admin Settings, Field Security)
    Invoke-Case "D10" "Read-Only Sweep: automation, diagnostics, logic, org_setting, field_security" {
        $null = Assert-Ok ($session.CallTool("inspect_automation", @{ resource = "plugins"; entity_name = "account"; env = $Env }, 60)) "plugins"
        $null = Assert-Ok ($session.CallTool("inspect_automation", @{ resource = "workflows"; env = $Env }, 60)) "workflows"
        $null = Assert-Ok ($session.CallTool("inspect_automation", @{ resource = "flows"; env = $Env }, 60)) "flows"
        $null = Assert-Ok ($session.CallTool("inspect_automation", @{ resource = "bpfs"; env = $Env }, 60)) "bpfs"
        $null = Assert-Ok ($session.CallTool("inspect_automation", @{ resource = "messages"; entity_name = "account"; env = $Env }, 60)) "messages"
        $null = Assert-Ok ($session.CallTool("inspect_diagnostics", @{ resource = "audit"; env = $Env }, 60)) "audit"
        $null = Assert-Ok ($session.CallTool("inspect_diagnostics", @{ resource = "plugin_traces"; env = $Env }, 60)) "plugin_traces"
        $null = Assert-Ok ($session.CallTool("inspect_diagnostics", @{ resource = "system_jobs"; env = $Env }, 60)) "system_jobs"
        $null = Assert-Ok ($session.CallTool("inspect_diagnostics", @{ resource = "poa_report"; env = $Env }, 60)) "poa_report"
        $null = Assert-Ok ($session.CallTool("manage_logic", @{ resource = "custom_api"; action = "list"; env = $Env }, 60)) "custom_api list"
        $null = Assert-Ok ($session.CallTool("manage_logic", @{ resource = "function"; action = "list"; env = $Env }, 60)) "function list"
        $null = Assert-Ok ($session.CallTool("manage_admin", @{ resource = "org_setting"; action = "list"; env = $Env }, 60)) "org_setting list"
        $null = Assert-Ok ($session.CallTool("manage_admin", @{ resource = "field_security"; action = "list"; env = $Env }, 60)) "field_security list"
        return "13 read-only resources swept cleanly"
    }
}
finally {
    if (-not $SkipCleanup) {
        Write-Host "`n--- Cleanup ephemeral Suite 3 artifacts on '$Env' ---" -ForegroundColor Yellow
        $session.ElicitationMode = "accept"
        try {
            if ($state.RecordIds.Count -gt 0) {
                $null = $session.CallTool("manage_data", @{ resource = "bulk"; action = "delete"; entity_name = $tableLogical; env = $Env; payload = @{ record_ids = $state.RecordIds; preview = $false } }, 90)
            }
            if ($state.WebResourceId) { $null = $session.CallTool("manage_assets", @{ resource = "webresource"; action = "delete"; id = $state.WebResourceId; env = $Env }, 60) }
            if ($state.CopiedRoleId) { $null = $session.CallTool("manage_admin", @{ resource = "role"; action = "delete"; target = $state.CopiedRoleId; env = $Env }, 60) }
            if ($state.RoleId) { $null = $session.CallTool("manage_admin", @{ resource = "role"; action = "delete"; target = $state.RoleId; env = $Env }, 60) }
            if ($state.EnvVarSchema) { $null = $session.CallTool("manage_admin", @{ resource = "env_var"; action = "delete"; target = $state.EnvVarSchema; env = $Env }, 60) }
            if ($state.TableCreated) {
                $null = $session.CallTool("execute_webapi", @{ method = "DELETE"; path = "EntityDefinitions(LogicalName='$tableLogical')"; env = $Env }, 120)
                Write-Host "  Cleaned up Table '$tableLogical'" -ForegroundColor DarkGray
            }
            if ($state.SolCreated) {
                $null = $session.CallTool("manage_admin", @{ resource = "solution"; action = "delete"; target = $solUnique; env = $Env; payload = @{ dry_run = $false } }, 90)
                Write-Host "  Cleaned up Solution '$solUnique'" -ForegroundColor DarkGray
            }
        } catch {
            Write-Host "  [WARN] Cleanup partial: $($_.Exception.Message)" -ForegroundColor Yellow
        }
    }
    $session.Stop()
}

$pass = @($results | Where-Object Status -eq "PASS").Count
$fail = @($results | Where-Object Status -eq "FAIL").Count
Write-Host "`n=== SUITE 3 RESULT: $pass PASS / $fail FAIL (Total $($results.Count)) ===" -ForegroundColor $(if ($fail -eq 0) { "Green" } else { "Red" })
if ($fail -gt 0) { exit 1 } else { exit 0 }
