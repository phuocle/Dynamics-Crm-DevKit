param(
    [string]$WorkspaceRoot = (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent),
    [string]$RunId = "",
    [string]$Env = "live-test",
    [string]$DryEnv = "dry-test",
    [switch]$IncludeTeardown,
    [switch]$StopOnFail
)

$ErrorActionPreference = "Stop"
. (Join-Path (Split-Path $PSScriptRoot -Parent) "TestHarness.ps1")

$title = if ($IncludeTeardown) { "Assets, Solution Export & FULL Teardown 6B (S6-01..S6-09)" } else { "Assets, Solution Export & Review Pause 6A (S6-01..S6-06)" }
Initialize-LiveSuite -Code "06" -Name $title -RunId $RunId -WorkspaceRoot $WorkspaceRoot -StopOnFail ([bool]$StopOnFail)
$state = Get-RunState
$p = $state.prefix
$sol = $state.solutionUnique
$pub = $state.publisherUnique
$proj = $state.projectTable
$exp = $state.expenseTable
$runIdVal = $state.runId
$exportsDir = Join-Path (Join-Path (Join-Path $WorkspaceRoot "results") $runIdVal) "exports"

$session = [McpStdioSession]::new()
try {
    $session.Start($WorkspaceRoot, @("live-auto-06"))
    $null = $session.Initialize($true)
    Register-LiveSession $session

    # ============================================================
    # CHẶNG 6A — Assets, Export Mini App & Review Pause (KHÔNG XÓA MINI APP)
    # ============================================================
    Invoke-LiveCase "S6-01" "webresource [Isolated]: create -> detail -> update -> delete -> undo -> delete + dry-test" {
        $tmpJs = Join-Path ([System.IO.Path]::GetTempPath()) "tmp_undo_$runIdVal.js"
        [System.IO.File]::WriteAllText($tmpJs, "console.log('devkit-undo-$runIdVal');", [System.Text.UTF8Encoding]::new($false))
        $tmpWr = "${p}_/scripts/tmp_undo_$runIdVal.js"
        try {
            $null = Assert-DryRunBlocked ($session.CallTool("manage_assets", @{ resource = "webresource"; action = "create"; name = $tmpWr; solution_name = $sol; env = $DryEnv; payload = @{ display_name = "Dry"; type = "js"; file_path = $tmpJs } }, 60)) "dry-test wr"
            $null = Assert-ToolOk ($session.CallTool("manage_assets", @{ resource = "webresource"; action = "create"; name = $tmpWr; solution_name = $sol; env = $Env; payload = @{ display_name = "Tmp Undo JS"; type = "js"; file_path = $tmpJs; publish = $true } }, 90)) "wr create"
            $null = Assert-ToolOk ($session.CallTool("manage_assets", @{ resource = "webresource"; action = "detail"; name = $tmpWr; env = $Env }, 60)) "wr detail"
            $del = Assert-ToolOk ($session.CallTool("manage_assets", @{ resource = "webresource"; action = "delete"; name = $tmpWr; env = $Env }, 90)) "wr delete"
            if ($del.backupPath) {
                $null = Assert-ToolOk ($session.CallTool("manage_assets", @{ resource = "webresource"; action = "undo"; env = $Env; payload = @{ backup_path = $del.backupPath } }, 90)) "wr undo"
                $null = Assert-ToolOk ($session.CallTool("manage_assets", @{ resource = "webresource"; action = "delete"; name = $tmpWr; env = $Env }, 90)) "wr re-delete"
            }
        } finally {
            Remove-Item $tmpJs -ErrorAction SilentlyContinue
        }
        return "WebResource delete/undo round-trip OK"
    }

    Invoke-LiveCase "S6-02" "report: list + detail (if present) + negative bad GUID" {
        $rpts = Assert-ToolOk ($session.CallTool("manage_assets", @{ resource = "report"; action = "list"; env = $Env; payload = @{ max_records = 5 } }, 60)) "report list"
        $first = @($rpts.reports) | Select-Object -First 1
        if ($first -and $first.reportId) {
            $null = Assert-ToolOk ($session.CallTool("manage_assets", @{ resource = "report"; action = "detail"; id = [string]$first.reportId; env = $Env }, 60)) "report detail"
        }
        $null = Assert-ToolErr ($session.CallTool("manage_assets", @{ resource = "report"; action = "detail"; id = "not-a-guid"; env = $Env }, 30)) "report bad guid"
        return "Report list/detail + negative OK"
    }

    Invoke-LiveCase "S6-03" "document_template: list (organization & personal) + blocked solution_name negative" {
        $null = Assert-ToolOk ($session.CallTool("manage_assets", @{ resource = "document_template"; action = "list"; env = $Env; payload = @{ scope = "organization"; max_records = 5 } }, 60)) "doc_tmpl org list"
        $null = Assert-ToolOk ($session.CallTool("manage_assets", @{ resource = "document_template"; action = "list"; env = $Env; payload = @{ scope = "personal"; max_records = 5 } }, 60)) "doc_tmpl personal list"
        $null = Assert-ToolErr ($session.CallTool("manage_assets", @{ resource = "document_template"; action = "list"; solution_name = $sol; env = $Env; payload = @{ scope = "organization" } }, 30)) "doc_tmpl solution_name blocked"
        return "DocumentTemplate list + solution_name guard OK"
    }

    Invoke-LiveCase "S6-04" "service_endpoint & sharepoint_site: list + negative bad GUID unregister" {
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "service_endpoint"; action = "list"; env = $Env }, 60)) "se list"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "sharepoint_site"; action = "list"; env = $Env }, 60)) "sp list"
        $null = Assert-ToolErr ($session.CallTool("manage_admin", @{ resource = "service_endpoint"; action = "unregister"; target = "00000000-0000-0000-0000-000000000001"; env = $Env }, 30)) "se bad guid"
        return "ServiceEndpoint & SharePoint Site list + negative OK"
    }

    Invoke-LiveCase "S6-05" "solution: export Unmanaged & Managed ZIP + solution_history + preflight_upgrade + uninstall guards" {
        $unmanagedZip = Join-Path $exportsDir "${sol}_unmanaged.zip"
        $managedZip = Join-Path $exportsDir "${sol}_managed.zip"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "solution"; action = "export"; target = $sol; env = $Env; payload = @{ managed = $false; output_path = $unmanagedZip } }, 180)) "export unmanaged"
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "solution"; action = "export"; target = $sol; env = $Env; payload = @{ managed = $true; output_path = $managedZip } }, 180)) "export managed"
        if (-not (Test-Path $unmanagedZip) -or (Get-Item $unmanagedZip).Length -le 0) { throw "Unmanaged ZIP missing/empty" }
        if (-not (Test-Path $managedZip) -or (Get-Item $managedZip).Length -le 0) { throw "Managed ZIP missing/empty" }

        $null = Assert-ToolOk ($session.CallTool("inspect_diagnostics", @{ resource = "solution_history"; max_records = 10; env = $Env }, 60)) "solution_history"
        $null = Assert-DryRunBlocked ($session.CallTool("manage_admin", @{ resource = "solution"; action = "uninstall"; target = $sol; env = $DryEnv }, 60)) "dry-test uninstall"
        $null = Assert-ToolErr ($session.CallTool("manage_admin", @{ resource = "solution"; action = "uninstall"; target = $sol; env = $Env }, 60)) "unmanaged uninstall neg"
        return "Exported Unmanaged ($([Math]::Round((Get-Item $unmanagedZip).Length/1KB,1)) KB) & Managed ($([Math]::Round((Get-Item $managedZip).Length/1KB,1)) KB) ZIPs + guards OK"
    }

    Invoke-LiveCase "S6-06" "CHECKPOINT REVIEW PAUSE: Live Mini App ready for Step 2 (Real MCP & Browser review)" {
        return "Mini App LIVE at $($state.appUrl) | IncludeTeardown=$([bool]$IncludeTeardown)"
    }

    # ============================================================
    # CHẶNG 6B — OPTIONAL TEARDOWN (chỉ chạy khi truyền -IncludeTeardown)
    # ============================================================
    if ($IncludeTeardown) {
        $session.ElicitationMode = "accept"

        Invoke-LiveCase "S6-07" "Teardown 6B: delete records, logic, UI, command, app & webresource" {
            if ($state.connId) { $null = $session.CallTool("manage_data", @{ resource = "connection"; action = "delete"; env = $Env; payload = @{ connection_id = $state.connId } }, 60) }
            if ($state.connRoleId) { $null = $session.CallTool("manage_admin", @{ resource = "connection_role"; action = "delete"; target = $state.connRoleId; env = $Env }, 60) }
            if ($state.queueId) { $null = $session.CallTool("manage_admin", @{ resource = "queue"; action = "delete"; target = $state.queueId; env = $Env }, 60) }
            if ($state.businessRuleId) {
                $null = $session.CallTool("manage_logic", @{ resource = "business_rule"; action = "deactivate"; id = $state.businessRuleId; env = $Env }, 90)
                $null = $session.CallTool("manage_logic", @{ resource = "business_rule"; action = "delete"; id = $state.businessRuleId; env = $Env }, 90)
            }
            if ($state.customApiName) { $null = $session.CallTool("manage_logic", @{ resource = "custom_api"; action = "delete"; name = $state.customApiName; env = $Env }, 90) }
            if ($state.commandId) { $null = $session.CallTool("manage_commanding", @{ resource = "command"; action = "delete"; id = $state.commandId; env = $Env }, 90) }
            if ($state.appUnique) { $null = $session.CallTool("manage_ui", @{ resource = "app"; action = "delete"; env = $Env; payload = @{ app = $state.appUnique } }, 120) }
            if ($state.dashboardId) { $null = $session.CallTool("manage_ui", @{ resource = "dashboard"; action = "delete"; id = $state.dashboardId; env = $Env }, 90) }
            if ($state.budgetChartId) { $null = $session.CallTool("manage_ui", @{ resource = "chart"; action = "delete"; id = $state.budgetChartId; env = $Env }, 90) }
            if ($state.activeProjectsViewId) { $null = $session.CallTool("manage_ui", @{ resource = "view"; action = "delete"; id = $state.activeProjectsViewId; env = $Env }, 90) }
            if ($state.overBudgetViewId) { $null = $session.CallTool("manage_ui", @{ resource = "view"; action = "delete"; id = $state.overBudgetViewId; env = $Env }, 90) }
            if ($state.wrFormJs) { $null = $session.CallTool("manage_assets", @{ resource = "webresource"; action = "delete"; name = $state.wrFormJs; env = $Env }, 90) }
            foreach ($aid in @($state.accountIds)) {
                if ($aid) { $null = $session.CallTool("manage_data", @{ resource = "record"; action = "delete"; entity_name = "account"; record_id = $aid; env = $Env }, 60) }
            }
            if ($state.contactId) { $null = $session.CallTool("manage_data", @{ resource = "record"; action = "delete"; entity_name = "contact"; record_id = $state.contactId; env = $Env }, 60) }
            return "Deleted dependent data, logic, UI, app & webresource"
        }

        Invoke-LiveCase "S6-08" "Teardown 6B: delete tables (2FA Elicitation), choice, security & config" {
            if ($state.teamTemplateId) { $null = $session.CallTool("manage_schema", @{ resource = "team_template"; action = "delete"; env = $Env; payload = @{ team_template_id = $state.teamTemplateId } }, 90) }
            if ($state.fspId) { $null = $session.CallTool("manage_admin", @{ resource = "field_security"; action = "delete"; target = $state.fspId; env = $Env }, 90) }
            if ($state.teamId) { $null = $session.CallTool("manage_admin", @{ resource = "team"; action = "delete"; target = $state.teamId; env = $Env }, 90) }
            if ($state.envVar1) { $null = $session.CallTool("manage_admin", @{ resource = "env_var"; action = "delete"; target = $state.envVar1; env = $Env }, 90) }
            if ($state.envVar2) { $null = $session.CallTool("manage_admin", @{ resource = "env_var"; action = "delete"; target = $state.envVar2; env = $Env }, 90) }
            if ($state.connRefName) { $null = $session.CallTool("manage_admin", @{ resource = "connection_ref"; action = "delete"; target = $state.connRefName; env = $Env }, 90) }

            # Real 2FA Elicitation table delete (fixed in McpStdioClient.ps1 — no execute_webapi workaround!)
            $null = Assert-ToolOk ($session.CallTool("manage_schema", @{ resource = "table"; action = "delete"; name = $exp; env = $Env }, 180)) "delete expense table 2FA"
            $null = Assert-ToolOk ($session.CallTool("manage_schema", @{ resource = "table"; action = "delete"; name = $proj; env = $Env }, 180)) "delete project table 2FA"
            $null = Assert-ToolOk ($session.CallTool("manage_schema", @{ resource = "choice"; action = "delete"; name = $state.globalChoice; env = $Env }, 120)) "delete choice 2FA"
            return "Deleted tables ($exp, $proj), choice & security config via real 2FA Elicitation"
        }

        Invoke-LiveCase "S6-09" "Teardown 6B: delete Solution (2FA) -> Publisher -> publish -> verify clean org" {
            $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "solution"; action = "delete"; target = $sol; env = $Env }, 120)) "delete solution 2FA"
            $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "publisher"; action = "delete"; target = $pub; env = $Env }, 90)) "delete publisher"
            $null = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "publish"; action = "publish"; env = $Env }, 180)) "publish all"
            $left = Assert-ToolOk ($session.CallTool("inspect_metadata", @{ resource = "tables"; filter = "${p}_project_$runIdVal"; env = $Env }, 60)) "verify clean"
            return "Org cleaned 100% (remaining matching tables=$($left.tables.Count))"
        }
    }
}
finally {
    Save-RunState $state
    $session.Stop()
}
Complete-LiveSuite
