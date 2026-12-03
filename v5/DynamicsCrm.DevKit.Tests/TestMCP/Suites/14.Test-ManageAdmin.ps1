param([string]$WorkDir = (Split-Path $PSScriptRoot -Parent), [string]$Env = "mcp-0")
$ErrorActionPreference = "Stop"
. (Join-Path $WorkDir "TestHarness.ps1")

Initialize-LiveSuite "14" "manage_admin (role, field_security, env_var, org_setting, publisher, solution, audit, publish)"
$stamp = (Get-Date).ToString("HHmmss")
$pubPrefix = "dks"
$solUnique = "DevKitAdmin_$stamp"
$fspTable = "${pubPrefix}_fsp$stamp"
$state = @{ SolCreated = $false; RoleId = $null; CopiedRoleId = $null; FspId = $null; FspTableCreated = $false; EnvVarSchema = $null; DefaultTeamId = $null }

$session = [McpStdioSession]::new()
try {
    $session.Start($WorkDir, @("devkit-live-14"))
    $null = $session.Initialize($true)
    Register-LiveSession $session

    Invoke-LiveCase "14.01" "publisher & solution: list, create, detail, update, export, clone_patch/clone_solution (dry_run)" {
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "publisher"; action = "list"; env = $Env; payload = @{ max_records = 10 } }, 60)) "pub list"
        $pub = Ensure-SmokePublisher -Session $session -Env $Env -Prefix $pubPrefix
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "publisher"; action = "detail"; target = $pub; env = $Env }, 60)) "pub detail"

        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "solution"; action = "list"; env = $Env; payload = @{ max_records = 10 } }, 60)) "sol list"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "solution"; action = "create"; env = $Env
            payload  = @{ unique_name = $solUnique; display_name = "DevKit Admin $stamp"; publisher = $pub; version = "1.0.0.0"; dry_run = $false }
        }, 60)) "sol create"
        $state.SolCreated = $true

        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "solution"; action = "detail"; target = $solUnique; env = $Env }, 60)) "sol detail"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "solution"; action = "update"; target = $solUnique; env = $Env
            payload  = @{ description = "Updated live admin test $stamp"; dry_run = $false }
        }, 60)) "sol update"

        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "solution"; action = "clone_patch"; target = $solUnique; env = $Env
            payload  = @{ display_name = "DevKit Admin Patch $stamp"; target_version = "1.0.1.0"; dry_run = $true }
        }, 60)) "sol clone_patch dry_run"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "solution"; action = "clone_solution"; target = $solUnique; env = $Env
            payload  = @{ target_version = "1.1.0.0"; dry_run = $true }
        }, 60)) "sol clone_solution dry_run"

        $exp = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "solution"; action = "export"; target = $solUnique; env = $Env; payload = @{ managed = $false } }, 120)) "sol export"
        if (-not (Test-Path $exp.savedPath)) { throw "Export zip missing" }

        # WU3-01: solution import (dry_run preview + live Elicitation accept) & connection_ref list
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "solution"; action = "import"; env = $Env
            payload  = @{ file_path = $exp.savedPath; dry_run = $true }
        }, 60)) "sol import dry_run"
        $session.ElicitationMode = "accept"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "solution"; action = "import"; env = $Env
            payload  = @{ file_path = $exp.savedPath; overwrite_unmanaged_customizations = $true; dry_run = $false }
        }, 120)) "sol import live"

        $crs = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "connection_ref"; action = "list"; env = $Env; payload = @{ max_records = 10 } }, 60)) "conn_ref list"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "connection_ref"; action = "list"; env = $Env; payload = @{ unbound_only = $true; max_records = 10 } }, 60)) "conn_ref unbound"
        $firstCr = @($crs.connectionReferences) | Select-Object -First 1
        if ($firstCr -and $firstCr.id) {
            $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "connection_ref"; action = "detail"; target = $firstCr.id; env = $Env }, 60)) "conn_ref detail"
        }

        return "pub='$pub', sol='$solUnique' (export+import live $($exp.sizeBytes)B), conn_refs=$($crs.totalCount)"
    }

    Invoke-LiveCase "14.02" "role: list -> user -> effective_privileges -> create -> detail -> update -> restore -> assign/unassign -> copy -> compare -> delete" {
        $who = Assert-ToolOk ($session.CallTool("get_context", @{ action = "whoami"; env = $Env }, 60)) "whoami"
        $tq = Assert-ToolOk ($session.CallTool("query_data", @{
            mode = "fetchxml"; max_records = 1; env = $Env
            query = "<fetch><entity name='team'><attribute name='teamid' /><filter><condition attribute='isdefault' operator='eq' value='1' /></filter></entity></fetch>"
        }, 60)) "default team"
        $state.DefaultTeamId = $tq.records[0].teamid

        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "role"; action = "list"; env = $Env; payload = @{ max_records = 10 } }, 60)) "role list"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "role"; action = "user"; env = $Env; payload = @{ user_id = $who.userId } }, 60)) "role user"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "role"; action = "effective_privileges"; target = $who.userId; entity_name = "account"; env = $Env }, 60)) "eff_priv"

        $r = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "role"; action = "create"; solution_name = $solUnique; env = $Env
            payload  = @{ role_name = "Admin Smoke Role $stamp" }
        }, 60)) "role create"
        $state.RoleId = $r.roleId

        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "role"; action = "detail"; target = $state.RoleId; entity_name = "account"; env = $Env }, 60)) "role detail"

        $upd = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "role"; action = "update"; target = $state.RoleId; env = $Env
            payload  = @{ privileges = @(@{ entity = "account"; right = "Read"; depth = "Organization" }) }
        }, 90)) "role update"

        if ($upd.backupPath) {
            $null = Assert-ToolOk ($session.CallTool("manage_admin", @{
                resource = "role"; action = "restore"; target = $state.RoleId; env = $Env
                payload  = @{ backup_path = $upd.backupPath }
            }, 90)) "role restore"
        }

        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "role"; action = "assign"; env = $Env
            payload  = @{ team_id = $state.DefaultTeamId; role_id = $state.RoleId }
        }, 60)) "role assign"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "role"; action = "unassign"; env = $Env
            payload  = @{ team_id = $state.DefaultTeamId; role_id = $state.RoleId }
        }, 60)) "role unassign"

        $rc = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "role"; action = "copy"; target = $state.RoleId; solution_name = $solUnique; env = $Env
            payload  = @{ role_name = "Admin Smoke Role Copy $stamp" }
        }, 60)) "role copy"
        $state.CopiedRoleId = $rc.roleId

        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "role"; action = "compare"; target = $state.RoleId; entity_name = "account"; env = $Env
            payload  = @{ compare_role = $state.CopiedRoleId }
        }, 60)) "role compare"

        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "role"; action = "delete"; target = $state.CopiedRoleId; env = $Env }, 60)) "del copy"
        $state.CopiedRoleId = $null
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "role"; action = "delete"; target = $state.RoleId; env = $Env }, 60)) "del role"
        $state.RoleId = $null
        return "Role full 12-action lifecycle OK"
    }

    Invoke-LiveCase "14.03" "field_security: list -> create -> detail -> update -> set_permissions (secured col) -> assign/unassign -> cleanup" {
        $tbl = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "table"; action = "create"; solution_name = $solUnique; env = $Env
            payload  = @{ display_name = "FSP Smoke $stamp"; display_collection_name = "FSP Smokes $stamp"; schema_name = $fspTable; ownership_type = "User"; primary_attribute_display_name = "Name" }
        }, 180)) "fsp table"
        $state.FspTableCreated = $true
        if ($tbl.logicalName) { $script:fspTable = $tbl.logicalName }

        $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "column"; action = "create"; entity_name = $fspTable; name = "${pubPrefix}_secret"; solution_name = $solUnique; env = $Env
            payload  = @{ display_name = "Secret"; attribute_type = "string"; max_length = 100; is_secured = $true }
        }, 120)) "secured col"

        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "field_security"; action = "list"; env = $Env }, 60)) "fsp list"
        $cr = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "field_security"; action = "create"; env = $Env
            payload  = @{ name = "Smoke FSP $stamp"; description = "Live test"; dry_run = $false }
        }, 60)) "fsp create"
        $fspId = if ($cr.profileId) { $cr.profileId } elseif ($cr.id) { $cr.id } else { $cr.fieldSecurityProfileId }
        $state.FspId = $fspId

        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "field_security"; action = "detail"; target = $fspId; env = $Env }, 60)) "fsp detail"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "field_security"; action = "update"; target = $fspId; env = $Env
            payload  = @{ description = "Updated $stamp"; dry_run = $false }
        }, 60)) "fsp update"

        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "field_security"; action = "set_permissions"; target = $fspId; env = $Env
            payload  = @{
                permissions = @(@{ entity_name = $fspTable; attribute_name = "${pubPrefix}_secret"; can_read = $true; can_create = $true; can_update = $false })
                dry_run = $false
            }
        }, 90)) "fsp set_permissions"

        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "field_security"; action = "assign"; target = $fspId; env = $Env
            payload  = @{ team_id = $state.DefaultTeamId; dry_run = $false }
        }, 60)) "fsp assign"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "field_security"; action = "unassign"; target = $fspId; env = $Env
            payload  = @{ team_id = $state.DefaultTeamId; dry_run = $false }
        }, 60)) "fsp unassign"

        $null = Assert-ToolOk ($session.CallTool("execute_webapi", @{ method = "DELETE"; url = "fieldsecurityprofiles($fspId)"; env = $Env }, 60)) "fsp delete"
        $state.FspId = $null
        return "Field Security Profile full 7-action lifecycle OK"
    }

    Invoke-LiveCase "14.04" "env_var: list -> create -> detail -> update -> clear -> delete" {
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "env_var"; action = "list"; env = $Env; payload = @{ max_records = 10 } }, 60)) "ev list"
        $ev = "AdminVar$stamp"
        $cr = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "env_var"; action = "create"; solution_name = $solUnique; env = $Env
            payload  = @{ variable_name = $ev; display_name = "Admin Var $stamp"; type = "string"; default_value = "a"; value = "b" }
        }, 60)) "ev create"
        $schema = if ($cr.schemaName) { $cr.schemaName } else { "${pubPrefix}_${ev}" }
        $state.EnvVarSchema = $schema
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "env_var"; action = "detail"; target = $schema; env = $Env }, 60)) "ev detail"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "env_var"; action = "update"; target = $schema; env = $Env; payload = @{ value = "c" } }, 60)) "ev update"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "env_var"; action = "clear"; target = $schema; env = $Env }, 60)) "ev clear"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "env_var"; action = "delete"; target = $schema; env = $Env }, 60)) "ev delete"
        $state.EnvVarSchema = $null
        return "env_var '$schema' full lifecycle OK"
    }

    Invoke-LiveCase "14.05" "org_setting (list/detail), audit (status/set_org/set_table/set_column dry_run), search_index (status/set_org/set_table/set_find_columns live), publish" {
        $os = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "org_setting"; action = "list"; env = $Env }, 60)) "org_setting list"
        $firstKey = ($os.settings | Select-Object -First 1).key
        if ($firstKey) {
            $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "org_setting"; action = "detail"; target = $firstKey; env = $Env }, 60)) "org_setting detail"
        }
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "audit"; action = "status"; env = $Env }, 60)) "audit status org"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "audit"; action = "status"; entity_name = "account"; env = $Env }, 60)) "audit status account"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "audit"; action = "set_org"; env = $Env; payload = @{ is_audit_enabled = $true; dry_run = $true } }, 60)) "audit set_org dry_run"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "audit"; action = "set_table"; entity_name = "account"; env = $Env; payload = @{ is_audit_enabled = $true; dry_run = $true } }, 60)) "audit set_table dry_run"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "audit"; action = "set_column"; entity_name = "account"; env = $Env; payload = @{ columns = @("name"); is_audit_enabled = $true; dry_run = $true } }, 60)) "audit set_column dry_run"

        # Dataverse Search Index Config (B-08)
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "publish"; target = $fspTable; env = $Env }, 90)) "publish fspTable"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "search_index"; action = "status"; env = $Env }, 60)) "search_index status org"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "search_index"; action = "status"; entity_name = "account"; env = $Env }, 60)) "search_index status account"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "search_index"; action = "set_org"; env = $Env; payload = @{ enabled = $true; dry_run = $true } }, 60)) "search_index set_org dry_run"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "search_index"; action = "set_table"; entity_name = $fspTable; env = $Env; payload = @{ enabled = $true; dry_run = $true } }, 60)) "search_index set_table dry_run"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "search_index"; action = "set_find_columns"; entity_name = $fspTable; env = $Env
            payload  = @{ add_columns = @("${pubPrefix}_secret"); publish = $true; dry_run = $false }
        }, 90)) "search_index add find_column live"
        $siCheck = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "search_index"; action = "status"; entity_name = $fspTable; env = $Env }, 60)) "search_index status verify"
        if (@($siCheck.table.findColumns) -notcontains "${pubPrefix}_secret") { throw "Expected ${pubPrefix}_secret in findColumns" }
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "search_index"; action = "set_find_columns"; entity_name = $fspTable; env = $Env
            payload  = @{ remove_columns = @("${pubPrefix}_secret"); publish = $false; dry_run = $false }
        }, 90)) "search_index remove find_column live"

        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "publish"; target = "account"; env = $Env }, 90)) "publish account"
        return "org_setting + audit + search_index (status/org/table/find_columns live) + publish OK"
    }
}
finally {
    $session.ElicitationMode = "accept"
    try {
        if ($state.FspId) { $null = $session.CallTool("execute_webapi", @{ method = "DELETE"; url = "fieldsecurityprofiles($($state.FspId))"; env = $Env }, 60) }
        if ($state.FspTableCreated) { $null = $session.CallTool("execute_webapi", @{ method = "DELETE"; url = "EntityDefinitions(LogicalName='$fspTable')"; env = $Env }, 120) }
        if ($state.CopiedRoleId) { $null = $session.CallTool("manage_admin", @{ resource = "role"; action = "delete"; target = $state.CopiedRoleId; env = $Env }, 60) }
        if ($state.RoleId) { $null = $session.CallTool("manage_admin", @{ resource = "role"; action = "delete"; target = $state.RoleId; env = $Env }, 60) }
        if ($state.EnvVarSchema) { $null = $session.CallTool("manage_admin", @{ resource = "env_var"; action = "delete"; target = $state.EnvVarSchema; env = $Env }, 60) }
        if ($state.SolCreated) { $null = $session.CallTool("manage_admin", @{ resource = "solution"; action = "delete"; target = $solUnique; env = $Env; payload = @{ dry_run = $false } }, 90) }
    } catch { }
    $session.Stop()
}
Complete-LiveSuite $WorkDir
exit 0
