# Dataverse Solution REA (Managed -> Unmanaged) Guide

## `preflight_gate`

Execute with **0 writes** BEFORE extracting or mutating anything:
1. Call `get_context(action='connections')` to verify `.env` aliases (`source_env`, `target_env`) — **never** pass raw connection strings.
2. Call `manage_admin(resource='solution', action='rea_preflight', target='<solution_name>', solution_name='<target_solution_name>', payload={'source_env':'<source_env>','target_env':'<target_env>','checkpoint_dir':'.solution-rea/<solution_name>'})`:
   - Enforces distinct Dataverse Organization IDs, blocks `target_env` with `DryRun=true`, blocks missing/system/already-Unmanaged (`ismanaged != true`) source solutions (`Default`, `Active`, `Basic`, `System`), and blocks Managed target collisions or Unmanaged targets without a bound `manifest.json` (unless `allow_reuse_unmanaged=true`).
   - Auto-emits `02-schema-parity-checklist.json` (exact `sourcePublisher` casing, Custom Table `AlternateKeys`, custom `ManyToManyRelationships`, `statuscode` labels + Option `Color`, Primary Name `RequiredLevel`, per-column `isAuditEnabled`, per-table `changeTrackingEnabled` & `syncToExternalSearchIndex`, System Entity renamed DisplayName & `componenttype=2` OOB attribute overrides with OptionSet labels/colors).

## `checkpoint_layout`

Separate **Checkpoint State** from the **DevKit Source Workspace** (relative paths resolve against the detected project root — `.env` dir or parent of `.agents/`, overridable via `workspace_dir`):
- **Checkpoint dir (`<workspace_root>/.solution-rea/<solution_unique_name>/`):** state, manifests, inventories, and `REA-*-PLAN.md` only:
  - `manifest.json`, `progress.json`, `id-map.json` (schemaVersion 2, table-scoped `(componentType, oldGuid) -> newGuid`)
  - `01-inventory.json` (`inspect_metadata(resource='solution_components', name='<solution>', options={'include_active_layers':true,'output_path':'.solution-rea/<solution_name>/01-inventory.json'})` — large solutions spill to `savedToFile`; call `rea_layer_delta` only on components with active layers).
  - `02-schema-parity-checklist.json`, `02-schema.json` (exact verbatim `SchemaName`/`LogicalName` case-for-case), `03-ui.json`, `04-logic.json`, `05-security-config.json`
  - Reverse plans & manifests: `03-ui/` (`ui-manifest.json`, `REA-UI-PLAN.md`, `grid-controls.json`, `appmodules.json`, `forms/<entity>/*.xml`, `views/<entity>/*.json`, `dashboards/*.xml`, `dialogs/*.xml`, `ribbon/<entity>.ribbondiff.xml`, `commands/appactions.json`), `06-webresources/` (`webresource-manifest.json`, `REA-WEBRESOURCE-PLAN.md`), `07-canvasapps/`, `08-pcf/<control>/` (`REA-PCF-PLAN.md`), `09-plugins/<asm>/` (`registration-plan.json`, `REA-PLUGIN-PLAN.md`), `10-reports/` (`report-manifest.json`, `REA-REPORT-PLAN.md`), `99-diff-and-gap-report.md`.
- **DevKit Source Workspace (`<workspace_root>/<SolutionName>/` with one `<SolutionName>.slnx`):** real DevKit projects via `devkit new-project` (`WebResource`/`WebResourceTs`, `Report`, `Server`/`Package`, `SolutionPackager`, optional PCF). Never leave loose source files in `.solution-rea/<solution_name>/`.

Check `progress.json` and `id-map.json` before each batch: skip ONLY verified `done` batches; never skip `partial`, `checkpoint_failed`, or `recovery_required`. Mutating REA routes (`rea_canvas_app deploy`, `rea_pcf deploy`, `rea_connector deploy`, `rea_replay_config`) mandate `solution_name` + verified `checkpoint_dir`.

## `token_budget_and_batching`

Enforce these 4 rules on every REA run to prevent O(N²) context bloat and token waste:

