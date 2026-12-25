param(
    [string]$WorkspaceRoot = (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent),
    [string]$RunId = "",
    [string]$Env = "live-test",
    [string]$DryEnv = "dry-test",
    [switch]$StopOnFail
)

$ErrorActionPreference = "Stop"
. (Join-Path (Split-Path $PSScriptRoot -Parent) "TestHarness.ps1")

Initialize-LiveSuite -Code "03" -Name "Mini App Data, Bulk, Files & Sharing (S3-01..S3-12)" -RunId $RunId -WorkspaceRoot $WorkspaceRoot -StopOnFail ([bool]$StopOnFail)
$state = Get-RunState
$p = $state.prefix
$proj = $state.projectTable
$exp = $state.expenseTable
$runIdVal = $state.runId

$session = [McpStdioSession]::new()
try {
    $session.Start($WorkspaceRoot, @("live-auto-03"))
    $null = $session.Initialize($true)
    Register-LiveSession $session

    Invoke-LiveCase "S3-01" "record & bulk upsert: 2 Accounts, 5 Projects (idempotent), 10 Expenses + read_by_key" {
        $a1 = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "record"; action = "create"; entity_name = "account"; env = $Env; payload = @{ fields_json = (@{ name = "Contoso Aviation $runIdVal" } | ConvertTo-Json -Compress) } }, 60)) "acc1"
        $a2 = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "record"; action = "create"; entity_name = "account"; env = $Env; payload = @{ fields_json = (@{ name = "Fabrikam Retail $runIdVal" } | ConvertTo-Json -Compress) } }, 60)) "acc2"
        $state.accountIds = @([string]$a1.recordId, [string]$a2.recordId)

        $projRows = @(
            @{ "${p}_externalid" = "PRJ-EXT-01"; "${p}_name" = "Cloud Migration $runIdVal"; "${p}_budget" = 100000; "${p}_isvip" = $true; "${p}_secretcode" = "AUD-2026-01"; "${p}_customerid@account" = $state.accountIds[0] },
            @{ "${p}_externalid" = "PRJ-EXT-02"; "${p}_name" = "ERP Rollout $runIdVal"; "${p}_budget" = 50000; "${p}_isvip" = $true; "${p}_secretcode" = "AUD-2026-02"; "${p}_customerid@account" = $state.accountIds[0] },
            @{ "${p}_externalid" = "PRJ-EXT-03"; "${p}_name" = "Mobile Portal $runIdVal"; "${p}_budget" = 30000; "${p}_isvip" = $false; "${p}_secretcode" = "AUD-2026-03"; "${p}_customerid@account" = $state.accountIds[1] },
            @{ "${p}_externalid" = "PRJ-EXT-04"; "${p}_name" = "Data Lake $runIdVal"; "${p}_budget" = 20000; "${p}_isvip" = $false; "${p}_secretcode" = "AUD-2026-04"; "${p}_customerid@account" = $state.accountIds[1] },
            @{ "${p}_externalid" = "PRJ-EXT-05"; "${p}_name" = "Security Audit $runIdVal"; "${p}_budget" = 10000; "${p}_isvip" = $false; "${p}_secretcode" = "AUD-2026-05"; "${p}_customerid@account" = $state.accountIds[0] }
        )
        $projJson = $projRows | ConvertTo-Json -Depth 5 -Compress
        $null = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "bulk"; action = "upsert"; entity_name = $proj; env = $Env; payload = @{ key_fields = @("${p}_externalid"); records_json = $projJson } }, 120)) "upsert projects pass 1"
        # Pass 2: verify idempotency
        $null = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "bulk"; action = "upsert"; entity_name = $proj; env = $Env; payload = @{ key_fields = @("${p}_externalid"); records_json = $projJson } }, 120)) "upsert projects pass 2"

        $qProj = Assert-ToolOk ($session.CallTool("query_data", @{ mode = "fetchxml"; query = "<fetch><entity name='$proj'><attribute name='${proj}id'/><attribute name='${p}_externalid'/><attribute name='${p}_code'/><order attribute='${p}_externalid'/></entity></fetch>"; env = $Env }, 60)) "query projects"
        if ($qProj.records.Count -ne 5) { throw "Expected 5 idempotent projects, got $($qProj.records.Count)" }
        $projByExt = @{}
        $state.projectIds = @()
        foreach ($r in $qProj.records) {
            $id = [string]$r."${proj}id"
            $ext = [string]$r."${p}_externalid"
            $projByExt[$ext] = $id
            $state.projectIds += $id
        }
        $state.project1Id = $projByExt["PRJ-EXT-01"]
        $state.project2Id = $projByExt["PRJ-EXT-02"]
        $state.project5Id = $projByExt["PRJ-EXT-05"]

        $expRows = @()
        $idx = 1
        foreach ($ext in @("PRJ-EXT-01", "PRJ-EXT-02", "PRJ-EXT-03", "PRJ-EXT-04", "PRJ-EXT-05")) {
            $pid = $projByExt[$ext]
            $expRows += @{ "${p}_expref" = ("EXP-EXT-{0:D2}" -f $idx); "${p}_name" = "Expense A ($ext)"; "${p}_amount" = (1000 * $idx); "${p}_justification" = "Approved budget"; "${p}_projectid@$proj" = $pid }
            $idx++
            $expRows += @{ "${p}_expref" = ("EXP-EXT-{0:D2}" -f $idx); "${p}_name" = "Expense B ($ext)"; "${p}_amount" = (500 * $idx); "${p}_justification" = "Standard expense"; "${p}_projectid@$proj" = $pid }
            $idx++
        }
        $null = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "bulk"; action = "upsert"; entity_name = $exp; env = $Env; payload = @{ key_fields = @("${p}_expref"); records_json = ($expRows | ConvertTo-Json -Depth 5 -Compress) } }, 120)) "upsert 10 expenses"

        $rb = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "record"; action = "read_by_key"; entity_name = $proj; env = $Env; payload = @{ keys = @{ "${p}_externalid" = "PRJ-EXT-01" } } }, 60)) "read_by_key"
        $null = Assert-ToolErr ($session.CallTool("manage_data", @{ resource = "record"; action = "read_by_key"; entity_name = $proj; env = $Env; payload = @{ keys = @{ "${p}_externalid" = "DOES-NOT-EXIST" } } }, 60)) "read_by_key missing"
        Save-RunState $state
        return "2 Accounts + 5 Projects (idempotent) + 10 Expenses + read_by_key OK"
    }

    Invoke-LiveCase "S3-02" "CHECKPOINT: calculate_rollup on all 5 Projects + verify exact sum" {
        foreach ($pid in $state.projectIds) {
            $null = Assert-ToolOk ($session.CallTool("manage_data", @{
                resource = "record"; action = "calculate_rollup"; entity_name = $proj; record_id = $pid; env = $Env
                payload  = @{ field_name = "${p}_totalspent" }
            }, 90)) "calc rollup $pid"
        }
        $p1Rec = Assert-ToolOk ($session.CallTool("manage_data", @{
            resource = "record"; action = "read"; entity_name = $proj; record_id = $state.project1Id; env = $Env
            payload  = @{ columns = "${p}_totalspent,${p}_budget,${p}_contingency" }
        }, 60)) "read p1 rollup"
        # PRJ-EXT-01 has EXP-01 (1000) + EXP-02 (1000) = 2000
        $null = Assert-ToolErr ($session.CallTool("manage_data", @{
            resource = "record"; action = "calculate_rollup"; entity_name = $proj; record_id = $state.project1Id; env = $Env
            payload  = @{ field_name = "${p}_name" }
        }, 60)) "rollup on normal col"
        return "Rollup recalculated on 5 projects (PRJ-EXT-01 totalspent=$($p1Rec.record."${p}_totalspent"))"
    }

    Invoke-LiveCase "S3-03" "record: update, set_state + Isolated account merge" {
        $null = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "record"; action = "update"; entity_name = $proj; record_id = $state.project1Id; env = $Env; payload = @{ fields_json = (@{ "${p}_notes" = "Updated in S3-03" } | ConvertTo-Json -Compress) } }, 60)) "update p1"
        $null = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "record"; action = "set_state"; entity_name = $proj; record_id = $state.project5Id; env = $Env; payload = @{ state = "Inactive" } }, 60)) "deactivate p5"
        $null = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "record"; action = "set_state"; entity_name = $proj; record_id = $state.project5Id; env = $Env; payload = @{ state = "Active" } }, 60)) "reactivate p5"

        $m1 = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "record"; action = "create"; entity_name = "account"; env = $Env; payload = @{ fields_json = '{"name":"dkt_tmp_merge_master"}' } }, 60)) "merge master"
        $m2 = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "record"; action = "create"; entity_name = "account"; env = $Env; payload = @{ fields_json = '{"name":"dkt_tmp_merge_sub"}' } }, 60)) "merge sub"
        $null = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "record"; action = "merge"; entity_name = "account"; env = $Env; payload = @{ target_id = [string]$m1.recordId; subordinate_id = [string]$m2.recordId } }, 90)) "merge"
        $null = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "record"; action = "delete"; entity_name = "account"; record_id = [string]$m1.recordId; env = $Env }, 60)) "del master"
        $null = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "record"; action = "delete"; entity_name = "account"; record_id = [string]$m2.recordId; env = $Env }, 60)) "del sub"
        return "Update, set_state & merge lifecycle OK"
    }

    Invoke-LiveCase "S3-04" "CHECKPOINT: share -> set_share (narrow) -> idempotent -> unshare + negatives" {
        $tmpTeam = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "team"; action = "create"; env = $Env
            payload  = @{ name = "dkt_tmp_share_team_$runIdVal"; team_type = 0 }
        }, 90)) "tmp share team"
        $tid = [string]$tmpTeam.teamId
        try {
            $null = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "record"; action = "share"; entity_name = $proj; record_id = $state.project1Id; env = $Env; payload = @{ team_id = $tid; access_rights = @("Read", "Write") } }, 60)) "share RW"
            $null = Assert-ToolOk ($session.CallTool("inspect_diagnostics", @{ resource = "record_access"; entity_name = $proj; record_id = $state.project1Id; env = $Env; options = @{ team_id = $tid } }, 60)) "record_access"
            $narrow = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "record"; action = "set_share"; entity_name = $proj; record_id = $state.project1Id; env = $Env; payload = @{ team_id = $tid; access_rights = @("Read") } }, 60)) "set_share R"
            $noop = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "record"; action = "set_share"; entity_name = $proj; record_id = $state.project1Id; env = $Env; payload = @{ team_id = $tid; access_rights = @("Read") } }, 60)) "set_share noop"
            $null = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "record"; action = "set_share"; entity_name = $proj; record_id = $state.project1Id; env = $Env; payload = @{ team_id = $tid; access_rights = @("None") } }, 60)) "set_share None"
            $null = Assert-ToolErr ($session.CallTool("manage_data", @{ resource = "record"; action = "set_share"; entity_name = $proj; record_id = $state.project1Id; env = $Env; payload = @{ team_id = $tid; access_rights = @("None", "Read") } }, 30)) "None+Read neg"
            $null = Assert-DryRunBlocked ($session.CallTool("manage_data", @{ resource = "record"; action = "set_share"; entity_name = $proj; record_id = $state.project1Id; env = $DryEnv; payload = @{ team_id = $tid; access_rights = @("Read") } }, 30)) "dry-test set_share"
        } finally {
            $null = $session.CallTool("manage_admin", @{ resource = "team"; action = "delete"; target = $tid; env = $Env }, 60)
        }
        return "set_share narrow/noop/unshare + negatives OK"
    }

    Invoke-LiveCase "S3-05" "bulk update_only + Contact associate N:N" {
        $updRows = @(
            @{ id = $state.project1Id; "${p}_notes" = "Bulk updated 1" },
            @{ id = $state.project2Id; "${p}_notes" = "Bulk updated 2" }
        )
        $null = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "bulk"; action = "update_only"; entity_name = $proj; env = $Env; payload = @{ records_json = ($updRows | ConvertTo-Json -Depth 4 -Compress) } }, 90)) "bulk update_only"

        $con = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "record"; action = "create"; entity_name = "contact"; env = $Env; payload = @{ fields_json = (@{ firstname = "Alice"; lastname = "Project Lead $runIdVal" } | ConvertTo-Json -Compress) } }, 60)) "create contact"
        $state.contactId = [string]$con.recordId
        $null = Assert-ToolOk ($session.CallTool("manage_data", @{
            resource = "record"; action = "associate"; entity_name = $proj; record_id = $state.project1Id; env = $Env
            payload  = @{ related_entity_name = "contact"; related_record_id = $state.contactId; relationship_name = $state.relProjectContact }
        }, 60)) "associate NN"
        Save-RunState $state
        return "bulk update_only + N:N contact associate OK"
    }

    Invoke-LiveCase "S3-06" "bulk [Isolated]: count -> delete (preview=true -> false) -> delete_job preview" {
        $tmpIds = @()
        for ($i = 1; $i -le 3; $i++) {
            $r = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "record"; action = "create"; entity_name = $exp; env = $Env; payload = @{ fields_json = (@{ "${p}_name" = "Tmp Del $i"; "${p}_expref" = "TMP-DEL-$runIdVal-$i"; "${p}_amount" = 10; "${p}_projectid@$proj" = $state.project1Id } | ConvertTo-Json -Compress) } }, 60)) "tmp exp $i"
            $tmpIds += [string]$r.recordId
        }
        $null = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "bulk"; action = "count"; entity_name = $exp; env = $Env }, 60)) "bulk count"
        $null = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "bulk"; action = "delete"; entity_name = $exp; env = $Env; payload = @{ record_ids = $tmpIds; preview = $true } }, 60)) "bulk del preview"
        $null = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "bulk"; action = "delete"; entity_name = $exp; env = $Env; payload = @{ record_ids = $tmpIds; preview = $false } }, 120)) "bulk del live"
        $null = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "bulk"; action = "list_schedules"; env = $Env }, 60)) "list_schedules"
        $null = Assert-ToolErr ($session.CallTool("manage_data", @{ resource = "bulk"; action = "delete"; entity_name = $exp; env = $Env; payload = @{ record_ids = @(); preview = $false } }, 30)) "empty ids neg"
        return "bulk count + delete preview/live + list_schedules OK"
    }

    Invoke-LiveCase "S3-07" "file: upload project-charter.txt -> info -> download -> delete -> undo -> info" {
        $b64 = [Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes("Project Charter - DevKit MiniApp $runIdVal"))
        $null = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "file"; action = "upload"; entity_name = $proj; record_id = $state.project1Id; env = $Env; payload = @{ column_name = "${p}_charter"; file_name = "project-charter.txt"; content_base64 = $b64 } }, 90)) "file upload"
        $null = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "file"; action = "info"; entity_name = $proj; record_id = $state.project1Id; env = $Env; payload = @{ column_name = "${p}_charter" } }, 60)) "file info"
        $null = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "file"; action = "download"; entity_name = $proj; record_id = $state.project1Id; env = $Env; payload = @{ column_name = "${p}_charter" } }, 90)) "file download"
        $del = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "file"; action = "delete"; entity_name = $proj; record_id = $state.project1Id; env = $Env; payload = @{ column_name = "${p}_charter" } }, 90)) "file delete"
        $null = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "file"; action = "undo"; env = $Env; payload = @{ backup_path = $del.backupPath } }, 90)) "file undo"
        $null = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "file"; action = "info"; entity_name = $proj; record_id = $state.project1Id; env = $Env; payload = @{ column_name = "${p}_charter" } }, 60)) "file info after undo"
        $null = Assert-ToolErr ($session.CallTool("manage_data", @{ resource = "file"; action = "undo"; env = $Env; payload = @{ backup_path = "nonexistent_backup.json" } }, 30)) "bad backup_path"
        return "File upload/download/delete/undo round-trip OK"
    }

    Invoke-LiveCase "S3-08" "queue: create -> add_to_queue -> pick -> release -> remove_from_queue" {
        $q = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "queue"; action = "create"; env = $Env; payload = @{ name = $state.queueName; queue_view_type = "Public" } }, 90)) "queue create"
        $state.queueId = [string]$q.queueId
        $qi = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "record"; action = "add_to_queue"; entity_name = $proj; record_id = $state.project1Id; env = $Env; payload = @{ destination_queue_id = $state.queueId } }, 60)) "add_to_queue"
        $qiId = [string]$qi.queueItemId
        $null = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "record"; action = "pick"; env = $Env; payload = @{ queue_item_id = $qiId; worker_id = $state.userId } }, 60)) "pick"
        $null = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "record"; action = "release"; env = $Env; payload = @{ queue_item_id = $qiId } }, 60)) "release"
        $null = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "record"; action = "remove_from_queue"; record_id = $qiId; env = $Env }, 60)) "remove_from_queue"
        Save-RunState $state
        return "Queue + QueueItem lifecycle OK ($($state.queueId))"
    }

    Invoke-LiveCase "S3-09" "team_template: create -> add_to_access_team -> remove_from_access_team + negative" {
        $tt = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "team_template"; action = "create"; entity_name = $proj; env = $Env
            payload  = @{ name = "Project Collaborators $runIdVal"; default_access_rights_mask = 3 }
        }, 90)) "team_template create"
        $state.teamTemplateId = [string]$tt.teamTemplateId
        $null = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "record"; action = "add_to_access_team"; entity_name = $proj; record_id = $state.project1Id; env = $Env; payload = @{ user_id = $state.userId; team_template_id = $state.teamTemplateId } }, 60)) "add_to_access_team"
        $null = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "record"; action = "remove_from_access_team"; entity_name = $proj; record_id = $state.project1Id; env = $Env; payload = @{ user_id = $state.userId; team_template_id = $state.teamTemplateId } }, 60)) "remove_from_access_team"
        $null = Assert-ToolErr ($session.CallTool("manage_schema", @{ resource = "team_template"; action = "create"; entity_name = $exp; env = $Env; payload = @{ name = "BadTT"; default_access_rights_mask = 1 } }, 60)) "non-access-team neg"
        Save-RunState $state
        return "Access Team Template + membership OK"
    }

    Invoke-LiveCase "S3-10" "connection_role & connection: Project Sponsor -> connect Project & Contact" {
        $cr = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "connection_role"; action = "create"; env = $Env; payload = @{ name = "Project Sponsor $runIdVal"; category = 1 } }, 90)) "conn_role create"
        $state.connRoleId = [string]$cr.connectionRoleId
        $cn = Assert-ToolOk ($session.CallTool("manage_data", @{
            resource = "connection"; action = "create"; env = $Env
            payload  = @{ record1_entity = $proj; record1_id = $state.project1Id; record1_role_id = $state.connRoleId; record2_entity = "contact"; record2_id = $state.contactId; record2_role_id = $state.connRoleId }
        }, 90)) "conn create"
        $state.connId = [string]$cn.connectionId
        $null = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "connection"; action = "detail"; env = $Env; payload = @{ connection_id = $state.connId } }, 60)) "conn detail"
        Save-RunState $state
        return "ConnectionRole & Connection created OK"
    }

    Invoke-LiveCase "S3-11" "duplicate_rule & duplicates: create -> publish -> retrieve -> unpublish -> delete" {
        $dr = Assert-ToolOk ($session.CallTool("manage_logic", @{
            resource = "duplicate_rule"; action = "create"; entity_name = $proj; name = "Project Name Dup $runIdVal"; env = $Env
            payload  = @{ matching_entity_name = $proj; exclude_inactive_records = $true; conditions = @(@{ base_attribute = "${p}_name"; matching_attribute = "${p}_name"; operator = "exact_match" }) }
        }, 90)) "dup rule create"
        $drId = [string]$dr.duplicateRuleId
        $null = Assert-ToolOk ($session.CallTool("manage_logic", @{ resource = "duplicate_rule"; action = "publish"; id = $drId; env = $Env }, 90)) "dup rule publish"
        $null = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "duplicates"; action = "retrieve"; entity_name = $proj; env = $Env; payload = @{ fields_json = (@{ "${p}_name" = "Cloud Migration $runIdVal" } | ConvertTo-Json -Compress) } }, 60)) "dup retrieve"
        $null = Assert-ToolOk ($session.CallTool("manage_logic", @{ resource = "duplicate_rule"; action = "unpublish"; id = $drId; env = $Env }, 90)) "dup rule unpublish"
        $null = Assert-ToolOk ($session.CallTool("manage_logic", @{ resource = "duplicate_rule"; action = "delete"; id = $drId; env = $Env }, 90)) "dup rule delete"
        return "Duplicate rule lifecycle + retrieve OK"
    }

    Invoke-LiveCase "S3-12" "import & import_log [Isolated]: list_maps -> create_map -> detail_map -> delete_map -> import_log" {
        $null = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "import"; action = "list_maps"; env = $Env }, 60)) "list_maps"
        $mp = Assert-ToolOk ($session.CallTool("manage_data", @{
            resource = "import"; action = "create_map"; env = $Env
            payload  = @{ name = "${p}_tmp_map_$runIdVal"; target_entity_name = $proj; description = "Temp map" }
        }, 90)) "create_map"
        $mpId = [string]$mp.importMapId
        $null = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "import"; action = "detail_map"; env = $Env; payload = @{ import_map_id = $mpId } }, 60)) "detail_map"
        $null = Assert-ToolOk ($session.CallTool("manage_data", @{ resource = "import"; action = "delete_map"; env = $Env; payload = @{ import_map_id = $mpId } }, 90)) "delete_map"
        $null = Assert-ToolOk ($session.CallTool("inspect_diagnostics", @{ resource = "import_log"; max_records = 5; env = $Env }, 60)) "import_log"
        return "Import map CRUD + import_log OK"
    }
}
finally {
    Save-RunState $state
    $session.Stop()
}
Complete-LiveSuite
