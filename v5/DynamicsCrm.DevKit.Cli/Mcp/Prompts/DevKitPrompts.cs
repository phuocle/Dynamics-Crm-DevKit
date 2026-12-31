#nullable enable
using ModelContextProtocol.Server;
using System.ComponentModel;

namespace DynamicsCrm.DevKit.Cli.Mcp.Prompts
{
    [McpServerPromptType]
    public sealed class DevKitPrompts
    {
        [McpServerPrompt(Name = "scaffold_dialog", Title = "Design a native Dataverse dialog (type 8)")]
        [Description("Design and validate a native dialog, then create it when requested.")]
        public static string ScaffoldDialog([Description("Desired fields, caller, outputs and button behavior.")] string request) =>
            "Design a systemform type 8 dialog. Distinguish table forms from dialogs. Keep the same env throughout. " +
            "Read docs://instructions_for_dialogxml sections intent,spec,controls,events. Resolve solution_name and publisher. " +
            "Use manage_ui(resource='dialog',action='list') for collisions. Never invent a GUID or handler. " +
            "Build payload.spec with lowercase logical IDs, outputs and explicit JS dependencies. " +
            "Call manage_ui(resource='dialog',action='validate') with name and solution_name. Show preview, unresolved dependencies and canApply. " +
            "Ask only about missing business decisions. No uploads, publishing or writes for preview. Revalidate after dependency changes. " +
            "For a requested creation with canApply=true, use action='create' with the validated spec, name and solution_name. " +
            "Publishing defaults to true. Set payload.publish=false for a draft. Inspect status, formId, published and readback before reporting success. " +
            "Report experimental client API limits. The request follows:\n" + request;

        [McpServerPrompt(Name = "impact_analysis", Title = "Column or table impact analysis (Where-Used)")]
        [Description("Analyze where a Dataverse table or column is referenced before modifying or deleting it.")]
        public static string ImpactAnalysis(
            [Description("Entity Display Name or logical name (e.g. 'Account' or 'account').")] string entity_name,
            [Description("Optional column logical or display name. Omit to analyze the whole table.")] string? column_name = null)
        {
            var scope = string.IsNullOrWhiteSpace(column_name)
                ? $"table '{entity_name}'"
                : $"column '{entity_name}.{column_name}'";
            var filterArg = string.IsNullOrWhiteSpace(column_name)
                ? ""
                : $", filter='{column_name}'";

            return
                $"Perform a full Where-Used impact analysis for Dataverse {scope}:\n" +
                $"1. Call inspect_metadata(resource='impact', name='{entity_name}'{filterArg}).\n" +
                $"2. If analyzing a calculated/rollup/Power Fx column or a column referenced by formulas, inspect selfFormulaDependencies and dependent formulas.\n" +
                $"3. Summarize blast radius by category (Forms, Views, Charts, Formulas, Plugin Steps, Workflows/Business Rules, Relationships, Alternate Keys, SDK Dependencies) and state the overall risk level.\n" +
                $"4. Provide an actionable checklist of what must be updated before changing or removing {scope}.";
        }

        [McpServerPrompt(Name = "debug_plugin_error", Title = "Debug Dataverse plugin error end-to-end")]
        [Description("Correlate plugin trace logs, registered plugin steps, and failed system jobs from a correlation ID or record URL.")]
        public static string DebugPluginError(
            [Description("Correlation ID GUID, Dynamics 365 record URL, or plugin type name.")] string correlation_id_or_url) =>
            $"Debug the Dataverse plugin error for '{correlation_id_or_url}':\n" +
            "1. If the input is a URL, call get_context(action='parse_url', input=...) to extract entity and record_id.\n" +
            "2. Call inspect_diagnostics(resource='plugin_traces', ...) filtered by correlation_id or recent lookback to read the full exception stack and message.\n" +
            "3. Call inspect_diagnostics(resource='system_jobs', options={status:'failed'}) if an async step failed.\n" +
            "4. Call inspect_automation(resource='plugins', ...) for the failing entity/type to verify stage, mode, filtering attributes, and images.\n" +
            "5. Summarize the root cause, the exact step/plugin involved, and the concrete code or registration fix.";

