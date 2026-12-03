param([string]$WorkDir = (Split-Path $PSScriptRoot -Parent), [string]$Env = "mcp-0")
$ErrorActionPreference = "Stop"
. (Join-Path $WorkDir "TestHarness.ps1")

Initialize-LiveSuite "08" "manage_data (record CRUD/set_state/associate/share, bulk/delete_job, file/image, deleted, demo)"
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

    Invoke-LiveCase "08.01" "Setup temp solution & table with File and Image columns" {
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

        $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "column"; action = "create"; entity_name = $tableLogical; name = "${pubPrefix}_photo"; solution_name = $solUnique; env = $Env
            payload  = @{ display_name = "Photo"; attribute_type = "image"; can_store_full_image = $true }
        }, 120)) "image col"

        return "table='$tableLogical' + file & image columns ready"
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

    Invoke-LiveCase "08.03" "record: associate -> disassociate (account/contact) & share -> unshare (default team)" {
        $tq = Assert-ToolOk ($session.CallTool("query_data", @{
            mode = "fetchxml"; max_records = 1; env = $Env
            query = "<fetch><entity name='team'><attribute name='teamid' /><filter><condition attribute='isdefault' operator='eq' value='1' /></filter></entity></fetch>"
        }, 60)) "default team"
        $teamId = $tq.records[0].teamid

        $acc = Assert-ToolOk ($session.CallTool("manage_data", @{
            resource = "record"; action = "create"; entity_name = "account"; env = $Env
            payload  = @{ fields_json = "{`"name`":`"Share Assoc Smoke $stamp`"}" }
        }, 60)) "acc"
        $state.AccountId = if ($acc.id) { $acc.id } else { $acc.recordId }

        $con = Assert-ToolOk ($session.CallTool("manage_data", @{
            resource = "record"; action = "create"; entity_name = "contact"; env = $Env
            payload  = @{ fields_json = "{`"firstname`":`"Assoc`",`"lastname`":`"Smoke $stamp`"}" }
        }, 60)) "con"
        $state.ContactId = if ($con.id) { $con.id } else { $con.recordId }

        $null = Assert-ToolOk ($session.CallTool("manage_data", @{
            resource = "record"; action = "associate"; entity_name = "account"; record_id = $state.AccountId; env = $Env
            payload  = @{ related_entity_name = "contact"; related_record_id = $state.ContactId; relationship_name = "contact_customer_accounts" }
        }, 60)) "associate"

        $null = Assert-ToolOk ($session.CallTool("manage_data", @{
            resource = "record"; action = "disassociate"; entity_name = "account"; record_id = $state.AccountId; env = $Env
            payload  = @{ related_entity_name = "contact"; related_record_id = $state.ContactId; relationship_name = "contact_customer_accounts" }
        }, 60)) "disassociate"

        $null = Assert-ToolOk ($session.CallTool("manage_data", @{
            resource = "record"; action = "share"; entity_name = "account"; record_id = $state.AccountId; env = $Env
            payload  = @{ team_id = $teamId; access_rights = @("Read", "Write") }
        }, 60)) "share"

        $null = Assert-ToolOk ($session.CallTool("manage_data", @{
            resource = "record"; action = "unshare"; entity_name = "account"; record_id = $state.AccountId; env = $Env
            payload  = @{ team_id = $teamId }
        }, 60)) "unshare"

        $null = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "record"; action = "delete"; entity_name = "contact"; record_id = $state.ContactId; env = $Env }, 60)) "del con"
        $state.ContactId = $null
        $null = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "record"; action = "delete"; entity_name = "account"; record_id = $state.AccountId; env = $Env }, 60)) "del acc"
        $state.AccountId = $null
        return "associate/disassociate + share/unshare OK"
    }

    Invoke-LiveCase "08.04" "file & image columns: upload -> info -> download -> delete" {
        $cr = Assert-ToolOk ($session.CallTool("manage_data", @{
            resource = "record"; action = "create"; entity_name = $tableLogical; env = $Env
            payload  = @{ fields_json = "{`"${pubPrefix}_name`":`"File & Image Row`"}" }
        }, 60)) "rec"
        $rid = if ($cr.id) { $cr.id } else { $cr.recordId }
        $tmpFile = Join-Path $env:TEMP "devkit_file_$stamp.txt"
        $dlFile = Join-Path $env:TEMP "devkit_dl_$stamp.txt"
        $dlImg = Join-Path $env:TEMP "devkit_dl_$stamp.png"
        # 1x1 PNG base64
        $pngB64 = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII="
        try {
            Set-Content -Path $tmpFile -Value "Hello Dataverse File $stamp" -Encoding UTF8
            $null = Assert-ToolOk ($session.CallTool("manage_data", @{
                resource = "file"; action = "upload"; entity_name = $tableLogical; record_id = $rid; env = $Env
                payload  = @{ column_name = "${pubPrefix}_document"; file_path = $tmpFile }
            }, 90)) "file upload"
            $null = Assert-ToolOk ($session.CallTool("manage_data", @{
                resource = "file"; action = "info"; entity_name = $tableLogical; record_id = $rid; env = $Env
                payload  = @{ column_name = "${pubPrefix}_document" }
            }, 60)) "file info"
            $null = Assert-ToolOk ($session.CallTool("manage_data", @{
                resource = "file"; action = "download"; entity_name = $tableLogical; record_id = $rid; env = $Env
                payload  = @{ column_name = "${pubPrefix}_document"; file_path = $dlFile }
            }, 90)) "file download"
            $null = Assert-ToolOk ($session.CallTool("manage_data", @{
                resource = "file"; action = "delete"; entity_name = $tableLogical; record_id = $rid; env = $Env
                payload  = @{ column_name = "${pubPrefix}_document" }
            }, 60)) "file delete"

            $null = Assert-ToolOk ($session.CallTool("manage_data", @{
                resource = "file"; action = "upload"; entity_name = $tableLogical; record_id = $rid; env = $Env
                payload  = @{ column_name = "${pubPrefix}_photo"; content_base64 = $pngB64; file_name = "smoke.png" }
            }, 90)) "img upload"
            $null = Assert-ToolOk ($session.CallTool("manage_data", @{
                resource = "file"; action = "info"; entity_name = $tableLogical; record_id = $rid; env = $Env
                payload  = @{ column_name = "${pubPrefix}_photo" }
            }, 60)) "img info"
            $null = Assert-ToolOk ($session.CallTool("manage_data", @{
                resource = "file"; action = "download"; entity_name = $tableLogical; record_id = $rid; env = $Env
                payload  = @{ column_name = "${pubPrefix}_photo"; file_path = $dlImg; full_size = $true }
            }, 90)) "img download"
            $null = Assert-ToolOk ($session.CallTool("manage_data", @{
                resource = "file"; action = "delete"; entity_name = $tableLogical; record_id = $rid; env = $Env
                payload  = @{ column_name = "${pubPrefix}_photo" }
            }, 60)) "img delete"
        } finally {
            $null = $session.CallTool("manage_data", @{ resource = "record"; action = "delete"; entity_name = $tableLogical; record_id = $rid; env = $Env }, 60)
            if (Test-Path $tmpFile) { Remove-Item $tmpFile -Force }
            if (Test-Path $dlFile) { Remove-Item $dlFile -Force }
            if (Test-Path $dlImg) { Remove-Item $dlImg -Force }
        }
        return "File + Image columns upload/info/download/delete OK"
    }

    Invoke-LiveCase "08.05" "bulk: upsert -> delete preview/live -> async delete_job preview/live + delete_job_status" {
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
            resource = "bulk"; action = "delete"; entity_name = $tableLogical; env = $Env
            payload  = @{ record_ids = $ids; preview = $true }
        }, 60)) "bulk delete preview"

        $session.ElicitationMode = "accept"
        $null = Assert-ToolOk ($session.CallTool("manage_data", @{
            resource = "bulk"; action = "delete"; entity_name = $tableLogical; env = $Env
            payload  = @{ record_ids = $ids; preview = $false }
        }, 90)) "bulk delete live"

        # Now upsert 2 more rows and test async bulk delete_job live + delete_job_status
        $rows2 = "[{`"${pubPrefix}_name`":`"Async 1`"},{`"${pubPrefix}_name`":`"Async 2`"}]"
        $null = Assert-ToolOk ($session.CallTool("manage_data", @{
            resource = "bulk"; action = "upsert"; entity_name = $tableLogical; env = $Env
            payload  = @{ records_json = $rows2 }
        }, 90)) "bulk upsert 2"

        $jobFetch = "<fetch><entity name='$tableLogical'><attribute name='${tableLogical}id' /></entity></fetch>"
        $null = Assert-ToolOk ($session.CallTool("manage_data", @{
            resource = "bulk"; action = "delete_job"; entity_name = $tableLogical; env = $Env
            payload  = @{ fetchxml = $jobFetch; job_name = "SmokeJob_$stamp"; preview = $true }
        }, 60)) "delete_job preview"

        $session.ElicitationMode = "accept"
        $job = Assert-ToolOk ($session.CallTool("manage_data", @{
            resource = "bulk"; action = "delete_job"; entity_name = $tableLogical; env = $Env
            payload  = @{ fetchxml = $jobFetch; job_name = "SmokeJob_$stamp"; preview = $false }
        }, 90)) "delete_job live"
        $jobId = if ($job.jobId) { $job.jobId } elseif ($job.asyncOperationId) { $job.asyncOperationId } else { $job.id }
        if ($jobId) {
            $null = Assert-ToolOk ($session.CallTool("manage_data", @{
                resource = "bulk"; action = "delete_job_status"; record_id = $jobId; env = $Env
            }, 60)) "delete_job_status"
        }
        return "bulk upsert + sync delete + async delete_job ($jobId) + status OK"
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
        if ($state.ContactId) { $null = $session.CallTool("manage_data", @{ resource = "record"; action = "delete"; entity_name = "contact"; record_id = $state.ContactId; env = $Env }, 60) }
        if ($state.AccountId) { $null = $session.CallTool("manage_data", @{ resource = "record"; action = "delete"; entity_name = "account"; record_id = $state.AccountId; env = $Env }, 60) }
        if ($state.TableCreated) { $null = $session.CallTool("execute_webapi", @{ method = "DELETE"; url = "EntityDefinitions(LogicalName='$tableLogical')"; env = $Env }, 120) }
        if ($state.SolCreated) { $null = $session.CallTool("manage_admin", @{ resource = "solution"; action = "delete"; target = $solUnique; env = $Env; payload = @{ dry_run = $false } }, 90) }
    } catch { }
    $session.Stop()
}
Complete-LiveSuite $WorkDir
exit 0
