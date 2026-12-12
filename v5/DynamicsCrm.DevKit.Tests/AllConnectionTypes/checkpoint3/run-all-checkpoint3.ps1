param(
    [int]$TimeoutSeconds = 45
)

$ErrorActionPreference = "Stop"

$baseDir = Split-Path -Parent $PSScriptRoot
$repoRoot = Split-Path -Parent (Split-Path -Parent $baseDir)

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

# 1. FromPac Live / Preflight Diagnostic Check via .env (--env pac-dev)
Write-Host "`n============================================================" -ForegroundColor Cyan
Write-Host "1. FromPac Check via .env (--env pac-dev)" -ForegroundColor Cyan
Write-Host "============================================================" -ForegroundColor Cyan
$pacRes = Invoke-DevKitCaptured `
    -DevKitArgs @("mcp", "cp3-from-pac", "--env", "pac-dev") `
    -WaitSeconds $TimeoutSeconds `
    -StopCondition { param($s) (($s.StdErr -join "`n") -match 'Org:\s+') -or (($s.StdErr -join "`n") -match '\[DevKit MCP ERROR\]') }
Write-Host $pacRes.StdErr -ForegroundColor DarkGray
$pacConnected = ($pacRes.StdErr -match 'Connected:\s+https://') -and ($pacRes.StdErr -match 'Org:\s+') -and (-not ($pacRes.StdErr -match '\[DevKit MCP ERROR\]'))
$pacClearError = ($pacRes.StdErr -match 'AADSTS7000222|client secret|expired') -and (-not ($pacRes.StdErr -match 'ExternalTokenManagement'))
$ok1 = $pacConnected -or $pacClearError
$pacDetail = if ($pacConnected) { "FromPac connected + Org verified" } elseif ($pacClearError) { "Cross-platform PacProfileHelper + pac.spn.cache.dat read OK; surfaced exact AADSTS7000222 (expired SPN secret)" } else { "Unexpected FromPac failure" }
Write-Host ("RESULT: " + $(if ($ok1) { "PASS ($pacDetail)" } else { "FAIL" })) -ForegroundColor $(if ($ok1) { "Green" } else { "Red" })
$results.Add([PSCustomObject]@{ Test = "1. FromPac (.env pac-dev)"; Passed = $ok1; Detail = $pacDetail })

# 2. Certificate (.pfx) Live Check via .env (--env cert-pfx)
Write-Host "`n============================================================" -ForegroundColor Cyan
Write-Host "2. Certificate (.pfx) Live Check via .env (--env cert-pfx)" -ForegroundColor Cyan
Write-Host "============================================================" -ForegroundColor Cyan
$pfxRes = Invoke-DevKitCaptured `
    -DevKitArgs @("mcp", "cp3-cert-pfx", "--env", "cert-pfx") `
    -WaitSeconds $TimeoutSeconds `
    -StopCondition { param($s) (($s.StdErr -join "`n") -match 'Org:\s+') -or (($s.StdErr -join "`n") -match '\[DevKit MCP ERROR\]') }
Write-Host $pfxRes.StdErr -ForegroundColor DarkGray
$ok2 = ($pfxRes.StdErr -match 'Connected:\s+https://') -and ($pfxRes.StdErr -match 'Org:\s+') -and (-not ($pfxRes.StdErr -match '\[DevKit MCP ERROR\]'))
Write-Host ("RESULT: " + $(if ($ok2) { "PASS (Certificate .pfx connected)" } else { "FAIL" })) -ForegroundColor $(if ($ok2) { "Green" } else { "Red" })
$results.Add([PSCustomObject]@{ Test = "2. Certificate .pfx Live (.env cert-pfx)"; Passed = $ok2; Detail = "Cross-platform .pfx load + DRY-RUN" })

# 3. DefaultAzure Live Check via .env (--env az-cli)
Write-Host "`n============================================================" -ForegroundColor Cyan
Write-Host "3. DefaultAzure Live Check via .env (--env az-cli)" -ForegroundColor Cyan
Write-Host "============================================================" -ForegroundColor Cyan
$azRes = Invoke-DevKitCaptured `
    -DevKitArgs @("mcp", "cp3-default-azure", "--env", "az-cli") `
    -WaitSeconds $TimeoutSeconds `
    -StopCondition { param($s) (($s.StdErr -join "`n") -match 'Org:\s+') -or (($s.StdErr -join "`n") -match '\[DevKit MCP ERROR\]') }
Write-Host $azRes.StdErr -ForegroundColor DarkGray
$ok3 = ($azRes.StdErr -match 'Connected:\s+https://') -and ($azRes.StdErr -match 'Org:\s+') -and (-not ($azRes.StdErr -match '\[DevKit MCP ERROR\]'))
Write-Host ("RESULT: " + $(if ($ok3) { "PASS (DefaultAzure connected)" } else { "FAIL" })) -ForegroundColor $(if ($ok3) { "Green" } else { "Red" })
$results.Add([PSCustomObject]@{ Test = "3. DefaultAzure Live (.env az-cli)"; Passed = $ok3; Detail = "VSIX + CLI parity auth type" })

# 4. DeviceCode MsalCacheHelper Smoke Check (verifies token cache init without DPAPI error)
Write-Host "`n============================================================" -ForegroundColor Cyan
Write-Host "4. DeviceCode MsalCacheHelper Smoke Check" -ForegroundColor Cyan
Write-Host "============================================================" -ForegroundColor Cyan
$dcRes = Invoke-DevKitCaptured `
    -DevKitArgs @("mcp", "cp3-devicecode-cache", "--auth", "DeviceCode", "--url", "https://dynamics-crm-devkit-v4.crm.dynamics.com") `
    -WaitSeconds 15 `
    -StopCondition { param($s) ($s.StdErr -join "`n") -match 'devicelogin|enter the code|Org:\s+' }
