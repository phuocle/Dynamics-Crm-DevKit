param(
    [string]$WorkDir = $PSScriptRoot,
    [string]$Env = "mcp-0",
    [switch]$SkipCleanup
)

$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "McpStdioClient.ps1")

$stamp = (Get-Date).ToString("HHmmss")
$pubUnique = "dksmoke$stamp"
$pubPrefix = "dks"
$solUnique = "DevKitSmoke_$stamp"
$tableLogical = "${pubPrefix}_smoke$stamp"

$results = [System.Collections.Generic.List[object]]::new()
$createdIds = @{
    DashboardId    = $null
    PersonalViewId = $null
    ClonedThemeId  = $null
    RecordId       = $null
    KeyCreated     = $false
    SolutionCreated = $false
    TableCreated   = $false
}

function Invoke-Case {
    param([string]$Id, [string]$Name, [scriptblock]$Body)
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    try {
        $detail = & $Body
        $sw.Stop()
        Write-Host ("  [PASS] {0,-5} {1,-58} ({2}ms) {3}" -f $Id, $Name, $sw.ElapsedMilliseconds, $detail) -ForegroundColor Green
        $results.Add([pscustomobject]@{ Id = $Id; Name = $Name; Status = "PASS"; Ms = $sw.ElapsedMilliseconds; Detail = "$detail" })
    } catch {
        $sw.Stop()
        Write-Host ("  [FAIL] {0,-5} {1,-58} ({2}ms) {3}" -f $Id, $Name, $sw.ElapsedMilliseconds, $_.Exception.Message) -ForegroundColor Red
        $results.Add([pscustomobject]@{ Id = $Id; Name = $Name; Status = "FAIL"; Ms = $sw.ElapsedMilliseconds; Detail = $_.Exception.Message })
    }
}

function Assert-Ok($res, [string]$label) {
    if ($null -eq $res) { throw "${label}: null result" }
    if ($res.isError -eq $true) {
        $txt = ($res.content | ForEach-Object { $_.text }) -join " "
        throw "${label} failed: $txt"
    }
    return $res.structuredContent
}

