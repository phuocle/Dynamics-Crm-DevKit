param(
    [string]$TenantId = "",
    [int]$TimeoutSeconds = 30,
    [switch]$SkipDefaultAzureLive
)

$ErrorActionPreference = "Stop"

$baseDir = Split-Path -Parent $PSScriptRoot
$envPath = Join-Path $baseDir ".env"

function Read-DotEnv([string]$path) {
    $map = @{}
    if (-not (Test-Path $path)) { return $map }
    foreach ($raw in Get-Content $path) {
        $line = $raw.Trim()
        if ([string]::IsNullOrWhiteSpace($line) -or $line.StartsWith("#")) { continue }
        $idx = $line.IndexOf('=')
        if ($idx -le 0) { continue }
        $k = $line.Substring(0, $idx).Trim()
        $v = $line.Substring($idx + 1).Trim().Trim('"').Trim("'")
        $map[$k] = $v
    }
    return $map
}

$localEnv = Read-DotEnv $envPath
$url = $localEnv["DEVKIT_1_URL"]
if ([string]::IsNullOrWhiteSpace($url)) { $url = "https://dynamics-crm-devkit-v4.crm.dynamics.com" }
if ([string]::IsNullOrWhiteSpace($TenantId)) { $TenantId = $localEnv["DEVKIT_1_TENANT_ID"] }

