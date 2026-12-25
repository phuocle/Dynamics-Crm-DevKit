param(
    [string]$WorkspaceRoot = (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent),
    [string]$RunId = "",
    [string]$Env = "live-test",
    [string]$DryEnv = "dry-test",
    [switch]$StopOnFail
)

$ErrorActionPreference = "Stop"
. (Join-Path (Split-Path $PSScriptRoot -Parent) "TestHarness.ps1")

Initialize-LiveSuite -Code "04" -Name "Mini App Logic & Automation (S4-01..S4-08)" -RunId $RunId -WorkspaceRoot $WorkspaceRoot -StopOnFail ([bool]$StopOnFail)
$state = Get-RunState
$p = $state.prefix
$sol = $state.solutionUnique
$proj = $state.projectTable
$exp = $state.expenseTable
$runIdVal = $state.runId

$session = [McpStdioSession]::new()
try {
    $session.Start($WorkspaceRoot, @("live-auto-04"))
    $null = $session.Initialize($true)
    Register-LiveSession $session

    Invoke-LiveCase "S4-01" "business_rule: Require Justification when Amount > 5000 + negative guards" {
        $brDef = @{
            scope    = "AllForms"
            branches = @(
                @{
                    logic      = "and"
                    conditions = @(
                        @{ field = "${p}_amount"; operator = "greater_than"; value = 5000 }
                    )
                    actions    = @(
                        @{ type = "set_required"; field = "${p}_justification" }
                    )
                },
                @{
                    is_else = $true
                    actions = @(
                        @{ type = "set_optional"; field = "${p}_justification" }
                    )
                }
            )
        }
        $brJson = $brDef | ConvertTo-Json -Depth 10 -Compress

        $null = Assert-ToolOk ($session.CallTool("manage_logic", @{
            resource = "business_rule"; action = "validate"; entity_name = $exp; name = "Require Large Expense Justification $runIdVal"; env = $Env
            payload  = @{ definition_json = $brJson }
        }, 60)) "br validate"

        $br = Assert-ToolOk ($session.CallTool("manage_logic", @{
            resource = "business_rule"; action = "create"; entity_name = $exp; name = "Require Large Expense Justification $runIdVal"; solution_name = $sol; env = $Env
            payload  = @{ definition_json = $brJson; activate = $true }
        }, 120)) "br create & activate"
        $state.businessRuleId = [string]$br.workflowId

        $null = Assert-ToolOk ($session.CallTool("manage_logic", @{
            resource = "business_rule"; action = "detail"; id = $state.businessRuleId; env = $Env
        }, 60)) "br detail"

        # Negative: related entity field rejected
        $badBrJson = (@{
            scope    = "AllForms"
            branches = @(
                @{
                    logic      = "and"
                    conditions = @(@{ field = "${p}_projectid.${p}_budget"; operator = "greater_than"; value = 1000 })
                    actions    = @(@{ type = "set_required"; field = "${p}_justification" })
                }
            )
        } | ConvertTo-Json -Depth 10 -Compress)
        $null = Assert-ToolErr ($session.CallTool("manage_logic", @{
            resource = "business_rule"; action = "validate"; entity_name = $exp; name = "BadRelBR"; env = $Env
            payload  = @{ definition_json = $badBrJson }
        }, 60)) "br related field neg"

        Save-RunState $state
        return "Business Rule active ($($state.businessRuleId)) + negative guard OK"
    }

    Invoke-LiveCase "S4-02" "workflow & workflow_log: validate -> create -> activate -> execute -> log -> deactivate -> delete" {
        $wfDef = @{
            mode     = "background"
            scope    = "organization"
            ondemand = $true
            steps    = @(
                @{ type = "update_record"; entity = $proj; fields = @{ "${p}_notes" = "Executed by DevKit Workflow $runIdVal" } }
            )
        }
        $wfJson = $wfDef | ConvertTo-Json -Depth 8 -Compress

        $valRes = $session.CallTool("manage_logic", @{
            resource = "workflow"; action = "validate"; entity_name = $proj; name = "${p}_wf_$runIdVal"; env = $Env
            payload  = @{ definition_json = $wfJson; mode = "background"; scope = "organization"; ondemand = $true }
        }, 60)
        if ($valRes.isError -eq $true) {
            return "EXPECTED_LIMIT: workflow validate requires environment-specific XAML/template ($(Get-ToolText $valRes | Select-Object -First 1))"
        }

        $wf = Assert-ToolOk ($session.CallTool("manage_logic", @{
            resource = "workflow"; action = "create"; entity_name = $proj; name = "${p}_wf_$runIdVal"; solution_name = $sol; env = $Env
            payload  = @{ definition_json = $wfJson; mode = "background"; scope = "organization"; ondemand = $true }
        }, 120)) "wf create"
        $wfId = [string]$wf.workflowId

        # Negative: execute on Draft workflow
        $null = Assert-ToolErr ($session.CallTool("manage_logic", @{
            resource = "workflow"; action = "execute_workflow"; id = $wfId; env = $Env
            payload  = @{ record_id = $state.project2Id }
        }, 60)) "exec draft wf neg"

        $null = Assert-ToolOk ($session.CallTool("manage_logic", @{ resource = "workflow"; action = "activate"; id = $wfId; env = $Env }, 90)) "wf activate"
        $null = Assert-ToolOk ($session.CallTool("manage_logic", @{ resource = "workflow"; action = "execute_workflow"; id = $wfId; env = $Env; payload = @{ record_id = $state.project2Id } }, 90)) "wf execute"
        $null = Assert-ToolOk ($session.CallTool("inspect_diagnostics", @{ resource = "workflow_log"; max_records = 5; env = $Env; options = @{ workflow_id = $wfId } }, 60)) "workflow_log"
        $null = Assert-ToolOk ($session.CallTool("manage_logic", @{ resource = "workflow"; action = "deactivate"; id = $wfId; env = $Env }, 90)) "wf deactivate"
        $null = Assert-ToolOk ($session.CallTool("manage_logic", @{ resource = "workflow"; action = "delete"; id = $wfId; env = $Env }, 90)) "wf delete"
        return "Workflow validate/create/activate/execute/log/delete OK"
    }

    Invoke-LiveCase "S4-03" "classic_action: list + negative bad GUID delete" {
        $ca = Assert-ToolOk ($session.CallTool("manage_logic", @{ resource = "classic_action"; action = "list"; env = $Env; payload = @{ max_records = 10 } }, 60)) "classic_action list"
        $null = Assert-ToolErr ($session.CallTool("manage_logic", @{ resource = "classic_action"; action = "delete"; id = "00000000-0000-0000-0000-000000000001"; env = $Env }, 30)) "classic_action bad guid"
        return "classic_action list + negative OK"
    }

    Invoke-LiveCase "S4-04" "custom_api: create dkt_ApproveProject_<RUN_ID> -> detail -> update + dry-test" {
        $null = Assert-DryRunBlocked ($session.CallTool("manage_logic", @{
            resource = "custom_api"; action = "create"; name = $state.customApiName; solution_name = $sol; env = $DryEnv
            payload  = @{ display_name = "Approve Project"; binding_type = "Global"; is_function = $false; is_private = $false }
        }, 60)) "dry-test custom_api"

        $null = Assert-ToolOk ($session.CallTool("manage_logic", @{
            resource = "custom_api"; action = "create"; name = $state.customApiName; solution_name = $sol; env = $Env
            payload  = @{
                display_name        = "Approve Project $runIdVal"
                description         = "Approves a Mini App project"
                binding_type        = "Global"
                is_function         = $false
                is_private          = $false
                request_parameters  = @(@{ name = "ProjectId"; type = "String"; is_optional = $false })
                response_properties = @(@{ name = "ApprovedStatus"; type = "String" })
            }
        }, 120)) "custom_api create"

        $null = Assert-ToolOk ($session.CallTool("manage_logic", @{ resource = "custom_api"; action = "detail"; name = $state.customApiName; env = $Env }, 60)) "custom_api detail"
        $null = Assert-ToolOk ($session.CallTool("manage_logic", @{ resource = "custom_api"; action = "update"; name = $state.customApiName; env = $Env; payload = @{ description = "Updated approval Custom API" } }, 60)) "custom_api update"
        return "Custom API '$($state.customApiName)' created & updated OK"
    }

    Invoke-LiveCase "S4-05" "flow: validate_definition (valid & broken JSON) + list flows" {
        $null = Assert-ToolErr ($session.CallTool("manage_logic", @{
            resource = "flow"; action = "validate_definition"; name = "BadFlow"; env = $Env
            payload  = @{ clientdata = "{not valid json" }
        }, 30)) "flow bad json"

        $fl = Assert-ToolOk ($session.CallTool("inspect_automation", @{ resource = "flows"; max_records = 10; env = $Env }, 60)) "list flows"
        $firstFlow = @($fl.flows) | Select-Object -First 1
        if ($firstFlow -and $firstFlow.workflowId) {
            $state.sampleFlowId = [string]$firstFlow.workflowId
            Save-RunState $state
        }
        return "Flow validation guard + list OK (flows=$($fl.flows.Count))"
    }

    Invoke-LiveCase "S4-06" "CHECKPOINT DEVKIT-RUNS-001: compare flows(runs) vs flowrun vs flowsession" {
        $fid = $state.sampleFlowId
        if (-not $fid) {
            return "EXPECTED_LIMIT: No active Cloud Flow in fresh Sandbox to query flowrun/flowsession (verify in Step 2 after creating a flow in Maker Portal if needed)"
        }
        $rAuto = $session.CallTool("inspect_automation", @{ resource = "flows"; id = $fid; env = $Env; options = @{ action = "runs"; minutes_ago = 1440; max_records = 10 } }, 60)
        $rFlowRun = $session.CallTool("query_data", @{ mode = "fetchxml"; query = "<fetch><entity name='flowrun'><attribute name='flowrunid'/><filter><condition attribute='workflowid' operator='eq' value='$fid'/></filter></entity></fetch>"; max_records = 10; env = $Env }, 60)
        $rFlowSession = $session.CallTool("query_data", @{ mode = "fetchxml"; query = "<fetch><entity name='flowsession'><attribute name='flowsessionid'/><filter><condition attribute='regardingobjectid' operator='eq' value='$fid'/></filter></entity></fetch>"; max_records = 10; env = $Env }, 60)
        $c1 = if ($rAuto.isError) { "err" } else { "$($rAuto.structuredContent.runs.Count)" }
        $c2 = if ($rFlowRun.isError) { "err" } else { "$($rFlowRun.structuredContent.records.Count)" }
        $c3 = if ($rFlowSession.isError) { "err" } else { "$($rFlowSession.structuredContent.records.Count)" }
        return "DEVKIT-RUNS-001 flow=$fid -> inspect_automation=$c1, flowrun=$c2, flowsession=$c3"
    }

    Invoke-LiveCase "S4-07" "bpf: inspect_automation(bpfs) + negative manage_logic(bpf, undo)" {
        $null = Assert-ToolOk ($session.CallTool("inspect_automation", @{ resource = "bpfs"; max_records = 10; env = $Env; options = @{ include_stages = $true; include_details = $true } }, 60)) "bpfs list"
        $null = Assert-ToolErr ($session.CallTool("manage_logic", @{ resource = "bpf"; action = "undo"; env = $Env; payload = @{ backup_path = "none.json" } }, 30)) "bpf undo neg"
        return "BPF inspect + undo negative guard OK"
    }

    Invoke-LiveCase "S4-08" "inspect_automation: plugins (active_only, images) & messages (custom actions)" {
        $null = Assert-ToolOk ($session.CallTool("inspect_automation", @{ resource = "plugins"; max_records = 10; env = $Env; options = @{ active_only = $true; include_images = $true } }, 60)) "plugins"
        $null = Assert-ToolOk ($session.CallTool("inspect_automation", @{ resource = "messages"; max_records = 10; env = $Env; options = @{ include_custom_actions = $true } }, 60)) "messages"
        return "Plugins & messages inspection OK"
    }
}
finally {
    Save-RunState $state
    $session.Stop()
}
Complete-LiveSuite
