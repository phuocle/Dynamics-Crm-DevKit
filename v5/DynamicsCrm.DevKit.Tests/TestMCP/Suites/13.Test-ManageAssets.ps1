param([string]$WorkDir = (Split-Path $PSScriptRoot -Parent), [string]$Env = "mcp-0")
$ErrorActionPreference = "Stop"
. (Join-Path $WorkDir "TestHarness.ps1")

Initialize-LiveSuite "13" "manage_assets (webresource CRUD, report list/detail)"
$stamp = (Get-Date).ToString("HHmmss")
$pubPrefix = "dks"
$solUnique = "DevKitAssets_$stamp"
$wrName = "${pubPrefix}_/scripts/asset_$stamp.js"
$state = @{ SolCreated = $false; WrId = $null }

$session = [McpStdioSession]::new()
try {
    $session.Start($WorkDir, @("devkit-live-13"))
    $null = $session.Initialize($true)
    Register-LiveSession $session

    Invoke-LiveCase "13.01" "webresource: list -> create -> detail -> update -> delete" {
        $pub = Ensure-SmokePublisher -Session $session -Env $Env -Prefix $pubPrefix
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "solution"; action = "create"; env = $Env
            payload  = @{ unique_name = $solUnique; display_name = "DevKit Assets $stamp"; publisher = $pub; version = "1.0.0.0"; dry_run = $false }
        }, 60)) "sol"
        $state.SolCreated = $true

        $null = Assert-ToolOk ($session.CallTool("manage_assets", @{ resource = "webresource"; action = "list"; env = $Env; payload = @{ max_records = 5 } }, 60)) "wr list"

        $tmpJs = Join-Path $env:TEMP "devkit_asset_$stamp.js"
        try {
            Set-Content -Path $tmpJs -Value "function smoke_$stamp() { return 1; }" -Encoding UTF8
            $wr = Assert-ToolOk ($session.CallTool("manage_assets", @{
                resource = "webresource"; action = "create"; name = $wrName; solution_name = $solUnique; env = $Env
                payload  = @{ display_name = "Asset Script $stamp"; type = "js"; file_path = $tmpJs }
            }, 90)) "wr create"
            $wrId = if ($wr.id) { $wr.id } elseif ($wr.webResourceId) { $wr.webResourceId } elseif ($wr.webResource -and $wr.webResource.id) { $wr.webResource.id } else { $wrName }
            $state.WrId = $wrId

            $null = Assert-ToolOk ($session.CallTool("manage_assets", @{ resource = "webresource"; action = "detail"; id = $wrId; env = $Env; payload = @{ include_content = $true } }, 60)) "wr detail"
            Set-Content -Path $tmpJs -Value "function smoke_$stamp() { return 2; }" -Encoding UTF8
            $null = Assert-ToolOk ($session.CallTool("manage_assets", @{ resource = "webresource"; action = "update"; id = $wrId; env = $Env; payload = @{ file_path = $tmpJs } }, 90)) "wr update"
            $null = Assert-ToolOk ($session.CallTool("manage_assets", @{ resource = "webresource"; action = "delete"; id = $wrId; env = $Env }, 90)) "wr delete"
            $state.WrId = $null
        } finally {
            if (Test-Path $tmpJs) { Remove-Item $tmpJs -Force }
        }
        return "WebResource '$wrName' full CRUD OK"
    }

    Invoke-LiveCase "13.02" "report: list & detail (mcp-0 & mcp-1)" {
        $r = Assert-ToolOk ($session.CallTool("manage_assets", @{ resource = "report"; action = "list"; env = $Env; payload = @{ max_records = 5 } }, 60)) "report list"
        $first = $r.reports | Select-Object -First 1
        if ($first) {
            $rid = if ($first.reportId) { $first.reportId } else { $first.id }
            $null = Assert-ToolOk ($session.CallTool("manage_assets", @{ resource = "report"; action = "detail"; id = $rid; env = $Env }, 60)) "report detail"
        }
        return "report list/detail OK (count=$(@($r.reports).Count))"
    }

    Invoke-LiveCase "13.03" "Negative: invalid resource" {
        $null = Assert-ToolErr ($session.CallTool("manage_assets", @{ resource = "bogus" }, 30)) "bad resource"
        return "Negative check OK"
    }
}
finally {
    $session.ElicitationMode = "accept"
    try {
        if ($state.WrId) { $null = $session.CallTool("manage_assets", @{ resource = "webresource"; action = "delete"; id = $state.WrId; env = $Env }, 60) }
        if ($state.SolCreated) { $null = $session.CallTool("manage_admin", @{ resource = "solution"; action = "delete"; target = $solUnique; env = $Env; payload = @{ dry_run = $false } }, 90) }
    } catch { }
    $session.Stop()
}
Complete-LiveSuite $WorkDir
