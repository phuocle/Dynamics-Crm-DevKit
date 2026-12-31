# Reusable MCP stdio JSON-RPC client for automated live testing of `devkit mcp`
# Supports tools/call, prompts/list, prompts/get, and automated MCP Elicitation (accept/decline).

class McpStdioSession {
    [System.Diagnostics.Process]$Process
    [int]$NextId = 1
    [System.Threading.Tasks.Task[string]]$StderrTask
    [string]$ElicitationMode = "accept"   # "accept" | "decline" | "cancel"
    [int]$ElicitationCount = 0
    [System.Collections.Generic.List[object]]$CallLog = [System.Collections.Generic.List[object]]::new()

    [void] Start([string]$WorkingDirectory, [string[]]$ExtraArgs) {
        $psi = [System.Diagnostics.ProcessStartInfo]::new()
        $psi.FileName = "devkit"
        $argList = @("mcp")
        if ($ExtraArgs) { $argList += $ExtraArgs }
        $psi.Arguments = ($argList -join " ")
        $psi.WorkingDirectory = $WorkingDirectory
        $psi.UseShellExecute = $false
        $psi.RedirectStandardInput = $true
        $psi.RedirectStandardOutput = $true
        $psi.RedirectStandardError = $true
        $psi.CreateNoWindow = $true
        $psi.StandardOutputEncoding = [System.Text.UTF8Encoding]::new($false)
        $psi.StandardErrorEncoding = [System.Text.UTF8Encoding]::new($false)

        $this.Process = [System.Diagnostics.Process]::Start($psi)
        $this.StderrTask = $this.Process.StandardError.ReadToEndAsync()
    }

    [string] GetStderrTail([int]$Lines = 20) {
        if ($null -ne $this.StderrTask -and $this.StderrTask.IsCompleted) {
            return (($this.StderrTask.Result -split "`r?`n") | Select-Object -Last $Lines) -join "`n"
        }
        return ""
    }

    [void] HandleServerRequest([object]$Msg) {
        if ($Msg.method -eq "elicitation/create") {
            $this.ElicitationCount++
            $resultObj = $null
            if ($this.ElicitationMode -eq "accept") {
                $content = @{}
                if ($null -ne $Msg.params -and $null -ne $Msg.params.requestedSchema -and $null -ne $Msg.params.requestedSchema.properties) {
                    foreach ($prop in $Msg.params.requestedSchema.properties.PSObject.Properties) {
                        $propType = $prop.Value.type
                        if ($propType -eq "boolean") {
                            $content[$prop.Name] = $true
                        } elseif ($propType -eq "string") {
                            $content[$prop.Name] = "confirmed"
                        } else {
                            $content[$prop.Name] = $true
                        }
                    }
                }
                $resultObj = @{ action = "accept"; content = $content }
            } elseif ($this.ElicitationMode -eq "decline") {
                $resultObj = @{ action = "decline" }
            } else {
                $resultObj = @{ action = "cancel" }
            }

            $resp = [ordered]@{
                jsonrpc = "2.0"
                id      = $Msg.id
                result  = $resultObj
            }
            $json = $resp | ConvertTo-Json -Depth 10 -Compress
            $this.Process.StandardInput.WriteLine($json)
            $this.Process.StandardInput.Flush()
        }
        elseif ($Msg.method -eq "roots/list") {
            $resp = [ordered]@{
                jsonrpc = "2.0"
                id      = $Msg.id
                result  = @{
                    roots = @(
                        @{ uri = ("file:///" + ($this.Process.StartInfo.WorkingDirectory -replace '\\', '/')); name = "TestMCP" }
                    )
                }
            }
            $json = $resp | ConvertTo-Json -Depth 10 -Compress
            $this.Process.StandardInput.WriteLine($json)
            $this.Process.StandardInput.Flush()
        }
    }

    [object] SendRequest([string]$Method, [hashtable]$Params, [int]$TimeoutSeconds = 120) {
        $id = $this.NextId++
        $payload = [ordered]@{
            jsonrpc = "2.0"
            id      = $id
            method  = $Method
            params  = $Params
        }
        $json = $payload | ConvertTo-Json -Depth 25 -Compress
        $this.Process.StandardInput.WriteLine($json)
        $this.Process.StandardInput.Flush()

        $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
        while ((Get-Date) -lt $deadline) {
            $readTask = $this.Process.StandardOutput.ReadLineAsync()
            $remainingMs = [int][Math]::Max(100, ($deadline - (Get-Date)).TotalMilliseconds)
            if (-not $readTask.Wait($remainingMs)) {
                throw "Timed out waiting for MCP response to '$Method' (id=$id) after ${TimeoutSeconds}s."
            }
            $line = $readTask.Result
            if ($null -eq $line) {
                $errTail = $this.GetStderrTail(20)
                throw "MCP server closed stdout unexpectedly while waiting for '$Method'. Stderr tail:`n$errTail"
            }
            if ([string]::IsNullOrWhiteSpace($line)) { continue }

            $msg = $line | ConvertFrom-Json
            # Server-initiated JSON-RPC request (has both id and method)
            if ($null -ne $msg.method -and $null -ne $msg.id) {
                $this.HandleServerRequest($msg)
                continue
            }
            # Notification (method without id) — ignore
            if ($null -ne $msg.method -and $null -eq $msg.id) {
                continue
            }
            if ($null -ne $msg.id -and [int]$msg.id -eq $id) {
                if ($null -ne $msg.error) {
                    throw "MCP JSON-RPC error ($($msg.error.code)): $($msg.error.message)"
                }
                return $msg.result
            }
        }
        throw "Timed out waiting for MCP response id=$id."
    }

    [void] SendNotification([string]$Method, [hashtable]$Params) {
        $payload = [ordered]@{
            jsonrpc = "2.0"
            method  = $Method
            params  = $Params
        }
        $json = $payload | ConvertTo-Json -Depth 10 -Compress
        $this.Process.StandardInput.WriteLine($json)
        $this.Process.StandardInput.Flush()
    }

    [object] Initialize([bool]$SupportElicitation = $true) {
        $caps = @{
            roots = @{ listChanged = $false }
        }
        if ($SupportElicitation) {
            $caps["elicitation"] = @{ form = @{} }
        }
        $initResult = $this.SendRequest("initialize", @{
            protocolVersion = "2025-06-18"
            capabilities    = $caps
            clientInfo      = @{ name = "DevKitLiveTester"; version = "1.0.0" }
        }, 120)
        $this.SendNotification("notifications/initialized", @{})
        return $initResult
    }

    [object] CallTool([string]$ToolName, [hashtable]$Arguments, [int]$TimeoutSeconds = 120) {
        $res = $this.SendRequest("tools/call", @{
            name      = $ToolName
            arguments = $Arguments
        }, $TimeoutSeconds)
        $txt = if ($null -ne $res -and $null -ne $res.content) {
            ($res.content | ForEach-Object { $_.text }) -join "`n"
        } else { "" }
        $this.CallLog.Add([pscustomobject]@{
            Tool      = $ToolName
            Arguments = ($Arguments | ConvertTo-Json -Depth 15)
            IsError   = [bool]($res.isError -eq $true)
            Response  = $txt
        })
        return $res
    }

    [void] Stop() {
        try {
            if ($null -ne $this.Process -and -not $this.Process.HasExited) {
                $this.Process.StandardInput.Close()
                if (-not $this.Process.WaitForExit(5000)) {
                    $this.Process.Kill()
                }
            }
        } catch { }
        try { $this.Process.Dispose() } catch { }
    }
}
