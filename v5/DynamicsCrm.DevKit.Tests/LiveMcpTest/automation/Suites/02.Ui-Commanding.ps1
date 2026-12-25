param(
    [string]$WorkspaceRoot = (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent),
    [string]$RunId = "",
    [string]$Env = "live-test",
    [string]$DryEnv = "dry-test",
    [switch]$StopOnFail
)

$ErrorActionPreference = "Stop"
. (Join-Path (Split-Path $PSScriptRoot -Parent) "TestHarness.ps1")

Initialize-LiveSuite -Code "02" -Name "Mini App UI & Commanding (S2-01..S2-11)" -RunId $RunId -WorkspaceRoot $WorkspaceRoot -StopOnFail ([bool]$StopOnFail)
$state = Get-RunState
$p = $state.prefix
$sol = $state.solutionUnique
$proj = $state.projectTable
$exp = $state.expenseTable
$runIdVal = $state.runId

$session = [McpStdioSession]::new()
try {
    $session.Start($WorkspaceRoot, @("live-auto-02"))
    $null = $session.Initialize($true)
    Register-LiveSession $session

    Invoke-LiveCase "S2-01" "webresource (JS) + Main Forms (Project w/ Subgrid & event, Expense)" {
        $tmpJs = Join-Path ([System.IO.Path]::GetTempPath()) "project_form_$runIdVal.js"
        $jsBody = @"
var DevKitProjectForm = (function () {
    function onLoad(executionContext) {
        var formContext = executionContext.getFormContext();
        if (formContext && formContext.ui) {
            formContext.ui.clearFormNotification("devkit_info");
        }
    }
    return { onLoad: onLoad };
})();
"@
        [System.IO.File]::WriteAllText($tmpJs, $jsBody, [System.Text.UTF8Encoding]::new($false))
        $wr = Assert-ToolOk ($session.CallTool("manage_assets", @{
            resource = "webresource"; action = "create"; name = $state.wrFormJs; solution_name = $sol; env = $Env
            payload  = @{ display_name = "Project Form Script"; type = "js"; file_path = $tmpJs; publish = $true }
        }, 120)) "create js wr"
        $state.wrFormJsId = if ($wr.webResourceId) { [string]$wr.webResourceId } else { [string]$wr.id }
        Remove-Item $tmpJs -ErrorAction SilentlyContinue

        $pForms = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "form"; action = "list"; entity_name = $proj; env = $Env }, 60)) "proj forms"
        $pMain = $pForms.forms | Where-Object { $_.formType -eq 2 } | Select-Object -First 1
        $state.mainProjectFormId = [string]$pMain.formId

        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "form"; action = "update"; entity_name = $proj; id = $pMain.formId; env = $Env
            payload  = @{
                operations = @(
                    @{ action = "manage_tab"; manage_action = "add"; name = "tab_financials"; label = "Financials"; columns = 2; sections = @(
                        @{ name = "sec_fin_left"; label = "Summary"; tab_column = 1 },
                        @{ name = "sec_fin_right"; label = "Expenses"; tab_column = 2 }
                    ) },
                    @{ action = "manage_fields"; manage_action = "add"; tab = "tab_financials"; section = "sec_fin_left"; fields = @(
                        @{ field = "${p}_code" },
                        @{ field = "${p}_status" },
                        @{ field = "${p}_isvip" },
                        @{ field = "${p}_customerid" },
                        @{ field = "${p}_budget" },
                        @{ field = "${p}_totalspent" },
                        @{ field = "${p}_contingency" },
                        @{ field = "${p}_charter" },
                        @{ field = "${p}_secretcode" },
                        @{ field = "${p}_notes" }
                    ) },
                    @{ action = "manage_subgrid"; manage_action = "add"; tab = "tab_financials"; section = "sec_fin_right"; control_id = "Subgrid_Expenses"; label = "Project Expenses"; target_entity = $exp; relationship = $state.relProjectExpense; rows_per_page = 10; rowspan = 6 },
                    @{ action = "manage_library"; manage_action = "add"; library_name = $state.wrFormJs },
                    @{ action = "manage_event"; manage_action = "add"; event_name = "onload"; library_name = $state.wrFormJs; function_name = "DevKitProjectForm.onLoad"; pass_execution_context = $true; enabled = $true }
                )
            }
        }, 180)) "update project form"

        $eForms = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "form"; action = "list"; entity_name = $exp; env = $Env }, 60)) "exp forms"
        $eMain = $eForms.forms | Where-Object { $_.formType -eq 2 } | Select-Object -First 1
        $state.mainExpenseFormId = [string]$eMain.formId

        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "form"; action = "update"; entity_name = $exp; id = $eMain.formId; env = $Env
            payload  = @{
                operations = @(
                    @{ action = "manage_tab"; manage_action = "add"; name = "tab_expense"; label = "Expense Details"; columns = 1; sections = @(
                        @{ name = "sec_exp_main"; label = "Details"; tab_column = 1 }
                    ) },
                    @{ action = "manage_fields"; manage_action = "add"; tab = "tab_expense"; section = "sec_exp_main"; fields = @(
                        @{ field = "${p}_expcode" },
                        @{ field = "${p}_projectid" },
                        @{ field = "${p}_amount" },
                        @{ field = "${p}_category" },
                        @{ field = "${p}_justification" },
                        @{ field = "${p}_notes" }
                    ) }
                )
            }
        }, 180)) "update expense form"

        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "form"; action = "detail"; entity_name = $proj; id = $pMain.formId; env = $Env; payload = @{ include_formxml = $true } }, 60)) "form readback"
        Save-RunState $state
        return "JS WR + Project Form (Subgrid+Event) + Expense Form updated OK"
    }

    Invoke-LiveCase "S2-02" "form [Isolated]: copy -> order -> state -> roles -> delete -> undo -> delete + dry-test" {
        $cp = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "form"; action = "copy"; id = $state.mainProjectFormId; solution_name = $sol; env = $Env
            payload  = @{ new_name = "${p}_tmp_form_$runIdVal" }
        }, 90)) "form copy"
        $cpId = [string]$cp.formId

        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "form"; action = "set_order"; entity_name = $proj; env = $Env; payload = @{ form_ids = @($state.mainProjectFormId, $cpId); form_type = 2 } }, 90)) "set_order"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "form"; action = "set_roles"; id = $cpId; env = $Env; payload = @{ is_fallback = $true } }, 90)) "set_roles"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "form"; action = "get_roles"; id = $cpId; env = $Env }, 60)) "get_roles"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "form"; action = "set_state"; id = $cpId; env = $Env; payload = @{ state = "inactive" } }, 90)) "set_state inactive"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "form"; action = "set_state"; id = $cpId; env = $Env; payload = @{ state = "active" } }, 90)) "set_state active"

        $null = Assert-DryRunBlocked ($session.CallTool("manage_ui", @{ resource = "form"; action = "delete"; id = $cpId; env = $DryEnv }, 60)) "dry-test form delete"
        $del = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "form"; action = "delete"; id = $cpId; env = $Env }, 90)) "form delete"
        if ($del.backupPath) {
            $und = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "form"; action = "undo"; env = $Env; payload = @{ backup_path = $del.backupPath } }, 120)) "form undo"
            $restoredId = if ($und.formId) { [string]$und.formId } else { $cpId }
            $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "form"; action = "delete"; id = $restoredId; env = $Env }, 90)) "form re-delete"
        }
        return "Isolated Form copy/order/roles/state/delete/undo/cleanup OK"
    }

    Invoke-LiveCase "S2-03" "dialog [Isolated]: list -> create -> detail -> copy -> delete + negative guards" {
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "dialog"; action = "list"; env = $Env; payload = @{ max_records = 10 } }, 60)) "dialog list"
        $spec = @{
            tabs = @(
                @{
                    name = "tab_main"; label = "Confirm"
                    sections = @(
                        @{
                            name = "sec_main"; label = "Info"
                            controls = @(
                                @{ kind = "label"; id = "lbl_msg"; label = "DevKit Live Automation Dialog" },
                                @{ kind = "button"; id = "btn_ok"; label = "OK" }
                            )
                        }
                    )
                }
            )
        }
        $dlg = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "dialog"; action = "create"; name = "${p}_tmp_dialog_$runIdVal"; solution_name = $sol; env = $Env
            payload  = @{ spec = $spec; description = "Temp automation dialog" }
        }, 120)) "dialog create"
        $dlgId = [string]$dlg.formId
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "dialog"; action = "detail"; id = $dlgId; env = $Env; payload = @{ include_spec = $true } }, 60)) "dialog detail"
        $cpDlg = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "dialog"; action = "copy"; id = $dlgId; solution_name = $sol; env = $Env; payload = @{ new_name = "${p}_tmp_dialog_cp_$runIdVal" } }, 90)) "dialog copy"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "dialog"; action = "delete"; id = [string]$cpDlg.formId; env = $Env }, 90)) "dialog copy delete"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "dialog"; action = "delete"; id = $dlgId; env = $Env }, 90)) "dialog delete"
        $null = Assert-ToolErr ($session.CallTool("manage_ui", @{ resource = "dialog"; action = "set_state"; id = $dlgId; env = $Env; payload = @{ state = "inactive" } }, 30)) "dialog set_state neg"
        return "Dialog CRUD/copy/delete + negative guard OK"
    }

    Invoke-LiveCase "S2-04" "view: System Views (Active Projects, Over-Budget) + Personal View [Isolated]" {
        $fxActive = "<fetch><entity name='$proj'><attribute name='${p}_code'/><attribute name='${p}_name'/><attribute name='${p}_status'/><attribute name='${p}_budget'/><attribute name='${p}_totalspent'/><attribute name='${p}_isvip'/><filter type='and'><condition attribute='statecode' operator='eq' value='0'/></filter></entity></fetch>"
        $v1 = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "view"; action = "create"; entity_name = $proj; name = "Active Projects"; solution_name = $sol; env = $Env
            payload  = @{ fetchxml = $fxActive; query_type = 0 }
        }, 120)) "create Active Projects"
        $state.activeProjectsViewId = [string]$v1.viewId

        $fxOver = "<fetch><entity name='$proj'><attribute name='${p}_code'/><attribute name='${p}_name'/><attribute name='${p}_budget'/><attribute name='${p}_totalspent'/><filter type='and'><condition attribute='${p}_budget' operator='gt' value='0'/></filter></entity></fetch>"
        $v2 = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "view"; action = "create"; entity_name = $proj; name = "Over-Budget Projects"; solution_name = $sol; env = $Env
            payload  = @{ fetchxml = $fxOver; query_type = 0 }
        }, 120)) "create Over-Budget"
        $state.overBudgetViewId = [string]$v2.viewId

        # Personal View [Isolated]
        $pv = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "view"; action = "create"; entity_name = $proj; name = "${p}_tmp_my_projects"; env = $Env
            payload  = @{ is_personal_view = $true; fetchxml = $fxActive }
        }, 90)) "create personal view"
        $pvId = [string]$pv.viewId
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "view"; action = "list_shares"; id = $pvId; env = $Env; payload = @{ is_personal_view = $true } }, 60)) "pv list_shares"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "view"; action = "delete"; id = $pvId; env = $Env; payload = @{ is_personal_view = $true } }, 90)) "pv delete"

        Save-RunState $state
        return "2 System Views kept + Personal View lifecycle OK"
    }

    Invoke-LiveCase "S2-05" "chart: System Chart (Budget by Status) + Personal Chart [Isolated]" {
        $ch = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "chart"; action = "create"; entity_name = $proj; name = "Budget by Status"; solution_name = $sol; env = $Env
            payload  = @{ chart_type = "Column"; group_by_column = "${p}_status"; aggregate_column = "${p}_budget"; aggregate_type = "sum" }
        }, 120)) "system chart"
        $state.budgetChartId = [string]$ch.chartId

        $pch = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "chart"; action = "create"; entity_name = $proj; name = "${p}_tmp_pchart_$runIdVal"; env = $Env
            payload  = @{ scope = "personal"; chart_type = "Column"; group_by_column = "${p}_status"; aggregate_column = "${p}_budget"; aggregate_type = "sum" }
        }, 90)) "personal chart"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "chart"; action = "delete"; id = [string]$pch.chartId; env = $Env; payload = @{ scope = "personal" } }, 90)) "del personal chart"

        $null = Assert-ToolErr ($session.CallTool("manage_ui", @{
            resource = "chart"; action = "create"; entity_name = $proj; name = "${p}_bad_chart"; env = $Env
            payload  = @{ scope = "personal"; datadescription = "<broken" }
        }, 30)) "bad datadescription"

        Save-RunState $state
        return "System Chart kept + Personal Chart lifecycle OK"
    }

    Invoke-LiveCase "S2-06" "dashboard: Project Executive Overview + roles + Personal Dashboard [Isolated]" {
        $dash = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "dashboard"; action = "create"; name = "Project Executive Overview"; solution_name = $sol; env = $Env
            payload  = @{
                kind   = "standard"
                layout = "2_column_regular"
                tiles  = @(
                    @{ kind = "view"; entity_name = $proj; view_id = $state.activeProjectsViewId; label = "Active Projects" },
                    @{ kind = "chart"; entity_name = $proj; view_id = $state.activeProjectsViewId; chart_id = $state.budgetChartId; label = "Budget by Status" }
                )
            }
        }, 120)) "system dashboard"
        $state.dashboardId = [string]$dash.dashboardId

        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "dashboard"; action = "get_roles"; id = $state.dashboardId; env = $Env }, 60)) "dash get_roles"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "dashboard"; action = "set_roles"; id = $state.dashboardId; env = $Env; payload = @{ is_fallback = $true } }, 90)) "dash set_roles"

        $pd = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "dashboard"; action = "create"; name = "${p}_tmp_pdash_$runIdVal"; env = $Env
            payload  = @{ scope = "personal"; kind = "standard"; layout = "2_column_regular"; tiles = @(@{ kind = "view"; entity_name = $proj; view_id = $state.activeProjectsViewId; label = "My Projects" }) }
        }, 90)) "personal dash"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "dashboard"; action = "delete"; id = [string]$pd.dashboardId; env = $Env; payload = @{ scope = "personal" } }, 90)) "del personal dash"

        $null = Assert-ToolErr ($session.CallTool("manage_ui", @{
            resource = "dashboard"; action = "create"; name = "BadPbi"; env = $Env
            payload  = @{ kind = "powerbi" }
        }, 30)) "blocked powerbi dash"

        Save-RunState $state
        return "System Dashboard kept + roles + Personal Dashboard OK"
    }

    Invoke-LiveCase "S2-07" "app & sitemap: DevKit Project Tracker + components + navigation + validate" {
        $app = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "app"; action = "create"; solution_name = $sol; env = $Env
            payload  = @{ unique_name = $state.appUnique; display_name = "DevKit Project Tracker"; description = "Live Test Mini App" }
        }, 120)) "app create"
        $state.appId = [string]$app.appId

        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "app"; action = "add_components"; env = $Env
            payload  = @{
                app           = $state.appUnique
                entity_name   = "$proj,$exp,account,contact"
                dashboard_ids = @($state.dashboardId)
                view_ids      = @($state.activeProjectsViewId, $state.overBudgetViewId)
                chart_ids     = @($state.budgetChartId)
            }
        }, 120)) "app add_components"

        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "app"; action = "update_navigation"; env = $Env
            payload  = @{
                app        = $state.appUnique
                operations = @(
                    @{ action = "add_area"; id = "area_main"; title = "Project Tracker" },
                    @{ action = "add_group"; area_id = "area_main"; id = "grp_projects"; title = "Projects & Expenses" },
                    @{ action = "add_item"; area_id = "area_main"; group_id = "grp_projects"; id = "sub_dash"; title = "Overview"; dashboard_id = $state.dashboardId },
                    @{ action = "add_item"; area_id = "area_main"; group_id = "grp_projects"; id = "sub_proj"; title = "Projects"; entity = $proj },
                    @{ action = "add_item"; area_id = "area_main"; group_id = "grp_projects"; id = "sub_exp"; title = "Expenses"; entity = $exp },
                    @{ action = "add_group"; area_id = "area_main"; id = "grp_customers"; title = "Customers" },
                    @{ action = "add_item"; area_id = "area_main"; group_id = "grp_customers"; id = "sub_acc"; title = "Accounts"; entity = "account" },
                    @{ action = "add_item"; area_id = "area_main"; group_id = "grp_customers"; id = "sub_con"; title = "Contacts"; entity = "contact" }
                )
            }
        }, 120)) "app update_navigation"

        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "app"; action = "validate"; env = $Env; payload = @{ app = $state.appUnique } }, 90)) "app validate"
        $smList = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "sitemap"; action = "list"; env = $Env }, 60)) "sitemap list"
        $state.appUrl = "$($state.environmentUrl.TrimEnd('/'))/main.aspx?appid=$($state.appId)"
        Save-RunState $state
        return "App '$($state.appUnique)' ready ($($state.appUrl))"
    }

    Invoke-LiveCase "S2-08" "offline_profile [Isolated]: create -> add_entity -> update -> remove -> delete" {
        $prof = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "offline_profile"; action = "create"; name = "${p}_offline_$runIdVal"; solution_name = $sol; env = $Env
            payload  = @{ description = "Temp offline profile" }
        }, 90)) "offline create"
        $profId = [string]$prof.profileId
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "offline_profile"; action = "add_entity"; id = $profId; entity_name = $proj; env = $Env; payload = @{ criteria = "all_records" } }, 90)) "offline add_entity"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "offline_profile"; action = "update_profile"; id = $profId; env = $Env; payload = @{ description = "Updated offline profile" } }, 90)) "offline update_profile"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "offline_profile"; action = "remove_entity"; id = $profId; entity_name = $proj; env = $Env }, 90)) "offline remove_entity"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "offline_profile"; action = "delete"; id = $profId; env = $Env }, 90)) "offline delete"
        return "Offline profile full lifecycle OK"
    }

    Invoke-LiveCase "S2-09" "theme [Isolated]: list -> create_classic -> detail -> get_modern -> delete" {
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "theme"; action = "list"; env = $Env }, 60)) "theme list"
        $th = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "theme"; action = "create_classic"; name = "${p}_theme_$runIdVal"; env = $Env
            payload  = @{ colors = @{ navbarbackgroundcolor = "#10598d" } }
        }, 90)) "theme create_classic"
        $thId = [string]$th.themeId
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "theme"; action = "detail"; id = $thId; env = $Env }, 60)) "theme detail"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "theme"; action = "get_modern"; env = $Env }, 60)) "theme get_modern"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "theme"; action = "delete"; id = $thId; env = $Env }, 90)) "theme delete"
        return "Theme classic CRUD + get_modern OK"
    }

    Invoke-LiveCase "S2-10" "ribbon: detail -> negative bad operation" {
        $null = Assert-ToolOk ($session.CallTool("manage_commanding", @{ resource = "ribbon"; action = "detail"; entity_name = $proj; env = $Env }, 90)) "ribbon detail"
        $null = Assert-ToolErr ($session.CallTool("manage_commanding", @{
            resource = "ribbon"; action = "update"; entity_name = $proj; env = $Env
            payload  = @{ operations = @(@{ action = "bogus_ribbon_op" }) }
        }, 60)) "ribbon bad op"
        return "Ribbon detail + validation guard OK"
    }

    Invoke-LiveCase "S2-11" "command: list -> create (Recalculate Summary) -> detail -> update" {
        $null = Assert-ToolOk ($session.CallTool("manage_commanding", @{ resource = "command"; action = "list"; entity_name = $proj; env = $Env; payload = @{ app_id = $state.appId } }, 60)) "cmd list"
        $cmd = Assert-ToolOk ($session.CallTool("manage_commanding", @{
            resource = "command"; action = "create"; entity_name = $proj; solution_name = $sol; env = $Env
            payload  = @{
                app_id       = $state.appId
                location     = "main_grid"
                label        = "Recalculate Summary"
                onclick_type = "none"
                sequence     = 50
            }
        }, 120)) "cmd create"
        $cmdId = [string]$cmd.commandId
        $state.commandId = $cmdId
        $null = Assert-ToolOk ($session.CallTool("manage_commanding", @{ resource = "command"; action = "detail"; id = $cmdId; env = $Env }, 60)) "cmd detail"
        $null = Assert-ToolOk ($session.CallTool("manage_commanding", @{ resource = "command"; action = "update"; id = $cmdId; env = $Env; payload = @{ tooltip_title = "Recalculate project totals" } }, 90)) "cmd update"
        Save-RunState $state
        return "Modern Command created & updated ($cmdId)"
    }
}
finally {
    Save-RunState $state
    $session.Stop()
}
Complete-LiveSuite