        [McpServerPrompt(Name = "pre_release_audit", Title = "Pre-release solution audit and cross-env diff")]
        [Description("Run pre-release health checks and optionally diff a solution against a target environment.")]
        public static string PreReleaseAudit(
            [Description("Solution unique or display name.")] string solution_name,
            [Description("Optional target .env alias/ID (e.g. 'UAT' or 'PROD') for cross-env diff.")] string? compare_env = null)
        {
            var diffStep = string.IsNullOrWhiteSpace(compare_env)
                ? "2. (Optional) If multiple environments exist in .env, call get_context(action='connections') and run inspect_metadata(resource='env_diff') against UAT/PROD.\n"
                : $"2. Call inspect_metadata(resource='env_diff', name='{solution_name}', options={{compare_env:'{compare_env}', scope:'solution', include_active_layers:true}}) and also compare env_vars.\n";

            return
                $"Run a pre-release audit for solution '{solution_name}':\n" +
                $"1. Call inspect_diagnostics(resource='health_check', options={{solution_name:'{solution_name}'}}) to check Active Unmanaged Layers, Missing Dependencies, Unfiltered Update Plugins, Empty Environment Variables, and recent trace errors.\n" +
                diffStep +
                "3. Group findings by Critical (release blockers) vs Warnings (recommended fixes) and give a clear Go / No-Go recommendation.";
        }

        [McpServerPrompt(Name = "security_troubleshoot", Title = "Troubleshoot Dataverse user record access")]
        [Description("Diagnose why a user cannot view or edit a specific Dataverse record by combining record access and merged role privileges.")]
        public static string SecurityTroubleshoot(
            [Description("User GUID, email, or domain name.")] string user,
            [Description("Dynamics 365 record URL or 'entity:guid'.")] string record_url) =>
            $"Troubleshoot why user '{user}' has an access issue on '{record_url}':\n" +
            "1. Parse the record URL via get_context(action='parse_url', input=...) to obtain entity_name and record_id.\n" +
            $"2. Call manage_admin(resource='role', action='effective_privileges', target='{user}', entity_name=...) to see merged Max Depth across direct and team roles.\n" +
            "3. Call inspect_diagnostics(resource='record_access', entity_name=..., record_id=..., options={user_id:...}) to check direct shares and effective rights on the record.\n" +
            "4. Check Business Unit ownership and Field Security Profiles if only specific columns are blocked.\n" +
            "5. Explain the exact missing privilege, depth gap, or share needed to resolve access safely.";

        [McpServerPrompt(Name = "entity_erd", Title = "Generate Mermaid ERD and schema summary")]
        [Description("Inspect one or more Dataverse tables (or a solution) and produce a Mermaid erDiagram with keys and formula dependencies.")]
        public static string EntityErd(
            [Description("Comma-separated table names or a solution unique name.")] string entities_or_solution) =>
            $"Generate a technical schema overview and Mermaid erDiagram for '{entities_or_solution}':\n" +
            "1. If a solution name was provided, call inspect_metadata(resource='solution_components', name=...) to find its tables; otherwise use the provided table list.\n" +
            "2. For each table, call inspect_metadata(resource='tables', name=..., detail_level='full') to gather key columns, relationships (1:N, N:1, N:N), alternate keys, and formulaDependencies.\n" +
            "3. Output a clean Mermaid `erDiagram` block followed by a concise table of primary keys, alternate keys, and calculated/rollup/Power Fx dependencies.";

        [McpServerPrompt(Name = "scaffold_mda_module", Title = "Scaffold a Model-Driven App module")]
        [Description("Guide step-by-step creation of a Dataverse table, columns, views, forms, app navigation, and security role in a solution.")]
        public static string ScaffoldMdaModule(
            [Description("Module or business domain name (e.g. 'Support Tickets').")] string module_name,
            [Description("Target unmanaged solution unique or display name.")] string solution_name) =>
            $"Plan and scaffold the Model-Driven App module '{module_name}' inside unmanaged solution '{solution_name}':\n" +
            $"1. Verify the unmanaged solution exists via manage_admin(resource='solution', action='detail', target='{solution_name}').\n" +
            "2. Only if payload details are missing, choose the relevant keys from the tool's guide index. Read table and column separately, e.g. read_instruction(name='schema_tools_guide', section='table') or read_instruction(name='schema_tools_guide', section='column').\n" +
            "3. Propose the schema (tables, columns, choices, relationships, alternate keys) and wait for confirmation before creating.\n" +
            "4. Create schema -> configure views & forms -> wire into Model-Driven App SiteMap -> configure security role privileges -> publish targeted customizations.";