1. **Mandatory Native Batch (`payload.items[]`) & Workflow Orchestration:**
   - **MUST use native `payload.items[]`** (NEVER call one-by-one) on batch-enabled routes:
     - `manage_schema(resource='column', action='create'|'update', entity_name=..., solution_name=..., payload={'items':[...],'publish':false,'continue_on_error':true})` — batch all columns of a table (or chunks of 15–30) per call instead of 140+ single calls.
     - `manage_commanding(resource='command', action='hide'|'show', solution_name=..., payload={'items':[...],'publish':false,'continue_on_error':true})` — batch all modern command hides/shows per table/app (e.g. 80+ Activate/Deactivate/New hides in a few calls).
   - For any replay or parity loop with `> 5` items lacking native batch (Views, Forms, Charts, Table Grid PCFs, AppModule components, per-table `env_diff`): **MUST** batch via a workflow orchestration script (calling MCP tools) or phase-isolated subagents (Phase 1: Schema, Phase 2: Server/WebResource/PCF/Report, Phase 3: UI/Commanding, Phase 4: Verification & SolutionPackager) — **NEVER** run item-by-item loops in the main conversation.
   - Always pass `publish: false` on bulk mutations and run `manage_admin(resource='publish', action='publish')` **once** at the end of a phase / Pre-Publish Gate.

2. **No Full-File Ingestion (cut `read_file` context bloat):**
   - **NEVER read files `> 10 KB` in full** into LLM context (`01-inventory.json`, `02-schema.json`, `02-schema-parity-checklist.json`, `grid-controls.json`, `REA-UI-PLAN.md`, `*.min.js`, `*.ribbondiff.xml`, `output.txt`, unpacked `Entity.xml`, etc.).
   - Use local scripts (PowerShell/Python) to filter, count, diff, or transform large files and print only compact summaries (counts, missing items, error lines, or the exact slice needed).
   - When inspecting large System Entities (`contact`, `systemuser`, etc.) via MCP: ALWAYS use filters & compact modes (`options.attribute_names`, `options.custom_only=true`, `detail_level='compact'|'standard'`, `surface`/`name_filter`); never fetch `detail_level='full'` for the whole table just to verify a few columns.

3. **Strict MCP/CLI-Only Dataverse Boundary:**
   - ALL Dataverse reads and writes MUST go exclusively through **MCP tools** or the **`devkit` CLI**.
   - **NEVER read `.env` files** and **NEVER** write custom scripts that call Dataverse Web API directly using credentials from `.env` (even batching/orchestration scripts must invoke MCP tools or `devkit` CLI).

4. **Compact Progress Reporting:**
   - After writing plan or report files (`REA-*-PLAN.md`, `99-diff-and-gap-report.md`), do NOT repeat the full file contents in chat; report only concise counts, key findings, and file paths.
   - **`rea_*` payload keys (`manage_admin(resource='solution')`)**: `source_env`, `target_env`, `source_solution`, `target_solution`, `checkpoint_dir`, `allow_reuse_unmanaged`, `inline_detail` (bool, default `false`), `mode` (`extract`|`deploy`|`reverse`), `object_id`, `component_type`, `include_changes`, `include_component_json`, `canvas_app`, `output_dir`, `id_map_path`, `source_environment_id`, `target_environment_id`, `source_instance_url`, `target_instance_url`, `connection_reference_map`, `publisher_unique_name`, `publisher_display_name`, `publisher_prefix`, `control_name`, `assembly_id` (for `rea_plugin`), `solution_path`, `include_unsecure_config`, `directory`, `rewrite`, `extensions` (`rea_scan_guids`), `tables`, `seed_tables`, `record_ids`, `activate_parents` (`rea_replay_config`).

## `replay_order`

**Exact Metadata Naming Parity (Mandatory):** ALWAYS pass exact source `SchemaName`/`LogicalName` verbatim, case-for-case from `02-schema.json` (tables, primary name, columns, choices, relationships, alternate keys). Never omit `schema_name` or reformat casing (`snake_case`, `UPPERCASE`, `PascalCase`).

