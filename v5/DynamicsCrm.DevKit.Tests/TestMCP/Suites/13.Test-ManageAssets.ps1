param([string]$WorkDir = (Split-Path $PSScriptRoot -Parent), [string]$Env = "mcp-0")
$ErrorActionPreference = "Stop"
. (Join-Path $WorkDir "TestHarness.ps1")

Initialize-LiveSuite "13" "manage_assets (webresource CRUD & SSRS report list/detail/download/create/add_dataset/update_dataset)"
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

    Invoke-LiveCase "13.02" "report: list -> detail -> download existing SSRS report" {
        $r = Assert-ToolOk ($session.CallTool("manage_assets", @{ resource = "report"; action = "list"; env = $Env; payload = @{ max_records = 5 } }, 60)) "report list"
        $first = $r.reports | Select-Object -First 1
        if ($null -eq $first) { throw "No reports found in org" }
        $rid = if ($first.reportId) { $first.reportId } else { $first.id }
        $null = Assert-ToolOk ($session.CallTool("manage_assets", @{ resource = "report"; action = "detail"; id = $rid; env = $Env }, 60)) "report detail"

        $dlDir = Join-Path $env:TEMP "devkit_rpt_dl_$stamp"
        try {
            $dl = Assert-ToolOk ($session.CallTool("manage_assets", @{
                resource = "report"; action = "download"; id = $rid; env = $Env
                payload  = @{ output_folder = $dlDir }
            }, 90)) "report download"
            $saved = if ($dl.savedPath) { $dl.savedPath } else { $dl.filePath }
            if ($saved -and -not (Test-Path $saved)) { throw "Downloaded RDL not found at $saved" }
            return "report list/detail/download OK (count=$(@($r.reports).Count))"
        } finally {
            if (Test-Path $dlDir) { Remove-Item $dlDir -Recurse -Force }
        }
    }

    Invoke-LiveCase "13.03" "report: create local .rdl -> add_dataset -> update_dataset (FetchXML)" {
        $rptDir = Join-Path $env:TEMP "devkit_rpt_local_$stamp"
        try {
            $cr = Assert-ToolOk ($session.CallTool("manage_assets", @{
                resource = "report"; action = "create"; name = "SmokeReport_$stamp"; env = $Env
                payload  = @{ output_folder = $rptDir }
            }, 60)) "report create"
            $rdlPath = if ($cr.filePath) { $cr.filePath } elseif ($cr.savedPath) { $cr.savedPath } else { Join-Path $rptDir "SmokeReport_$stamp.rdl" }
            if (-not (Test-Path $rdlPath)) { throw "Created RDL not found at $rdlPath" }

            $null = Assert-ToolOk ($session.CallTool("manage_assets", @{
                resource = "report"; action = "add_dataset"; env = $Env
                payload  = @{
                    file_path    = $rdlPath
                    dataset_name = "AccountsDS"
                    fetchxml     = "<fetch><entity name='account'><attribute name='accountid' /><attribute name='name' /></entity></fetch>"
                }
            }, 60)) "add_dataset"

            $null = Assert-ToolOk ($session.CallTool("manage_assets", @{
                resource = "report"; action = "update_dataset"; env = $Env
                payload  = @{
                    file_path    = $rdlPath
                    dataset_name = "AccountsDS"
                    fetchxml     = "<fetch><entity name='account'><attribute name='accountid' /><attribute name='name' /><attribute name='telephone1' /></entity></fetch>"
                }
            }, 60)) "update_dataset"

            return "Local RDL create + add_dataset + update_dataset OK"
        } finally {
            if (Test-Path $rptDir) { Remove-Item $rptDir -Recurse -Force }
        }
    }

    Invoke-LiveCase "13.04" "Negative: invalid resource" {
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
