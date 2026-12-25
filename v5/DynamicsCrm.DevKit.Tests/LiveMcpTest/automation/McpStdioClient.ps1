# Reusable MCP stdio JSON-RPC 2.0 client for automated live testing of `devkit mcp`
# Upgraded from TestMCP/McpStdioClient.ps1:
#   - Supports 1-click AND 2FA typed-text MCP Elicitation (auto-parses "Type '<token>' to confirm")
#   - Supports per-call ElicitationTextOverride (for negative TextMismatch testing)
#   - UTF-8 (no BOM) stdin/stdout/stderr handling
#   - Full CallLog (with ElapsedMs & StructuredContent) + ElicitationLog for reporting & token audits

class McpStdioSession {
    [System.Diagnostics.Process]$Process
    [System.IO.StreamWriter]$StdinWriter
    [int]$NextId = 1
    [System.Threading.Tasks.Task[string]]$StderrTask
    [string]$ElicitationMode = "accept"   # "accept" | "decline" | "cancel"
    [string]$ElicitationTextOverride = $null
    [int]$ElicitationCount = 0
    [System.Collections.Generic.List[object]]$ElicitationLog = [System.Collections.Generic.List[object]]::new()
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
        $this.StdinWriter = [System.IO.StreamWriter]::new(
            $this.Process.StandardInput.BaseStream,
            [System.Text.UTF8Encoding]::new($false)
        )
        $this.StdinWriter.AutoFlush = $true
        $this.StderrTask = $this.Process.StandardError.ReadToEndAsync()
    }

    [void] WriteJsonLine([object]$Payload, [int]$Depth = 25) {
        $json = $Payload | ConvertTo-Json -Depth $Depth -Compress
        $this.StdinWriter.WriteLine($json)
        $this.StdinWriter.Flush()
    }

    [string] GetStderrTail([int]$Lines = 25) {
        if ($null -ne $this.StderrTask -and $this.StderrTask.IsCompleted) {
            return (($this.StderrTask.Result -split "`r?`n") | Select-Object -Last $Lines) -join "`n"
        }
        return ""
    }

    hidden [string] ResolveExpectedConfirmText([object]$PropValue, [string]$Message) {
        if (-not [string]::IsNullOrEmpty($this.ElicitationTextOverride)) {
            return $this.ElicitationTextOverride
        }
        $title = if ($null -ne $PropValue -and $null -ne $PropValue.title) { [string]$PropValue.title } else { "" }
        # Matches InteractiveConfirmation.cs:270 -> "Type '<expectedTextValue>' to confirm"
        if ($title -match "Type\s+'([^']+)'") {
            return $Matches[1]
        }
        if ($title -match "'([^']+)'") {
            return $Matches[1]
        }
        if ($title -match '"([^"]+)"') {
            return $Matches[1]
        }
        if (-not [string]::IsNullOrEmpty($Message) -and $Message -match "Type\s+'([^']+)'") {
            return $Matches[1]
        }
        return "confirmed"
    }

    [void] HandleServerRequest([object]$Msg) {
        if ($Msg.method -eq "elicitation/create") {
            $this.ElicitationCount++
            $resultObj = $null
            $msgText = if ($null -ne $Msg.params -and $null -ne $Msg.params.message) { [string]$Msg.params.message } else { "" }
            $content = [ordered]@{}

            if ($this.ElicitationMode -eq "accept") {
                if ($null -ne $Msg.params -and $null -ne $Msg.params.requestedSchema -and $null -ne $Msg.params.requestedSchema.properties) {
                    foreach ($prop in $Msg.params.requestedSchema.properties.PSObject.Properties) {
                        $propType = [string]$prop.Value.type
                        if ($propType -eq "boolean") {
                            $content[$prop.Name] = $true
                        } elseif ($propType -eq "string") {
                            $content[$prop.Name] = $this.ResolveExpectedConfirmText($prop.Value, $msgText)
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

            $this.ElicitationLog.Add([pscustomobject]@{
                Timestamp = (Get-Date).ToString("HH:mm:ss.fff")
                Mode      = $this.ElicitationMode
                Message   = $msgText
                Content   = ($content | ConvertTo-Json -Depth 6 -Compress)
            })

            $resp = [ordered]@{
                jsonrpc = "2.0"
                id      = $Msg.id
                result  = $resultObj
            }
            $this.WriteJsonLine($resp, 10)
        }
        elseif ($Msg.method -eq "roots/list") {
            $uriPath = ($this.Process.StartInfo.WorkingDirectory -replace '\\', '/').TrimStart('/')
            $resp = [ordered]@{
                jsonrpc = "2.0"
                id      = $Msg.id
                result  = @{
                    roots = @(
                        @{ uri = "file:///$uriPath"; name = "LiveMcpTest" }
                    )
                }
            }
            $this.WriteJsonLine($resp, 10)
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
        $this.WriteJsonLine($payload, 25)

        $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
        while ((Get-Date) -lt $deadline) {
            $readTask = $this.Process.StandardOutput.ReadLineAsync()
            $remainingMs = [int][Math]::Max(100, ($deadline - (Get-Date)).TotalMilliseconds)
            if (-not $readTask.Wait($remainingMs)) {
                throw "Timed out waiting for MCP response to '$Method' (id=$id) after ${TimeoutSeconds}s."
            }
            $line = $readTask.Result
            if ($null -eq $line) {
                $errTail = $this.GetStderrTail(25)
                throw "MCP server closed stdout unexpectedly while waiting for '$Method'. Stderr tail:`n$errTail"
            }
            if ([string]::IsNullOrWhiteSpace($line)) { continue }

            $msg = $line | ConvertFrom-Json
            # Server-initiated JSON-RPC request (has both id and method)
            if ($null -ne $msg.method -and $null -ne $msg.id) {
                $this.HandleServerRequest($msg)
                continue
            }
            # Notification (method without id) — ignore (e.g. notifications/progress)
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
        $this.WriteJsonLine($payload, 10)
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
            clientInfo      = @{ name = "LiveMcpTestAutomation"; version = "2.0.0" }
        }, 120)
        $this.SendNotification("notifications/initialized", @{})
        return $initResult
    }

    [object] CallTool([string]$ToolName, [hashtable]$Arguments, [int]$TimeoutSeconds = 180) {
        $sw = [System.Diagnostics.Stopwatch]::StartNew()
        $res = $this.SendRequest("tools/call", @{
            name      = $ToolName
            arguments = $Arguments
        }, $TimeoutSeconds)
        $sw.Stop()

        $txt = if ($null -ne $res -and $null -ne $res.content) {
            ($res.content | ForEach-Object { $_.text }) -join "`n"
        } else { "" }

        $this.CallLog.Add([pscustomobject]@{
            Tool              = $ToolName
            ArgumentsObj      = $Arguments
            Arguments         = ($Arguments | ConvertTo-Json -Depth 20)
            IsError           = [bool]($res.isError -eq $true)
            Response          = $txt
            ElapsedMs         = $sw.ElapsedMilliseconds
            StructuredContent = $res.structuredContent
        })
        return $res
    }

    [void] Stop() {
        try {
            if ($null -ne $this.StdinWriter) { $this.StdinWriter.Close() }
        } catch { }
        try {
            if ($null -ne $this.Process -and -not $this.Process.HasExited) {
                if (-not $this.Process.WaitForExit(5000)) {
                    $this.Process.Kill()
                }
            }
        } catch { }
        try { $this.Process.Dispose() } catch { }
    }
}
