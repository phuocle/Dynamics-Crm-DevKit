param([string]$WorkDir = (Split-Path $PSScriptRoot -Parent), [string]$Env = "mcp-0")
$ErrorActionPreference = "Stop"
. (Join-Path $WorkDir "TestHarness.ps1")

Initialize-LiveSuite "12" "manage_logic (custom_api CRUD, function list/detail, automation state validation)"
$stamp = (Get-Date).ToString("HHmmss")
$pubPrefix = "dks"
$solUnique = "DevKitLogic_$stamp"
$apiName = "${pubPrefix}_SmokeApi$stamp"
$state = @{ SolCreated = $false; ApiCreated = $false }

$session = [McpStdioSession]::new()
try {
    $session.Start($WorkDir, @("devkit-live-12"))
    $null = $session.Initialize($true)
    Register-LiveSession $session

    Invoke-LiveCase "12.01" "custom_api: list -> create (with req/resp params) -> detail -> update -> delete" {
        $pub = Ensure-SmokePublisher -Session $session -Env $Env -Prefix $pubPrefix
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "solution"; action = "create"; env = $Env
            payload  = @{ unique_name = $solUnique; display_name = "DevKit Logic $stamp"; publisher = $pub; version = "1.0.0.0"; dry_run = $false }
        }, 60)) "sol"
        $state.SolCreated = $true

        $null = Assert-ToolOk ($session.CallTool("manage_logic", @{ resource = "custom_api"; action = "list"; env = $Env }, 60)) "list"

        $null = Assert-ToolOk ($session.CallTool("manage_logic", @{
            resource = "custom_api"; action = "create"; name = $apiName; solution_name = $solUnique; env = $Env
            payload  = @{
                display_name = "Smoke API $stamp"
                description  = "Created by live test"
                binding_type = "Global"
                is_function  = $false
                is_private   = $false
                request_parameters  = @(@{ name = "InputText"; type = "String"; is_optional = $false })
                response_properties = @(@{ name = "OutputText"; type = "String" })
            }
        }, 90)) "create"
        $state.ApiCreated = $true

        $null = Assert-ToolOk ($session.CallTool("manage_logic", @{ resource = "custom_api"; action = "detail"; name = $apiName; env = $Env }, 60)) "detail"
        $null = Assert-ToolOk ($session.CallTool("manage_logic", @{
            resource = "custom_api"; action = "update"; name = $apiName; env = $Env
            payload  = @{ description = "Updated live test $stamp" }
        }, 60)) "update"
        $null = Assert-ToolOk ($session.CallTool("manage_logic", @{ resource = "custom_api"; action = "delete"; name = $apiName; env = $Env }, 90)) "delete"
        $state.ApiCreated = $false
        return "Custom API '$apiName' full CRUD + params OK"
    }

    Invoke-LiveCase "12.02" "function: list Power Fx functions + detail if present (mcp-0 & mcp-1)" {
        $f0 = Assert-ToolOk ($session.CallTool("manage_logic", @{ resource = "function"; action = "list"; env = $Env }, 60)) "fn mcp-0"
        $f1 = Assert-ToolOk ($session.CallTool("manage_logic", @{ resource = "function"; action = "list"; env = "mcp-1" }, 60)) "fn mcp-1"
        $first = @($f1.functions) | Select-Object -First 1
        if ($first -and $first.uniqueName) {
            $null = Assert-ToolOk ($session.CallTool("manage_logic", @{ resource = "function"; action = "detail"; name = $first.uniqueName; env = "mcp-1" }, 60)) "fn detail"
            return "function list + detail ($($first.uniqueName)) OK"
        }
        return "function list OK on mcp-0 & mcp-1 (0 functions present)"
    }

    Invoke-LiveCase "12.03" "Negative: invalid resource & invalid automation action" {
        $null = Assert-ToolErr ($session.CallTool("manage_logic", @{ resource = "bogus" }, 30)) "bad resource"
        $null = Assert-ToolErr ($session.CallTool("manage_logic", @{ resource = "workflow"; action = "bogus"; env = $Env }, 30)) "bad action"
        return "Negative validations OK"
    }
}
finally {
    $session.ElicitationMode = "accept"
    try {
        if ($state.ApiCreated) { $null = $session.CallTool("manage_logic", @{ resource = "custom_api"; action = "delete"; name = $apiName; env = $Env }, 60) }
        if ($state.SolCreated) { $null = $session.CallTool("manage_admin", @{ resource = "solution"; action = "delete"; target = $solUnique; env = $Env; payload = @{ dry_run = $false } }, 90) }
    } catch { }
    $session.Stop()
}
Complete-LiveSuite $WorkDir
exit 0