Execute strictly in topological order on `target_env`:
1. **Publisher -> Unmanaged Solution:** `manage_admin(resource='publisher'|'solution', action='create')` — preserve exact `publisher_display_name` casing from `sourcePublisher` (e.g. `ABIZ`, never `abiz`).
2. **Global Choices**
3. **Tables -> Non-Lookup Columns -> Relationships / Lookups -> Calculated / Rollup -> Alternate Keys:**
   - **Custom Table Alternate Keys & N:N Relationships:** `componenttype=14` at root only lists System Entity keys; inspect `EntityMetadata.Keys` and `manyToManyRelationships` (`02-schema-parity-checklist.json`) on EVERY table and replay all Alternate Keys + custom `ManyToManyRelationships`.
   - **Custom `statuscode` labels & colors:** replay `statuscode` labels and Option `Color` (`#RRGGBB`) on ALL tables, incl. OOB `1`/`2` renames (e.g. `1=Draft`, `2=Posted`).
   - **Primary Name `RequiredLevel`, Auditing & System Entity OOB Attributes (`componenttype=2` — 5-Point Live Check):** replay Primary Name `RequiredLevel`, per-column `isAuditEnabled`, and renamed System Entity `DisplayName`/`DisplayCollectionName`. For EVERY System Entity `componenttype=2` in `01-inventory.json`, MUST verify live via `inspect_metadata`: (1) `DisplayName`, (2) `RequiredLevel`, (3) `IsAuditEnabled`, (4) `OptionSet` labels + Option `Color` (`#RRGGBB`, esp. `statecode`/`statuscode`), (5) explicit solution membership (`AddSolutionComponent` so `Attribute (typeId=2)` count matches 100%). Never put unverified `componenttype=2` in Bucket (C).
   - **Dataverse Search (`SyncToExternalSearchIndex`) & Change Tracking:** `manage_schema(table, create)` does not set `SyncToExternalSearchIndex`. For EVERY table where `syncToExternalSearchIndex=true` in `02-schema-parity-checklist.json`, after enabling and publishing `change_tracking=true`, call `manage_admin(resource='search_index', action='set_table', entity_name='<table_logical_name>', payload={'enabled':true})`.
   - **Custom Virtual Tables Sub-Order:** `DataSource Virtual Table (built-in provider b2112a7e-...) -> Build & Deploy DataProvider Plugin Assembly -> Create EntityDataProvider & EntityDataSource record -> Create Virtual Table -> Create Lookups/Views/Forms/SiteMap referencing the Virtual Table`. **Mandatory:** add `EntityDataSource` (`componenttype=183`) into `<target_solution_name>` so `Solution.xml` has zero `MissingDependencies`.
4. **Env Variables -> Connection References -> Custom Connectors** (`rea_connector` `mode='deploy'` — Mini ZIP + interactive confirmation + auto-delete temp solution).
5. **Web Resources -> SSRS Reports -> PCF Controls -> Component Libraries -> Custom Pages & Canvas Apps:**
   - **Web Resources:** `rea_webresource(mode='extract')` -> execute `REA-WEBRESOURCE-PLAN.md` in `<workspace_root>/<SolutionName>/` (`devkit new-project --type WebResource|WebResourceTs`, `rea_scan_guids`, `devkit webresource` or `manage_assets`).
   - **SSRS Reports:** `rea_report(mode='extract')` -> execute `REA-REPORT-PLAN.md` (`devkit new-project --type Report`, `rea_scan_guids`, `devkit report --type upload --create`, `manage_assets(report, update)` for categories/entities/visibility/parent_report).
   - **PCF Controls:** `rea_pcf(mode='deploy')` or Mode 2 `mode='reverse'` (`REA-PCF-PLAN.md`) + `inspect_metadata(custom_controls, bundle_info)`.
   - **Custom Pages & Canvas Apps:** `rea_canvas_app(mode='deploy', id_map_path=...)` + `inspect_metadata(pages, detail)`.
