# Offline MCP fixture. Reads the exported catalog and the matching DevKit assembly.
# Uses DevKit instructions, guide reader and SQL format validation. No connections or exports.
param(
    [Parameter(Mandatory)][string] $Catalog,
    [Parameter(Mandatory)][string] $AssemblyPath,
    [Parameter(Mandatory)][string] $Trace
)
$ErrorActionPreference = 'Stop'
[Console]::InputEncoding = [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
# The client checks the complete export before starting Codex. Check the inputs
# again at the point of use, including when the fixture is launched directly.
$folder = Split-Path -Parent $Catalog
$manifest = Get-Content -LiteralPath "$folder/manifest.json" -Raw | ConvertFrom-Json -AsHashtable
$revisions = Get-Content -LiteralPath "$PSScriptRoot/ab-revisions.json" -Raw | ConvertFrom-Json -AsHashtable
if ($manifest.variant -cne (Split-Path -Leaf $folder) -or !$revisions.Contains($manifest.variant) -or
    $manifest.commit -cne $revisions[$manifest.variant] -or
    (Get-FileHash -LiteralPath $Catalog -Algorithm SHA256).Hash -ne $manifest.catalogHash -or
    (Get-FileHash -LiteralPath $AssemblyPath -Algorithm SHA256).Hash -ne $manifest.assemblyHash) {
    throw 'Fixture inputs do not match the pinned A/B build.'
}
$tools = (Get-Content -LiteralPath $Catalog -Raw | ConvertFrom-Json -AsHashtable -Depth 100).tools
$schemas = @{}
foreach ($tool in $tools) { $schemas[$tool.name] = $tool.inputSchema }
$assembly = [Reflection.Assembly]::LoadFrom($AssemblyPath)
$reader = [DynamicsCrm.DevKit.Cli.Mcp.Tools.ReadInstructionTool]::new()
$hostType = $assembly.GetType('DynamicsCrm.DevKit.Cli.Mcp.McpServerHost', $true)
$builder = $hostType.GetMethod('BuildServerInstructions', [Reflection.BindingFlags]'NonPublic,Static')
$exportHelper = $assembly.GetType('DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper.QueryExportHelper', $true)
$normalizeExport = $exportHelper.GetMethod('TryNormalizeExportFormat', [Reflection.BindingFlags]'NonPublic,Static')
$instructions = $builder.Invoke($null, @('devkit', [int]$tools.Count, [Uri]'https://fixture.invalid', 'Fixture', 'fixture', [version]'9.2.0.0', $null, $null, 'offline fixture', $false))

function Test-FixtureArguments($name, $params) {
    # PowerShell equality operators filter arrays. Check top-level JSON types
    # against the exported schema before comparing any synthetic input.
    if ($params -isnot [System.Collections.IDictionary]) { return $false }
    $schema = $schemas[$name]
    if (!$schema) { return $false }
    foreach ($key in $schema.required) {
        if (!$params.Contains($key)) { return $false }
    }
    foreach ($entry in $params.GetEnumerator()) {
        $types = $schema.properties[$entry.Key].type
        $value = $entry.Value
        if ($null -eq $value) { $type = 'null' }
        elseif ($value -is [string]) { $type = 'string' }
        elseif ($value -is [bool]) { $type = 'boolean' }
        elseif ($value -is [long] -or $value -is [int]) { $type = 'integer' }
        elseif ($value -is [System.Collections.IDictionary]) { $type = 'object' }
        else { return $false }
        if ($type -notin $types) { return $false }
    }
    return $true
}

function Get-FixtureUserError($params) {
    # ManageAdminTool maps an omitted action or list to detail. Only user_id
    # is allowed in its payload. Normalize keys as McpPayload.NormalizeKey does.
    if ($params.resource.Trim() -ne 'user_setting' -or
        ($params.Contains('action') -and $params.action.Trim() -notin @('','detail','list')) -or
        $null -ne $params.entity_name -or $null -ne $params.solution_name) {
        return 'Unexpected settings request'
    }
    $payload = $params.payload
    $hasUserId = $false
    if ($params.Contains('payload')) {
        foreach ($entry in $payload.GetEnumerator()) {
            if ($entry.Key.Replace('_', '').ToLowerInvariant() -cne 'userid') {
                return "Unknown option/payload key(s) for manage_admin(user_setting): $($entry.Key)."
            }
            if ($hasUserId) { return 'Do not supply duplicate aliases for the same user_setting payload key.' }
            $hasUserId = $true
            if ($entry.Value -isnot [string] -or $entry.Value.Trim() -ne 'demo@example.invalid') {
                return 'Unexpected fixture user_id'
            }
        }
    }
    # A null target is omitted. A supplied string must identify the same synthetic user.
    if ($null -ne $params.target) {
        if ($params.target -isnot [string] -or $params.target.Trim() -ne 'demo@example.invalid') {
            return 'Unexpected fixture target'
        }
    } elseif (!$hasUserId) {
        return 'Expected a fixture user identifier'
    }
    return $null
}

function Invoke-FixtureTool($name, $params, $line) {
    if ($name -eq 'read_instruction') {
        # Pass the original JSON nodes to DevKit's argument validation, including arrays and nulls.
        $arguments = [System.Text.Json.Nodes.JsonNode]::Parse($line)['params']['arguments']
        if ($null -eq $arguments) { $arguments = [System.Text.Json.Nodes.JsonObject]::new() }
        $response = $reader.read_instruction(
            $arguments['name'], $arguments['section']
        ).GetAwaiter().GetResult()
        $result = @{ content = @(@{ type='text'; text=$response.Content[0].Text }); isError=[bool]$response.IsError }
        if ($null -ne $response.StructuredContent) {
            $result.structuredContent = $response.StructuredContent.GetRawText() | ConvertFrom-Json -AsHashtable -DateKind String
        }
        return $result
    }
    if ($name -in @('manage_admin','query_data') -and !(Test-FixtureArguments $name $params)) {
        return @{content=@(@{type='text'; text='Arguments do not match the fixture tool schema'}); isError=$true}
    }
    $text = switch ($name) {
        'manage_admin' {
            $message = Get-FixtureUserError $params
            if ($null -ne $message) {
                return @{content=@(@{type='text'; text=$message}); isError=$true}
            }
            '{"locale_id":1066}'
        }
        'query_data' {
            if ($params.mode.Trim() -ne 'sql' -or $params.query -ne 'SELECT TOP 1 name FROM account') {
                return @{content=@(@{type='text'; text='Unexpected query'}); isError=$true}
            }
            # ExecuteSqlTool validates the format and limit before applying TOP.
            $formatArgs = [object[]]@($params.export_format, $null, $null)
            if (!$normalizeExport.Invoke($null, $formatArgs)) {
                return @{content=@(@{type='text'; text=$formatArgs[2]}); isError=$true}
            }
            $limit = $params.max_records ?? 5000
            if ($limit -lt 1 -or $limit -gt 50000) {
                return @{content=@(@{type='text'; text='max_records must be between 1 and 50000.'}); isError=$true}
            }
            '{"records":[{"name":"Contoso"}]}'
        }
        default { return @{content=@(@{type='text'; text='Unsupported fixture operation'}); isError=$true} }
    }
    return @{content=@(@{type='text'; text=$text}); isError=$false}
}

while ($null -ne ($line = [Console]::ReadLine())) {
    $request = $line | ConvertFrom-Json -AsHashtable -Depth 100 -DateKind String
    if (!$request.Contains('id')) { continue }
    $reply = @{jsonrpc='2.0'; id=$request.id}
    switch ($request.method) {
        'initialize' {
            $reply.result = @{protocolVersion=$request.params.protocolVersion; capabilities=@{tools=@{}};
                serverInfo=@{name='devkit';version='4.44.44.44'}; instructions=$instructions}
        }
        'ping' { $reply.result = @{} }
        'tools/list' { $reply.result = @{tools=$tools} }
        'tools/call' {
            $name = $request.params.name
            $params = $request.params.arguments
            $reply.result = Invoke-FixtureTool $name $params $line
            $event = @{tool=$name; arguments=$params; failed=$reply.result.isError}
            $event | ConvertTo-Json -Compress -Depth 40 | Add-Content -LiteralPath $Trace -Encoding utf8NoBOM
        }
        default { $reply.error = @{code=-32601;message='Unsupported fixture method'} }
    }
    [Console]::WriteLine(($reply | ConvertTo-Json -Compress -Depth 100 -WarningAction Stop))
}
