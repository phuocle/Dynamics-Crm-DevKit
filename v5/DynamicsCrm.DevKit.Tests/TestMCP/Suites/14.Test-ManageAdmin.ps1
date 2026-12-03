param([string]$WorkDir = (Split-Path $PSScriptRoot -Parent), [string]$Env = "mcp-0")
$ErrorActionPreference = "Stop"
. (Join-Path $WorkDir "TestHarness.ps1")

Initialize-LiveSuite "14" "manage_admin (role, field_security, env_var, org_setting, publisher, solution, audit, publish)"
$stamp = (Get-Date).ToString("HHmmss")
$pubPrefix = "dks"
$solUnique = "DevKitAdmin_$stamp"
$state = @{ SolCreated = $false; RoleId = $null; CopiedRoleId = $null; FspId = $null; EnvVarSchema = $null }

$session = [McpStdioSession]::new()
try {
    $session.Start($WorkDir, @("devkit-live-14"))
    $null = $session.Initialize($true)
    Register-LiveSession $session

    Invoke-LiveCase "14.01" "publisher & solution: list, create, detail, update, export" {
        $pub = Ensure-SmokePublisher -Session $session -Env $Env -Prefix $pubPrefix
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "publisher"; action = "detail"; target = $pub; env = $Env }, 60)) "pub detail"

        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "solution"; action = "create"; env = $Env
            payload  = @{ unique_name = $solUnique; display_name = "DevKit Admin $stamp"; publisher = $pub; version = "1.0.0.0"; dry_run = $false }
        }, 60)) "sol create"
        $state.SolCreated = $true

        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "solution"; action = "detail"; target = $solUnique; env = $Env }, 60)) "sol detail"
        $exp = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "solution"; action = "export"; target = $solUnique; env = $Env; payload = @{ managed = $false } }, 120)) "sol export"
        if (-not (Test-Path $exp.savedPath)) { throw "Export zip missing" }
        return "pub='$pub', sol='$solUnique', zip=$($exp.sizeBytes)B"
    }

    Invoke-LiveCase "14.02" "role: list -> create -> update -> copy -> compare -> effective_privileges -> delete" {
        $who = Assert-ToolOk ($session.CallTool("get_context", @{ action = "whoami"; env = $Env }, 60)) "whoami"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "role"; action = "effective_privileges"; target = $who.userId; entity_name = "account"; env = $Env }, 60)) "eff_priv"

        $r = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "role"; action = "create"; solution_name = $solUnique; env = $Env
            payload  = @{ role_name = "Admin Smoke Role $stamp" }
        }, 60)) "role create"
        $state.RoleId = $r.roleId

        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "role"; action = "update"; target = $state.RoleId; env = $Env
            payload  = @{ privileges = @(@{ entity = "account"; right = "Read"; depth = "Organization" }) }
        }, 90)) "role update"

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
        return "Role full lifecycle + effective_privileges + compare OK"
    }

    Invoke-LiveCase "14.03" "field_security: list -> create -> detail -> update -> cleanup" {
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
        $null = Assert-ToolOk ($session.CallTool("execute_webapi", @{ method = "DELETE"; url = "fieldsecurityprofiles($fspId)"; env = $Env }, 60)) "fsp delete"
        $state.FspId = $null
        return "Field Security Profile create/detail/update/cleanup OK"
    }

    Invoke-LiveCase "14.04" "env_var: create -> detail -> update -> clear -> delete" {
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

    Invoke-LiveCase "14.05" "org_setting (list/detail), audit (status/set_org dry_run), publish (targeted)" {
        $os = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "org_setting"; action = "list"; env = $Env }, 60)) "org_setting list"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "audit"; action = "status"; env = $Env }, 60)) "audit status"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "audit"; action = "set_org"; env = $Env; payload = @{ is_audit_enabled = $true; dry_run = $true } }, 60)) "audit dry_run"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "publish"; target = "account"; env = $Env }, 90)) "publish account"
        return "org_setting + audit + targeted publish OK"
    }
}
finally {
    $session.ElicitationMode = "accept"
    try {
        if ($state.FspId) { $null = $session.CallTool("execute_webapi", @{ method = "DELETE"; url = "fieldsecurityprofiles($($state.FspId))"; env = $Env }, 60) }
        if ($state.CopiedRoleId) { $null = $session.CallTool("manage_admin", @{ resource = "role"; action = "delete"; target = $state.CopiedRoleId; env = $Env }, 60) }
        if ($state.RoleId) { $null = $session.CallTool("manage_admin", @{ resource = "role"; action = "delete"; target = $state.RoleId; env = $Env }, 60) }
        if ($state.EnvVarSchema) { $null = $session.CallTool("manage_admin", @{ resource = "env_var"; action = "delete"; target = $state.EnvVarSchema; env = $Env }, 60) }
        if ($state.SolCreated) { $null = $session.CallTool("manage_admin", @{ resource = "solution"; action = "delete"; target = $solUnique; env = $Env; payload = @{ dry_run = $false } }, 90) }
    } catch { }
    $session.Stop()
}
Complete-LiveSuite $WorkDir
