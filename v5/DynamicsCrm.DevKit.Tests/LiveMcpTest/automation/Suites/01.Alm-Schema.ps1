param(
    [string]$WorkspaceRoot = (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent),
    [string]$RunId = "",
    [string]$Env = "live-test",
    [string]$DryEnv = "dry-test",
    [switch]$StopOnFail
)

$ErrorActionPreference = "Stop"
. (Join-Path (Split-Path $PSScriptRoot -Parent) "TestHarness.ps1")

Initialize-LiveSuite -Code "01" -Name "Mini App Schema & ALM Foundation (S1-01..S1-13)" -RunId $RunId -WorkspaceRoot $WorkspaceRoot -StopOnFail ([bool]$StopOnFail)
$state = Get-RunState
$p = $state.prefix
$pub = $state.publisherUnique
$sol = $state.solutionUnique
$proj = $state.projectTable
$exp = $state.expenseTable
$choice = $state.globalChoice

$session = [McpStdioSession]::new()
try {
    $session.Start($WorkspaceRoot, @("live-auto-01"))
    $null = $session.Initialize($true)
    Register-LiveSession $session

    Invoke-LiveCase "S1-01" "publisher: create -> detail -> update + dry-test & duplicate negative" {
        $null = Assert-DryRunBlocked ($session.CallTool("manage_admin", @{
            resource = "publisher"; action = "create"; env = $DryEnv
            payload  = @{ unique_name = $pub; display_name = "DevKit MiniApp Publisher"; prefix = $p; option_value_prefix = 10000 }
        }, 60)) "dry-test pub"

        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "publisher"; action = "create"; env = $Env
            payload  = @{ unique_name = $pub; display_name = "DevKit MiniApp Publisher"; prefix = $p; option_value_prefix = 10000 }
        }, 60)) "pub create"

        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "publisher"; action = "detail"; target = $pub; env = $Env
        }, 60)) "pub detail"

        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "publisher"; action = "update"; target = $pub; env = $Env
            payload  = @{ description = "Publisher for DevKit Project & Expense Tracker" }
        }, 60)) "pub update"

        $null = Assert-ToolErr ($session.CallTool("manage_admin", @{
            resource = "publisher"; action = "create"; env = $Env
            payload  = @{ unique_name = $pub; display_name = "Dup"; prefix = $p }
        }, 60)) "dup pub"

        Save-RunState $state
        return "Publisher '$pub' (prefix=$p) created & verified"
    }

    Invoke-LiveCase "S1-02" "solution: create -> detail -> update + invalid publisher negative" {
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "solution"; action = "create"; env = $Env
            payload  = @{ unique_name = $sol; display_name = "DevKit Project & Expense Tracker"; publisher = $pub; version = "1.0.0.0" }
        }, 60)) "sol create"

        $det = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "solution"; action = "detail"; target = $sol; env = $Env
        }, 60)) "sol detail"

        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "solution"; action = "update"; target = $sol; env = $Env
            payload  = @{ description = "End-to-end MCP live test mini app" }
        }, 60)) "sol update"

        $null = Assert-ToolErr ($session.CallTool("manage_admin", @{
            resource = "solution"; action = "create"; env = $Env
            payload  = @{ unique_name = "bad_sol_$($state.runId)"; display_name = "Bad"; publisher = "nonexistent_pub_xyz"; version = "1.0.0.0" }
        }, 60)) "bad publisher"
        return "Solution '$sol' created (isManaged=$($det.isManaged))"
    }

    Invoke-LiveCase "S1-03" "table: create Project & Expense tables + dry-test negative" {
        $null = Assert-DryRunBlocked ($session.CallTool("manage_schema", @{
            resource = "table"; action = "create"; solution_name = $sol; env = $DryEnv
            payload  = @{ schema_name = $proj; display_name = "Project"; display_collection_name = "Projects"; primary_attribute_display_name = "Project Name"; ownership_type = "User" }
        }, 60)) "dry-test table"

        $t1 = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "table"; action = "create"; solution_name = $sol; env = $Env
            payload  = @{
                schema_name                    = $proj
                display_name                   = "Project"
                display_collection_name        = "Projects"
                primary_attribute_display_name = "Project Name"
                ownership_type                 = "User"
                entity_color                   = "#10598d"
                is_audit_enabled               = $true
                is_quick_create_enabled        = $true
                is_duplicate_detection_enabled = $true
                is_access_teams_enabled        = $true
            }
        }, 180)) "create project table"
        if ($t1.logicalName) { $proj = [string]$t1.logicalName; $state.projectTable = $proj }

        $t2 = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "table"; action = "create"; solution_name = $sol; env = $Env
            payload  = @{
                schema_name                    = $exp
                display_name                   = "Project Expense"
                display_collection_name        = "Project Expenses"
                primary_attribute_display_name = "Expense Title"
                ownership_type                 = "User"
                entity_color                   = "#066453"
                is_audit_enabled               = $true
                is_quick_create_enabled        = $true
            }
        }, 180)) "create expense table"
        if ($t2.logicalName) { $exp = [string]$t2.logicalName; $state.expenseTable = $exp }

        Save-RunState $state
        return "Tables '$proj' & '$exp' created"
    }

    Invoke-LiveCase "S1-04" "table: update & enable_capabilities (one-way via Elicitation) + readback" {
        $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "table"; action = "update"; name = $proj; env = $Env
            payload  = @{ entity_color = "#0b5d3f"; description = "Tracks projects, budgets, and expenses" }
        }, 120)) "table update"

        $session.ElicitationMode = "accept"
        $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "table"; action = "enable_capabilities"; name = $proj; env = $Env
            payload  = @{ has_notes = $true; change_tracking = $true; is_connections_enabled = $true; is_queues_enabled = $true }
        }, 180)) "enable_capabilities"

        $null = Assert-ToolErr ($session.CallTool("manage_schema", @{
            resource = "table"; action = "update"; name = "nonexistent_table_xyz"; env = $Env
            payload  = @{ description = "nope" }
        }, 60)) "missing table update"

        $rb = Assert-ToolOk ($session.CallTool("inspect_metadata", @{
            resource = "tables"; name = $proj; detail_level = "full"; env = $Env
        }, 90)) "readback project"
        return "Capabilities enabled & verified (entitySet=$($rb.entitySetName))"
    }

    Invoke-LiveCase "S1-05" "column: AutoNumber (dkt_code, dkt_expcode) + get_auto_number_seed + negative" {
        $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "column"; action = "create"; entity_name = $proj; name = "${p}_code"; solution_name = $sol; env = $Env
            payload  = @{ display_name = "Project Code"; attribute_type = "string"; max_length = 50; auto_number_format = "PRJ-{SEQNUM:4}"; auto_number_seed = 1000 }
        }, 120)) "dkt_code"

        $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "column"; action = "create"; entity_name = $exp; name = "${p}_expcode"; solution_name = $sol; env = $Env
            payload  = @{ display_name = "Expense Code"; attribute_type = "string"; max_length = 50; auto_number_format = "EXP-{SEQNUM:4}"; auto_number_seed = 5000 }
        }, 120)) "dkt_expcode"

        $seed = Assert-ToolOk ($session.CallTool("inspect_metadata", @{
            resource = "tables"; name = $proj; env = $Env
            options  = @{ action = "get_auto_number_seed"; attribute_name = "${p}_code" }
        }, 60)) "get_auto_number_seed"

        $null = Assert-ToolErr ($session.CallTool("inspect_metadata", @{
            resource = "tables"; name = $proj; env = $Env
            options  = @{ action = "get_auto_number_seed"; attribute_name = "${p}_name" }
        }, 60)) "seed on non-autonumber"
        return "AutoNumber created & seed readback=$($seed.seed)"
    }

    Invoke-LiveCase "S1-06" "column: business columns on Project & Expense + bad autonumber negative" {
        $projCols = @(
            @{ name = "${p}_budget"; payload = @{ display_name = "Budget"; attribute_type = "money"; min_value = 0; max_value = 50000000; precision = 2 } },
            @{ name = "${p}_notes"; payload = @{ display_name = "Project Notes"; attribute_type = "memo"; max_length = 4000 } },
            @{ name = "${p}_isvip"; payload = @{ display_name = "VIP Project"; attribute_type = "boolean"; true_label = "VIP"; false_label = "Standard"; true_color = "#12805c"; false_color = "#658092"; true_description = "Executive priority"; false_description = "Standard project" } },
            @{ name = "${p}_charter"; payload = @{ display_name = "Project Charter"; attribute_type = "file" } },
            @{ name = "${p}_secretcode"; payload = @{ display_name = "Finance Audit Code"; attribute_type = "string"; max_length = 100; is_secured = $true } },
            @{ name = "${p}_externalid"; payload = @{ display_name = "External Project ID"; attribute_type = "string"; max_length = 100 } }
        )
        foreach ($c in $projCols) {
            $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
                resource = "column"; action = "create"; entity_name = $proj; name = $c.name; solution_name = $sol; env = $Env
                payload  = $c.payload
            }, 120)) "proj col $($c.name)"
        }

        $expCols = @(
            @{ name = "${p}_amount"; payload = @{ display_name = "Amount"; attribute_type = "money"; min_value = 0; max_value = 10000000; precision = 2 } },
            @{ name = "${p}_justification"; payload = @{ display_name = "Justification"; attribute_type = "string"; max_length = 500 } },
            @{ name = "${p}_notes"; payload = @{ display_name = "Expense Notes"; attribute_type = "memo"; max_length = 4000 } },
            @{ name = "${p}_expref"; payload = @{ display_name = "External Expense Ref"; attribute_type = "string"; max_length = 100 } }
        )
        foreach ($c in $expCols) {
            $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
                resource = "column"; action = "create"; entity_name = $exp; name = $c.name; solution_name = $sol; env = $Env
                payload  = $c.payload
            }, 120)) "exp col $($c.name)"
        }

        $null = Assert-ToolErr ($session.CallTool("manage_schema", @{
            resource = "column"; action = "create"; entity_name = $proj; name = "${p}_badauto"; solution_name = $sol; env = $Env
            payload  = @{ display_name = "Bad"; attribute_type = "string"; max_length = 50; auto_number_format = "PRJ-{BAD:1}" }
        }, 60)) "bad autonumber syntax"
        return "Created 6 Project columns + 4 Expense columns cleanly"
    }

    Invoke-LiveCase "S1-07" "choice & column: Global/Local choices, option descriptions, reorder, update_state_labels + negative" {
        $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "choice"; action = "create"; name = $choice; solution_name = $sol; env = $Env
            payload  = @{ display_name = "Project Status"; options = "Draft;Active;On Hold;Completed" }
        }, 120)) "global choice create"

        $chDet = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "choice"; action = "detail"; name = $choice; env = $Env
        }, 60)) "choice detail"
        $optVals = @($chDet.options | ForEach-Object { [int]$_.value })
        if ($optVals.Count -ge 4) {
            $state.statusDraft = $optVals[0]
            $state.statusActive = $optVals[1]
            $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
                resource = "choice"; action = "update_option_descriptions"; name = $choice; env = $Env
                payload  = @{ option_descriptions = @(@{ value = $optVals[0]; description = "Initial draft" }, @{ value = $optVals[1]; description = "In progress" }) }
            }, 90)) "option descriptions"

            $reordered = @($optVals[1], $optVals[0], $optVals[2], $optVals[3])
            $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
                resource = "choice"; action = "reorder"; name = $choice; env = $Env
                payload  = @{ option_order = $reordered }
            }, 90)) "choice reorder"
        }

        $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "column"; action = "create"; entity_name = $proj; name = "${p}_status"; solution_name = $sol; env = $Env
            payload  = @{ display_name = "Project Status"; attribute_type = "picklist"; global_optionset_name = $choice }
        }, 120)) "bind global choice"

        $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "column"; action = "create"; entity_name = $exp; name = "${p}_category"; solution_name = $sol; env = $Env
            payload  = @{ display_name = "Category"; attribute_type = "picklist"; options = @(@{ label = "Travel"; value = 100000000 }, @{ label = "Software"; value = 100000001 }, @{ label = "Hardware"; value = 100000002 }) }
        }, 120)) "local picklist"

        $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "column"; action = "update_state_labels"; entity_name = $proj; name = "statecode"; env = $Env
            payload  = @{ state_labels = @(@{ value = 0; label = "Active" }, @{ value = 1; label = "Inactive" }) }
        }, 90)) "update_state_labels"

        $null = Assert-ToolErr ($session.CallTool("manage_schema", @{
            resource = "column"; action = "reorder"; entity_name = $proj; name = "statuscode"; env = $Env
            payload  = @{ option_order = @(1, 2) }
        }, 60)) "reorder statuscode negative"

        Save-RunState $state
        return "Global/Local choices, reorder & state labels OK"
    }

    Invoke-LiveCase "S1-08" "relationship: 1:N (Account->Project, Project->Expense), N:N (Project<->Contact) + update" {
        $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "relationship"; action = "create_1n"; name = $state.relAccountProject; solution_name = $sol; env = $Env
            payload  = @{
                referenced_entity   = "account"
                referencing_entity  = $proj
                attribute_name      = "${p}_customerid"
                lookup_display_name = "Customer"
                cascade_preset      = "Referential"
                menu_behavior       = "UseLabel"
                menu_label          = "Projects"
            }
        }, 120)) "rel account->project"

        $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "relationship"; action = "create_1n"; name = $state.relProjectExpense; solution_name = $sol; env = $Env
            payload  = @{
                referenced_entity   = $proj
                referencing_entity  = $exp
                attribute_name      = "${p}_projectid"
                lookup_display_name = "Project"
                cascade_preset      = "Parental"
                menu_behavior       = "UseLabel"
                menu_label          = "Expenses"
            }
        }, 120)) "rel project->expense"

        $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "relationship"; action = "create_nn"; name = $state.relProjectContact; solution_name = $sol; env = $Env
            payload  = @{ entity1 = $proj; entity2 = "contact" }
        }, 120)) "rel nn project<->contact"

        $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "relationship"; action = "update"; name = $state.relAccountProject; env = $Env
            payload  = @{ cascade_assign = "NoCascade" }
        }, 120)) "update rel"

        $null = Assert-ToolErr ($session.CallTool("manage_schema", @{
            resource = "relationship"; action = "create_1n"; name = "${p}_bad_rel"; solution_name = $sol; env = $Env
            payload  = @{ referenced_entity = "invalid_table_xyz"; referencing_entity = $proj; attribute_name = "${p}_badid"; lookup_display_name = "Bad" }
        }, 60)) "invalid table rel"
        return "2x 1:N + 1x N:N created & updated OK"
    }

    Invoke-LiveCase "S1-09" "column: Rollup (dkt_totalspent) + check_rollup_limits + negative" {
        $before = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "column"; action = "check_rollup_limits"; entity_name = $proj; env = $Env
        }, 60)) "check_rollup_limits before"

        $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "column"; action = "create"; entity_name = $proj; name = "${p}_totalspent"; solution_name = $sol; env = $Env
            payload  = @{
                display_name      = "Total Spent"
                attribute_type    = "money"
                precision         = 2
                rollup_definition = @{
                    related_entity = $exp
                    relationship   = $state.relProjectExpense
                    aggregate      = "sum"
                    field          = "${p}_amount"
                }
            }
        }, 180)) "create rollup"

        $after = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "column"; action = "check_rollup_limits"; entity_name = $proj; env = $Env
        }, 60)) "check_rollup_limits after"

        $null = Assert-ToolErr ($session.CallTool("manage_schema", @{
            resource = "column"; action = "create"; entity_name = $proj; name = "${p}_badrollup"; solution_name = $sol; env = $Env
            payload  = @{ display_name = "Bad"; attribute_type = "money"; rollup_definition = @{ aggregate = "sum" } }
        }, 60)) "bad rollup"
        return "Rollup dkt_totalspent created (count before=$($before.tableRollupCount), after=$($after.tableRollupCount))"
    }

    Invoke-LiveCase "S1-10" "column: Power Fx Formula (dkt_contingency) + validate_formula + inspect_prompt" {
        $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "column"; action = "validate_formula"; entity_name = $proj; env = $Env
            payload  = @{ attribute_type = "decimal"; formula_expression = "Decimal(${p}_budget) * 0.1" }
        }, 60)) "validate_formula"

        $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "column"; action = "create"; entity_name = $proj; name = "${p}_contingency"; solution_name = $sol; env = $Env
            payload  = @{ display_name = "Contingency Reserve"; attribute_type = "decimal"; precision = 2; formula_expression = "Decimal(${p}_budget) * 0.1" }
        }, 180)) "create formula"

        $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "column"; action = "inspect_prompt"; entity_name = $proj; env = $Env
        }, 60)) "inspect_prompt"

        $null = Assert-ToolErr ($session.CallTool("manage_schema", @{
            resource = "column"; action = "validate_formula"; entity_name = $proj; env = $Env
            payload  = @{ attribute_type = "money"; formula_expression = "Decimal(${p}_budget) * 0.1" }
        }, 60)) "blocked money formula"
        return "Power Fx dkt_contingency created + inspect_prompt OK"
    }

    Invoke-LiveCase "S1-11" "attribute_map: list -> create (Project.notes -> Expense.notes) -> detail + dup negative" {
        $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "attribute_map"; action = "list"; env = $Env
            payload  = @{ source_entity = $proj; target_entity = $exp }
        }, 60)) "map list"

        $created = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "attribute_map"; action = "create"; solution_name = $sol; env = $Env
            payload  = @{ source_entity = $proj; target_entity = $exp; source_attribute = "${p}_notes"; target_attribute = "${p}_notes" }
        }, 90)) "map create"

        if ($created.attributeMapId) {
            $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
                resource = "attribute_map"; action = "detail"; env = $Env
                payload  = @{ attribute_map_id = $created.attributeMapId }
            }, 60)) "map detail"
        }

        $null = Assert-ToolErr ($session.CallTool("manage_schema", @{
            resource = "attribute_map"; action = "create"; solution_name = $sol; env = $Env
            payload  = @{ source_entity = $proj; target_entity = $exp; source_attribute = "${p}_notes"; target_attribute = "${p}_notes" }
        }, 60)) "dup map"
        return "AttributeMap Project.notes -> Expense.notes created & verified"
    }

    Invoke-LiveCase "S1-12" "key: Alternate Keys on Project.dkt_externalid & Expense.dkt_expref + negative" {
        $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "key"; action = "create"; entity_name = $proj; name = "${p}_externalid_key"; solution_name = $sol; env = $Env
            payload  = @{ display_name = "External Project ID Key"; key_attributes = @("${p}_externalid"); lcid = 1033; wait_for_index = $true; timeout_seconds = 90 }
        }, 150)) "project key"

        $null = Assert-ToolOk ($session.CallTool("manage_schema", @{
            resource = "key"; action = "create"; entity_name = $exp; name = "${p}_expref_key"; solution_name = $sol; env = $Env
            payload  = @{ display_name = "External Expense Ref Key"; key_attributes = @("${p}_expref"); lcid = 1033; wait_for_index = $true; timeout_seconds = 90 }
        }, 150)) "expense key"

        $null = Assert-ToolOk ($session.CallTool("manage_schema", @{ resource = "key"; action = "list"; entity_name = $proj; env = $Env }, 60)) "key list"
        $kd = Assert-ToolOk ($session.CallTool("manage_schema", @{ resource = "key"; action = "detail"; entity_name = $proj; name = "${p}_externalid_key"; env = $Env }, 60)) "key detail"

        $null = Assert-ToolErr ($session.CallTool("manage_schema", @{
            resource = "key"; action = "create"; entity_name = $proj; name = "${p}_bad_key"; solution_name = $sol; env = $Env
            payload  = @{ display_name = "Bad"; key_attributes = @("nonexistent_col_xyz") }
        }, 60)) "bad key col"
        return "Alternate Keys created (status=$($kd.indexStatus))"
    }

    Invoke-LiveCase "S1-13" "publish: publish Project, Expense & Account customizations" {
        $null = Assert-ToolOk ($session.CallTool("manage_admin", @{
            resource = "publish"; action = "publish"; target = "$proj,$exp,account"; env = $Env
        }, 180)) "publish"
        return "Published $proj, $exp, account cleanly"
    }
}
finally {
    Save-RunState $state
    $session.Stop()
}
Complete-LiveSuite
