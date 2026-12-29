# Dataverse Solution REA (Managed -> Unmanaged) Guide

## `preflight_gate`

Execute these checks with **0 writes** BEFORE extracting or mutating anything:
1. Call `get_context(action='connections')` to verify configured `.env` aliases (`source_env`, `target_env`) — **never** accept or pass raw connection strings.
2. Call `manage_admin(resource='solution', action='rea_preflight', target='<solution_name>', solution_name='<target_solution_name>', payload={'source_env':'<source_env>','target_env':'<target_env>','checkpoint_dir':'.solution-rea/<solution_name>'})`:
   - Enforces distinct Dataverse Organization IDs (even when two aliases look different).
   - Blocks when `target_env` has `DryRun = true` or mutations blocked.
   - Blocks if `solution_name` is missing, is a system solution (`Default`, `Active`, `Basic`, `System`), or has `ismanaged != true` (if already Unmanaged, use `manage_admin(resource='solution', action='export')` instead).
   - Blocks if a Managed solution named `target_solution_name` exists on `target_env`, or if an Unmanaged target exists without a matching bound `manifest.json` (unless `allow_reuse_unmanaged=true`).

## `checkpoint_layout`

Persist progress under `.solution-rea/<solution_unique_name>/` so interrupted sessions resume cleanly:
- `manifest.json` (bound to `sourceOrgId`, `targetOrgId`, `sourceSolutionId`, `sourceVersion`, `targetSolutionName`, `targetExistedAtPreflight`, `allowReuseUnmanaged`), `progress.json`, `id-map.json` (schemaVersion 2, table-scoped `(componentType, oldGuid) -> newGuid`)
- `01-inventory.json` (`inspect_metadata(resource='solution_components', name='<solution>', options={'include_active_layers':true,'output_path':'.solution-rea/<solution_name>/01-inventory.json'})` — for large solutions, `solution_components` automatically saves the full JSON to disk and returns a compact summary with `truncated: true`, `savedToFile`, `fileSizeBytes`, `countsByComponentType`, and `activeLayerCount`/`componentsWithActiveLayer`; read or query `savedToFile` directly instead of expecting all components inline. Prefer checking `include_active_layers: true` / `active_layers_only: true` first and calling `manage_admin(resource='solution', action='rea_layer_delta', target='<object_id>', solution_name='<source_solution>', payload={'source_env':'<src>','component_type':<int>})` only on components that actually have active layers, or use `options={'include_layer_delta':true,'output_path':'.solution-rea/<solution_name>/01-inventory.json'}` to spill full deltas to disk.)
- `02-schema.json` (must record exact source `SchemaName` and `LogicalName` verbatim, case-for-case — including `primaryNameAttribute`, `navigationPropertyName`, and N:N `intersectEntityName` — before replaying), `03-ui.json`, `04-logic.json`, `05-security-config.json`
- `06-webresources/`, `07-canvasapps/`, `08-pcf/`, `09-plugins/`
- `99-diff-and-gap-report.md` (source vs target verification + manual post-deploy checklist)

Always check `progress.json` and `id-map.json` before each batch (single-writer workflow: run one REA session per checkpoint directory): skip ONLY verified `done` batches; never skip `partial`, `checkpoint_failed`, or `recovery_required` batches (if `recovery_required` or both checkpoint files fail to persist after target writes, reconcile target records and `id-map.json` manually before resuming). Every mutating REA route (`rea_canvas_app deploy`, `rea_pcf deploy`, `rea_connector deploy`, `rea_replay_config`) mandates `solution_name` + verified `checkpoint_dir` from `rea_preflight`; full-table `rea_replay_config` requires explicit non-bypassable interactive approval, while mini-solution deploys use the configured MCP confirmation policy.

## `replay_order`

**Exact Metadata Naming Parity (Mandatory):** When creating metadata on `target_env` (tables, primary name attribute, columns, global choices, 1:N / N:1 / N:N relationships, lookups, and alternate keys), **ALWAYS** pass the exact `SchemaName` (and `LogicalName` where supported) copied **verbatim, character-for-character and case-for-case** from `source_env` (`02-schema.json`). **Never** omit `schema_name` and rely on `display_name` auto-generation, and **never** normalize or reformat casing (if source is `snake_case`, keep `snake_case`; if `UPPERCASE`, keep `UPPERCASE`; if `PascalCase`, keep `PascalCase`).