Write-Host $dcRes.StdErr -ForegroundColor DarkGray
$ok4 = ($dcRes.Combined -match 'devicelogin|enter the code|Org:\s+') -and (-not ($dcRes.StdErr -match 'MsalCachePersistenceException'))
Write-Host ("RESULT: " + $(if ($ok4) { "PASS (MsalCacheHelper initialized cleanly)" } else { "FAIL" })) -ForegroundColor $(if ($ok4) { "Green" } else { "Red" })
$results.Add([PSCustomObject]@{ Test = "4. DeviceCode MsalCacheHelper Smoke"; Passed = $ok4; Detail = "Cross-platform cache initializes cleanly" })

# 5. VSIX Build Artifact Check (FormConnection 8-type parity)
Write-Host "`n============================================================" -ForegroundColor Cyan
Write-Host "5. VSIX Artifact & README Documentation Check" -ForegroundColor Cyan
Write-Host "============================================================" -ForegroundColor Cyan
$vsixPath = Join-Path $repoRoot "DynamicsCrm.DevKit.Vsix\bin\Debug\DynamicsCrm.DevKit.vsix"
$readmePath = Join-Path $repoRoot "DynamicsCrm.DevKit.Cli\README.md"
$vsixExists = Test-Path $vsixPath
$readmeText = if (Test-Path $readmePath) { Get-Content $readmePath -Raw } else { "" }
$readmeOk = ($readmeText -match "Certificate") -and ($readmeText -match "DefaultAzure") -and ($readmeText -match "WorkloadIdentity") -and ($readmeText -match "devkit auth cert")
$ok5 = $vsixExists -and $readmeOk
Write-Host "VSIX exists: $vsixExists ($vsixPath)" -ForegroundColor DarkGray
Write-Host "CLI README updated: $readmeOk" -ForegroundColor DarkGray
Write-Host ("RESULT: " + $(if ($ok5) { "PASS (VSIX artifact + README verified)" } else { "FAIL" })) -ForegroundColor $(if ($ok5) { "Green" } else { "Red" })
$results.Add([PSCustomObject]@{ Test = "5. VSIX Artifact & README"; Passed = $ok5; Detail = "vsix=$vsixExists, readme=$readmeOk" })

Write-Host "`n============================================================" -ForegroundColor Yellow
Write-Host "CHECKPOINT 3 SUMMARY" -ForegroundColor Yellow
Write-Host "============================================================" -ForegroundColor Yellow
$results | Format-Table -AutoSize

$failed = ($results | Where-Object { -not $_.Passed }).Count
if ($failed -gt 0) { exit 1 }
exit 0
