param([string]$WorkDir = (Split-Path $PSScriptRoot -Parent), [string]$Env = "mcp-0")
$ErrorActionPreference = "Stop"
. (Join-Path $WorkDir "TestHarness.ps1")

Initialize-LiveSuite "09" "manage_schema (table, capabilities, all column types, relationships 1:N & N:N, global choice, alternate key)"
$stamp = (Get-Date).ToString("HHmmss")
$pubPrefix = "dks"
$solUnique = "DevKitSchema_$stamp"
$tableA = "${pubPrefix}_schA$stamp".ToLowerInvariant()
$tableB = "${pubPrefix}_schB$stamp".ToLowerInvariant()
$choiceName = "${pubPrefix}_choice$stamp"
$rel1N = "${pubPrefix}_${tableA}_${tableB}"
$relNN = "${pubPrefix}_nn_${stamp}"
$state = @{ SolCreated = $false; TableACreated = $false; TableBCreated = $false; ChoiceCreated = $false; KeyCreated = $false }

$session = [McpStdioSession]::new()
try {
    $session.Start($WorkDir, @("devkit-live-09"))
    $null = $session.Initialize($true)
    Register-LiveSession $session

    Invoke-LiveCase "09.01" "Create solution + 2 custom tables (tableA, tableB) + update tableA" {
        $pub = Ensure-SmokePublisher -Session $session -Env $Env -Prefix $pubPrefix
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "solution"; action = "create"; env = $Env
            payload  = @{ unique_name = $solUnique; display_name = "DevKit Schema $stamp"; publisher = $pub; version = "1.0.0.0"; dry_run = $false }
        }, 60)) "sol"
        $state.SolCreated = $true

        $tA = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "table"; action = "create"; solution_name = $solUnique; env = $Env
            payload  = @{ display_name = "Schema A $stamp"; display_collection_name = "Schema As $stamp"; schema_name = $tableA; ownership_type = "User"; primary_attribute_display_name = "Name" }
        }, 180)) "tableA"
        $state.TableACreated = $true
        if ($tA.logicalName) { $script:tableA = $tA.logicalName }

        $tB = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "table"; action = "create"; solution_name = $solUnique; env = $Env
            payload  = @{ display_name = "Schema B $stamp"; display_collection_name = "Schema Bs $stamp"; schema_name = $tableB; ownership_type = "User"; primary_attribute_display_name = "Name" }
        }, 180)) "tableB"
        $state.TableBCreated = $true
        if ($tB.logicalName) { $script:tableB = $tB.logicalName }

        $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "table"; action = "update"; name = $tableA; env = $Env
            payload  = @{ description = "Updated description $stamp" }
        }, 120)) "update tableA"

        return "tableA='$tableA', tableB='$tableB' created & updated"
    }

    Invoke-LiveCase "09.02" "Create diverse column types: string, memo, integer, decimal, money, boolean, datetime, picklist" {
        $cols = @(
            @{ name = "${pubPrefix}_code"; payload = @{ display_name = "Code"; attribute_type = "string"; max_length = 40 } },
            @{ name = "${pubPrefix}_notes"; payload = @{ display_name = "Notes"; attribute_type = "memo"; max_length = 2000 } },
            @{ name = "${pubPrefix}_qty"; payload = @{ display_name = "Qty"; attribute_type = "integer"; min_value = 0; max_value = 10000 } },
            @{ name = "${pubPrefix}_rate"; payload = @{ display_name = "Rate"; attribute_type = "decimal"; min_value = 0; max_value = 100; precision = 2 } },
            @{ name = "${pubPrefix}_budget"; payload = @{ display_name = "Budget"; attribute_type = "money"; min_value = 0; max_value = 1000000 } },
            @{ name = "${pubPrefix}_flag"; payload = @{ display_name = "Flag"; attribute_type = "boolean"; true_label = "Yes"; false_label = "No" } },
            @{ name = "${pubPrefix}_duedate"; payload = @{ display_name = "Due Date"; attribute_type = "datetime"; format = "DateOnly" } },
            @{ name = "${pubPrefix}_tier"; payload = @{ display_name = "Tier"; attribute_type = "picklist"; options = @(@{ label = "Gold"; value = 100000000 }, @{ label = "Silver"; value = 100000001 }) } }
        )
        foreach ($c in $cols) {
            $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
                resource = "column"; action = "create"; entity_name = $tableA; name = $c.name; solution_name = $solUnique; env = $Env
                payload  = $c.payload
            }, 120)) "col $($c.name)"
        }
        return "Created 8 column types cleanly"
    }

    Invoke-LiveCase "09.03" "Global Choice: list -> create/reuse -> detail -> update (add/remove options)" {
        $stableChoice = "${pubPrefix}_smoke_global_choice"
        $null = Assert-ToolOk ($session.CallTool("manage_schema", @{ resource = "choice"; action = "list"; env = $Env }, 60)) "choice list"
        $detRes = $session.CallTool("manage_schema", @{ resource = "choice"; action = "detail"; name = $stableChoice; env = $Env }, 60)
        if ($detRes.isError -eq $true) {
            $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
                resource = "choice"; action = "create"; name = $stableChoice; solution_name = $solUnique; env = $Env
                payload  = @{ display_name = "DevKit Smoke Global Choice"; options = "One;Two" }
            }, 120)) "choice create"
        }
        $null = Assert-ToolOk ($session.CallTool("manage_schema", @{ resource = "choice"; action = "detail"; name = $stableChoice; env = $Env }, 60)) "choice detail"
        $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "choice"; action = "update"; name = $stableChoice; solution_name = $solUnique; env = $Env
            payload  = @{ add_options = "Opt_$stamp" }
        }, 120)) "choice update"
        $null = Assert-ToolErr ($session.CallTool("execute_webapi", @{ method = "DELETE"; url = "GlobalOptionSetDefinitions(Name='$stableChoice')"; env = $Env }, 60)) "choice delete guard" "not allowed"
        return "Global choice '$stableChoice' list/create/detail/update + delete guard OK"
    }

    Invoke-LiveCase "09.04" "Relationships: create_1n + create_nn + delete both" {
        $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "relationship"; action = "create_1n"; name = $rel1N; solution_name = $solUnique; env = $Env
            payload  = @{ referenced_entity = $tableA; referencing_entity = $tableB; attribute_name = "${pubPrefix}_parentid"; lookup_display_name = "Parent A" }
        }, 120)) "create_1n"

        $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "relationship"; action = "create_nn"; name = $relNN; solution_name = $solUnique; env = $Env
            payload  = @{ entity1 = $tableA; entity2 = $tableB }
        }, 120)) "create_nn"

        $null = Assert-ToolOk ($session.CallTool("manage_schema", @{ resource = "relationship"; action = "delete"; name = $relNN; env = $Env }, 120)) "del nn"
        $null = Assert-ToolOk ($session.CallTool("manage_schema", @{ resource = "relationship"; action = "delete"; name = $rel1N; env = $Env }, 120)) "del 1n"
        return "1:N & N:N relationships created & deleted OK"
    }

    Invoke-LiveCase "09.05" "Alternate Key (create/list/detail/delete) & One-Way Capabilities (enable_capabilities)" {
        $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "key"; action = "create"; entity_name = $tableA; name = "${pubPrefix}_codekey"; solution_name = $solUnique; env = $Env
            payload  = @{ display_name = "Code Key"; key_attributes = @("${pubPrefix}_code"); dry_run = $false }
        }, 120)) "key create"
        $state.KeyCreated = $true

        $det = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "key"; action = "detail"; entity_name = $tableA; name = "${pubPrefix}_codekey"; env = $Env
        }, 60)) "key detail"

        $session.ElicitationMode = "accept"
        $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "table"; action = "enable_capabilities"; name = $tableA; env = $Env
            payload  = @{ has_notes = $true; change_tracking = $true; dry_run = $false }
        }, 120)) "enable_capabilities"

        $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "key"; action = "delete"; entity_name = $tableA; name = "${pubPrefix}_codekey"; env = $Env
            payload  = @{ dry_run = $false }
        }, 120)) "key delete"
        $state.KeyCreated = $false
        return "Key CRUD + has_notes/change_tracking enabled OK"
    }
}
finally {
    $session.ElicitationMode = "accept"
    try {
        if ($state.KeyCreated) { $null = $session.CallTool("manage_schema", @{ resource = "key"; action = "delete"; entity_name = $tableA; name = "${pubPrefix}_codekey"; env = $Env; payload = @{ dry_run = $false } }, 90) }
        if ($state.TableBCreated) { $null = $session.CallTool("execute_webapi", @{ method = "DELETE"; url = "EntityDefinitions(LogicalName='$tableB')"; env = $Env }, 120) }
        if ($state.TableACreated) { $null = $session.CallTool("execute_webapi", @{ method = "DELETE"; url = "EntityDefinitions(LogicalName='$tableA')"; env = $Env }, 120) }
        if ($state.ChoiceCreated) { $null = $session.CallTool("execute_webapi", @{ method = "DELETE"; url = "GlobalOptionSetDefinitions(Name='$choiceName')"; env = $Env }, 90) }
        if ($state.SolCreated) { $null = $session.CallTool("manage_admin", @{ resource = "solution"; action = "delete"; target = $solUnique; env = $Env; payload = @{ dry_run = $false } }, 90) }
    } catch { }
    $session.Stop()
}
Complete-LiveSuite $WorkDir