6. **Views -> Charts -> Table Grid PCFs -> Forms & Dialogs (`formtype=8`) -> Dashboards (Mandatory via `rea_ui`):**
   - **`isFullEntity` Warning:** Custom tables (`rootcomponentbehavior=0`) omit `systemform` (60), `savedquery` (26), `customcontroldefaultconfig` (Table Grid PCF), and `ribbondiff` (50/55) from `solutioncomponent`. ALWAYS run `rea_ui(mode='extract')` (works when `source_env` has `dryRun=true`).
   - **Views:** replay ALL Custom Entity Public Views (not just default), deactivate/rename OOB `Active`/`Inactive` views to match 100%, set exact `isdefault`, AND replay ALL System Entity View overrides (`componenttype=26`: Active/Inactive, Advanced Find, Associated, Lookup).
   - **Quick Find Views (`querytype=4`):** apply Quick Find Find Columns (`<filter isquickfindfields="1">`) via `manage_admin(resource='search_index', action='set_find_columns', entity_name='<table_logical_name>', payload={'columns':[...]})` rather than relying solely on `manage_ui(resource='view', action='update')`, so Memo, long-text (2000+ chars), and PowerFx Formula find columns are never dropped by FetchXML `Severity=1` validation.
   - **Table Grid PCFs:** bind every table in `03-ui/grid-controls.json` across all 3 `formFactor`s (`0/1/2`) incl. `Microsoft.PowerApps.PowerAppsOneGrid` + `GridCustomizerControlFullName` (remapping Nested Grid `ChildItems` ViewIds via `id-map.json`/`rea_scan_guids`).
   - **Forms, Dialogs & Deep Cross-Entity GUID / NavBar Remapping:**
     - **Pre-Form Cross-Check:** verify EVERY `<RelationshipName>` in `03-ui/forms/*.xml` exists in target schema first; clean `<NavBarByRelationshipItem>` against target relationships.
     - **Strict GUID Remap Order:** `Views -> Forms -> views-id-map/forms-id-map/id-map.json -> rea_scan_guids` (`.cs/.js/.ts/.xml/.json/.xaml`) across FormXML (`<QuickFormId>`, `FormComponentControl`), `03-ui/grid-controls.json` (`ChildItems` ViewIds), and WebResource JS constants before final deploy/publish.
     - Sync display names + `FormXml` for Main, QuickCreate, **Card (`type=11`)**, and **QuickView (`type=6`)** (never default `Information`), remapping subgrid `<ViewId>`, dashboard `<ViewId>`/`<VisualizationId>`, `<QuickFormId>`/`FormComponentControl`, and lookup default views.
7. **Security Roles -> Field Security Profiles:**
   - **Never truncate base/misc privileges:** preserve ALL privileges on `componenttype=20` roles (including `Basic User` base privileges + misc privileges: `prvExportToExcel`, `prvPrint`, `prvUseOfficeApps`, `prvUseTabletApp`, `prvWorkflowExecution`, etc.). Prefer `copy` from `Basic User` (or replay 100% of `privilegeGroups` + misc privileges) and verify count via `manage_admin(resource='role', action='detail')`.
8. **Custom APIs -> Plugins & CWAs (Mandatory Decompile -> Rebuild -> Deploy — DO NOT stop at `rea_plugin` extraction):**
   - Run `rea_plugin` (`output_dir: '.solution-rea/<src_sol>/09-plugins/<assembly_name>/'` to save `.dll`/`.nupkg`; verify `primaryDllFileName`) -> `ilspycmd -p -o decompiled <primaryDllFileName>` -> `devkit new-project` (`--type Shared` before `--type Server`; `--type Package` for `componenttype=10041` NuGet) + `devkit new-item` -> port logic + `[CrmPluginRegistration]` -> `rea_scan_guids` -> `dotnet build` -> `devkit server` deploy -> bind `CustomAPI.PluginTypeId`. **Plugin Package (`componenttype=10041`, `--type Package`):** add `"<ProjectName>.dll"` to `excludefiles` in `DynamicsCrm.DevKit.Cli.json` so `devkit server` deploys `.nupkg` only. Defer only if tools unavailable, heavily obfuscated, or package unreadable.
   - **Plugin Managed Identity (`componenttype=10034`):** when `01-inventory.json` contains `componenttype=10034` (`ManagedIdentity`) or `rea_plugin` reports `managedIdentity`:
     1. Run `devkit server --type managedidentity --action detail --id <objectId> --env <source_env>` to identify the bound `assembly`/`package` and source `name`/`tenantId`/`applicationId`.
     2. After scaffolding the rebuilt plugin project (`devkit new-project --type Server|Package`), automatically run `devkit new-item --type BatFile --name Plugin-Managed-Identity.ps1 --project <BoundPluginProject> --env <target_env> --plain` (scaffolds `Plugin-Managed-Identity.ps1`, `Plugin-Managed-Identity-Config.json`, and `Plugin-Managed-Identity.md`).
     3. Optionally pre-fill non-secret fields in `Plugin-Managed-Identity-Config.json` (`EnvironmentIds` with `target_env` Environment ID, suggested `AppName`), keeping `CertificatePassword` empty for the user.
     4. Never blindly copy source `ApplicationId`/`TenantId` across environments or run `az` scripts automatically without user confirmation.
     5. In `99-diff-and-gap-report.md` Bucket (B), record the exact `ManagedIdentity` GUID, bound project name, and point the user to `Plugin-Managed-Identity-Config.json` + `Plugin-Managed-Identity.ps1` (or `devkit server --type managedidentity --action create|bind` if reusing an existing Entra App/FIC), followed by rebuilding and running `devkit server`.
