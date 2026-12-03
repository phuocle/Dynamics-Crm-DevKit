param([string]$WorkDir = (Split-Path $PSScriptRoot -Parent), [string]$Env = "mcp-0")
$ErrorActionPreference = "Stop"
. (Join-Path $WorkDir "TestHarness.ps1")

Initialize-LiveSuite "10" "manage_ui (form, view, chart, dashboard, theme, app)"
$stamp = (Get-Date).ToString("HHmmss")
$pubPrefix = "dks"
$solUnique = "DevKitUi_$stamp"
$tableLogical = "${pubPrefix}_ui$stamp"
$appUnique = "${pubPrefix}_UiApp$stamp"
$state = @{ SolCreated = $false; TableCreated = $false; AppId = $null }

$session = [McpStdioSession]::new()
try {
    $session.Start($WorkDir, @("devkit-live-10"))
    $null = $session.Initialize($true)
    Register-LiveSession $session

    Invoke-LiveCase "10.01" "Setup temp solution & table" {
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
        return "table='$tableLogical' ready"
    }

    Invoke-LiveCase "10.02" "form: list -> copy -> update (props/spacer/iframe) -> get_roles -> set_order discovery -> delete" {
        $forms = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "form"; action = "list"; entity_name = $tableLogical; env = $Env }, 60)) "list"
        $main = $forms.forms | Where-Object { $_.formType -eq 2 } | Select-Object -First 1
        $cp = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "form"; action = "copy"; id = $main.formId; solution_name = $solUnique; env = $Env
            payload  = @{ new_name = "UI Main Copy $stamp"; dry_run = $false }
        }, 90)) "copy"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "form"; action = "update"; entity_name = $tableLogical; id = $cp.formId; env = $Env
            payload  = @{ operations = @(@{ action = "manage_form_properties"; manage_action = "update"; show_image = $false; max_width = 1440 }) }
        }, 120)) "update props"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "form"; action = "get_roles"; id = $cp.formId; env = $Env }, 60)) "get_roles"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "form"; action = "set_order"; entity_name = $tableLogical; env = $Env }, 60)) "set_order discovery"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "form"; action = "delete"; id = $cp.formId; env = $Env; payload = @{ dry_run = $false } }, 90)) "delete"
        return "Form copy/update/roles/order/delete OK"
    }

    Invoke-LiveCase "10.03" "view: system create + PowerAppsOneGrid bind/unbind + copy + personal view create/delete" {
        $v = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "view"; action = "create"; entity_name = $tableLogical; name = "UI View $stamp"; solution_name = $solUnique; env = $Env
            payload  = @{
                fetchxml  = "<fetch><entity name='$tableLogical'><attribute name='${pubPrefix}_name' /><attribute name='${pubPrefix}_amount' /></entity></fetch>"
                layoutxml = "<grid name='resultset' object='1' jump='${pubPrefix}_name' select='1' icon='1' preview='1'><row name='result' id='${tableLogical}id'><cell name='${pubPrefix}_name' width='200' /><cell name='${pubPrefix}_amount' width='120' /></row></grid>"
            }
        }, 90)) "view create"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "view"; action = "bind_control"; entity_name = $tableLogical; id = $v.viewId; env = $Env
            payload  = @{ custom_control_name = "Microsoft.PowerApps.PowerAppsOneGrid"; enable_editing = $true; dry_run = $false }
        }, 120)) "bind_control"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "view"; action = "unbind_control"; entity_name = $tableLogical; id = $v.viewId; env = $Env
            payload  = @{ dry_run = $false }
        }, 120)) "unbind_control"
        $pv = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "view"; action = "create"; entity_name = $tableLogical; name = "Personal UI View $stamp"; env = $Env
            payload  = @{
                is_personal_view = $true
                fetchxml  = "<fetch><entity name='$tableLogical'><attribute name='${pubPrefix}_name' /></entity></fetch>"
                layoutxml = "<grid name='resultset' object='1' jump='${pubPrefix}_name' select='1' icon='1' preview='1'><row name='result' id='${tableLogical}id'><cell name='${pubPrefix}_name' width='200' /></row></grid>"
            }
        }, 60)) "pv create"
        $session.ElicitationMode = "accept"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "view"; action = "delete"; entity_name = $tableLogical; id = $pv.viewId; env = $Env
            payload  = @{ is_personal_view = $true }
        }, 60)) "pv delete"
        return "System View + PowerAppsOneGrid + Personal View OK"
    }

    Invoke-LiveCase "10.04" "chart & dashboard & theme full lifecycles" {
        $ch = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "chart"; action = "create"; entity_name = $tableLogical; name = "UI Chart $stamp"; solution_name = $solUnique; env = $Env
            payload  = @{ chart_type = "column"; group_by_column = "statecode"; aggregate_column = "${pubPrefix}_amount"; aggregate_type = "sum"; publish = $false }
        }, 90)) "chart create"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "chart"; action = "delete"; entity_name = $tableLogical; id = $ch.chartId; env = $Env; payload = @{ confirmed = $true; publish = $false } }, 90)) "chart del"

        $dash = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "dashboard"; action = "create"; name = "UI Dash $stamp"; solution_name = $solUnique; env = $Env
            payload  = @{ kind = "standard"; layout = "2_column_regular"; tiles = @(@{ kind = "iframe"; id = "IFRAME_ui"; label = "Web"; url = "https://example.com" }); dry_run = $false }
        }, 90)) "dash create"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "dashboard"; action = "delete"; id = $dash.dashboardId; env = $Env; payload = @{ dry_run = $false } }, 90)) "dash del"

        $themes = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "theme"; action = "list"; env = $Env }, 60)) "theme list"
        $baseId = ($themes.themes | Select-Object -First 1).themeId
        $cl = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "theme"; action = "clone"; id = $baseId; env = $Env; payload = @{ new_name = "UI Theme $stamp"; dry_run = $false } }, 60)) "theme clone"
        $session.ElicitationMode = "accept"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "theme"; action = "delete"; id = $cl.themeId; env = $Env; payload = @{ dry_run = $false } }, 60)) "theme del"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "theme"; action = "apply_modern"; env = $Env; payload = @{ webresource_name = "dks_modern_theme_$stamp"; base_palette_color = "#087f79"; dry_run = $true } }, 60)) "modern theme dry_run"
        return "Chart + Dashboard + Classic/Modern Theme OK"
    }

    Invoke-LiveCase "10.05" "app: list -> create -> detail -> update_navigation -> get_settings -> validate -> cleanup" {
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "app"; action = "list"; env = $Env; payload = @{ max_records = 5 } }, 60)) "app list"
        $app = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "app"; action = "create"; solution_name = $solUnique; env = $Env
            payload  = @{ display_name = "UI Smoke App $stamp"; unique_name = $appUnique; description = "Temp live test app" }
        }, 120)) "app create"
        $state.AppId = if ($app.appModuleId) { $app.appModuleId } else { $app.id }

        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "app"; action = "detail"; id = $state.AppId; env = $Env }, 60)) "app detail"

        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "app"; action = "update_navigation"; id = $state.AppId; env = $Env
            payload  = @{
                operations = @(
                    @{ action = "add_area"; id = "Area_Smoke"; title = "Smoke Area" },
                    @{ action = "add_group"; area = "Area_Smoke"; id = "Group_Smoke"; title = "Smoke Group" },
                    @{ action = "add_item"; area = "Area_Smoke"; group = "Group_Smoke"; id = "sa_smoke"; title = "Smoke Items"; entity = $tableLogical }
                )
            }
        }, 120)) "app nav"

        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "app"; action = "get_settings"; id = $state.AppId; env = $Env; payload = @{ max_records = 10 } }, 60)) "app settings"
        $null = Assert-ToolOk ($session.CallTool("manage_ui", @{ resource = "app"; action = "validate"; id = $state.AppId; env = $Env }, 90)) "app validate"
        return "App '$appUnique' create/nav/settings/validate OK"
    }
}
finally {
    $session.ElicitationMode = "accept"
    try {
        if ($state.AppId) { $null = $session.CallTool("execute_webapi", @{ method = "DELETE"; url = "appmodules($($state.AppId))"; env = $Env }, 90) }
        if ($state.TableCreated) { $null = $session.CallTool("execute_webapi", @{ method = "DELETE"; url = "EntityDefinitions(LogicalName='$tableLogical')"; env = $Env }, 120) }
        if ($state.SolCreated) { $null = $session.CallTool("manage_admin", @{ resource = "solution"; action = "delete"; target = $solUnique; env = $Env; payload = @{ dry_run = $false } }, 90) }
    } catch { }
    $session.Stop()
}
Complete-LiveSuite $WorkDir