Execute strictly in topological order on `target_env` using real public MCP routes:
1. Publisher -> Unmanaged Solution (`manage_admin(resource='publisher'|'solution', action='create')`)
2. Global Choices
3. Tables -> Non-Lookup Columns -> Relationships / Lookups -> Calculated / Rollup -> Alternate Keys
4. Environment Variables -> Connection References -> Custom Connectors (`manage_admin(resource='solution', action='rea_connector', target='<connector_guid>', solution_name='<target_sol>', payload={'mode':'deploy','source_env':'<src>','target_env':'<dst>','checkpoint_dir':'.solution-rea/<src_sol>'})` — Mini ZIP + interactive confirmation + auto-delete temp solution)
5. Web Resources -> PCF Controls (`manage_admin(resource='solution', action='rea_pcf', target='<control_name>', solution_name='<target_sol>', payload={'mode':'deploy','source_env':'<src>','target_env':'<dst>','checkpoint_dir':'.solution-rea/<src_sol>'})` or Mode 2 `payload={'mode':'reverse','source_env':'<src>','output_dir':'...'}` + `inspect_metadata(resource='custom_controls', name='<control_name>', env='<src>', options={'action':'bundle_info'})`) -> Component Libraries -> Custom Pages & Canvas Apps (`manage_admin(resource='solution', action='rea_canvas_app', target='<app_name>', solution_name='<target_sol>', payload={'mode':'deploy','source_env':'<src>','target_env':'<dst>','checkpoint_dir':'.solution-rea/<src_sol>','id_map_path':'.solution-rea/<src_sol>/id-map.json'})` + `inspect_metadata(resource='pages', name='<page_name>', env='<src>', options={'action':'detail'})`)
6. Views -> Charts -> Forms & Dialogs (`formtype=8`) -> Dashboards
7. Security Roles -> Field Security Profiles
8. Custom APIs -> Plugins & Custom Workflow Activities (`manage_admin(resource='solution', action='rea_plugin', target='<assembly_guid>', solution_name='<src_sol>', payload={'source_env':'<src>','output_dir':'.solution-rea/<src_sol>/09-plugins/<assembly_name>/'})` — requires `solution_name`/`source_solution` for `solutioncomponent type=92` scoping; omit `output_dir` for metadata-only, or pass `output_dir` and verify the saved `primaryDllFileName` exists and is non-empty before `ilspycmd` -> `devkit new-project`/`new-item --project` -> `manage_admin(resource='solution', action='rea_scan_guids', payload={'directory':'<workspace_dir>','id_map_path':'.solution-rea/<src_sol>/id-map.json','rewrite':false|true})` -> `dotnet build` -> `devkit server`)
9. Business Rules -> Classic Custom Actions -> Classic Workflows (trigger & `runas` parity) -> BPF via SDK `manage_logic(resource='bpf', action='create_definition', env='<target_env>', solution_name='<target_sol>', name='<bpf_name>', entity_name='<primary_entity>', payload={'uniquename':'...','xaml':'...'})` (check `addedToSolution` and `solutionWarning`) followed by separate `manage_logic(resource='bpf', action='assign_roles', env='<target_env>', id='<bpf_id>', payload={'role_ids':['...']})` (or `role_names`) -> Cloud Flows (Draft)
10. SiteMap -> Model-Driven Apps -> Ribbon / Commands -> Enterprise Config & Optional Seed Data (`manage_admin(resource='solution', action='rea_replay_config', solution_name='<target_sol>', payload={'source_env':'<src>','target_env':'<dst>','checkpoint_dir':'.solution-rea/<src_sol>','id_map_path':'.solution-rea/<src_sol>/id-map.json','tables':[...],'seed_tables':[...],'record_ids':[...]})` — order: `queue -> template -> sla -> slaitem -> routingrule -> routingruleitem -> convertrule -> convertruleitem` + custom seed tables; passing `seed_tables` without `tables` runs **seed-only**; `tables:[]`/`seed_tables:[]`/`record_ids:[]`/`null` are rejected pre-I/O; omitting `record_ids` requires explicit non-bypassable interactive full-table confirmation)
11. `manage_admin(resource='publish', action='publish', env='<target_env>')` -> `manage_admin(resource='solution', action='rea_scan_guids', payload={'directory':'<workspace_dir>','id_map_path':'.solution-rea/<src_sol>/id-map.json','rewrite':false})` -> write `99-diff-and-gap-report.md` (include case-sensitive `SchemaName`/`LogicalName` parity check for every created table, column, choice, relationship, and alternate key)

## `hard_limitations`

Always include these manual post-deploy items in `99-diff-and-gap-report.md`:
1. **OAuth Connections & Secrets:** Cloud Flow activation requires manual Connection authorization on `target_env`; Key Vault `Secret` Environment Variables, Plugin Secure Configurations, and Custom Connector OAuth Client Secrets cannot be read from `source_env`.
2. **Strong-Name Key (`.snk`):** Original publisher private key cannot be recovered; plugins must be re-signed with a new `.snk`.
3. **Canvas App Sharing & Embeds:** Standalone Canvas App share permissions live outside Dataverse Solutions; regenerated `canvasappid` requires updating Teams/SharePoint/Power BI embed links.
4. **Base Managed Dependencies:** First-party (D365 Sales/Field Service) or third-party base Managed Solutions must be pre-installed on `target_env`.
5. **Heavily Obfuscated Plugins / Complex Commercial PCFs:** Require manual developer review if clean editable source is desired.
6. **Out-of-Scope Ecosystems:** Power Pages / Portals, Copilot Studio Agents, AI Builder Models.
