param(
    [string]$WorkDir = $PSScriptRoot
)

$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "McpStdioClient.ps1")

$results = [System.Collections.Generic.List[object]]::new()

function Invoke-TestCase {
    param(
        [string]$Id,
        [string]$Name,
        [scriptblock]$Body
    )
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    try {
        $detail = & $Body
        $sw.Stop()
        Write-Host ("  [PASS] {0,-5} {1,-55} ({2}ms) {3}" -f $Id, $Name, $sw.ElapsedMilliseconds, $detail) -ForegroundColor Green
        $results.Add([pscustomobject]@{ Id = $Id; Name = $Name; Status = "PASS"; Ms = $sw.ElapsedMilliseconds; Detail = "$detail" })
    } catch {
        $sw.Stop()
        Write-Host ("  [FAIL] {0,-5} {1,-55} ({2}ms) {3}" -f $Id, $Name, $sw.ElapsedMilliseconds, $_.Exception.Message) -ForegroundColor Red
        $results.Add([pscustomobject]@{ Id = $Id; Name = $Name; Status = "FAIL"; Ms = $sw.ElapsedMilliseconds; Detail = $_.Exception.Message })
    }
}

function Assert-ToolOk($res, [string]$label) {
    if ($null -eq $res) { throw "${label}: null result" }
    if ($res.isError -eq $true) {
        $txt = ($res.content | ForEach-Object { $_.text }) -join " "
        throw "${label} returned isError=true: $txt"
    }
    return $res.structuredContent
}