9. **Business Rules -> Classic Actions -> Classic Workflows -> BPF** (`manage_logic(resource='bpf', action='create_definition', env='<target_env>', solution_name='<target_sol>', ...)` checking `addedToSolution`/`solutionWarning`; ensure BPF backing entity is added as a **full entity** `do_not_include_subcomponents=false` / `rootcomponentbehavior=0` to avoid `Active MissingDependencies` in `Other/Solution.xml`, + separate `assign_roles`) **-> Cloud Flows (Draft)**.
10. **SiteMap -> Model-Driven Apps -> Classic Ribbon & Modern Commands -> Config/Seed Data:**
    - **AppModule (`03-ui/appmodules.json`):** replay FULL `appmodulecomponent` list (all Tables, Forms, Dashboards, **and ALL Views**) + `navigationOptions` (`showHome`, `showRecents`, `showPinned`, `enableCollapsibleGroups`).
    - **Classic Ribbon & Modern Commands (AFTER WebResources & App):** replay `03-ui/ribbon/*.ribbondiff.xml` (incl. `applicationribbon`) via `manage_commanding(ribbon, update)` AND `03-ui/commands/appactions.json` via `manage_commanding(command)` with remapped `app_id` and exact **`name` + `location`** pairs (`New` vs `NewRecord` vs `AddNewStandard` per `Form`/`MainGrid`/`SubGrid`/`AssociatedGrid`).
    - **Config/Seed Data:** `rea_replay_config` (`queue -> template -> sla -> slaitem -> routingrule -> routingruleitem -> convertrule -> convertruleitem` + `seed_tables`).
11. **Pre-Publish Parity Gate & Publish:** verify Form/View/Dashboard/Table Grid PCF/AppModule/Classic Ribbon/Role privilege/Modern Command counts, `manage_admin(resource='search_index', action='status')` (custom `indexedTables`), and Quick Find (`querytype=4`) `isquickfindfields="1"` columns between `source_env` and `target_env`, then `manage_admin(resource='publish', action='publish', env='<target_env>')` and `rea_scan_guids(rewrite=false)`.
12. **Mandatory Final Verification Gate (`final_verification_gate`):** NEVER declare 100% complete before running the `SolutionPackager` Extract & Diff gate.

## `final_verification_gate`

Execute **after Publish All Customizations** and **before** concluding Solution REA:
1. **Scaffold DevKit `SolutionPackager` project in `<SolutionName>.slnx`:**
   `devkit new-project --type SolutionPackager --name <Publisher>.SolutionPackager --solution <Solution>.slnx --env <target_env>`
   Configure `Extract-Unmanaged` (or `Extract-Both`) in `DynamicsCrm.DevKit.Cli.json` (`solution: "<target_solution>"`, `folder: "<SolutionPackagerFolder>"`).
2. **Extract Unmanaged Solution from `<target_env>`:**
   `devkit solution --env <target_env> --json DynamicsCrm.DevKit.Cli.json --profile <ExtractProfile>` (fallback: `manage_admin(solution, export)` + `pac solution unpack`).
3. **Automated Diff Verification (Unpacked XML + MCP `env_diff` vs `<source_env>`):**
   - `inspect_metadata(resource='env_diff', env='<source_env>', options={'compare_env':'<target_env>','scope':'table','target':'<each_table>'})` for EVERY table -> 0 missing/extra columns, 0 `RequiredLevel`/`isAuditEnabled`/`statuscode` label or Option `Color` drifts, 0 missing `AlternateKey`s or custom `ManyToManyRelationships`. For EVERY System Entity `componenttype=2` in `01-inventory.json`, confirm all **5 points** live (`DisplayName`, `RequiredLevel`, `IsAuditEnabled`, `OptionSet` labels + `Color`, explicit solution membership -> `Attribute (typeId=2)` count matches 100%).
   - `inspect_metadata(resource='env_diff', env='<source_env>', options={'compare_env':'<target_env>','scope':'env_vars'})` -> 0 diffs.
   - Compare `manage_admin(resource='search_index', action='status')` (custom `indexedTables`) and Quick Find (`querytype=4`) `<filter isquickfindfields="1">` columns between `<source_env>` and `<target_env>` -> 0 missing indexed tables and 0 dropped find columns.
   - Compare unpacked `Other/Solution.xml` (`Active MissingDependencies == 0` — including BPF backing entities added as full entity `rootcomponentbehavior=0`; `RootComponents` incl. `EntityDataSource` type `183`) and folders (`Entities/*/SavedQueries`, `FormXml`, `Visualizations`, `RibbonDiff.xml`, `Roles`, `appactions`, `AppModules`, `Controls`, `WebResources`, `Reports`, `PluginAssemblies`, `SdkMessageProcessingSteps`) vs live `<source_env>` via MCP (`manage_admin`, `manage_ui`, `query_data` for `customcontroldefaultconfig`, `savedquery`, `systemform`, `savedqueryvisualization`, `role`, `appaction`, `appsetting`).
