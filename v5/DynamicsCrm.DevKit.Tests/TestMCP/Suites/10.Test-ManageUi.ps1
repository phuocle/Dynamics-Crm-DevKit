param([string]$WorkDir = (Split-Path $PSScriptRoot -Parent), [string]$Env = "mcp-0")
$ErrorActionPreference = "Stop"
. (Join-Path $WorkDir "TestHarness.ps1")

Initialize-LiveSuite "10" "manage_ui (form, view, chart, dashboard, theme, app)"
$stamp = (Get-Date).ToString("HHmmss")
$pubPrefix = "dks"
$solUnique = "DevKitUi_$stamp"
$tableLogical = "${pubPrefix}_ui$stamp"
$appUnique = "${pubPrefix}_UiApp$stamp"
$wrName = "${pubPrefix}_/ui_smoke_$stamp.html"
$state = @{ SolCreated = $false; TableCreated = $false; AppId = $null; WrId = $null; MainFormId = $null }

$session = [McpStdioSession]::new()
try {
    $session.Start($WorkDir, @("devkit-live-10"))
    $null = $session.Initialize($true)
    Register-LiveSession $session

    Invoke-LiveCase "10.01" "Setup temp solution, table, columns (decimal/datetime/lookup) & HTML webresource" {
        $pub = Ensure-SmokePublisher -Session $session -Env $Env -Prefix $pubPrefix
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "solution"; action = "create"; env = $Env
            payload  = @{ unique_name = $solUnique; display_name = "DevKit UI $stamp"; publisher = $pub; version = "1.0.0.0"; dry_run = $false }
        }, 60)) "sol"
        $state.SolCreated = $true

        $tbl = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "table"; action = "create"; solution_name = $solUnique; env = $Env
            payload  = @{ display_name = "UI Smoke $stamp"; display_collection_name = "UI Smokes $stamp"; schema_name = $tableLogical; ownership_type = "User"; primary_attribute_display_name = "Name" }
        }, 180)) "table"
        $state.TableCreated = $true
        if ($tbl.logicalName) { $script:tableLogical = $tbl.logicalName }

        $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "column"; action = "create"; entity_name = $tableLogical; name = "${pubPrefix}_amount"; solution_name = $solUnique; env = $Env
            payload  = @{ display_name = "Amount"; attribute_type = "decimal"; min_value = 0; max_value = 100000; precision = 2 }
        }, 120)) "amount"

        $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "column"; action = "create"; entity_name = $tableLogical; name = "${pubPrefix}_duedate"; solution_name = $solUnique; env = $Env
            payload  = @{ display_name = "Due Date"; attribute_type = "datetime" }
        }, 120)) "due"

        $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "column"; action = "create"; entity_name = $tableLogical; name = "${pubPrefix}_account"; solution_name = $solUnique; env = $Env
            payload  = @{ display_name = "Account"; attribute_type = "lookup"; lookup_target = "account" }
        }, 120)) "lookup"

        $tmpHtml = Join-Path $env:TEMP "ui_smoke_$stamp.html"
        Set-Content -Path $tmpHtml -Value "<html><body>UI Smoke</body></html>" -Encoding UTF8
        $state.TmpHtml = $tmpHtml
        $wr = Assert-ToolOk ($session.CallTool("manage_assets", @{
            resource = "webresource"; action = "create"; name = $wrName; solution_name = $solUnique; env = $Env
            payload  = @{ display_name = "UI Smoke HTML $stamp"; type = "html"; file_path = $tmpHtml }
        }, 90)) "wr create"
        $state.WrId = if ($wr.webResourceId) { $wr.webResourceId } else { $wr.id }

        return "table='$tableLogical', wr='$wrName' ready"
    }

    Invoke-LiveCase "10.02" "form: list -> detail -> navigation_list -> copy -> rename -> set_roles/get_roles -> set_order -> set_state -> create/delete QuickView" {
        $forms = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "form"; action = "list"; entity_name = $tableLogical; env = $Env }, 60)) "list"
        $main = $forms.forms | Where-Object { $_.formType -eq 2 } | Select-Object -First 1
        $state.MainFormId = $main.formId

        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "form"; action = "detail"; entity_name = $tableLogical; id = $main.formId; env = $Env }, 60)) "detail"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "form"; action = "navigation_list"; entity_name = $tableLogical; id = $main.formId; env = $Env }, 60)) "navigation_list"

        $cp = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "form"; action = "copy"; id = $main.formId; solution_name = $solUnique; env = $Env
            payload  = @{ new_name = "UI Main Copy $stamp"; dry_run = $false }
        }, 90)) "copy"

        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "form"; action = "rename"; entity_name = $tableLogical; id = $cp.formId; name = "UI Main Renamed $stamp"; env = $Env
        }, 90)) "rename"

        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "form"; action = "set_roles"; id = $main.formId; env = $Env
            payload  = @{ is_fallback = $true; dry_run = $false }
        }, 90)) "set_roles main fallback"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "form"; action = "set_roles"; id = $cp.formId; env = $Env
            payload  = @{ is_fallback = $true; dry_run = $false }
        }, 90)) "set_roles copy fallback"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "form"; action = "get_roles"; id = $cp.formId; env = $Env }, 60)) "get_roles"

        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "form"; action = "set_order"; entity_name = $tableLogical; env = $Env }, 60)) "set_order discovery"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "form"; action = "set_order"; entity_name = $tableLogical; env = $Env
            payload  = @{ form_ids = @($main.formId, $cp.formId); form_type = 2; dry_run = $true }
        }, 60)) "set_order dry_run"

        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "form"; action = "set_state"; id = $cp.formId; env = $Env
            payload  = @{ state = "inactive"; dry_run = $false }
        }, 90)) "set_state inactive"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "form"; action = "set_state"; id = $cp.formId; env = $Env
            payload  = @{ state = "active"; dry_run = $false }
        }, 90)) "set_state active"

        # Clone existing Quick View FormXML via form create
        $qvExisting = $forms.forms | Where-Object { $_.formType -eq 6 } | Select-Object -First 1
        if ($qvExisting) {
            $qvDet = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "form"; action = "detail"; entity_name = $tableLogical; id = $qvExisting.formId; env = $Env; payload = @{ include_formxml = $true } }, 60)) "qv detail"
            $qvCreated = Assert-ToolOk ($session.CallTool("manage_ui", @{
                resource = "form"; action = "create"; entity_name = $tableLogical; name = "UI QuickView $stamp"; solution_name = $solUnique; env = $Env
                payload  = @{ form_type = 6; formxml = $qvDet.formXml; dry_run = $false }
            }, 120)) "qv create"
            $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "form"; action = "delete"; id = $qvCreated.formId; env = $Env; payload = @{ dry_run = $false } }, 90)) "qv delete"
        }

        $state.CopyFormId = $cp.formId
        return "Form lifecycle (list/detail/nav/copy/rename/roles/order/state/create-qv) OK"
    }

    Invoke-LiveCase "10.03" "form AST: tab/section/fields/header/spacer/iframe/webresource/lookup/timer/kb_search/quick_view + undo + delete" {
        $cpId = $state.CopyFormId
        $upd1 = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "form"; action = "update"; entity_name = $tableLogical; id = $cpId; env = $Env
            payload  = @{
                operations = @(
                    @{ action = "manage_form_properties"; manage_action = "update"; show_image = $false; max_width = 1440; show_navigation_items = $true },
                    @{ action = "manage_tab"; manage_action = "add"; name = "tab_details"; label = "Details"; columns = 2; sections = @(
                        @{ name = "details_sec_left"; label = "Left"; tab_column = 1 },
                        @{ name = "details_sec_right"; label = "Right"; tab_column = 2 }
                    ) },
                    @{ action = "manage_section"; manage_action = "update"; tab = "tab_details"; section = "details_sec_left"; show_bar = $true; cell_label_position = "Top"; label_width = 130 },
                    @{ action = "manage_fields"; manage_action = "add"; tab = "tab_details"; section = "details_sec_left"; fields = @(
                        @{ field = "${pubPrefix}_amount"; label = "Total Amount" },
                        @{ field = "${pubPrefix}_account" },
                        @{ field = "${pubPrefix}_duedate" }
                    ) },
                    @{ action = "manage_fields"; manage_action = "add_header"; fields = @(@{ field = "ownerid" }) },
                    @{ action = "manage_spacer"; manage_action = "add"; tab = "tab_details"; section = "details_sec_left" },
                    @{ action = "manage_iframe"; manage_action = "add"; tab = "tab_details"; section = "details_sec_right"; control_id = "IFRAME_smoke"; url = "https://example.com"; label = "External"; rowspan = 6 },
                    @{ action = "manage_webresource"; manage_action = "add"; tab = "tab_details"; section = "details_sec_right"; webresource_name = $wrName; rowspan = 6 },
                    @{ action = "manage_lookup"; manage_action = "update"; field = "${pubPrefix}_account"; disable_mru = $true; disable_quick_find = $false },
                    @{ action = "manage_timer"; manage_action = "add"; tab = "tab_details"; section = "details_sec_right"; control_id = "SLA_Timer"; failure_time_field = "${pubPrefix}_duedate" },
                    @{ action = "manage_kb_search"; manage_action = "add"; tab = "tab_details"; section = "details_sec_right"; control_id = "KB_Smoke"; number_of_results = 5 }
                )
            }
        }, 180)) "form ast batch 1"

        $backupPath = $upd1.backupPath
        if (-not $backupPath) { throw "Expected backupPath from form update" }

        # Find an account Quick View form to test manage_quick_view + all-record-types manage_subgrid
        $accForms = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "form"; action = "list"; entity_name = "account"; env = $Env; payload = @{ form_type = 6 } }, 60)) "acc qv list"
        $accQv = $accForms.forms | Select-Object -First 1
        if ($accQv) {
            $null = Assert-ToolOk ($session.CallTool("manage_ui", @{
                resource = "form"; action = "update"; entity_name = $tableLogical; id = $cpId; env = $Env
                payload  = @{
                    operations = @(
                        @{ action = "manage_quick_view"; manage_action = "add"; tab = "tab_details"; section = "details_sec_left"; lookup_field = "${pubPrefix}_account"; related_entity = "account"; quick_form_id = $accQv.formId; label = "Account Quick View" },
                        @{ action = "manage_subgrid"; manage_action = "add"; tab = "tab_details"; section = "details_sec_right"; control_id = "Subgrid_Accounts"; label = "All Accounts"; target_entity = "account"; rows_per_page = 5; rowspan = 6 }
                    )
                }
            }, 180)) "form ast batch 2 (qv + subgrid)"
        }

        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "form"; action = "undo"; entity_name = $tableLogical; id = $cpId; env = $Env
            payload  = @{ formxml = $backupPath }
        }, 120)) "form undo"

        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "form"; action = "delete"; id = $cpId; env = $Env; payload = @{ dry_run = $false } }, 90)) "form delete"
        return "FormXML AST (13 operation families) + undo + delete OK"
    }

    Invoke-LiveCase "10.04" "view (system): list -> create -> detail -> update(cell_updates_json) -> rename -> copy -> set_default -> set_state -> bind/update/unbind_control -> undo -> delete" {
        $views = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "view"; action = "list"; entity_name = $tableLogical; env = $Env }, 60)) "view list"
        $origDefault = $views.views | Where-Object { $_.isDefault -eq $true -and $_.queryType -eq 0 } | Select-Object -First 1

        $v = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "view"; action = "create"; entity_name = $tableLogical; name = "UI View $stamp"; solution_name = $solUnique; env = $Env
            payload  = @{
                fetchxml  = "<fetch><entity name='$tableLogical'><attribute name='${pubPrefix}_name' /><attribute name='${pubPrefix}_amount' /></entity></fetch>"
                description = "Initial view"
            }
        }, 90)) "view create"

        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "view"; action = "detail"; entity_name = $tableLogical; id = $v.viewId; env = $Env
            payload  = @{ include_layoutjson = $true }
        }, 60)) "view detail"

        $upd = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "view"; action = "update"; entity_name = $tableLogical; id = $v.viewId; env = $Env
            payload  = @{
                description = "Updated view"
                cell_updates_json = @(@{ cell_name = "${pubPrefix}_amount"; set_attributes = @{ width = "150" } })
            }
        }, 120)) "view update cell"

        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "view"; action = "rename"; entity_name = $tableLogical; id = $v.viewId; name = "UI View Renamed $stamp"; env = $Env
        }, 90)) "view rename"

        $vCopy = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "view"; action = "copy"; id = $v.viewId; solution_name = $solUnique; env = $Env
            payload  = @{ new_name = "UI View Copy $stamp"; description = "Copied"; dry_run = $false }
        }, 90)) "view copy"

        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "view"; action = "set_default"; entity_name = $tableLogical; id = $vCopy.viewId; env = $Env
        }, 90)) "view set_default copy"

        if ($origDefault) {
            $null = Assert-ToolOk ($session.CallTool("manage_ui", @{
                resource = "view"; action = "set_default"; entity_name = $tableLogical; id = $origDefault.viewId; env = $Env
            }, 90)) "view restore default"
        }

        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "view"; action = "set_state"; entity_name = $tableLogical; id = $vCopy.viewId; env = $Env
            payload  = @{ state = "inactive" }
        }, 90)) "view set_state inactive"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "view"; action = "set_state"; entity_name = $tableLogical; id = $vCopy.viewId; env = $Env
            payload  = @{ state = "active" }
        }, 90)) "view set_state active"

        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "view"; action = "bind_control"; entity_name = $tableLogical; id = $v.viewId; env = $Env
            payload  = @{ custom_control_name = "Microsoft.PowerApps.PowerAppsOneGrid"; enable_editing = $true; dry_run = $false }
        }, 120)) "bind_control"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "view"; action = "update_control"; entity_name = $tableLogical; id = $v.viewId; env = $Env
            payload  = @{ custom_control_name = "Microsoft.PowerApps.PowerAppsOneGrid"; enable_grouping = $true; dry_run = $false }
        }, 120)) "update_control"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "view"; action = "unbind_control"; entity_name = $tableLogical; id = $v.viewId; env = $Env
            payload  = @{ dry_run = $false }
        }, 120)) "unbind_control"

        if ($upd.fetchXmlBackupPath -and $upd.layoutXmlBackupPath) {
            $null = Assert-ToolOk ($session.CallTool("manage_ui", @{
                resource = "view"; action = "undo"; entity_name = $tableLogical; id = $v.viewId; env = $Env
                payload  = @{ fetchxml = $upd.fetchXmlBackupPath; layoutxml = $upd.layoutXmlBackupPath }
            }, 120)) "view undo"
        }

        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "view"; action = "delete"; id = $vCopy.viewId; env = $Env; payload = @{ publish = $false; dry_run = $false } }, 90)) "view copy delete"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "view"; action = "delete"; id = $v.viewId; env = $Env; payload = @{ publish = $false; dry_run = $false } }, 90)) "view delete"
        return "System View full lifecycle (12 actions) OK"
    }

    Invoke-LiveCase "10.05" "view (personal): create -> list -> detail -> copy -> delete (Elicitation)" {
        $pv = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "view"; action = "create"; entity_name = $tableLogical; name = "Personal UI View $stamp"; env = $Env
            payload  = @{
                is_personal_view = $true
                fetchxml  = "<fetch><entity name='$tableLogical'><attribute name='${pubPrefix}_name' /></entity></fetch>"
                layoutxml = "<grid name='resultset' object='1' jump='${pubPrefix}_name' select='1' icon='1' preview='1'><row name='result' id='${tableLogical}id'><cell name='${pubPrefix}_name' width='200' /></row></grid>"
            }
        }, 60)) "pv create"

        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "view"; action = "list"; entity_name = $tableLogical; env = $Env; payload = @{ is_personal_view = $true } }, 60)) "pv list"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "view"; action = "detail"; entity_name = $tableLogical; id = $pv.viewId; env = $Env; payload = @{ is_personal_view = $true } }, 60)) "pv detail"

        $pvCopy = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "view"; action = "copy"; id = $pv.viewId; env = $Env
            payload  = @{ is_personal_view = $true; new_name = "Personal UI Copy $stamp"; dry_run = $false }
        }, 60)) "pv copy"

        # Share & Unshare Personal View with default team
        $tq = Assert-ToolOk ($session.CallTool("query_data", @{
            mode = "fetchxml"; max_records = 1; env = $Env
            query = "<fetch><entity name='team'><attribute name='teamid' /><filter><condition attribute='isdefault' operator='eq' value='1' /></filter></entity></fetch>"
        }, 60)) "default team"
        $teamId = $tq.records[0].teamid
        if ($teamId) {
            $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "view"; action = "share"; id = $pv.viewId; env = $Env; payload = @{ team_id = $teamId } }, 60)) "pv share"
            $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "view"; action = "unshare"; id = $pv.viewId; env = $Env; payload = @{ team_id = $teamId } }, 60)) "pv unshare"
        }

        $session.ElicitationMode = "accept"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "view"; action = "delete"; entity_name = $tableLogical; id = $pvCopy.viewId; env = $Env; payload = @{ is_personal_view = $true } }, 60)) "pv copy delete"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "view"; action = "delete"; entity_name = $tableLogical; id = $pv.viewId; env = $Env; payload = @{ is_personal_view = $true } }, 60)) "pv delete"
        return "Personal View create/list/detail/copy/share/unshare/delete OK"
    }

    Invoke-LiveCase "10.06" "chart: create -> list -> detail -> update -> rename -> delete" {
        $ch = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "chart"; action = "create"; entity_name = $tableLogical; name = "UI Chart $stamp"; solution_name = $solUnique; env = $Env
            payload  = @{ chart_type = "column"; group_by_column = "statecode"; aggregate_column = "${pubPrefix}_amount"; aggregate_type = "sum"; publish = $false }
        }, 90)) "chart create"

        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "chart"; action = "list"; entity_name = $tableLogical; env = $Env }, 60)) "chart list"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "chart"; action = "detail"; entity_name = $tableLogical; id = $ch.chartId; env = $Env }, 60)) "chart detail"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "chart"; action = "update"; entity_name = $tableLogical; id = $ch.chartId; env = $Env
            payload  = @{ description = "Updated chart description"; publish = $false }
        }, 90)) "chart update"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "chart"; action = "rename"; entity_name = $tableLogical; id = $ch.chartId; name = "UI Chart Renamed $stamp"; env = $Env
            payload  = @{ publish = $false }
        }, 90)) "chart rename"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "chart"; action = "delete"; entity_name = $tableLogical; id = $ch.chartId; env = $Env; payload = @{ confirmed = $true; publish = $false } }, 90)) "chart del"
        return "Chart create/list/detail/update/rename/delete OK"
    }

    Invoke-LiveCase "10.07" "dashboard (standard + interactive_single dry_run) & theme (list/detail/clone/update/delete/apply_modern)" {
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "dashboard"; action = "list"; env = $Env; payload = @{ kind = "all" } }, 60)) "dash list"
        $dash = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "dashboard"; action = "create"; name = "UI Dash $stamp"; solution_name = $solUnique; env = $Env
            payload  = @{ kind = "standard"; layout = "2_column_regular"; tiles = @(@{ kind = "iframe"; id = "IFRAME_ui"; label = "Web"; url = "https://example.com" }); dry_run = $false }
        }, 90)) "dash create"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "dashboard"; action = "detail"; id = $dash.dashboardId; env = $Env }, 60)) "dash detail"
        $dashUpd = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "dashboard"; action = "update"; id = $dash.dashboardId; env = $Env
            payload  = @{ kind = "standard"; layout = "2_column_regular"; tiles = @(@{ kind = "iframe"; id = "IFRAME_ui2"; label = "Web 2"; url = "https://example.org" }); dry_run = $false }
        }, 90)) "dash update"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "dashboard"; action = "rename"; id = $dash.dashboardId; name = "UI Dash Renamed $stamp"; env = $Env
            payload  = @{ dry_run = $false }
        }, 90)) "dash rename"
        if ($dashUpd.backupPath) {
            $null = Assert-ToolOk ($session.CallTool("manage_ui", @{
                resource = "dashboard"; action = "undo"; id = $dash.dashboardId; env = $Env
                payload  = @{ formxml = $dashUpd.backupPath; dry_run = $false }
            }, 90)) "dash undo"
        }
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "dashboard"; action = "delete"; id = $dash.dashboardId; env = $Env; payload = @{ dry_run = $false } }, 90)) "dash del"

        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "dashboard"; action = "create"; entity_name = $tableLogical; name = "UI Interactive $stamp"; env = $Env
            payload  = @{ kind = "interactive_single"; filter_by_column = "createdon"; timeframe = "ThisMonth"; dry_run = $true }
        }, 60)) "dash interactive_single dry_run"

        $themes = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "theme"; action = "list"; env = $Env }, 60)) "theme list"
        $baseId = ($themes.themes | Select-Object -First 1).themeId
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "theme"; action = "detail"; id = $baseId; env = $Env }, 60)) "theme detail"
        $cl = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "theme"; action = "clone"; id = $baseId; env = $Env; payload = @{ new_name = "UI Theme $stamp"; dry_run = $false } }, 60)) "theme clone"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "theme"; action = "update"; id = $cl.themeId; env = $Env; payload = @{ navbar_background_color = "#123456"; dry_run = $false } }, 60)) "theme update"
        $session.ElicitationMode = "accept"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "theme"; action = "delete"; id = $cl.themeId; env = $Env; payload = @{ dry_run = $false } }, 60)) "theme del"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "theme"; action = "apply_modern"; env = $Env; payload = @{ webresource_name = "dks_modern_theme_$stamp"; base_palette_color = "#087f79"; dry_run = $true } }, 60)) "modern theme dry_run"
        return "Dashboard (std+interactive) & Theme (list/detail/clone/update/delete/modern) OK"
    }

    Invoke-LiveCase "10.08" "app: list -> create -> detail -> update -> update_navigation -> add/remove_components -> get/set_roles -> get/set_setting -> validate -> undo" {
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "app"; action = "list"; env = $Env; payload = @{ max_records = 5 } }, 60)) "app list"
        $app = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "app"; action = "create"; solution_name = $solUnique; env = $Env
            payload  = @{ display_name = "UI Smoke App $stamp"; unique_name = $appUnique; description = "Temp live test app" }
        }, 120)) "app create"
        $state.AppId = if ($app.appModuleId) { $app.appModuleId } else { $app.id }

        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "app"; action = "detail"; id = $state.AppId; env = $Env }, 60)) "app detail"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "app"; action = "update"; id = $state.AppId; env = $Env
            payload  = @{ description = "Updated live test app" }
        }, 90)) "app update"

        $nav = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "app"; action = "update_navigation"; id = $state.AppId; env = $Env
            payload  = @{
                operations = @(
                    @{ action = "add_area"; id = "Area_Smoke"; label = "Smoke Area" },
                    @{ action = "add_group"; area = "Area_Smoke"; id = "Group_Smoke"; label = "Smoke Group" },
                    @{ action = "add_item"; area = "Area_Smoke"; group = "Group_Smoke"; id = "sa_smoke"; label = "Smoke Items"; entity = $tableLogical }
                )
            }
        }, 120)) "app nav"

        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "app"; action = "add_components"; id = $state.AppId; entity_name = $tableLogical; env = $Env
            payload  = @{ form_ids = @($state.MainFormId) }
        }, 120)) "app add_components"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "app"; action = "remove_components"; id = $state.AppId; entity_name = $tableLogical; env = $Env
            payload  = @{ form_ids = @($state.MainFormId) }
        }, 120)) "app remove_components"

        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "app"; action = "get_roles"; id = $state.AppId; env = $Env }, 60)) "app get_roles"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "app"; action = "set_roles"; id = $state.AppId; env = $Env
            payload  = @{ role_ids = @() }
        }, 90)) "app set_roles"

        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "app"; action = "get_settings"; id = $state.AppId; env = $Env; payload = @{ max_records = 10 } }, 60)) "app settings"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "app"; action = "set_setting"; id = $state.AppId; env = $Env
            payload  = @{ setting_name = "AllowNotificationsEarlyAccess"; value = $true }
        }, 90)) "app set_setting"

        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "app"; action = "validate"; id = $state.AppId; env = $Env }, 90)) "app validate"

        if ($nav.backupPath) {
            $null = Assert-ToolOk ($session.CallTool("manage_ui", @{
                resource = "app"; action = "undo"; id = $state.AppId; env = $Env
                payload  = @{ operations = $nav.backupPath }
            }, 120)) "app undo"
        }

        return "App full lifecycle (12 actions) OK"
    }

    Invoke-LiveCase "10.09" "offline_profile: list -> detail -> add_entity (dry_run) -> publish (dry_run)" {
        $profs = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "offline_profile"; action = "list"; env = $Env }, 60)) "offline list"
        $first = @($profs.profiles) | Select-Object -First 1
        if ($first -and $first.profileId) {
            $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "offline_profile"; action = "detail"; id = $first.profileId; env = $Env }, 60)) "offline detail"
            $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "offline_profile"; action = "add_entity"; id = $first.profileId; entity_name = $tableLogical; env = $Env; payload = @{ criteria = "all_records"; dry_run = $true } }, 60)) "offline add dry_run"
            $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "offline_profile"; action = "publish"; id = $first.profileId; env = $Env; payload = @{ dry_run = $true } }, 60)) "offline publish dry_run"
            return "offline_profile list/detail/add_entity(dry_run)/publish(dry_run) OK ($($first.name))"
        }
        return "offline_profile list OK (0 profiles provisioned)"
    }
}
finally {
    $session.ElicitationMode = "accept"
    try {
        if ($state.AppId) { $null = $session.CallTool("execute_webapi", @{ method = "DELETE"; url = "appmodules($($state.AppId))"; env = $Env }, 90) }
        if ($state.TableCreated) { $null = $session.CallTool("execute_webapi", @{ method = "DELETE"; url = "EntityDefinitions(LogicalName='$tableLogical')"; env = $Env }, 120) }
        if ($state.WrId) { $null = $session.CallTool("manage_assets", @{ resource = "webresource"; action = "delete"; id = $state.WrId; env = $Env }, 60) }
        if ($state.TmpHtml -and (Test-Path $state.TmpHtml)) { Remove-Item $state.TmpHtml -Force -ErrorAction SilentlyContinue }
        if ($state.SolCreated) { $null = $session.CallTool("manage_admin", @{ resource = "solution"; action = "delete"; target = $solUnique; env = $Env; payload = @{ dry_run = $false } }, 90) }
    } catch { }
    $session.Stop()
}
Complete-LiveSuite $WorkDir
exit 0