function Invoke-DevKitCaptured {
    param(
        [string[]]$DevKitArgs,
        [int]$WaitSeconds = 20,
        [scriptblock]$StopCondition = $null
    )

    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = "devkit"
    $psi.Arguments = ($DevKitArgs | ForEach-Object { if ($_ -match '\s|;') { "`"$_`"" } else { $_ } }) -join " "
    $psi.WorkingDirectory = $baseDir
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.RedirectStandardInput = $true
    $psi.CreateNoWindow = $true

    $proc = New-Object System.Diagnostics.Process
    $proc.StartInfo = $psi

    $state = [hashtable]::Synchronized(@{
        StdOut = (New-Object System.Collections.Generic.List[string])
        StdErr = (New-Object System.Collections.Generic.List[string])
    })

    $outEvent = Register-ObjectEvent -InputObject $proc -EventName OutputDataReceived -MessageData $state -Action {
        if ($null -ne $EventArgs.Data) { $Event.MessageData.StdOut.Add($EventArgs.Data) }
    }
    $errEvent = Register-ObjectEvent -InputObject $proc -EventName ErrorDataReceived -MessageData $state -Action {
        if ($null -ne $EventArgs.Data) { $Event.MessageData.StdErr.Add($EventArgs.Data) }
    }

    $proc.Start() | Out-Null
    $proc.BeginOutputReadLine()
    $proc.BeginErrorReadLine()

    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    while ($sw.Elapsed.TotalSeconds -lt $WaitSeconds) {
        if ($null -ne $StopCondition -and (& $StopCondition $state)) { break }
        if ($proc.HasExited) { Start-Sleep -Milliseconds 250; break }
        Start-Sleep -Milliseconds 200
    }

    if (-not $proc.HasExited) {
        try { $proc.Kill() } catch {}
        $proc.WaitForExit(3000) | Out-Null
    }
    Start-Sleep -Milliseconds 150
    Unregister-Event -SourceIdentifier $outEvent.Name -ErrorAction SilentlyContinue
    Unregister-Event -SourceIdentifier $errEvent.Name -ErrorAction SilentlyContinue
    Remove-Job -Id $outEvent.Id -Force -ErrorAction SilentlyContinue
    Remove-Job -Id $errEvent.Id -Force -ErrorAction SilentlyContinue

    return [PSCustomObject]@{
        StdOut   = ($state.StdOut -join "`n")
        StdErr   = ($state.StdErr -join "`n")
        Combined = (($state.StdOut -join "`n") + "`n" + ($state.StdErr -join "`n"))
    }
}

$results = New-Object System.Collections.Generic.List[object]

# 1. CLI Help & MCP Setup Guide check
Write-Host "`n============================================================" -ForegroundColor Cyan
Write-Host "1. CLI --help & MCP --setup-guide advertise Wave 2 auth types" -ForegroundColor Cyan
Write-Host "============================================================" -ForegroundColor Cyan
$helpRes  = Invoke-DevKitCaptured -DevKitArgs @("--help") -WaitSeconds 15
$guideRes = Invoke-DevKitCaptured -DevKitArgs @("mcp", "--setup-guide") -WaitSeconds 15
$helpOk = ($helpRes.Combined -match "DefaultAzure") -and ($helpRes.Combined -match "ManagedIdentity") -and ($helpRes.Combined -match "WorkloadIdentity")
$guideOk = ($guideRes.Combined -match "DefaultAzure") -and ($guideRes.Combined -match "ManagedIdentity") -and ($guideRes.Combined -match "WorkloadIdentity")
$ok1 = $helpOk -and $guideOk
Write-Host ("RESULT: " + $(if ($ok1) { "PASS" } else { "FAIL" })) -ForegroundColor $(if ($ok1) { "Green" } else { "Red" })
$results.Add([PSCustomObject]@{ Test = "1. Help & Setup Guide"; Passed = $ok1; Detail = "help=$helpOk, setup-guide=$guideOk" })

# 2. Sovereign Cloud Smoke Check (US Government DeviceCode -> deviceloginus)
Write-Host "`n============================================================" -ForegroundColor Cyan
Write-Host "2. Sovereign Cloud Smoke Check (US Gov DeviceCode endpoint)" -ForegroundColor Cyan
Write-Host "============================================================" -ForegroundColor Cyan
$govRes = Invoke-DevKitCaptured `
    -DevKitArgs @("mcp", "cp2-usgov-smoke", "--auth", "DeviceCode", "--url", "https://fake.crm.microsoftdynamics.us") `
    -WaitSeconds 15 `
    -StopCondition { param($s) ($s.StdErr -join "`n") -match 'deviceloginus|microsoftonline\.us' }
Write-Host $govRes.StdErr -ForegroundColor DarkGray
$ok2 = $govRes.Combined -match 'deviceloginus|microsoftonline\.us'
Write-Host ("RESULT: " + $(if ($ok2) { "PASS (US Gov endpoint detected)" } else { "FAIL (US Gov endpoint NOT detected)" })) -ForegroundColor $(if ($ok2) { "Green" } else { "Red" })
$results.Add([PSCustomObject]@{ Test = "2. Sovereign Cloud US Gov Smoke"; Passed = $ok2; Detail = "DeviceCode URL points to US Gov" })

# 3. ManagedIdentity Negative Check on Local Machine (must fail cleanly without hanging)
Write-Host "`n============================================================" -ForegroundColor Cyan
Write-Host "3. ManagedIdentity Local Negative Check (non-Azure host)" -ForegroundColor Cyan
Write-Host "============================================================" -ForegroundColor Cyan
$miRes = Invoke-DevKitCaptured `
    -DevKitArgs @("mcp", "cp2-mi-local", "--auth", "ManagedIdentity", "--url", $url) `
    -WaitSeconds 20 `
    -StopCondition { param($s) ($s.StdErr -join "`n") -match '\[DevKit MCP ERROR\]' }
Write-Host $miRes.StdErr -ForegroundColor DarkGray
$ok3 = ($miRes.StdErr -match '\[DevKit MCP ERROR\]') -and ($miRes.StdErr -match 'ManagedIdentity|IMDS|endpoint|unavailable|Authentication')
Write-Host ("RESULT: " + $(if ($ok3) { "PASS (clean local error)" } else { "FAIL (unexpected error/timeout)" })) -ForegroundColor $(if ($ok3) { "Green" } else { "Red" })
$results.Add([PSCustomObject]@{ Test = "3. ManagedIdentity Local Negative"; Passed = $ok3; Detail = "Fails cleanly off Azure" })

# 4. DefaultAzure Live Check (requires az login --tenant <TENANT_ID> --allow-no-subscriptions)
if (-not $SkipDefaultAzureLive) {
    Write-Host "`n============================================================" -ForegroundColor Cyan
    Write-Host "4. DefaultAzure Live Check (az login / VS credential chain)" -ForegroundColor Cyan
    Write-Host "============================================================" -ForegroundColor Cyan
    $daArgs = @("mcp", "cp2-default-azure", "--auth", "DefaultAzure", "--url", $url)
    if (-not [string]::IsNullOrWhiteSpace($TenantId)) {
        $daArgs += @("--tenantid", $TenantId)
    }
    $daRes = Invoke-DevKitCaptured `
        -DevKitArgs $daArgs `
        -WaitSeconds $TimeoutSeconds `
        -StopCondition { param($s) (($s.StdErr -join "`n") -match 'Org:\s+') -or (($s.StdErr -join "`n") -match '\[DevKit MCP ERROR\]') }
    Write-Host $daRes.StdErr -ForegroundColor DarkGray
    $ok4 = ($daRes.StdErr -match 'Connected:\s+https://') -and ($daRes.StdErr -match 'Org:\s+') -and (-not ($daRes.StdErr -match '\[DevKit MCP ERROR\]'))
    Write-Host ("RESULT: " + $(if ($ok4) { "PASS (Connected + Org verified)" } else { "FAIL (Run 'az login --tenant $TenantId --allow-no-subscriptions' first)" })) -ForegroundColor $(if ($ok4) { "Green" } else { "Red" })
    $results.Add([PSCustomObject]@{ Test = "4. DefaultAzure Live (args-only)"; Passed = $ok4; Detail = "Requires az login on target tenant" })

    # 5. DefaultAzure Live via .env Group 4 (DEVKIT_4_* / --env az-cli)
    Write-Host "`n============================================================" -ForegroundColor Cyan
    Write-Host "5. DefaultAzure Live via .env Group 4 (--env az-cli)" -ForegroundColor Cyan
    Write-Host "============================================================" -ForegroundColor Cyan
    $daEnvRes = Invoke-DevKitCaptured `
        -DevKitArgs @("mcp", "cp2-env-az-cli", "--env", "az-cli") `
        -WaitSeconds $TimeoutSeconds `
        -StopCondition { param($s) (($s.StdErr -join "`n") -match 'Org:\s+') -or (($s.StdErr -join "`n") -match '\[DevKit MCP ERROR\]') }
    Write-Host $daEnvRes.StdErr -ForegroundColor DarkGray
    $ok5 = ($daEnvRes.StdErr -match 'Connected:\s+https://') -and ($daEnvRes.StdErr -match 'Org:\s+') -and (-not ($daEnvRes.StdErr -match '\[DevKit MCP ERROR\]'))
    Write-Host ("RESULT: " + $(if ($ok5) { "PASS (Connected + Org verified via .env)" } else { "FAIL" })) -ForegroundColor $(if ($ok5) { "Green" } else { "Red" })
    $results.Add([PSCustomObject]@{ Test = "5. DefaultAzure Live (.env az-cli)"; Passed = $ok5; Detail = "Reads DEVKIT_4_* from .env" })

    # 6. WorkloadIdentity Live via .env Group 5 (DEVKIT_5_* / --env workload-id)
    Write-Host "`n============================================================" -ForegroundColor Cyan
    Write-Host "6. WorkloadIdentity Live via .env Group 5 (--env workload-id)" -ForegroundColor Cyan
    Write-Host "============================================================" -ForegroundColor Cyan
    $wiEnvRes = Invoke-DevKitCaptured `
        -DevKitArgs @("mcp", "cp2-env-workload-id", "--env", "workload-id") `
        -WaitSeconds $TimeoutSeconds `
        -StopCondition { param($s) (($s.StdErr -join "`n") -match 'Org:\s+') -or (($s.StdErr -join "`n") -match '\[DevKit MCP ERROR\]') }
    Write-Host $wiEnvRes.StdErr -ForegroundColor DarkGray
    $ok6 = ($wiEnvRes.StdErr -match 'Connected:\s+https://') -and ($wiEnvRes.StdErr -match 'Org:\s+') -and (-not ($wiEnvRes.StdErr -match '\[DevKit MCP ERROR\]'))
    Write-Host ("RESULT: " + $(if ($ok6) { "PASS (Connected + Org verified via .env)" } else { "FAIL" })) -ForegroundColor $(if ($ok6) { "Green" } else { "Red" })
    $results.Add([PSCustomObject]@{ Test = "6. WorkloadIdentity Live (.env workload-id)"; Passed = $ok6; Detail = "Reads DEVKIT_5_* (ChainedTokenCredential)" })
}

Write-Host "`n============================================================" -ForegroundColor Yellow
Write-Host "CHECKPOINT 2 SUMMARY" -ForegroundColor Yellow
Write-Host "============================================================" -ForegroundColor Yellow
$results | Format-Table -AutoSize

$failed = ($results | Where-Object { -not $_.Passed }).Count
if ($failed -gt 0) { exit 1 }
exit 0