4. **Write Final `99-diff-and-gap-report.md` in 3 Buckets (Strict Evidence-Only Rule):**
   - **(A) Real Missed / Mismatch:** must be 0 (or root-caused and marked `INCOMPLETE`).
   - **(B) Hard Platform Limitations / Env-specific:** ONLY items backed by actual un-replayed or secret-missing components (e.g., an actual `env_var` with `type=Secret`/`secretStore`, `ConnectionReference`, `CustomConnector`, `ServiceEndpoint`, Managed Identity, or Elicitation-only flag present in `01-inventory.json`).
   - **(C) Expected Diffs:** regenerated GUIDs, `.snk` `PublicKeyToken`. NEVER place System Entity `componenttype=2` items in Bucket (C) without verifying all 5 live points above. For Modern Command (`appaction`) count diffs, NEVER collapse into a single net number — separate **empty/stub source records** (`onClickEventType=None` & `visibilityType=None` not matching any real OOB Ribbon ID, e.g. `Mscrm.*.New`, intentionally not recreated) from **real OOB buttons** (`NewRecord`, `AddNewStandard`), reporting each signed direction explicitly (e.g. `-3 stub .New not recreated` + `+1 real OOB SubGrid.NewRecord` = net `-2`) with a `uniquename` reconciliation table.
   - **Evidence-Only Enforcement:** every item in Bucket (A) and Bucket (B) MUST cite concrete evidence from actual diff outputs (`01-inventory.json` vs `99-target-inventory.json`, `env_diff`, or `Other/Solution.xml` — including exact `componentType`, `objectId`, or schema name). NEVER copy generic boilerplate examples (e.g. "Secrets / Key Vault / OAuth credentials") into Bucket (B) without a real matching component, and NEVER infer missing secrets from business-table column names (e.g. `*_password`, `*_secret`) when schema and `AttributeMaskingRule` bindings have 0 diffs (record-level data is out of scope when `include_seed_data=none`). If a bucket has no real evidenced items, explicitly write `None`.
   Never conclude "100% complete" prior to completing this gate.

## `hard_limitations`

Reference list — include in `99-diff-and-gap-report.md` Bucket (B) ONLY when evidenced by actual components in `01-inventory.json` (otherwise write `None`):
1. **OAuth Connections & Secrets:** Cloud Flow activation needs manual Connection auth; Key Vault `Secret` Env Vars, Plugin Secure Configs, and Custom Connector OAuth Secrets cannot be read from `source_env`.
2. **Strong-Name Key (`.snk`):** Original publisher key cannot be recovered; plugins must be re-signed with a new `.snk`.
3. **Canvas App Sharing & Embeds:** Share permissions live outside solutions; new `canvasappid` requires updating Teams/SharePoint/Power BI embeds.
4. **Base Managed Dependencies:** First-party/third-party base Managed Solutions must be pre-installed on `target_env`.
5. **Plugin Managed Identity (`componenttype=10034`):** Requires target-environment Entra App Registration, Code Signing Certificate, and Federated Identity Credentials — never copy source `ApplicationId`/`TenantId` or auto-run `az` scripts without confirmation; scaffold via `devkit new-item --type BatFile --name Plugin-Managed-Identity.ps1 --project <BoundPluginProject> --env <target_env> --plain` and document the exact `ManagedIdentity` GUID and bound project name in Bucket (B) (or use `devkit server --type managedidentity --action create|bind` when reusing an existing Entra App/FIC).
6. **Heavily Obfuscated Plugins / Complex Commercial PCFs:** Require manual review for clean editable source.
7. **Out-of-Scope Ecosystems:** Power Pages / Portals, Copilot Studio Agents, AI Builder Models.