        [McpServerPrompt(Name = "dynamic_ribbon_flyout", Title = "Build a dynamic Ribbon FlyoutAnchor (Entity or Global ApplicationRibbon)")]
        [Description("Guide end-to-end creation of a dynamic PopulateDynamically FlyoutAnchor (with UCI SourceControlId JS scoping) on a specific table or global ApplicationRibbon.")]
        public static string DynamicRibbonFlyout(
            [Description("Target entity logical/display name (e.g. 'account') or 'applicationribbon' for a global multi-table flyout.")] string entity_name,
            [Description("JavaScript web resource name hosting the enable, populate, and click handlers.")] string webresource_name,
            [Description("Optional Model-Driven App unique name when scoping an ApplicationRibbon flyout to one app.")] string? app_unique_name = null)
        {
            var appScopeStep = string.IsNullOrWhiteSpace(app_unique_name)
                ? ""
                : $" Scope visibility to app '{app_unique_name}' via Xrm.Utility.getGlobalContext().getCurrentAppProperties().";

            return
                $"Configure a dynamic Ribbon FlyoutAnchor on '{entity_name}' using JS web resource '{webresource_name}':\n" +
                "1. Call read_instruction(name='docs://instructions_for_manage_ribbon', section='dynamic_flyout') to follow the UCI golden pattern (fallback <Menu>, 3-part SourceControlId prefix, CommandValueId, and FormStateRule Create+invert for Inactive records).\n" +
                $"2. Inspect JS web resource '{webresource_name}' (local file or manage_assets(resource='webresource', action='detail')) to verify exact enable, populate, and click function names, parameters, and matching run_command_id.{appScopeStep}\n" +
                $"3. Call manage_commanding(resource='ribbon', action='detail', entity_name='{entity_name}') to inspect existing unmanaged customizations.\n" +
                $"4. Call manage_commanding(resource='ribbon', action='update', entity_name='{entity_name}') with add_flyout_dynamic operation(s) (specify group such as 'ExportData'/'Management' when placing in OOB groups; template_alias auto-defaults to 'o1').\n" +
                "5. Wait for the returned PublishAll async job via inspect_diagnostics(resource='system_jobs', record_id=...) before running readback verification.";
        }

