# Rebuild the pinned, post-pull comparison in a fresh temp directory.
# No Codex requests or Dataverse calls are made here.
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$run = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) "devkit-ab-$([guid]::NewGuid())")
$project = 'DynamicsCrm.DevKit.Cli.UnitTests'
$exporter = "$project/Cli/Mcp/Infrastructure/McpInputSchemaEnricherTests.cs"
$revisions = Get-Content -Raw -LiteralPath "$PSScriptRoot/ab-revisions.json" | ConvertFrom-Json -AsHashtable
Push-Location "$PSScriptRoot/../.."
try {
    foreach ($key in 'B','A') {
        $dir = New-Item -ItemType Directory -Path "$run/$key"
        $src = New-Item -ItemType Directory -Path "$dir/src"
        $archive = "$dir/source.tar"
        $paths = @('DynamicsCrm.DevKit.Cli', 'DynamicsCrm.DevKit.Shared', $project, 'NuGet.config',
            'DynamicsCrm.DevKit.Vsix.UnitTests/Lib/DevKitJsonRoundTripTests.cs', 'images/icon.png',
            'ItemTemplates', 'ProjectTemplates')
        git archive --format=tar --output=$archive $revisions[$key] -- @paths
        tar -xf $archive -C $src
        if ($key -eq 'A') {
            # Same tools/list export and guide hash in both variants. Keep A's production sources.
            Copy-Item -LiteralPath "$run/B/src/$exporter" -Destination "$src/$exporter"
        }
        dotnet test "$src/$project/$project.csproj" --filter 'FullyQualifiedName~ToolsList_AdvertisesAndExportsAllFourteenSchemas'
        foreach ($file in 'mcp-tools-list.json','mcp-guide-sections.json') {
            Copy-Item -LiteralPath "$src/$project/bin/Debug/net10.0/$file" -Destination $dir
        }
        $dll = Resolve-Path "$src/DynamicsCrm.DevKit.Cli/bin/Debug/net10.0/DynamicsCrm.DevKit.Cli.dll"
        # Pin the exact build that supplied the exported catalog, including its embedded guides.
        $tested = "$src/$project/bin/Debug/net10.0/DynamicsCrm.DevKit.Cli.dll"
        $assemblyHash = (Get-FileHash -LiteralPath $tested -Algorithm SHA256).Hash.ToLowerInvariant()
        if ((Get-FileHash -LiteralPath $dll.Path -Algorithm SHA256).Hash -ne $assemblyHash) {
            throw "The $key CLI assembly differs from the one used by the exporter."
        }
        [ordered]@{
            variant = $key
            commit = $revisions[$key]
            assemblyHash = $assemblyHash
            catalogHash = (Get-FileHash -LiteralPath "$dir/mcp-tools-list.json" -Algorithm SHA256).Hash.ToLowerInvariant()
            guideHash = (Get-FileHash -LiteralPath "$dir/mcp-guide-sections.json" -Algorithm SHA256).Hash.ToLowerInvariant()
        } | ConvertTo-Json | Set-Content -LiteralPath "$dir/manifest.json" -Encoding utf8NoBOM
        node "$PSScriptRoot/audit.mjs" $dir.FullName
        node "$PSScriptRoot/column-tasks.mjs" $dir.FullName
    }
    node "$PSScriptRoot/fixture.integration.mjs" $run.FullName (Get-Command pwsh).Source
    Write-Host "A/B directory = $($run.FullName)"
} finally {
    Pop-Location
}
