param(
    [string]$WorkDir = $PSScriptRoot
)

$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "McpStdioClient.ps1")

$session = [McpStdioSession]::new()
try {
    Write-Host "Starting 'devkit mcp' in $WorkDir ..." -ForegroundColor Cyan
    $session.Start($WorkDir, @("devkit-live-verify"))
    $init = $session.Initialize($false)
    Write-Host "Connected MCP Server: $($init.serverInfo.name) v$($init.serverInfo.version)" -ForegroundColor Green

    $toolsRes = $session.SendRequest("tools/list", @{}, 30)
    $promptsRes = $session.SendRequest("prompts/list", @{}, 30)
    Write-Host "Catalog: $($toolsRes.tools.Count) tool(s), $($promptsRes.prompts.Count) prompt(s)" -ForegroundColor Green

    Write-Host "`n--- 1. Discovering configured .env groups ---" -ForegroundColor Cyan
    $connRes = $session.CallTool("get_context", @{ action = "connections" }, 30)
    if ($connRes.isError) {
        throw "get_context(connections) failed: $($connRes.content[0].text)"
    }
    $groups = $connRes.structuredContent.groups
    Write-Host "Found $($groups.Count) environment group(s):" -ForegroundColor Green

    $summary = @()
    foreach ($g in $groups) {
        $selector = if ($g.alias) { $g.alias } else { $g.env }
        Write-Host "`n--- 2. Verifying LIVE connection for env='$selector' (id=$($g.env), dryRun=$($g.dryRun), auth=$($g.authType)) ---" -ForegroundColor Cyan
        try {
            $who = $session.CallTool("get_context", @{ action = "whoami"; env = $selector }, 90)
            if ($who.isError) {
                $errText = ($who.content | ForEach-Object { $_.text }) -join " "
                Write-Host "  [FAIL] $errText" -ForegroundColor Red
                $summary += [pscustomobject]@{
                    Env      = $g.env
                    Alias    = $g.alias
                    DryRun   = $g.dryRun
                    AuthType = $g.authType
                    Url      = $g.url
                    Status   = "FAIL"
                    Org      = ""
                    Version  = ""
                    User     = ""
                    IsAdmin  = $false
                    Error    = $errText
                }
            } else {
                $sc = $who.structuredContent
                $roleNames = @($sc.roles | ForEach-Object { if ($_ -is [string]) { $_ } else { $_.name } })
                $isAdmin = ($roleNames -contains "System Administrator")
                Write-Host "  [PASS] Org=$($sc.orgFriendlyName) ($($sc.orgUniqueName)) | Ver=$($sc.version) | Url=$($sc.environmentUrl) | User=$($sc.fullName) | Roles=[$($roleNames -join ', ')] (SysAdmin=$isAdmin)" -ForegroundColor Green
                $summary += [pscustomobject]@{
                    Env      = $g.env
                    Alias    = $g.alias
                    DryRun   = $g.dryRun
                    AuthType = $g.authType
                    Url      = $sc.environmentUrl
                    Status   = "PASS"
                    Org      = "$($sc.orgFriendlyName) ($($sc.orgUniqueName))"
                    Version  = $sc.version
                    User     = $sc.fullName
                    IsAdmin  = $isAdmin
                    Error    = ""
                }
            }
        } catch {
            Write-Host "  [FAIL] $($_.Exception.Message)" -ForegroundColor Red
            $summary += [pscustomobject]@{
                Env      = $g.env
                Alias    = $g.alias
                DryRun   = $g.dryRun
                AuthType = $g.authType
                Url      = $g.url
                Status   = "FAIL"
                Org      = ""
                Version  = ""
                User     = ""
                IsAdmin  = $false
                Error    = $_.Exception.Message
            }
        }
    }

    Write-Host "`n=== SUMMARY ===" -ForegroundColor Cyan
    $summary | Format-Table Env, Alias, DryRun, AuthType, Status, Org, Version, IsAdmin -AutoSize
}
catch {
    Write-Host "`n[FATAL] $($_.Exception.Message)" -ForegroundColor Red
    $errTail = $session.GetStderrTail(20)
    if ($errTail) {
        Write-Host "--- MCP Stderr (last 20 lines) ---" -ForegroundColor Yellow
        Write-Host $errTail
    }
    exit 1
}
finally {
    $session.Stop()
}
