param(
    [string]$TenantId = "",
    [int]$TimeoutSeconds = 25
)

$ErrorActionPreference = "Stop"

$baseDir = Split-Path -Parent $PSScriptRoot
$envPath = Join-Path $baseDir ".env"
$rootEnvPath = "D:\github\Dynamics-Crm-DevKit\v5\.env"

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
$rootEnv  = Read-DotEnv $rootEnvPath

$url        = $localEnv["DEVKIT_1_URL"]
$clientId   = $localEnv["DEVKIT_1_CLIENT_ID"]
$thumbprint = $localEnv["DEVKIT_1_CERT_THUMBPRINT"]
$pfxPath    = $localEnv["DEVKIT_2_CERT_PATH"]
$pfxPwd     = $localEnv["DEVKIT_2_CERT_PASSWORD"]
if ([string]::IsNullOrWhiteSpace($TenantId)) {
    $TenantId = $localEnv["DEVKIT_1_TENANT_ID"]
}
$clientSecret = $rootEnv["DEVKIT_CLIENT_SECRET"]

function Test-McpConnect {
    param(
        [string]$TestName,
        [string[]]$DevKitArgs,
        [string]$ForbiddenSecret = ""
    )

    Write-Host "`n============================================================" -ForegroundColor Cyan
    Write-Host "RUNNING: $TestName" -ForegroundColor Cyan
    Write-Host "============================================================" -ForegroundColor Cyan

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
        Lines     = (New-Object System.Collections.Generic.List[string])
        Connected = $false
        HasOrg    = $false
        HasError  = $false
    })

    $errEvent = Register-ObjectEvent -InputObject $proc -EventName ErrorDataReceived -MessageData $state -Action {
        $line = $EventArgs.Data
        if ($null -ne $line) {
            $s = $Event.MessageData
            $s.Lines.Add($line)
            if ($line -match 'Connected:\s+https://') { $s.Connected = $true }
            if ($line -match 'Org:\s+') { $s.HasOrg = $true }
            if ($line -match '\[DevKit MCP ERROR\]') { $s.HasError = $true }
        }
    }

    $proc.Start() | Out-Null
    $proc.BeginErrorReadLine()

    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    while ($sw.Elapsed.TotalSeconds -lt $TimeoutSeconds) {
        if ($state.Connected -and $state.HasOrg) { break }
        if ($state.HasError -and $proc.HasExited) { break }
        if ($proc.HasExited) { Start-Sleep -Milliseconds 300; break }
        Start-Sleep -Milliseconds 200
    }

    if (-not $proc.HasExited) {
        try { $proc.Kill() } catch {}
        $proc.WaitForExit(3000) | Out-Null
    }
    Start-Sleep -Milliseconds 150
    Unregister-Event -SourceIdentifier $errEvent.Name -ErrorAction SilentlyContinue
    Remove-Job -Id $errEvent.Id -Force -ErrorAction SilentlyContinue

    foreach ($l in $state.Lines) {
        Write-Host "  $l" -ForegroundColor DarkGray
    }

    $allText = $state.Lines -join "`n"
    $secretLeaked = (-not [string]::IsNullOrEmpty($ForbiddenSecret)) -and $allText.Contains($ForbiddenSecret)

    $passed = $state.Connected -and $state.HasOrg -and (-not $state.HasError) -and (-not $secretLeaked)
    $reason = if ($passed) { "Connected + Org verified" }
              elseif ($secretLeaked) { "FAIL: Secret/password leaked in stderr!" }
              elseif ($state.HasError) { "FAIL: MCP error reported" }
              else { "FAIL: Timeout after ${TimeoutSeconds}s without Connected/Org" }

    if ($passed) {
        Write-Host "RESULT: PASS ($reason)" -ForegroundColor Green
    } else {
        Write-Host "RESULT: FAIL ($reason)" -ForegroundColor Red
    }

    return [PSCustomObject]@{
        Test   = $TestName
        Status = if ($passed) { "PASS" } else { "FAIL" }
        Detail = $reason
    }
}

$results = @()

# Test 1: Certificate via Windows Cert Store Thumbprint
$t1Args = @("mcp", "cp1-cert-thumb", "--auth", "Certificate", "--url", $url, "--clientid", $clientId, "--certthumbprint", $thumbprint, "--certstore", "My")
if (-not [string]::IsNullOrWhiteSpace($TenantId)) { $t1Args += @("--tenantid", $TenantId) }
$results += Test-McpConnect -TestName "1. Certificate (Thumbprint)" -DevKitArgs $t1Args

# Test 2: Certificate via .pfx file path (alias ClientCertificate)
$t2Args = @("mcp", "cp1-cert-pfx", "--auth", "ClientCertificate", "--url", $url, "--clientid", $clientId, "--certpath", $pfxPath, "--certpassword", $pfxPwd)
if (-not [string]::IsNullOrWhiteSpace($TenantId)) { $t2Args += @("--tenantid", $TenantId) }
$results += Test-McpConnect -TestName "2. ClientCertificate (.pfx file)" -DevKitArgs $t2Args -ForbiddenSecret $pfxPwd

# Test 3: --conn Raw SDK Passthrough with AuthType=Certificate
$connCert = "AuthType=Certificate;Url=$url;ClientId=$clientId;Thumbprint=$thumbprint;StoreName=My;"
if (-not [string]::IsNullOrWhiteSpace($TenantId)) { $connCert += "TenantId=$TenantId;" }
$results += Test-McpConnect -TestName "3. --conn Raw Passthrough (Certificate)" -DevKitArgs @("mcp", "cp1-conn-cert", "--conn", $connCert)

# Test 4: --conn Raw SDK Passthrough with AuthType=ClientSecret + RequireNewInstance (+ optional TenantId)
if (-not [string]::IsNullOrWhiteSpace($clientSecret)) {
    $connSpn = "AuthType=ClientSecret;Url=$url;ClientId=$clientId;ClientSecret=$clientSecret;RequireNewInstance=true;"
    if (-not [string]::IsNullOrWhiteSpace($TenantId)) { $connSpn += "TenantId=$TenantId;" }
    $results += Test-McpConnect -TestName "4. --conn Raw Passthrough (ClientSecret + RequireNewInstance)" -DevKitArgs @("mcp", "cp1-conn-spn", "--conn", $connSpn) -ForbiddenSecret $clientSecret
} else {
    $results += [PSCustomObject]@{ Test = "4. --conn Raw Passthrough (ClientSecret)"; Status = "SKIP"; Detail = "DEVKIT_CLIENT_SECRET not found in root .env" }
}

# Test 5: .env Multi-Group mode (--env cert-thumb and --env cert-pfx)
$results += Test-McpConnect -TestName "5A. MCP .env group (--env cert-thumb)" -DevKitArgs @("mcp", "cp1-env-thumb", "--env", "cert-thumb")
$results += Test-McpConnect -TestName "5B. MCP .env group (--env cert-pfx)" -DevKitArgs @("mcp", "cp1-env-pfx", "--env", "cert-pfx") -ForbiddenSecret $pfxPwd

Write-Host "`n==================== CHECKPOINT 1 SUMMARY ====================" -ForegroundColor Yellow
$results | Format-Table -AutoSize
