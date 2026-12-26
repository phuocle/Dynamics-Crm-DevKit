# Dataverse Solution REA Guide (`docs://solution_rea_guide`)

## `preflight_gate` — Mandatory Pre-Flight Fast-Fail Gate (0 writes)

Before extracting any component or performing any write, verify ALL conditions below and **fast-fail immediately** if any check fails:
1. Call `connection_list()` (or `get_context(action='connections')`):
   - Both `source_env` and `target_env` MUST resolve to configured `.env` connection aliases or IDs (never raw connection strings).
   - `source_env` and `target_env` MUST NOT resolve to the same Dataverse org URL.
   - `target_env` MUST NOT have `DryRun = true` (mutations blocked).
2. Query `solution` on `source_env` (`uniquename = solution_name`, columns: `solutionid`, `uniquename`, `friendlyname`, `ismanaged`, `version`, `publisherid`):
   - **Fast-fail** if not found.
   - **Fast-fail** if `uniquename` is a system solution (`Default`, `Active`, `Basic`, `System`).
   - **Fast-fail** if `ismanaged != true`: tell the user `solution_name` is already **Unmanaged**, so REA is unnecessary and they should use standard `ExportSolution` / `pac solution export`.
3. Query `solution` on `target_env` (`uniquename = target_solution_name`):
   - **Fast-fail** if a **Managed** solution with `target_solution_name` is already installed on `target_env`.
   - If an **Unmanaged** solution already exists on `target_env` and `.solution-rea/<solution_name>/progress.json` does **not** exist, **fast-fail** or ask explicit confirmation before reusing it.

## `checkpoint_layout` — Checkpoint Directory, progress.json & id-map.json

Persist all extracted blueprints and replay state on disk under `.solution-rea/<solution_unique_name>/` so long runs never lose context:
- `manifest.json`: `source_env`, `target_env`, `solution_name`, `target_solution_name`, `publisherPrefix`, `decompile_pcf`, `include_seed_data`, timestamp.
- `progress.json`: per-phase and per-component status (`pending` | `done` | `failed` | `manual`). Always read `progress.json` on startup and skip items marked `done`; update after every batch.
- `id-map.json`: canonical `{ "<oldGuid>": { "newGuid": "<newGuid>", "componentType": "...", "logicalName": "..." } }` for IDs that Dataverse forces to regenerate (`canvasappid`, `plugintypeid`, `sdkmessageprocessingstepid`, colliding IDs).
- `01-inventory.json`: component inventory from `get_solution_components(include_layer_delta=true)` isolating only the target solution's `msdyn_componentlayer`.
- `02-schema.json`, `03-ui.json`, `04-logic.json`, `05-security-config.json`
- `06-webresources/`, `07-canvasapps/`, `08-pcf/`, `09-plugins/`
- `99-diff-and-gap-report.md`: final source vs target diff and manual post-deploy checklist.

## `replay_order` — Mandatory Topological Replay Order & Component Rules

Replay components onto `target_env` strictly in this order, preserving original GUIDs on `Create` whenever Dataverse permits (`GuidPreservationHelper`):
1. Publisher → Unmanaged Solution (`target_solution_name`).
2. Global Choices.
3. Tables → Non-Lookup Columns → Relationships / Lookups → Calculated / Rollup Columns → Alternate Keys.
4. Environment Variables → Connection References → Custom Connectors (Mini Unmanaged ZIP + **auto-delete temp solution**).
5. Web Resources → PCF Controls (Mode 1 Repackage via Mini Unmanaged ZIP + **auto-delete temp solution**; optionally Mode 2 TS skeleton when `decompile_pcf=true`) → Component Libraries (`1`, Mini ZIP) → Custom Pages (`2`, preserve `canvasapp.name`, Mini ZIP) → Canvas Apps (`0`, Mini ZIP).
6. Views → Charts → Forms & Dialogs (`formtype=8`) → Dashboards (rewrite mapped GUIDs via `id-map.json`).
7. Security Roles → Field Security Profiles.
8. Custom APIs → Plugins & Custom Workflow Activities (extract `.dll` or `.nupkg`, filter steps by `solutioncomponent` `type=92`, decompile via `ilspycmd -p`, scaffold with `devkit new-project --type Server|Package` & `devkit new-item --type Plugin|Workflow`, run `SmartGuidScanner`, sign with new `.snk`, `dotnet build`, `devkit server`).
9. Business Rules → Classic Custom Actions → Classic Workflows (raw `xaml` + all trigger flags) → BPF (`category=4` via SDK `manage_logic(resource='bpf', action='create_definition')` + `assign_roles`) → Cloud Flows (`clientdata` JSON in Draft).
10. SiteMap → Model-Driven Apps → Ribbon / Commands → Enterprise Config (`queue` → `template` → `sla` → `slaitem` → `routingrule` → `routingruleitem` → `convertrule` → `convertruleitem`) → Optional Seed Data (`include_seed_data`, preserving record GUIDs).
11. `PublishAll` → run `SmartGuidScanner` verification → write `99-diff-and-gap-report.md`.

## `hard_limitations` — Known Hard Limitations & Post-Deploy Manual Checklist

Always include these non-automatable items in `99-diff-and-gap-report.md`:
1. **OAuth Connections & Secrets:** Cloud Flow activation requires manual Connection authorization on `target_env`; Key Vault `Secret` Environment Variables and Custom Connector OAuth Client Secrets cannot be read from `source_env`.
2. **Strong-Name Key (`.snk`):** Original publisher private key cannot be recovered; re-sign plugins with a new `.snk` and update any `PublicKeyToken` references.
3. **Canvas App Sharing & External Embeds:** Re-share standalone Canvas Apps with Users/Groups and update Teams/SharePoint/Power BI embeds or Model-Driven Embedded Canvas App `<AppId>` for the new `canvasappid`.
4. **Base Managed Dependencies:** First-party (D365 Sales, Field Service, Omnichannel) or third-party base Managed Solutions must be pre-installed on `target_env`.
5. **Heavily Obfuscated Plugins / Complex Commercial PCFs:** Require manual review if clean editable source code is desired (keep Mode 1 Repackage for heavily obfuscated PCFs).
6. **Out-of-Scope Ecosystems:** Power Pages / Portals, Copilot Studio Agents, AI Builder Models.
