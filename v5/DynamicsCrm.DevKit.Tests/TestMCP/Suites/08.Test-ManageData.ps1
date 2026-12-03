param([string]$WorkDir = (Split-Path $PSScriptRoot -Parent), [string]$Env = "mcp-0")
$ErrorActionPreference = "Stop"
. (Join-Path $WorkDir "TestHarness.ps1")

Initialize-LiveSuite "08" "manage_data (record CRUD/set_state/associate/share, bulk, file, deleted, demo)"
$stamp = (Get-Date).ToString("HHmmss")
$pubPrefix = "dks"
$solUnique = "DevKitData_$stamp"
$tableLogical = "${pubPrefix}_data$stamp"
$state = @{ SolCreated = $false; TableCreated = $false; AccountId = $null; ContactId = $null }

$session = [McpStdioSession]::new()
try {
    $session.Start($WorkDir, @("devkit-live-08"))
    $null = $session.Initialize($true)
    Register-LiveSession $session

    Invoke-LiveCase "08.01" "Setup temp solution & table with String, Decimal, File, Image columns" {
        $pub = Ensure-SmokePublisher -Session $session -Env $Env -Prefix $pubPrefix
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "solution"; action = "create"; env = $Env
            payload  = @{ unique_name = $solUnique; display_name = "DevKit Data $stamp"; publisher = $pub; version = "1.0.0.0"; dry_run = $false }
        }, 60)) "sol create"
        $state.SolCreated = $true

        $tbl = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "table"; action = "create"; solution_name = $solUnique; env = $Env
            payload  = @{ display_name = "Data Smoke $stamp"; display_collection_name = "Data Smokes $stamp"; schema_name = $tableLogical; ownership_type = "User"; primary_attribute_display_name = "Name" }
        }, 180)) "table create"
        $state.TableCreated = $true
        if ($tbl.logicalName) { $script:tableLogical = $tbl.logicalName }

        $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "column"; action = "create"; entity_name = $tableLogical; name = "${pubPrefix}_document"; solution_name = $solUnique; env = $Env
            payload  = @{ display_name = "Document"; attribute_type = "file" }
        }, 120)) "file col"

        return "table='$tableLogical' + file column ready"
    }

    Invoke-LiveCase "08.02" "record: create -> read -> update -> set_state (Inactive/Active) -> delete" {
        $cr = Assert-ToolOk ($session.CallTool("manage_data", @{
            resource = "record"; action = "create"; entity_name = $tableLogical; env = $Env
            payload  = @{ fields_json = "{`"${pubPrefix}_name`":`"Row 1`"}" }
        }, 60)) "create"
        $id = if ($cr.id) { $cr.id } else { $cr.recordId }

        $null = Assert-ToolOk ($session.CallTool("manage_data", @{
            resource = "record"; action = "read"; entity_name = $tableLogical; record_id = $id; env = $Env
            payload  = @{ columns = "${pubPrefix}_name,statecode,statuscode" }
        }, 60)) "read"

        $null = Assert-ToolOk ($session.CallTool("manage_data", @{
            resource = "record"; action = "update"; entity_name = $tableLogical; record_id = $id; env = $Env
            payload  = @{ fields_json = "{`"${pubPrefix}_name`":`"Row 1 Updated`"}" }
        }, 60)) "update"

        $st1 = Assert-ToolOk ($session.CallTool("manage_data", @{
            resource = "record"; action = "set_state"; entity_name = $tableLogical; record_id = $id; env = $Env
            payload  = @{ state = "Inactive" }
        }, 60)) "set_state Inactive"
        if ($st1.current.state -ne 1) { throw "Expected state=1" }

        $st2 = Assert-ToolOk ($session.CallTool("manage_data", @{
            resource = "record"; action = "set_state"; entity_name = $tableLogical; record_id = $id; env = $Env
            payload  = @{ state = "Active" }
        }, 60)) "set_state Active"
        if ($st2.current.state -ne 0) { throw "Expected state=0" }

        $null = Assert-ToolOk ($session.CallTool("manage_data", @{
            resource = "record"; action = "delete"; entity_name = $tableLogical; record_id = $id; env = $Env
        }, 60)) "delete"
        return "CRUD + set_state OK ($id)"
    }

    Invoke-LiveCase "08.03" "record: share -> unshare with default team on account" {
        $tq = Assert-ToolOk ($session.CallTool("query_data", @{
            mode = "fetchxml"; max_records = 1; env = $Env
            query = "<fetch><entity name='team'><attribute name='teamid' /><filter><condition attribute='isdefault' operator='eq' value='1' /></filter></entity></fetch>"
        }, 60)) "default team"
        $teamId = $tq.records[0].teamid
        $acc = Assert-ToolOk ($session.CallTool("manage_data", @{
            resource = "record"; action = "create"; entity_name = "account"; env = $Env
            payload  = @{ fields_json = "{`"name`":`"Share Smoke $stamp`"}" }
        }, 60)) "acc"
        $state.AccountId = if ($acc.id) { $acc.id } else { $acc.recordId }

        $null = Assert-ToolOk ($session.CallTool("manage_data", @{
            resource = "record"; action = "share"; entity_name = "account"; record_id = $state.AccountId; env = $Env
            payload  = @{ team_id = $teamId; access_rights = @("Read", "Write") }
        }, 60)) "share"

        $null = Assert-ToolOk ($session.CallTool("manage_data", @{
            resource = "record"; action = "unshare"; entity_name = "account"; record_id = $state.AccountId; env = $Env
            payload  = @{ team_id = $teamId }
        }, 60)) "unshare"

        $null = Assert-ToolOk ($session.CallTool("manage_data", @{
            resource = "record"; action = "delete"; entity_name = "account"; record_id = $state.AccountId; env = $Env
        }, 60)) "del acc"
        $state.AccountId = $null
        return "share & unshare with team $teamId OK"
    }

    Invoke-LiveCase "08.04" "file: upload -> info -> download -> delete on file column" {
        $cr = Assert-ToolOk ($session.CallTool("manage_data", @{
            resource = "record"; action = "create"; entity_name = $tableLogical; env = $Env
            payload  = @{ fields_json = "{`"${pubPrefix}_name`":`"File Row`"}" }
        }, 60)) "rec"
        $rid = if ($cr.id) { $cr.id } else { $cr.recordId }
        $tmpFile = Join-Path $env:TEMP "devkit_file_$stamp.txt"
        $dlFile = Join-Path $env:TEMP "devkit_dl_$stamp.txt"
        try {
            Set-Content -Path $tmpFile -Value "Hello Dataverse File $stamp" -Encoding UTF8
            $null = Assert-ToolOk ($session.CallTool("manage_data", @{
                resource = "file"; action = "upload"; entity_name = $tableLogical; record_id = $rid; env = $Env
                payload  = @{ column_name = "${pubPrefix}_document"; file_path = $tmpFile }
            }, 90)) "upload"

            $null = Assert-ToolOk ($session.CallTool("manage_data", @{
                resource = "file"; action = "info"; entity_name = $tableLogical; record_id = $rid; env = $Env
                payload  = @{ column_name = "${pubPrefix}_document" }
            }, 60)) "info"

            $null = Assert-ToolOk ($session.CallTool("manage_data", @{
                resource = "file"; action = "download"; entity_name = $tableLogical; record_id = $rid; env = $Env
                payload  = @{ column_name = "${pubPrefix}_document"; file_path = $dlFile }
            }, 90)) "download"

            $null = Assert-ToolOk ($session.CallTool("manage_data", @{
                resource = "file"; action = "delete"; entity_name = $tableLogical; record_id = $rid; env = $Env
                payload  = @{ column_name = "${pubPrefix}_document" }
            }, 60)) "file delete"
        } finally {
            $null = $session.CallTool("manage_data", @{ resource = "record"; action = "delete"; entity_name = $tableLogical; record_id = $rid; env = $Env }, 60)
            if (Test-Path $tmpFile) { Remove-Item $tmpFile -Force }
            if (Test-Path $dlFile) { Remove-Item $dlFile -Force }
        }
        return "file upload/info/download/delete OK"
    }

    Invoke-LiveCase "08.05" "bulk: upsert -> delete preview -> delete live & delete_job preview" {
        $rows = "[{`"${pubPrefix}_name`":`"Bulk 1`"},{`"${pubPrefix}_name`":`"Bulk 2`"}]"
        $null = Assert-ToolOk ($session.CallTool("manage_data", @{
            resource = "bulk"; action = "upsert"; entity_name = $tableLogical; env = $Env
            payload  = @{ records_json = $rows }
        }, 90)) "bulk upsert"

        $fx = Assert-ToolOk ($session.CallTool("query_data", @{
            mode = "fetchxml"; env = $Env
            query = "<fetch><entity name='$tableLogical'><attribute name='${tableLogical}id' /></entity></fetch>"
        }, 60)) "fetch ids"
        $pk = "${tableLogical}id"
        $ids = @($fx.records | ForEach-Object { $_.$pk })

        $null = Assert-ToolOk ($session.CallTool("manage_data", @{
            resource = "bulk"; action = "delete_job"; entity_name = $tableLogical; env = $Env
            payload  = @{ fetchxml = "<fetch><entity name='$tableLogical'><attribute name='${tableLogical}id' /></entity></fetch>"; job_name = "SmokeJob_$stamp"; preview = $true }
        }, 60)) "delete_job preview"

        $null = Assert-ToolOk ($session.CallTool("manage_data", @{
            resource = "bulk"; action = "delete"; entity_name = $tableLogical; env = $Env
            payload  = @{ record_ids = $ids; preview = $true }
        }, 60)) "bulk delete preview"

        $session.ElicitationMode = "accept"
        $null = Assert-ToolOk ($session.CallTool("manage_data", @{
            resource = "bulk"; action = "delete"; entity_name = $tableLogical; env = $Env
            payload  = @{ record_ids = $ids; preview = $false }
        }, 90)) "bulk delete live"
        return "bulk upsert + delete_job preview + bulk delete ($($ids.Count)) OK"
    }

    Invoke-LiveCase "08.06" "demo: generate 3 records -> cleanup & deleted: status/list" {
        $gen = Assert-ToolOk ($session.CallTool("manage_data", @{
            resource = "demo"; action = "generate"; entity_name = $tableLogical; env = $Env
            payload  = @{ count = 3; seed = 42; from_date = "2026-01-01"; to_date = "2026-12-31" }
        }, 90)) "demo generate"

        $fx = Assert-ToolOk ($session.CallTool("query_data", @{
            mode = "fetchxml"; env = $Env
            query = "<fetch><entity name='$tableLogical'><attribute name='${tableLogical}id' /></entity></fetch>"
        }, 60)) "fetch demo"
        $pk = "${tableLogical}id"
        $ids = @($fx.records | ForEach-Object { $_.$pk })
        if ($ids.Count -gt 0) {
            $session.ElicitationMode = "accept"
            $null = $session.CallTool("manage_data", @{ resource = "bulk"; action = "delete"; entity_name = $tableLogical; env = $Env; payload = @{ record_ids = $ids; preview = $false } }, 90)
        }
        $null = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "deleted"; action = "status"; env = $Env }, 60)) "deleted status"
        return "demo generated & cleaned ($($ids.Count)), deleted status OK"
    }
}
finally {
    $session.ElicitationMode = "accept"
    try {
        if ($state.AccountId) { $null = $session.CallTool("manage_data", @{ resource = "record"; action = "delete"; entity_name = "account"; record_id = $state.AccountId; env = $Env }, 60) }
        if ($state.TableCreated) { $null = $session.CallTool("execute_webapi", @{ method = "DELETE"; url = "EntityDefinitions(LogicalName='$tableLogical')"; env = $Env }, 120) }
        if ($state.SolCreated) { $null = $session.CallTool("manage_admin", @{ resource = "solution"; action = "delete"; target = $solUnique; env = $Env; payload = @{ dry_run = $false } }, 90) }
    } catch { }
    $session.Stop()
}
Complete-LiveSuite $WorkDir