        [McpServerPrompt(Name = "solution_rea", Title = "Convert Managed Solution to Unmanaged Solution (REA)")]
        [Description("Reverse-engineer and convert a Managed Solution from source_env into a clean Unmanaged Solution on target_env using checkpointed blueprints.")]
        public static string SolutionRea(
            [Description("Source .env connection alias or ID (e.g. 'PROD' or 'UAT') from get_context(action='connections'). Never pass a connection string.")] string? source_env = null,
            [Description("Target .env connection alias or ID (e.g. 'DEV2' or 'SANDBOX') from get_context(action='connections'). Never pass a connection string.")] string? target_env = null,
            [Description("Unique name of the source Managed Solution on source_env.")] string? solution_name = null,
            [Description("Optional unique name of the target Unmanaged Solution on target_env (defaults to solution_name).")] string? target_solution_name = null,
            [Description("Optional: 'true' to also scaffold TypeScript/React reverse workspaces for PCF controls (default 'false' = Mode 1 Unmanaged Repackage).")] string? decompile_pcf = null,
            [Description("Optional comma-separated custom config table logical names to copy with preserved record GUIDs.")] string? include_seed_data = null)
        {
            if (Tools.SolutionPackaging.SolutionReaOperations.LooksLikeRawConnectionString(source_env) ||
                Tools.SolutionPackaging.SolutionReaOperations.LooksLikeRawConnectionString(target_env) ||
                Tools.SolutionPackaging.SolutionReaOperations.LooksLikeRawConnectionString(solution_name) ||
                Tools.SolutionPackaging.SolutionReaOperations.LooksLikeRawConnectionString(target_solution_name))
            {
                throw new System.ArgumentException("Raw connection strings or URLs are forbidden in solution_rea. Pass configured .env aliases from get_context(action='connections').");
            }

            var hasSourceEnv = !string.IsNullOrWhiteSpace(source_env);
            var hasTargetEnv = !string.IsNullOrWhiteSpace(target_env);
            var hasSolutionName = !string.IsNullOrWhiteSpace(solution_name);

            var srcEnv = hasSourceEnv ? source_env!.Trim() : "<source_env>";
            var dstEnv = hasTargetEnv ? target_env!.Trim() : "<target_env>";
            var srcSol = hasSolutionName ? solution_name!.Trim() : "<solution_name>";
            var hasTargetSol = !string.IsNullOrWhiteSpace(target_solution_name);
            var effectiveTarget = hasTargetSol ? target_solution_name!.Trim() : srcSol;

            if (hasSolutionName && !IsSafeIdentifierToken(srcSol))
                throw new System.ArgumentException("solution_name and target_solution_name must contain only letters, digits, underscores, dots, or hyphens.");
            if (hasTargetSol && !IsSafeIdentifierToken(effectiveTarget))
                throw new System.ArgumentException("solution_name and target_solution_name must contain only letters, digits, underscores, dots, or hyphens.");

            var decompilePcf = ParseBoolFlag(decompile_pcf);

            var missing = new System.Collections.Generic.List<string>(3);
            if (!hasSourceEnv) missing.Add("source_env");
            if (!hasTargetEnv) missing.Add("target_env");
            if (!hasSolutionName) missing.Add("solution_name");

            var missingStep = missing.Count > 0
                ? $"0. Missing required parameters ({string.Join(", ", missing)}): call get_context(action='connections') first to list configured .env aliases (never accept raw connection strings), and ask the user to confirm the missing parameter(s) (plus optional target_solution_name, decompile_pcf, include_seed_data) before executing Step 2.\n"
                : "";

            string seedLine;
            if (string.IsNullOrWhiteSpace(include_seed_data))
            {
                seedLine = "";
            }
            else
            {
                var parsedTables = include_seed_data.Split(',', System.StringSplitOptions.RemoveEmptyEntries | System.StringSplitOptions.TrimEntries);
                foreach (var t in parsedTables)
                {
                    if (!IsSafeLogicalName(t))
                        throw new System.ArgumentException($"Invalid table logical name '{t}' in include_seed_data. Use comma-separated Dataverse logical names (letters, digits, underscores).");
                }
                var seedArrayJson = System.Text.Json.JsonSerializer.Serialize(parsedTables);
                seedLine = $"\n   - Seed-only: pass `seed_tables: {seedArrayJson}` (no `tables`) to `rea_replay_config`.";
            }

            var pcfModeNote = decompilePcf
                ? $"\n   - PCF Mode 2 requested (`decompile_pcf=true`): `rea_pcf(mode='reverse', output_dir='.solution-rea/{srcSol}/08-pcf/<control>')`."
                : "";

            return
                $"Convert Managed Solution '{srcSol}' from '{srcEnv}' into Unmanaged Solution '{effectiveTarget}' on '{dstEnv}' (decompile_pcf={decompilePcf}):\n" +
                missingStep +
                "1. **Load Spec:** `read_instruction(name='docs://solution_rea_guide', section='preflight_gate, checkpoint_layout, token_budget_and_batching, hard_limitations')` and `section='replay_order, final_verification_gate'`.\n" +
                $"2. **Pre-Flight (0 writes):** `get_context(action='connections')` + `manage_admin(resource='solution', action='rea_preflight', target='{srcSol}', solution_name='{effectiveTarget}', payload={{\"source_env\":\"{srcEnv}\",\"target_env\":\"{dstEnv}\",\"checkpoint_dir\":\".solution-rea/{srcSol}\"}})`. Stop on failure (`ismanaged=true`, distinct orgs, target not dry-run). Never bypass preflight/confirmations.\n" +
                $"3. **Inventory & Resume:** `inspect_metadata(resource='solution_components', name='{srcSol}', env='{srcEnv}', options={{\"include_active_layers\":true,\"output_path\":\".solution-rea/{srcSol}/01-inventory.json\"}})` (`rea_layer_delta` only on active layers). Resume via `progress.json` + `id-map.json` (skip ONLY `done`).\n" +
                "4. **Token Budget & Batching (`token_budget_and_batching`):**\n" +
                "   - **Native batch `payload.items[]`:** ALWAYS batch columns via `manage_schema(resource='column', action='create'|'update')` and hides/shows via `manage_commanding(resource='command', action='hide'|'show')` (`publish:false`, `continue_on_error:true`). Loops `> 5` without native batch: use workflow scripts or phase subagents; publish once per phase.\n" +
                "   - **Context hygiene:** NEVER full-read files `> 10 KB` (summarize via local scripts); filter System Entities (`attribute_names`/`custom_only=true`/`detail_level='compact'|'standard'`, `surface`/`name_filter`).\n" +
                "   - **MCP/CLI-only:** NEVER read `.env` or call Dataverse Web API directly; keep chat updates concise.\n" +
                $"5. **Topological Replay onto '{dstEnv}'** (checkpoint `.solution-rea/{srcSol}/`; projects in **DevKit Source Workspace** `<workspace_root>/{srcSol}/` with one `.slnx`; pass `solution_name='{effectiveTarget}'` + `checkpoint_dir` on mutating routes):\n" +
                $"   - **Schema (`02-schema-parity-checklist.json`):** verbatim casing; replay `AlternateKeys`, `ManyToManyRelationships`, `statuscode` labels/colors, `componenttype=2` (5-point live check + `AddSolutionComponent`), `syncToExternalSearchIndex` (`manage_admin(resource='search_index', action='set_table', ...)`), `EntityDataSource` (`componenttype=183`).\n" +
                $"   - **Assets & Apps:** `rea_webresource`, `rea_report`, `rea_pcf`, `rea_canvas_app`, `rea_connector`, `rea_replay_config` (`REA-WEBRESOURCE-PLAN.md`, `REA-REPORT-PLAN.md`, `REA-PCF-PLAN.md`).{pcfModeNote}{seedLine}\n" +
                $"   - **UI (`rea_ui` -> `REA-UI-PLAN.md`):** replay Views + Quick Find (`manage_admin(resource='search_index', action='set_find_columns', ...)` for `isquickfindfields=\"1\"`), Grid PCFs (`03-ui/grid-controls.json` + remapped `ChildItems`), Forms (Main/QC/Card/QV; check `<RelationshipName>` & `<NavBarByRelationshipItem>`; remap `Views -> Forms -> id-map.json -> rea_scan_guids` on `<QuickFormId>`, `FormComponentControl`, `grid-controls.json`, JS), Dashboards, AppModule, Ribbons, Commands.\n" +
                "   - **Roles:** preserve 100% base/misc privileges (prefer `copy` from `Basic User`).\n" +
                $"   - **Plugins (`rea_plugin`, `output_dir: '.solution-rea/{srcSol}/09-plugins/<asm>/'` -> `REA-PLUGIN-PLAN.md`):** **DO NOT stop at `rea_plugin` extraction** — check `primaryDllFileName`, `ilspycmd -p -o decompiled`, scaffold (`componenttype=10041` `--type Package`: add `\"<ProjectName>.dll\"` to `excludefiles`), `rea_scan_guids`, `dotnet build`, deploy via `devkit server`. Managed Identity (`componenttype=10034`): `devkit server --type managedidentity --action detail`, scaffold `devkit new-item --type BatFile --name Plugin-Managed-Identity.ps1` + `Plugin-Managed-Identity-Config.json` (never copy source IDs/auto-run `az`), note in Bucket (B).\n" +
                $"   - **BPF:** `manage_logic(resource='bpf', action='create_definition', env='{dstEnv}', solution_name='{effectiveTarget}', ...)` (check `addedToSolution`/`solutionWarning`, full backing entity `do_not_include_subcomponents=false` -> `Active MissingDependencies == 0`), then `action='assign_roles'`.\n" +
                $"6. **Pre-Publish Verification Gate & Publish:** verify UI/Grid/Ribbon/Role/Command counts, `manage_admin(resource='search_index', action='status')`, Quick Find `isquickfindfields=\"1\"` (flag misses `INCOMPLETE`), then `manage_admin(resource='publish', action='publish', env='{dstEnv}')`.\n" +
                $"7. **Final Verification Gate (`final_verification_gate`):** `devkit new-project --type SolutionPackager`, extract `{effectiveTarget}`, run `env_diff` (tables + `env_vars`), verify `Active MissingDependencies == 0`, write `.solution-rea/{srcSol}/99-diff-and-gap-report.md` in 3 buckets — (A) Missed (0), (B) Hard Limitations, (C) Expected Diffs (split `appaction` stub `onClickEventType=None`/`visibilityType=None` vs real OOB buttons; never unverified `componenttype=2`). **Strict Evidence-Only Rule**: cite concrete diff evidence; never copy boilerplate or infer secrets when `AttributeMaskingRule` has 0 diffs; write `None` if empty. Never declare 100% complete before this gate.";
        }

        private static bool ParseBoolFlag(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return false;
            var trimmed = value.Trim();
            return string.Equals(trimmed, "true", System.StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmed, "1", System.StringComparison.Ordinal)
                || string.Equals(trimmed, "yes", System.StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsSafeIdentifierToken(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Contains("..", System.StringComparison.Ordinal))
                return false;
            foreach (var ch in value)
            {
                if (!(char.IsLetterOrDigit(ch) || ch is '_' or '.' or '-'))
                    return false;
            }
            return true;
        }

        private static bool IsSafeLogicalName(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return false;
            foreach (var ch in value)
            {
                if (!(char.IsLetterOrDigit(ch) || ch == '_'))
                    return false;
            }
            return true;
        }
    }
}