$session = [McpStdioSession]::new()
try {
    Write-Host "=== LIVE SUITE 1: READ-ONLY, MULTI-ENV DIFF & DRY-RUN GUARD ===" -ForegroundColor Cyan
    $session.Start($WorkDir, @("devkit-live-suite1"))
    $null = $session.Initialize($true)

    Invoke-TestCase "T01" "Catalog: 14 tools & 6 prompts + prompts/get" {
        $t = $session.SendRequest("tools/list", @{}, 30)
        $p = $session.SendRequest("prompts/list", @{}, 30)
        if ($t.tools.Count -ne 14) { throw "Expected 14 tools, got $($t.tools.Count)" }
        if ($p.prompts.Count -ne 6) { throw "Expected 6 prompts, got $($p.prompts.Count)" }
        $g = $session.SendRequest("prompts/get", @{ name = "impact_analysis"; arguments = @{ entity_name = "account"; column_name = "name" } }, 30)
        if (-not $g.messages -or $g.messages.Count -lt 1) { throw "prompts/get returned no messages" }
        return "tools=14, prompts=6"
    }

    Invoke-TestCase "T02" "read_instruction: required name + exact section (no catalog or full-guide mode)" {
        $empty = $session.CallTool("read_instruction", @{}, 30)
        if ($empty.isError -ne $true) { throw "read_instruction without arguments must be rejected (no catalog mode)" }
        $sec = Assert-ToolOk ($session.CallTool("read_instruction", @{ name = "schema_tools_guide"; section = "table, dependencies" }, 30)) "sections"
        if ($sec.mode -ne "section") { throw "Expected mode=section, got $($sec.mode)" }
        if ((@($sec.matchedSections) -join ",") -ne "table,dependencies") { throw "Expected matchedSections=table,dependencies, got $(@($sec.matchedSections) -join ',')" }
        return "mode=$($sec.mode), matched=$(@($sec.matchedSections) -join ','), lines=$($sec.lines)/$($sec.totalLines)"
    }

    Invoke-TestCase "T03" "inspect_metadata(tables): account full (mcp-0)" {
        $sc = Assert-ToolOk ($session.CallTool("inspect_metadata", @{ resource = "tables"; name = "account"; detail_level = "full"; env = "mcp-0" }, 60)) "tables"
        return "attrs=$($sc.attributes.Count), rels1N=$($sc.oneToManyRelationships.Count)"
    }

    Invoke-TestCase "T04" "inspect_metadata(pages): canvasapp discovery (mcp-1)" {
        $sc = Assert-ToolOk ($session.CallTool("inspect_metadata", @{ resource = "pages"; env = "mcp-1" }, 60)) "pages"
        return "pages=$($sc.count)"
    }

    Invoke-TestCase "T05" "WU2-01 inspect_metadata(impact): account.name (mcp-1)" {
        $sc = Assert-ToolOk ($session.CallTool("inspect_metadata", @{ resource = "impact"; name = "account"; filter = "name"; env = "mcp-1" }, 120)) "impact"
        return "risk=$($sc.riskSummary.level), refs=$($sc.riskSummary.totalReferences) (forms=$($sc.forms.Count), views=$($sc.views.Count))"
    }

    Invoke-TestCase "T06" "WU2-02 env_diff(table): account mcp-0 vs mcp-1" {
        $sc = Assert-ToolOk ($session.CallTool("inspect_metadata", @{ resource = "env_diff"; name = "account"; env = "mcp-0"; options = @{ compare_env = "mcp-1"; scope = "table" } }, 120)) "env_diff table"
        return "onlySrc=$($sc.columns.onlyInSource.Count), onlyCmp=$($sc.columns.onlyInCompare.Count), changed=$($sc.columns.changed.Count)"
    }

    Invoke-TestCase "T07" "WU2-02 env_diff(env_vars): mcp-1 vs mcp-2" {
        $sc = Assert-ToolOk ($session.CallTool("inspect_metadata", @{ resource = "env_diff"; env = "mcp-1"; options = @{ compare_env = "mcp-2"; scope = "env_vars" } }, 120)) "env_diff env_vars"
        return "onlySrc=$($sc.onlyInSource.Count), onlyCmp=$($sc.onlyInCompare.Count), diff=$($sc.differentValues.Count)"
    }

    Invoke-TestCase "T08" "WU2-02 env_diff(roles): System Customizer mcp-0 vs mcp-1" {
        $sc = Assert-ToolOk ($session.CallTool("inspect_metadata", @{ resource = "env_diff"; name = "System Customizer"; env = "mcp-0"; options = @{ compare_env = "mcp-1"; scope = "roles" } }, 120)) "env_diff roles"
        return "onlySrc=$($sc.onlyInSource.Count), onlyCmp=$($sc.onlyInCompare.Count), depthDiff=$($sc.depthChanged.Count)"
    }

    $who0 = Assert-ToolOk ($session.CallTool("get_context", @{ action = "whoami"; env = "mcp-0" }, 60)) "whoami"
    Invoke-TestCase "T09" "WU2-03 role(effective_privileges): mcp-0 user on account" {
        $sc = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "role"; action = "effective_privileges"; target = $who0.userId; entity_name = "account"; env = "mcp-0" }, 60)) "effective_privileges"
        if ($sc.effectivePrivilegeCount -lt 1) { throw "Expected >=1 effective privileges for SysAdmin on account" }
        return "privs=$($sc.effectivePrivilegeCount), directRoles=$($sc.directRoles.Count)"
    }

    Invoke-TestCase "T10" "WU2-03 role(compare): SysAdmin vs SysCustomizer (account)" {
        $sc = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "role"; action = "compare"; target = "System Administrator"; entity_name = "account"; payload = @{ compare_role = "System Customizer" }; env = "mcp-0" }, 60)) "role compare"
        return "onlyA=$($sc.onlyInRoleACount), onlyB=$($sc.onlyInRoleBCount), depthDiff=$($sc.depthChangedCount), same=$($sc.unchangedCount)"
    }

    Invoke-TestCase "T11" "WU2-04 inspect_diagnostics(health_check): org mcp-1" {
        $sc = Assert-ToolOk ($session.CallTool("inspect_diagnostics", @{ resource = "health_check"; env = "mcp-1" }, 120)) "health_check"
        return "status=$($sc.healthStatus), err=$($sc.counts.errors), warn=$($sc.counts.warnings), info=$($sc.counts.info)"
    }

    Invoke-TestCase "T12" "WU2-06 manage_admin(audit, status): org mcp-0" {
        $sc = Assert-ToolOk ($session.CallTool("manage_admin", @{ resource = "audit"; action = "status"; env = "mcp-0" }, 60)) "audit status"
        return "orgAudit=$($sc.organization.isAuditEnabled), auditedTables=$($sc.auditedTableCount)"
    }

    Invoke-TestCase "T13" "Dry-Run Guard on mcp-1 blocks live publisher create" {
        $res = $session.CallTool("manage_admin", @{
            resource = "publisher"
            action   = "create"
            env      = "mcp-1"
            payload  = @{ unique_name = "should_never_create"; display_name = "Blocked"; prefix = "blk"; dry_run = $false }
        }, 60)
        $blocked = ($res.isError -eq $true) -or ($res.structuredContent.status -eq "not_executed") -or ($res.structuredContent.status -eq "dry_run")
        if (-not $blocked) { throw "Expected dry-run guard to block mutation on mcp-1!" }
        return "Blocked cleanly (status=$($res.structuredContent.status), isError=$($res.isError))"
    }

    $pass = @($results | Where-Object Status -eq "PASS").Count
    $fail = @($results | Where-Object Status -eq "FAIL").Count
    Write-Host "`n=== SUITE 1 RESULT: $pass PASS / $fail FAIL (Total $($results.Count)) ===" -ForegroundColor $(if ($fail -eq 0) { "Green" } else { "Red" })
    if ($fail -gt 0) { exit 1 } else { exit 0 }
}
finally {
    $session.Stop()
}
