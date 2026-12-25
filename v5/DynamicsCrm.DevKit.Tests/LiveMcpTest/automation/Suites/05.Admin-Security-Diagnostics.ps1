param(
    [string]$WorkspaceRoot = (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent),
    [string]$RunId = "",
    [string]$Env = "live-test",
    [string]$DryEnv = "dry-test",
    [switch]$StopOnFail
)

$ErrorActionPreference = "Stop"
. (Join-Path (Split-Path $PSScriptRoot -Parent) "TestHarness.ps1")

Initialize-LiveSuite -Code "05" -Name "Admin, Security & Diagnostics (S5-01..S5-14)" -RunId $RunId -WorkspaceRoot $WorkspaceRoot -StopOnFail ([bool]$StopOnFail)
$state = Get-RunState
$p = $state.prefix
$sol = $state.solutionUnique
$proj = $state.projectTable
$exp = $state.expenseTable
$runIdVal = $state.runId
$exportsDir = Join-Path (Join-Path (Join-Path $WorkspaceRoot "results") $runIdVal) "exports"

$session = [McpStdioSession]::new()
try {
    $session.Start($WorkspaceRoot, @("live-auto-05"))
    $null = $session.Initialize($true)
    Register-LiveSession $session

    Invoke-LiveCase "S5-01" "env_var: create + export_batch + validate_batch + delete/undo [Isolated]" {
        $ev1 = "${p}_ApprovalThreshold_$runIdVal"
        $ev2 = "${p}_AppConfig_$runIdVal"
        $evTmp = "${p}_tmp_ev_$runIdVal"
        $state.envVar1 = $ev1
        $state.envVar2 = $ev2

        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "env_var"; action = "create"; target = $ev1; solution_name = $sol; env = $Env
            payload  = @{ display_name = "Approval Threshold"; type = "number"; default_value = "5000"; is_required = $true; hint = "Expenses above this require justification" }
        }, 90)) "ev1 create"

        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "env_var"; action = "create"; target = $ev2; solution_name = $sol; env = $Env
            payload  = @{ display_name = "App Config"; type = "json"; default_value = '{"currency":"USD"}' }
        }, 90)) "ev2 create"

        $evExportPath = Join-Path $exportsDir "env-vars-$runIdVal.json"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "env_var"; action = "export_batch"; solution_name = $sol; env = $Env
            payload  = @{ output_path = $evExportPath }
        }, 60)) "ev export_batch"

        $null = Assert-ToolErr ($session.CallTool("manage_admin", @{
            resource = "env_var"; action = "validate_batch"; env = $Env
            payload  = @{ variables = @(@{ schema_name = $ev1; value = "6000" }, @{ schema_name = $ev1; value = "7000" }) }
        }, 60)) "ev dup validate_batch neg"

        # Isolated delete + undo + re-delete
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "env_var"; action = "create"; target = $evTmp; solution_name = $sol; env = $Env
            payload  = @{ display_name = "Tmp EV"; type = "string"; default_value = "hello" }
        }, 90)) "evTmp create"
        $del = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "env_var"; action = "delete"; target = $evTmp; env = $Env }, 90)) "evTmp delete"
        if ($del.backupPath) {
            $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "env_var"; action = "undo"; env = $Env; payload = @{ backup_path = $del.backupPath } }, 90)) "evTmp undo"
            $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "env_var"; action = "delete"; target = $evTmp; env = $Env }, 90)) "evTmp re-delete"
        }
        Save-RunState $state
        return "env_var CRUD, batch export/validate & delete/undo OK"
    }

    Invoke-LiveCase "S5-02" "env_setting: list -> detail -> dry-test blocked (up-to-date resource name)" {
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "env_setting"; action = "list"; env = $Env }, 60)) "env_setting list"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "env_setting"; action = "detail"; target = "auto_save"; env = $Env }, 60)) "env_setting detail"
        $null = Assert-DryRunBlocked ($session.CallTool("manage_admin", @{ resource = "env_setting"; action = "set"; target = "auto_save"; env = $DryEnv; payload = @{ value = $true } }, 60)) "env_setting dry-test"
        return "env_setting list/detail/dry-test OK"
    }

    Invoke-LiveCase "S5-03" "connection_ref: create -> update -> unbind -> delete/undo [Isolated] + negatives" {
        $crName = $state.connRefName
        $connector = "/providers/Microsoft.PowerApps/apis/shared_commondataserviceforapps"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "connection_ref"; action = "create"; target = $crName; solution_name = $sol; env = $Env
            payload  = @{ connector_id = $connector; display_name = "Project Tracker Dataverse" }
        }, 90)) "cr create"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "connection_ref"; action = "update"; target = $crName; env = $Env
            payload  = @{ display_name = "Project Tracker Dataverse Ref"; description = "Used by approval flow" }
        }, 60)) "cr update"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "connection_ref"; action = "unbind"; target = $crName; env = $Env }, 60)) "cr unbind"

        # Isolated delete/undo
        $tmpCr = "${p}_tmp_cr_$runIdVal"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "connection_ref"; action = "create"; target = $tmpCr; solution_name = $sol; env = $Env; payload = @{ connector_id = $connector; display_name = "Tmp CR" } }, 90)) "tmpCr create"
        $del = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "connection_ref"; action = "delete"; target = $tmpCr; env = $Env }, 90)) "tmpCr delete"
        if ($del.backupPath) {
            $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "connection_ref"; action = "undo"; env = $Env; payload = @{ backup_path = $del.backupPath } }, 90)) "tmpCr undo"
            $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "connection_ref"; action = "delete"; target = $tmpCr; env = $Env }, 90)) "tmpCr re-delete"
        }

        $null = Assert-ToolErr ($session.CallTool("manage_admin", @{ resource = "connection_ref"; action = "create"; target = $crName; solution_name = $sol; env = $Env; payload = @{ connector_id = $connector; display_name = "Dup" } }, 60)) "cr dup neg"
        return "connection_ref full lifecycle + undo + negatives OK"
    }

    Invoke-LiveCase "S5-04" "CHECKPOINT: field_security can_read_unmasked=3 delete/undo round-trip + copy + remove_permissions" {
        $fsp = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "field_security"; action = "create"; target = $state.fspName; solution_name = $sol; env = $Env
            payload  = @{ description = "Audit finance code unmasked" }
        }, 90)) "fsp create"
        $fspId = [string]$fsp.profileId
        $state.fspId = $fspId

        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "field_security"; action = "set_permissions"; target = $fspId; env = $Env
            payload  = @{
                permissions = @(
                    @{ entity_name = $proj; attribute_name = "${p}_secretcode"; can_read = $true; can_create = $true; can_update = $true; can_read_unmasked = 3 }
                )
            }
        }, 90)) "fsp set_permissions"

        $cp = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "field_security"; action = "copy"; target = $fspId; env = $Env
            payload  = @{ name = "${p}_tmp_fsp_copy_$runIdVal"; include_members = $false }
        }, 90)) "fsp copy"
        $cpId = [string]$cp.profileId
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "field_security"; action = "remove_permissions"; target = $cpId; env = $Env
            payload  = @{ permissions = @(@{ entity_name = $proj; attribute_name = "${p}_secretcode" }) }
        }, 90)) "fsp remove_permissions"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "field_security"; action = "delete"; target = $cpId; env = $Env }, 90)) "fsp copy delete"

        # 2FA Delete + Undo round-trip on Finance Auditors
        $del = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "field_security"; action = "delete"; target = $fspId; env = $Env }, 90)) "fsp delete 2FA"
        $und = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "field_security"; action = "undo"; env = $Env; payload = @{ backup_path = $del.backupPath } }, 90)) "fsp undo"
        if ($und.profileId) { $state.fspId = [string]$und.profileId }

        $det = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "field_security"; action = "detail"; target = $state.fspId; env = $Env }, 60)) "fsp detail after undo"
        $perm = @($det.permissions) | Where-Object { $_.attributeName -eq "${p}_secretcode" } | Select-Object -First 1
        if (-not $perm) { throw "Expected restored permission for ${p}_secretcode after undo" }

        $null = Assert-ToolErr ($session.CallTool("manage_admin", @{ resource = "field_security"; action = "delete"; target = "System Administrator"; env = $Env }, 60)) "sysadmin fsp protected"
        Save-RunState $state
        return "FSP delete/undo round-trip OK (canReadUnmasked=$($perm.canReadUnmasked))"
    }

    Invoke-LiveCase "S5-05" "field_security: batch assign (dedup) -> effective_permissions -> unassign + negative" {
        $u1 = $state.userId
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "field_security"; action = "assign"; target = $state.fspId; env = $Env; payload = @{ user_ids = @($u1, $u1) } }, 90)) "fsp batch assign"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "field_security"; action = "effective_permissions"; env = $Env; payload = @{ user_id = $u1; entity_name = $proj } }, 60)) "fsp effective"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "field_security"; action = "unassign"; target = $state.fspId; env = $Env; payload = @{ user_ids = @($u1) } }, 90)) "fsp batch unassign"
        $null = Assert-ToolErr ($session.CallTool("manage_admin", @{ resource = "field_security"; action = "assign"; target = $state.fspId; env = $Env; payload = @{ user_id = $u1; user_ids = @($u1) } }, 30)) "both user_id & user_ids neg"
        return "FSP batch assign/unassign + effective_permissions OK"
    }

    Invoke-LiveCase "S5-06" "team: create -> detail -> update -> add/list/remove members + guardrails" {
        $tm = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "team"; action = "create"; env = $Env; payload = @{ name = $state.teamName; team_type = 0 } }, 90)) "team create"
        $state.teamId = [string]$tm.teamId
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "team"; action = "detail"; target = $state.teamId; env = $Env }, 60)) "team detail"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "team"; action = "update"; target = $state.teamId; env = $Env; payload = @{ description = "Reviews project budgets" } }, 60)) "team update"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "team"; action = "add_members"; target = $state.teamId; env = $Env; payload = @{ user_ids = @($state.userId, $state.userId) } }, 90)) "team add_members"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "team"; action = "list_members"; target = $state.teamId; env = $Env }, 60)) "team list_members"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "team"; action = "remove_members"; target = $state.teamId; env = $Env; payload = @{ user_ids = @($state.userId) } }, 90)) "team remove_members"
        $null = Assert-ToolErr ($session.CallTool("manage_admin", @{ resource = "team"; action = "update"; target = $state.teamId; env = $Env; payload = @{ team_type = 1 } }, 60)) "team_type immutable"
        Save-RunState $state
        return "Team CRUD + members + guardrails OK ($($state.teamId))"
    }

    Invoke-LiveCase "S5-07" "role: list -> copy -> detail -> list_members -> effective_privileges -> delete + protected" {
        $roles = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "role"; action = "list"; env = $Env }, 60)) "role list"
        $srcRole = @($roles.roles) | Where-Object { $_.name -eq "Basic User" -or $_.name -like "*User*" } | Select-Object -First 1
        if (-not $srcRole) { $srcRole = @($roles.roles) | Select-Object -First 1 }
        $cpRole = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "role"; action = "copy"; target = [string]$srcRole.name; env = $Env; payload = @{ role_name = "${p}_role_$runIdVal" } }, 90)) "role copy"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "role"; action = "detail"; target = "${p}_role_$runIdVal"; env = $Env }, 60)) "role detail"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "role"; action = "list_members"; target = "${p}_role_$runIdVal"; env = $Env }, 60)) "role list_members"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "role"; action = "effective_privileges"; env = $Env; payload = @{ user_id = $state.userId; entity_name = $proj } }, 60)) "role effective"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "role"; action = "delete"; target = "${p}_role_$runIdVal"; env = $Env }, 90)) "role delete"
        $null = Assert-ToolErr ($session.CallTool("manage_admin", @{ resource = "role"; action = "delete"; target = "System Administrator"; env = $Env }, 60)) "sysadmin role protected"
        return "Role copy/detail/members/effective/delete + protected OK"
    }

    Invoke-LiveCase "S5-08" "business_unit & user [Isolated]: BU create/update/disable/delete + Root BU protected + user list/detail" {
        $bus = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "business_unit"; action = "list"; env = $Env }, 60)) "bu list"
        $rootBu = @($bus.businessUnits) | Where-Object { -not $_.parentBusinessUnitId } | Select-Object -First 1
        $bu = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "business_unit"; action = "create"; env = $Env; payload = @{ name = "${p}_tmp_bu_$runIdVal"; parent_id = [string]$rootBu.businessUnitId } }, 90)) "bu create"
        $buId = [string]$bu.businessUnitId
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "business_unit"; action = "detail"; target = $buId; env = $Env }, 60)) "bu detail"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "business_unit"; action = "update"; target = $buId; env = $Env; payload = @{ division_name = "QA" } }, 60)) "bu update"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "business_unit"; action = "disable"; target = $buId; env = $Env }, 60)) "bu disable"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "business_unit"; action = "delete"; target = $buId; env = $Env }, 60)) "bu delete"
        $null = Assert-ToolErr ($session.CallTool("manage_admin", @{ resource = "business_unit"; action = "delete"; target = [string]$rootBu.businessUnitId; env = $Env }, 60)) "root bu protected"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "user"; action = "list"; env = $Env; payload = @{ max_records = 5 } }, 60)) "user list"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "user"; action = "detail"; target = $state.userId; env = $Env }, 60)) "user detail"
        return "BU full lifecycle + Root BU guard + user list/detail OK"
    }

    Invoke-LiveCase "S5-09" "hierarchy [Isolated]: inspect_model -> create/detail/update/delete position + dry-test" {
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "hierarchy"; action = "inspect_model"; env = $Env }, 60)) "inspect_model"
        $null = Assert-DryRunBlocked ($session.CallTool("manage_admin", @{ resource = "hierarchy"; action = "create_position"; env = $DryEnv; payload = @{ name = "DryPos" } }, 60)) "dry-test pos"
        $pos = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "hierarchy"; action = "create_position"; env = $Env; payload = @{ name = "${p}_tmp_pos_$runIdVal" } }, 90)) "create_position"
        $posId = [string]$pos.positionId
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "hierarchy"; action = "detail_position"; target = $posId; env = $Env }, 60)) "detail_position"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "hierarchy"; action = "update_position"; target = $posId; env = $Env; payload = @{ description = "Updated pos" } }, 60)) "update_position"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "hierarchy"; action = "delete_position"; target = $posId; env = $Env }, 60)) "delete_position"
        return "Hierarchy inspect & position CRUD OK"
    }

    Invoke-LiveCase "S5-10" "currency: list -> detail base currency + set_rate on base currency negative" {
        $curs = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "currency"; action = "list"; env = $Env }, 60)) "currency list"
        $base = @($curs.currencies) | Where-Object { $_.isBaseCurrency -eq $true } | Select-Object -First 1
        if (-not $base) { $base = @($curs.currencies) | Select-Object -First 1 }
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "currency"; action = "detail"; target = [string]$base.currencyId; env = $Env }, 60)) "currency detail"
        $null = Assert-ToolErr ($session.CallTool("manage_admin", @{ resource = "currency"; action = "set_rate"; target = [string]$base.currencyId; env = $Env; payload = @{ exchange_rate = 1.5 } }, 60)) "base set_rate neg"
        return "Currency list/detail + base rate guard OK"
    }

    Invoke-LiveCase "S5-11" "audit: status -> list_partitions -> inspect_diagnostics(audit) + bad audit_id negative" {
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "audit"; action = "status"; env = $Env }, 60)) "audit status"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "audit"; action = "list_partitions"; env = $Env }, 60)) "audit list_partitions"
        $null = Assert-ToolOk ($session.CallTool("inspect_diagnostics", @{ resource = "audit"; max_records = 5; env = $Env }, 60)) "diag audit"
        $null = Assert-ToolErr ($session.CallTool("inspect_diagnostics", @{ resource = "audit"; env = $Env; options = @{ audit_id = "not-a-guid" } }, 30)) "bad audit_id"
        return "Audit status/partitions/diag + negative OK"
    }

    Invoke-LiveCase "S5-12" "diagnostics: plugin_traces, system_jobs(rollup_calculate) & cleanup(preview=true)" {
        $null = Assert-ToolOk ($session.CallTool("inspect_diagnostics", @{ resource = "plugin_traces"; max_records = 5; env = $Env; options = @{ errors_only = $true; min_duration_ms = 0 } }, 60)) "traces"
        $null = Assert-ToolOk ($session.CallTool("inspect_diagnostics", @{ resource = "system_jobs"; max_records = 5; env = $Env; options = @{ operation_type = "rollup_calculate" } }, 60)) "rollup jobs"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "diagnostics"; action = "cleanup"; env = $Env; payload = @{ target_type = "plugin_traces"; older_than_days = 30; preview = $true } }, 60)) "cleanup preview"
        return "Traces, rollup jobs & cleanup preview OK"
    }

    Invoke-LiveCase "S5-13" "retention_policy: list + negative invalid validate" {
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "retention_policy"; action = "list"; env = $Env }, 60)) "retention list"
        $null = Assert-ToolErr ($session.CallTool("manage_admin", @{ resource = "retention_policy"; action = "create"; env = $Env; payload = @{} }, 30)) "retention missing fields neg"
        return "Retention policy list + negative guard OK"
    }

    Invoke-LiveCase "S5-14" "solution translations: export_translation -> validate_translation -> import_translation + negative" {
        $trZip = Join-Path $exportsDir "translations-$runIdVal.zip"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "solution"; action = "export_translation"; target = $sol; env = $Env; payload = @{ output_path = $trZip } }, 120)) "export_translation"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "solution"; action = "validate_translation"; env = $Env; payload = @{ file_path = $trZip } }, 60)) "validate_translation"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "solution"; action = "import_translation"; env = $Env; payload = @{ file_path = $trZip } }, 180)) "import_translation"
        $null = Assert-ToolErr ($session.CallTool("manage_admin", @{ resource = "solution"; action = "validate_translation"; env = $Env; payload = @{ file_path = "nonexistent_translations.zip" } }, 30)) "missing translation file"
        return "Solution translations export/validate/import OK"
    }
}
finally {
    Save-RunState $state
    $session.Stop()
}
Complete-LiveSuite
