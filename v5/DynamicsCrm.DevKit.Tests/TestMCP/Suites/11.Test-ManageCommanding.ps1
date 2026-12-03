param([string]$WorkDir = (Split-Path $PSScriptRoot -Parent), [string]$Env = "mcp-0")
$ErrorActionPreference = "Stop"
. (Join-Path $WorkDir "TestHarness.ps1")

Initialize-LiveSuite "11" "manage_commanding (classic ribbon & modern command bar appaction deep lifecycle)"
$stamp = (Get-Date).ToString("HHmmss")
$pubPrefix = "dks"
$solUnique = "DevKitCmd_$stamp"
$tableLogical = "${pubPrefix}_cmd$stamp"
$wrName = "${pubPrefix}_/scripts/cmd_$stamp.js"
$appUnique = "${pubPrefix}_CmdApp$stamp"
$state = @{ SolCreated = $false; TableCreated = $false; WrId = $null; AppId = $null; CmdId = $null; FlyoutId = $null }

$session = [McpStdioSession]::new()
try {
    $session.Start($WorkDir, @("devkit-live-11"))
    $null = $session.Initialize($true)
    Register-LiveSession $session

    Invoke-LiveCase "11.01" "Setup temp solution, custom table, JS webresource & MDA app" {
        $pub = Ensure-SmokePublisher -Session $session -Env $Env -Prefix $pubPrefix
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "solution"; action = "create"; env = $Env
            payload  = @{ unique_name = $solUnique; display_name = "DevKit Cmd $stamp"; publisher = $pub; version = "1.0.0.0"; dry_run = $false }
        }, 60)) "sol"
        $state.SolCreated = $true

        $tbl = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "table"; action = "create"; solution_name = $solUnique; env = $Env
            payload  = @{ display_name = "Cmd Smoke $stamp"; display_collection_name = "Cmd Smokes $stamp"; schema_name = $tableLogical; ownership_type = "User"; primary_attribute_display_name = "Name" }
        }, 180)) "table"
        $state.TableCreated = $true
        if ($tbl.logicalName) { $script:tableLogical = $tbl.logicalName }

        $tmpJs = Join-Path $env:TEMP "devkit_cmd_$stamp.js"
        try {
            Set-Content -Path $tmpJs -Value "var CmdSmoke = { run: function() { return true; }, canRun: function() { return true; } };" -Encoding UTF8
            $wr = Assert-ToolOk ($session.CallTool("manage_assets", @{
                resource = "webresource"; action = "create"; name = $wrName; solution_name = $solUnique; env = $Env
                payload  = @{ display_name = "Cmd Script $stamp"; type = "js"; file_path = $tmpJs }
            }, 90)) "wr create"
            $state.WrId = if ($wr.id) { $wr.id } elseif ($wr.webResourceId) { $wr.webResourceId } elseif ($wr.webResource -and $wr.webResource.id) { $wr.webResource.id } else { $wrName }
        } finally {
            if (Test-Path $tmpJs) { Remove-Item $tmpJs -Force }
        }

        $app = Assert-ToolOk ($session.CallTool("manage_ui", @{
            resource = "app"; action = "create"; solution_name = $solUnique; env = $Env
            payload  = @{ display_name = "Cmd Smoke App $stamp"; unique_name = $appUnique; description = "Temp cmd app" }
        }, 120)) "app create"
        $state.AppId = if ($app.appModuleId) { $app.appModuleId } else { $app.id }
        return "table='$tableLogical', wr='$wrName', app='$appUnique'"
    }

    Invoke-LiveCase "11.02" "ribbon: list -> buttons -> detail on custom table" {
        $null = Assert-ToolOk ($session.CallTool("manage_commanding", @{ resource = "ribbon"; action = "list"; entity_name = $tableLogical; env = $Env }, 90)) "ribbon list"
        $null = Assert-ToolOk ($session.CallTool("manage_commanding", @{ resource = "ribbon"; action = "buttons"; entity_name = $tableLogical; env = $Env }, 90)) "ribbon buttons"
        $null = Assert-ToolOk ($session.CallTool("manage_commanding", @{ resource = "ribbon"; action = "detail"; entity_name = $tableLogical; env = $Env }, 90)) "ribbon detail"
        return "ribbon list + buttons + detail OK"
    }

    Invoke-LiveCase "11.03" "ribbon: update (add_button + add_flyout_static) -> undo from backup" {
        $upd = Assert-ToolOk ($session.CallTool("manage_commanding", @{
            resource = "ribbon"; action = "update"; entity_name = $tableLogical; env = $Env
            payload  = @{
                operations = @(
                    @{
                        action          = "add_button"
                        surface         = "form"
                        label           = "Smoke Action"
                        library         = $wrName
                        function        = "CmdSmoke.run"
                        enable_library  = $wrName
                        enable_function = "CmdSmoke.canRun"
                        tooltip_title   = "Smoke Tip"
                        sequence        = 90
                    },
                    @{
                        action  = "add_flyout_static"
                        surface = "main_grid"
                        label   = "Smoke Menu"
                        items   = @(
                            @{
                                label           = "Menu Item 1"
                                library         = $wrName
                                function        = "CmdSmoke.run"
                                enable_library  = $wrName
                                enable_function = "CmdSmoke.canRun"
                            }
                        )
                    }
                )
            }
        }, 180)) "ribbon update"

        $backup = $upd.backupPath
        if ($backup -and (Test-Path $backup)) {
            # Wait for async PublishAll triggered by ribbon update before importing undo
            $undoRes = $null
            for ($attempt = 1; $attempt -le 4; $attempt++) {
                Start-Sleep -Seconds 20
                $undoRes = $session.CallTool("manage_commanding", @{
                    resource = "ribbon"; action = "undo"; entity_name = $tableLogical; env = $Env
                    payload  = @{ ribbonxml = $backup }
                }, 180)
                if ($undoRes.isError -ne $true) { break }
                $errTxt = ($undoRes.content | ForEach-Object { $_.text }) -join " "
                if ($errTxt -notlike "*0x80071151*" -and $errTxt -notlike "*PublishAll*") { break }
            }
            $null = Assert-ToolOk $undoRes "ribbon undo"
            return "add_button + add_flyout_static + undo OK"
        }
        return "add_button + add_flyout_static OK (no backup undo needed)"
    }

    Invoke-LiveCase "11.04" "command: list -> create (app scope) -> detail -> update -> hide -> show -> delete" {
        $null = Assert-ToolOk ($session.CallTool("manage_commanding", @{ resource = "command"; action = "list"; entity_name = $tableLogical; env = $Env }, 120)) "cmd list"

        $cr = Assert-ToolOk ($session.CallTool("manage_commanding", @{
            resource = "command"; action = "create"; entity_name = $tableLogical; solution_name = $solUnique; env = $Env
            payload  = @{
                app_id                 = $state.AppId
                location               = "form"
                label                  = "Modern Smoke $stamp"
                onclick_type           = "javascript"
                javascript_webresource = $wrName
                javascript_function    = "CmdSmoke.run"
                sequence               = 100
            }
        }, 120)) "cmd create"
        $cmdId = if ($cr.commandId) { $cr.commandId } elseif ($cr.id) { $cr.id } else { $cr.command.id }
        $state.CmdId = $cmdId

        $null = Assert-ToolOk ($session.CallTool("manage_commanding", @{ resource = "command"; action = "detail"; id = $cmdId; env = $Env }, 60)) "cmd detail"
        $null = Assert-ToolOk ($session.CallTool("manage_commanding", @{
            resource = "command"; action = "update"; id = $cmdId; env = $Env
            payload  = @{ label = "Modern Smoke Updated"; tooltip_title = "Updated Tip"; sequence = 110 }
        }, 90)) "cmd update"
        $null = Assert-ToolOk ($session.CallTool("manage_commanding", @{ resource = "command"; action = "hide"; id = $cmdId; entity_name = $tableLogical; env = $Env; payload = @{ app_id = $state.AppId; location = "form" } }, 90)) "cmd hide"
        $null = Assert-ToolOk ($session.CallTool("manage_commanding", @{ resource = "command"; action = "show"; id = $cmdId; entity_name = $tableLogical; env = $Env; payload = @{ app_id = $state.AppId; location = "form" } }, 90)) "cmd show"
        $null = Assert-ToolOk ($session.CallTool("manage_commanding", @{ resource = "command"; action = "delete"; id = $cmdId; env = $Env }, 90)) "cmd delete"
        $state.CmdId = $null
        return "Modern command create/detail/update/hide/show/delete OK ($cmdId)"
    }

    Invoke-LiveCase "11.05" "command: add_flyout -> add_flyout_item -> remove_flyout_item -> delete flyout" {
        $fl = Assert-ToolOk ($session.CallTool("manage_commanding", @{
            resource = "command"; action = "add_flyout"; entity_name = $tableLogical; solution_name = $solUnique; env = $Env
            payload  = @{
                app_id   = $state.AppId
                location = "form"
                label    = "Smoke Flyout $stamp"
                items    = @(
                    @{ label = "Child 1"; onclick_type = "javascript"; javascript_webresource = $wrName; javascript_function = "CmdSmoke.run"; sequence = "10000" }
                )
            }
        }, 120)) "add_flyout"
        $flyId = if ($fl.commandId) { $fl.commandId } elseif ($fl.flyoutId) { $fl.flyoutId } elseif ($fl.id) { $fl.id } else { $fl.command.id }
        $state.FlyoutId = $flyId

        $item = Assert-ToolOk ($session.CallTool("manage_commanding", @{
            resource = "command"; action = "add_flyout_item"; entity_name = $tableLogical; solution_name = $solUnique; env = $Env
            payload  = @{
                flyout_command_id      = $flyId
                label                  = "Child 2"
                onclick_type           = "javascript"
                javascript_webresource = $wrName
                javascript_function    = "CmdSmoke.run"
                sequence               = 20000
            }
        }, 120)) "add_flyout_item"
        $itemId = if ($item.commandId) { $item.commandId } elseif ($item.id) { $item.id } else { $item.command.id }
        if ($itemId) {
            $null = Assert-ToolOk ($session.CallTool("manage_commanding", @{ resource = "command"; action = "remove_flyout_item"; id = $itemId; env = $Env }, 90)) "remove_flyout_item"
        }

        $null = Assert-ToolOk ($session.CallTool("manage_commanding", @{ resource = "command"; action = "delete"; id = $flyId; env = $Env }, 90)) "delete flyout"
        $state.FlyoutId = $null
        return "Flyout + add/remove item + delete OK ($flyId)"
    }

    Invoke-LiveCase "11.06" "Negative: invalid resource" {
        $null = Assert-ToolErr ($session.CallTool("manage_commanding", @{ resource = "bogus" }, 30)) "bad resource"
        return "Negative check OK"
    }
}
finally {
    $session.ElicitationMode = "accept"
    try {
        if ($state.FlyoutId) { $null = $session.CallTool("manage_commanding", @{ resource = "command"; action = "delete"; id = $state.FlyoutId; env = $Env }, 90) }
        if ($state.CmdId) { $null = $session.CallTool("manage_commanding", @{ resource = "command"; action = "delete"; id = $state.CmdId; env = $Env }, 90) }
        if ($state.AppId) { $null = $session.CallTool("execute_webapi", @{ method = "DELETE"; url = "appmodules($($state.AppId))"; env = $Env }, 90) }
        if ($state.WrId) { $null = $session.CallTool("manage_assets", @{ resource = "webresource"; action = "delete"; id = $state.WrId; env = $Env }, 90) }
        if ($state.TableCreated) { $null = $session.CallTool("execute_webapi", @{ method = "DELETE"; url = "EntityDefinitions(LogicalName='$tableLogical')"; env = $Env }, 120) }
        if ($state.SolCreated) { $null = $session.CallTool("manage_admin", @{ resource = "solution"; action = "delete"; target = $solUnique; env = $Env; payload = @{ dry_run = $false } }, 90) }
    } catch { }
    $session.Stop()
}
Complete-LiveSuite $WorkDir