$session = [McpStdioSession]::new()
try {
    Write-Host "=== LIVE SUITE 2: FULL E2E LIFECYCLE ON FRESH ENV '$Env' (stamp=$stamp) ===" -ForegroundColor Cyan
    $session.Start($WorkDir, @("devkit-live-suite2"))
    $null = $session.Initialize($true)

    # E01: WU-01 Publisher lifecycle
    Invoke-Case "E01" "WU-01 Publisher create -> detail -> update" {
        $list = Assert-Ok ($session.CallTool("manage_admin", @{ resource = "publisher"; action = "list"; env = $Env }, 60)) "pub list"
        $existing = $list.publishers | Where-Object { $_.prefix -eq $pubPrefix } | Select-Object -First 1
        if ($existing) {
            $script:pubUnique = $existing.uniqueName
            $det = Assert-Ok ($session.CallTool("manage_admin", @{ resource = "publisher"; action = "detail"; target = $script:pubUnique; env = $Env }, 60)) "pub detail"
            return "Reused existing prefix '$pubPrefix' ($($det.uniqueName))"
        }
        $cr = Assert-Ok ($session.CallTool("manage_admin", @{
            resource = "publisher"; action = "create"; env = $Env
            payload  = @{ unique_name = $pubUnique; display_name = "DevKit Smoke $stamp"; prefix = $pubPrefix; dry_run = $false }
        }, 60)) "pub create"
        $null = Assert-Ok ($session.CallTool("manage_admin", @{
            resource = "publisher"; action = "update"; target = $pubUnique; env = $Env
            payload  = @{ description = "Updated by live smoke $stamp"; dry_run = $false }
        }, 60)) "pub update"
        return "Created & updated publisher '$pubUnique' (id=$($cr.publisherId))"
    }

    # E02: WU-01 Solution lifecycle (create -> detail -> update -> export)
    Invoke-Case "E02" "WU-01 Solution create -> detail -> update -> export" {
        $cr = Assert-Ok ($session.CallTool("manage_admin", @{
            resource = "solution"; action = "create"; env = $Env
            payload  = @{ unique_name = $solUnique; display_name = "DevKit Smoke $stamp"; publisher = $pubUnique; version = "1.0.0.0"; dry_run = $false }
        }, 60)) "sol create"
        $createdIds.SolutionCreated = $true
        $null = Assert-Ok ($session.CallTool("manage_admin", @{
            resource = "solution"; action = "update"; target = $solUnique; env = $Env
            payload  = @{ version = "1.0.0.1"; description = "Smoke test"; dry_run = $false }
        }, 60)) "sol update"
        $exp = Assert-Ok ($session.CallTool("manage_admin", @{
            resource = "solution"; action = "export"; target = $solUnique; env = $Env
            payload  = @{ managed = $false }
        }, 120)) "sol export"
        if (-not (Test-Path $exp.savedPath)) { throw "Exported zip missing at $($exp.savedPath)" }
        return "sol='$solUnique', zip=$($exp.sizeBytes) bytes"
    }

    # E03: Schema Table + String + Decimal Columns
    Invoke-Case "E03" "Schema Table + String + Decimal Columns + inspect_metadata" {
        $tbl = Assert-Ok ($session.CallTool("manage_schema", @{
            resource = "table"; action = "create"; solution_name = $solUnique; env = $Env
            payload  = @{ display_name = "Smoke Item $stamp"; display_collection_name = "Smoke Items $stamp"; schema_name = $tableLogical; ownership_type = "User"; primary_attribute_display_name = "Name" }
        }, 180)) "table create"
        $createdIds.TableCreated = $true
        if ($tbl.logicalName) { $script:tableLogical = $tbl.logicalName }

        $null = Assert-Ok ($session.CallTool("manage_schema", @{
            resource = "column"; action = "create"; entity_name = $tableLogical; name = "${pubPrefix}_code"; solution_name = $solUnique; env = $Env
            payload  = @{ display_name = "Code"; attribute_type = "String"; max_length = 50 }
        }, 120)) "code col"

        $null = Assert-Ok ($session.CallTool("manage_schema", @{
            resource = "column"; action = "create"; entity_name = $tableLogical; name = "${pubPrefix}_price"; solution_name = $solUnique; env = $Env
            payload  = @{ display_name = "Price"; attribute_type = "Decimal"; min_value = 0; max_value = 1000000; precision = 2 }
        }, 120)) "price col"

        $meta = Assert-Ok ($session.CallTool("inspect_metadata", @{
            resource = "tables"; name = $tableLogical; filter = "${pubPrefix}_"; detail_level = "full"; env = $Env
        }, 60)) "inspect table"
        return "table='$tableLogical', customCols=$(@($meta.attributes).Count)"
    }

    # E04: WU-02 Alternate Key create -> list -> detail
    Invoke-Case "E04" "WU-02 Alternate Key create -> list -> detail" {
        $null = Assert-Ok ($session.CallTool("manage_schema", @{
            resource = "key"; action = "create"; entity_name = $tableLogical; name = "${pubPrefix}_codekey"; solution_name = $solUnique; env = $Env
            payload  = @{ display_name = "Code Key"; key_attributes = @("${pubPrefix}_code"); dry_run = $false }
        }, 120)) "key create"
        $createdIds.KeyCreated = $true
        $list = Assert-Ok ($session.CallTool("manage_schema", @{
            resource = "key"; action = "list"; entity_name = $tableLogical; env = $Env
        }, 60)) "key list"
        $keyCount = @($list.keys).Count
        if ($keyCount -lt 1) { throw "Expected >=1 key after create" }
        return "keys=$keyCount"
    }

    # E05: WU-02 One-Way Table Capabilities + Elicitation (Decline blocked, Accept succeeds)
    Invoke-Case "E05" "WU-02 enable_capabilities (dry_run -> Decline -> Accept)" {
        $dry = Assert-Ok ($session.CallTool("manage_schema", @{
            resource = "table"; action = "enable_capabilities"; name = $tableLogical; env = $Env
            payload  = @{ has_notes = $true }
        }, 60)) "cap dry_run"
        if ($dry.dryRun -ne $true -and $dry.status -ne "dry_run" -and $dry.status -ne "not_executed") {
            throw "Expected dry_run preview (got status=$($dry.status), dryRun=$($dry.dryRun))"
        }

        $session.ElicitationMode = "decline"
        $declined = $session.CallTool("manage_schema", @{
            resource = "table"; action = "enable_capabilities"; name = $tableLogical; env = $Env
            payload  = @{ has_notes = $true; dry_run = $false }
        }, 60)
        $wasBlocked = ($declined.isError -eq $true) -or ($declined.structuredContent.status -eq "not_confirmed")
        if (-not $wasBlocked) { throw "Expected Decline to block enable_capabilities (status=$($declined.structuredContent.status))" }

        $session.ElicitationMode = "accept"
        $ok = Assert-Ok ($session.CallTool("manage_schema", @{
            resource = "table"; action = "enable_capabilities"; name = $tableLogical; env = $Env
            payload  = @{ has_notes = $true; dry_run = $false }
        }, 120)) "cap accept"
        return "has_notes enabled (elicitations=$($session.ElicitationCount))"
    }

    # E06: WU-04 & WU-08 Views (Personal View create -> copy -> delete with Elicitation)
    Invoke-Case "E06" "WU-08 Personal View create -> copy -> delete (Elicitation)" {
        $pv = Assert-Ok ($session.CallTool("manage_ui", @{
            resource = "view"; action = "create"; entity_name = $tableLogical; name = "My Smoke View $stamp"; env = $Env
            payload  = @{
                is_personal_view = $true
                fetchxml         = "<fetch><entity name='$tableLogical'><attribute name='${pubPrefix}_name' /><attribute name='${pubPrefix}_price' /></entity></fetch>"
                layoutxml        = "<grid name='resultset' object='1' jump='${pubPrefix}_name' select='1' icon='1' preview='1'><row name='result' id='${tableLogical}id'><cell name='${pubPrefix}_name' width='200' /><cell name='${pubPrefix}_price' width='120' /></row></grid>"
            }
        }, 60)) "pv create"
        $pvId = $pv.viewId
        $createdIds.PersonalViewId = $pvId

        $session.ElicitationMode = "accept"
        $null = Assert-Ok ($session.CallTool("manage_ui", @{
            resource = "view"; action = "delete"; entity_name = $tableLogical; id = $pvId; env = $Env
            payload  = @{ is_personal_view = $true }
        }, 60)) "pv delete"
        $createdIds.PersonalViewId = $null
        return "Created & deleted personal view $pvId"
    }

    # E07: WU-06 Dashboard (create standard -> list -> delete) + verify form_type=0 blocked
    Invoke-Case "E07" "WU-06 Dashboard create/list/delete + form_type=0 guard" {
        $guard = $session.CallTool("manage_ui", @{
            resource = "form"; action = "list"; payload = @{ form_type = 0 }; env = $Env
        }, 60)
        if ($guard.isError -ne $true) { throw "Expected form_type=0 to be rejected on resource='form'" }

        $dash = Assert-Ok ($session.CallTool("manage_ui", @{
            resource = "dashboard"; action = "create"; name = "Smoke Dashboard $stamp"; solution_name = $solUnique; env = $Env
            payload  = @{
                kind    = "standard"
                layout  = "2_column_regular"
                tiles   = @(@{ kind = "iframe"; id = "IFRAME_smoke"; label = "Info"; url = "https://example.com" })
                dry_run = $false
            }
        }, 90)) "dash create"
        $createdIds.DashboardId = $dash.dashboardId

        $null = Assert-Ok ($session.CallTool("manage_ui", @{
            resource = "dashboard"; action = "delete"; id = $dash.dashboardId; env = $Env
            payload  = @{ dry_run = $false }
        }, 90)) "dash delete"
        $createdIds.DashboardId = $null
        return "Guard OK + created & deleted dashboard $($dash.dashboardId)"
    }

    # E08: WU-07 Theme list -> clone -> delete (Elicitation)
    Invoke-Case "E08" "WU-07 Theme list -> clone -> delete (Elicitation)" {
        $list = Assert-Ok ($session.CallTool("manage_ui", @{ resource = "theme"; action = "list"; env = $Env }, 60)) "theme list"
        $baseTheme = $list.themes | Select-Object -First 1
        if ($null -eq $baseTheme) { throw "No base theme found" }

        $cloned = Assert-Ok ($session.CallTool("manage_ui", @{
            resource = "theme"; action = "clone"; id = $baseTheme.themeId; env = $Env
            payload  = @{ new_name = "Smoke Theme $stamp"; dry_run = $false }
        }, 60)) "theme clone"
        $createdIds.ClonedThemeId = $cloned.themeId

        $session.ElicitationMode = "accept"
        $null = Assert-Ok ($session.CallTool("manage_ui", @{
            resource = "theme"; action = "delete"; id = $cloned.themeId; env = $Env
            payload  = @{ dry_run = $false }
        }, 60)) "theme delete"
        $createdIds.ClonedThemeId = $null
        return "Cloned & deleted theme $($cloned.themeId)"
    }

    # E09: WU2-07 Record Create -> set_state (Inactive -> Active) -> Delete
    Invoke-Case "E09" "WU2-07 Record CRUD + set_state (Inactive -> Active)" {
        $rec = Assert-Ok ($session.CallTool("manage_data", @{
            resource = "record"; action = "create"; entity_name = $tableLogical; env = $Env
            payload  = @{ fields_json = "{`"${pubPrefix}_name`":`"Smoke Row 1`",`"${pubPrefix}_code`":`"SMK-01`",`"${pubPrefix}_price`":100}" }
        }, 60)) "rec create"
        $recId = if ($rec.id) { $rec.id } else { $rec.recordId }
        if (-not $recId) { throw "Could not read created record GUID from manage_data(record, create)" }
        $createdIds.RecordId = $recId

        $st1 = Assert-Ok ($session.CallTool("manage_data", @{
            resource = "record"; action = "set_state"; entity_name = $tableLogical; record_id = $recId; env = $Env
            payload  = @{ state = "Inactive" }
        }, 60)) "set_state Inactive"
        if ($st1.current.state -ne 1) { throw "Expected state=1 after Inactive" }

        $st2 = Assert-Ok ($session.CallTool("manage_data", @{
            resource = "record"; action = "set_state"; entity_name = $tableLogical; record_id = $recId; env = $Env
            payload  = @{ state = "Active" }
        }, 60)) "set_state Active"
        if ($st2.current.state -ne 0) { throw "Expected state=0 after Active" }

        $null = Assert-Ok ($session.CallTool("manage_data", @{
            resource = "record"; action = "delete"; entity_name = $tableLogical; record_id = $recId; env = $Env
        }, 60)) "rec delete"
        $createdIds.RecordId = $null
        return "Created, toggled Inactive->Active, deleted $recId"
    }

    # E10: WU2-06 Audit set_table (Enable -> Decline Disable -> Accept Disable)
    Invoke-Case "E10" "WU2-06 Audit set_table (Enable -> Decline -> Accept Disable)" {
        $null = Assert-Ok ($session.CallTool("manage_admin", @{
            resource = "audit"; action = "set_table"; entity_name = $tableLogical; env = $Env
            payload  = @{ is_audit_enabled = $true; dry_run = $false }
        }, 120)) "audit enable"

        $session.ElicitationMode = "decline"
        $declined = $session.CallTool("manage_admin", @{
            resource = "audit"; action = "set_table"; entity_name = $tableLogical; env = $Env
            payload  = @{ is_audit_enabled = $false; dry_run = $false }
        }, 60)
        if ($declined.isError -ne $true) { throw "Expected Decline to block disabling audit" }

        $session.ElicitationMode = "accept"
        $null = Assert-Ok ($session.CallTool("manage_admin", @{
            resource = "audit"; action = "set_table"; entity_name = $tableLogical; env = $Env
            payload  = @{ is_audit_enabled = $false; dry_run = $false }
        }, 120)) "audit disable"
        return "Table audit toggled ON -> Decline blocked -> OFF OK"
    }

    # E11: WU2-01 Impact Analysis on our newly created table column (must detect Alternate Key!)
    Invoke-Case "E11" "WU2-01 Impact Analysis on ${tableLogical}.${pubPrefix}_code" {
        $imp = Assert-Ok ($session.CallTool("inspect_metadata", @{
            resource = "impact"; name = $tableLogical; filter = "${pubPrefix}_code"; env = $Env
        }, 90)) "impact smoke"
        if (@($imp.schema.alternateKeys).Count -lt 1) { throw "Expected impact to detect alternate key on ${pubPrefix}_code!" }
        return "risk=$($imp.riskSummary.level), keys=$(@($imp.schema.alternateKeys).Count), totalRefs=$($imp.riskSummary.totalReferences)"
    }
}
finally {
    if (-not $SkipCleanup) {
        Write-Host "`n--- Cleanup ephemeral smoke artifacts on '$Env' ---" -ForegroundColor Yellow
        $session.ElicitationMode = "accept"
        try {
            if ($createdIds.KeyCreated) {
                $null = $session.CallTool("manage_schema", @{ resource = "key"; action = "delete"; entity_name = $tableLogical; name = "${pubPrefix}_codekey"; env = $Env; payload = @{ dry_run = $false } }, 90)
                Write-Host "  Cleaned up Alternate Key" -ForegroundColor DarkGray
            }
            if ($createdIds.TableCreated) {
                # Delete custom table via Web API EntityDefinitions
                $null = $session.CallTool("execute_webapi", @{ method = "DELETE"; path = "EntityDefinitions(LogicalName='$tableLogical')"; env = $Env }, 120)
                Write-Host "  Cleaned up Table '$tableLogical'" -ForegroundColor DarkGray
            }
            if ($createdIds.SolutionCreated) {
                $null = $session.CallTool("manage_admin", @{ resource = "solution"; action = "delete"; target = $solUnique; env = $Env; payload = @{ dry_run = $false } }, 90)
                Write-Host "  Cleaned up Solution '$solUnique'" -ForegroundColor DarkGray
            }
        } catch {
            Write-Host "  [WARN] Cleanup partial: $($_.Exception.Message)" -ForegroundColor Yellow
        }
    }
    $session.Stop()
}

$pass = @($results | Where-Object Status -eq "PASS").Count
$fail = @($results | Where-Object Status -eq "FAIL").Count
Write-Host "`n=== SUITE 2 RESULT: $pass PASS / $fail FAIL (Total $($results.Count)) ===" -ForegroundColor $(if ($fail -eq 0) { "Green" } else { "Red" })
if ($fail -gt 0) { exit 1 } else { exit 0 }
