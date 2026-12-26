# Dataverse Solution REA (Managed → Unmanaged) — AI Step-by-Step Implementation Playbook

> **Audience:** AI Coding Agents (Antigravity, Claude Code, Codex, Cursor) executing upgrades to `DynamicsCrm.DevKit` (`branch: v5.5`) and running the `dataverse-solution-rea` workflow.
> **Companion Vietnamese Report:** `v5/.Docs/MCP-Solution-REA-Analysis.html`
> **Goal:** Push automated Managed Solution (`env_source`) → Unmanaged Solution (`env_target`) conversion to **~97–99%** with **zero context loss**, strict backward compatibility, and full unit test coverage.

---

## 0. Context-Preservation & Execution Rules (READ FIRST)

When executing any phase below in a fresh or resumed session:
1. **Work strictly one Phase at a time.** Do NOT combine unrelated phases in a single massive edit.
2. **Preserve 100% Windows + Linux cross-platform compatibility:**
   - Use `Path.Combine` / `Path.DirectorySeparatorChar` (never hardcode `\` in paths).
   - `v5/DynamicsCrm.DevKit.Shared` compiles for `net462`/`net472`/`net48` as well as `net10.0` — do NOT use C# 12 collection expressions or `.NET Core`-only APIs in `Shared/`.
3. **Preserve existing MCP safety invariants:**
   - Never weaken existing validation, optimistic concurrency (`RowVersion` / `expected_version`), backup/undo guards, or `McpPayload.ValidateAllowedKeys`.
4. **Update checkboxes (`[ ]` → `[x]`) in this file** at the end of each completed phase so any future agent can resume immediately without re-scanning the entire repo.
5. **Verification Gate for every Phase:**
   - Add targeted unit tests in `v5/DynamicsCrm.DevKit.Cli.UnitTests/`.
   - Run `dotnet test v5/DynamicsCrm.DevKit.Cli.UnitTests/DynamicsCrm.DevKit.Cli.UnitTests.csproj --no-restore --filter "<PhaseTestFilter>"` (0 warnings, 0 failures).
   - Update relevant MCP instruction docs (`docs://...`) whenever new actions or payload keys are added.
6. **Legal & IP Boundary:**
   - The REA workflow is strictly intended for **owned/authorized solutions** (disaster recovery, lost DEV environment, legacy modernization, internal solution splitting). Never include bypasses for DRM, license checks, or unauthorized ISV piracy.

---

## 1. Current Baseline (`v5.5`) & Target Architecture

### Already Supported in `v5.5` (~90–95% baseline)
- **Schema:** Publisher, Solution, Global Choices, Tables, Columns (including Calculated & Rollup JSON authoring), Alternate Keys, Relationships (`manage_admin`, `manage_schema`).
- **UI & Apps:** Main/QC/QV/Card Forms, Dialogs (`formtype = 8` incl. manifest-driven PCF), Views, Charts, Dashboards, SiteMap, Model-Driven Apps, Ribbon/Commands (`manage_ui`, `manage_app`, `manage_commanding`).
- **Assets & Security:** Web Resources, Environment Variables, Connection References, Security Roles, Field Security Profiles, Reports (RDL), Document Templates (`manage_assets`, `manage_admin`, `manage_report`).
- **Server Logic & Automation:** Custom APIs, Low-code Functions, Duplicate Detection Rules, Business Rules (JSON ↔ XAML), Classic Custom Actions, Classic Workflows (raw `xaml` create/update), Cloud Flows (raw `clientdata` / `definition_json` create/update) (`manage_logic`).
- **CLI Scaffolding:** `devkit new-project`, `devkit new-item`, `devkit deploy` for Plugins, Custom Workflow Activities, Custom APIs, Web Resources, Proxy Types.

### Key Target Architecture Principle
1. **Use high-level DevKit MCP CRUD / SDK tools** for standard metadata, UI, and automation components (including **BPF `category = 4`** via SDK `workflow` Create/Update + Activate), **preserving original GUIDs** on `Create` whenever Dataverse permits.
2. **Use a unified Mini Unmanaged Solution ZIP Engine (`ImportSolutionRequest`)** ONLY for platform-provisioned binary/package components where direct `IOrganizationService.Create` is insufficient:
   - Canvas Apps (`0`), Component Libraries (`1`), Custom Pages (`2`)
   - PCF Controls (`customcontrol`)
   - Custom Connectors (`connector`)
   - **Mandatory Auto-Cleanup Rule:** Whenever a temporary unmanaged mini solution container (e.g. `devkit_rea_tmp_<id>`) is imported, immediately attach the imported component(s) to the target Unmanaged Solution (`AddSolutionComponentRequest`) and **auto-delete the temporary unmanaged solution container** (`Delete("solution", tempSolutionId)`) so `env_target` has zero leftover temporary solutions (deleting an unmanaged solution only removes the container, never the components).
3. **Use Local Checkpointed Blueprints (`.solution-rea/<solution_name>/`)** with `id-map.json` and `progress.json` so AI agents never overflow context or lose state across turns.

---

## 2. Phase-by-Phase Implementation Plan

### Phase 1 — Classic Workflow Trigger Parity (`ClassicWorkflowOperations`)
- [x] **Status:** Completed (`feat/solution-rea`)
- **Target Files:**
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/Workflow/ClassicWorkflowOperations.cs`
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/GetWorkflowsTool.cs`
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/Models/WorkflowEntry.cs`
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Resources/Instructions/server_logic_guide.md`
  - `v5/DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/GetWorkflows/GetWorkflowsToolTests_ClassicWorkflow.cs`
- **Requirements:**
  1. Extend `ClassicWorkflowOperations.AuthoringKeys` (keep all existing keys backward-compatible) with optional trigger & execution flags:
     - `triggeroncreate` (`bool`)
     - `triggerondelete` (`bool`)
     - `triggeronupdateattributelist` (`string` / comma-separated logical names)
     - `subprocess` (`bool`)
     - `runas` (`int` or string: `0` / `'owner'` = Owner, `1` / `'calling_user'` = CallingUser)
     - `asyncautodelete` (`bool`)
     - `syncworkflowlogonfailure` (`bool`)
  2. Include all of the above columns in `WorkflowReadColumns` and in `GetWorkflowsTool` detail output so `get_workflows` → `manage_logic(workflow: create)` round-trips losslessly.
  3. Validate types cleanly (e.g., `runas` in `{0, 1}`, attribute list trimmed/normalized).
- **Acceptance Criteria:**
  - Creating/updating a Classic Workflow with `xaml` + trigger flags persists all trigger columns and reads them back accurately.
  - Existing Classic Workflow tests remain 100% green.

---

### Phase 2 — Solution Layer Delta (`msdyn_componentlayer`) & GUID Preservation Helper
- [x] **Status:** Completed (`feat/solution-rea`)
- **Target Files:**
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/GetSolutionComponentsTool.cs`
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/Models/SolutionComponentEntry.cs`
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/Helper/SolutionLayerDeltaHelper.cs`
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/Helper/GuidPreservationHelper.cs`
  - `v5/DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/Helper/SolutionReaPhase2Tests.cs`
- **Requirements:**
  1. **Solution Layer Delta:** Add an optional inspection mode/helper querying `msdyn_componentlayer` (filtered by `msdyn_solutionname` and `msdyn_componentid`) so REA extracts **only** the customizations belonging to the target Managed Solution (avoiding pollution from other solutions installed on `env_source`).
  2. **Preserve Original GUIDs:** For components that support explicit `Id` on `Create` (`systemform`, `savedquery`, `role`, `workflow`, `webresource`, custom config records), support passing optional `preserve_id` / explicit GUID when the target ID does not already exist in `env_target`.
  3. Define the canonical `id-map.json` schema (`{ "oldGuid": { "newGuid": "...", "componentType": "...", "logicalName": "..." } }`) for IDs that Dataverse forces to regenerate (`canvasappid`, `plugintypeid`, `sdkmessageprocessingstepid`, etc.).
- **Acceptance Criteria:**
  - Unit tests verify layer filtering isolates target solution layer from stacked layers.
  - Unit tests verify GUID preservation when ID is unused and safe fallback/mapping when ID collides.

---

### Phase 3 — Mini Unmanaged Solution ZIP Engine (Core Reusable Infrastructure)
- [x] **Status:** Completed (`feat/solution-rea`)
- **Target Files:**
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionXmlTemplates.cs`
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/MiniSolutionZipBuilder.cs`
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/MiniSolutionImporter.cs`
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/Helper/DataverseMutationExecutor.cs` (`ExecuteApprovedMiniSolutionImport`)
  - `v5/DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/SolutionPackaging/MiniSolutionZipBuilderTests.cs`
- **Requirements:**
  1. Build a deterministic, pure-C# (`System.IO.Compression.ZipArchive`, cross-platform) builder that generates a valid Dataverse **Unmanaged Solution `.zip`** (`<Managed>0</Managed>`) containing:
     - `[Content_Types].xml`
     - `solution.xml` (bound to target `Publisher` prefix/optionvalueprefix & temporary or target `Solution` unique name + version)
     - `customizations.xml` (minimal valid `<ImportExportXml>` containing only the requested component section(s))
     - Component payload files (`CanvasApps/*`, `Controls/*`, `Connectors/*`).
  2. Provide `MiniSolutionImporter.ImportAsync(...)` wrapping `ImportSolutionRequest` (with `OverwriteUnmanagedCustomizations = true`, `PublishWorkflows = false` by default, `HoldingSolution = false`) + structured import job result/error extraction from `importjob`.
  3. **Mandatory Auto-Cleanup of Temporary Mini Solution:** When `MiniSolutionImporter` uses a temporary unmanaged solution container (e.g. `devkit_rea_tmp_<shortGuid>`), after `ImportSolutionRequest` succeeds it MUST:
     - Add the imported component(s) to the real target Unmanaged Solution via `SolutionComponentCreateHelper.AddExistingComponent` (if not already present), and
     - **Automatically delete the temporary unmanaged `solution` record** (`service.Delete("solution", tempSolutionId)`) so no orphan temporary solutions remain on `env_target` (in Dataverse, deleting an unmanaged solution only removes the container and preserves all components). Also verify deletion on readback and surface a warning if cleanup fails.
  4. Enforce strict XML escaping and path-traversal guards (no `..`, normalized `/` ZIP entry paths).
- **Acceptance Criteria:**
  - Generated ZIP passes structural validation (`[Content_Types].xml`, `solution.xml` `<Managed>0</Managed>`, valid XML, forward-slash ZIP entries on both Linux and Windows).
  - Unit tests verify ZIP layout for all 3 component families (CanvasApp/CustomPage, PCF, CustomConnector) AND verify temporary unmanaged solution auto-deletion after import.

---

### Phase 4 — CanvasApp Engine (Custom Page `2`, Canvas App `0`, Component Library `1`)
- [ ] **Status:** Not started
- **Target Files:**
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/GetPagesTool.cs`
  - New folder: `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/CanvasApp/`
    - `CanvasAppExtractor.cs` (downloads `canvasapp.document` via `InitializeFileBlocksDownload` / `DownloadBlock`)
    - `MsappInspector.cs` (reads `.msapp` ZIP: `Properties.json`, `Header.json`, `References/DataSources.json`, `Controls/*.json` / screen list)
    - `MsappRewriter.cs` (rewrites `databasereferences`, `connectionreferences`, `environmentId`, `workflowId`, `viewId` while **preserving `canvasapp.name`**)
    - `CanvasAppDeployer.cs` (packages `.msapp` + `*.meta.xml` via `MiniSolutionZipBuilder` → `ImportSolutionRequest`)
  - Wire into MCP tool router (e.g., `manage_ui` or `manage_app` resource `page`/`canvas_app`).
- **Requirements:**
  1. Support all 3 `canvasapptype` values (`0 = canvas_app`, `1 = component_library`, `2 = custom_page`) with one shared engine.
  2. Never use raw `IOrganizationService.Create("canvasapp")` for deployment — always deploy via `MiniSolutionZipBuilder` (`ImportSolutionRequest`).
  3. Preserve `canvasapp.name` (including 5-char suffix) so SiteMap `<SubArea Page="...">` and JS `Xrm.Navigation.navigateTo({ pageType: "custom", name: "..." })` do not break.
  4. Return a clear post-deploy checklist for Canvas Apps (`canvasapptype = 0`):
     - Non-Dataverse connectors requiring OAuth authorization.
     - SharePoint/SQL data sources that need URL/List remapping.
     - New `canvasappid` notice for external embeds (Teams/SharePoint/Power BI) and Embedded Canvas Apps on Main Forms.
     - Reminder to re-share standalone Canvas Apps with Users/Groups.
- **Acceptance Criteria:**
  - Unit tests cover `.msapp` ZIP inspection, `DataSources.json` & `databasereferences` rewriting, `canvasapp.name` preservation, and Mini Solution ZIP generation.

---

### Phase 5 — PCF Engine (`customcontrol` + `bundle.js`)
- [ ] **Status:** Not started
- **Target Files:**
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/GetCustomControlsTool.cs`
  - New folder: `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/Pcf/`
    - `PcfExtractor.cs` (extracts `customcontrol.manifest` + all related webresources `/cc_<prefix>.<Namespace>.<Name>/*`: `bundle.js`, `.css`, `.resx`, icons)
    - `PcfRepackager.cs` (**Mode 1 — Repackage Unmanaged:** rebuilds `ControlManifest.xml` + `bundle.js` + assets → deploys via `MiniSolutionZipBuilder`)
    - `PcfReverseHelper.cs` (**Mode 2 — Optional `--decompile-pcf`:** detects `.js.map`, invokes webpack unbundler e.g. `webcrack`/`wakaru` if available, emits AI-ready workspace with `ControlManifest.Input.xml` + `.css` + `.resx` + unbundled business logic separated from `node_modules`)
- **Requirements:**
  1. **Mode 1 (Default, ~95–100% fidelity):** Repackages original `bundle.js` + `manifest` + resources as an Unmanaged PCF control on `env_target`.
  2. **Mode 2 (Optional REA to TS/React):** Prepares a clean DevKit/PAC PCF TypeScript project skeleton with the exact manifest contract so the AI agent can reconstruct `init`, `updateView`, `getOutputs`, `destroy` + React components cleanly, then run `npm run build`.
  3. Flag heavily obfuscated bundles (`javascript-obfuscator` heuristics) and recommend staying on Mode 1 unless manual review is planned.
- **Acceptance Criteria:**
  - Unit tests cover manifest parsing, webresource discovery under `/cc_*`, Mode 1 ZIP packaging, and `.js.map` / obfuscation detection.

---

### Phase 6 — BPF (`category = 4`) SDK Authoring, Cloning & Security Role Assignment
- [ ] **Status:** Not started
- **Target Files:**
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/Workflow/BpfGraphOperations.cs`
  - New helper: `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/Workflow/BpfAuthoringOperations.cs`
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/ManageLogicTool.cs`
- **Requirements:**
  1. Keep `undo` after BPF `delete` **blocked** (backing table & runtime instances are permanently deleted by Dataverse).
  2. Implement **SDK-native BPF Create / Update / Clone** directly via `IOrganizationService` (no Mini Solution ZIP needed):
     - Create `workflow` record (`category = 4`, `type = 1`, `businessprocesstype = 0`, `primaryentity`, `uniquename`, `name`, `description`, `xaml`, `clientdata`, optional preserved `workflowid`).
     - Add to target Unmanaged Solution via `SolutionComponentCreateHelper.AddExistingComponent(componentType: 29, workflowId, solutionName)`.
     - Validate graph via existing `BpfGraphOperations` before writing, and support `activate` (`SetStateRequest`) so Dataverse automatically provisions the `<prefix>_<bpfname>` backing entity and `processstage` rows.
  3. Add BPF Security Role assignment action to grant/revoke the 6 backing-entity privileges (`prvCreate`, `prvRead`, `prvWrite`, `prvDelete`, `prvAppend`, `prvAppendTo`) on the BPF's backing table.
- **Acceptance Criteria:**
  - Unit tests verify SDK `workflow` (`category = 4`) create/update payload construction, solution component linking, role privilege mapping, and that `undo` after `delete` remains safely blocked.

---

### Phase 7 — Plugin Assembly (`.dll`) & Plugin Package (`.nupkg`) Pipeline + Smart GUID Scanner
- [ ] **Status:** Not started
- **Target Files:**
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/GetPluginsTool.cs`
  - New helper: `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/Plugin/PluginReversePipeline.cs`
  - New helper: `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/Helper/SmartGuidScanner.cs`
- **Requirements:**
  1. Support **both** legacy `pluginassembly` (`sourcetype = 0`, Base64 `.dll`) and modern **`pluginpackage`** (`sourcetype = 2`, Base64 `.nupkg` containing `.nuspec` + clean primary `.dll`).
  2. Extract full registration graph: `plugintype.typename`, `isworkflowactivity`, `sdkmessageprocessingstep` (message, primary/secondary entity, stage, mode, filtering attributes, rank, unsecure/secure config, impersonation, state), and `sdkmessageprocessingstepimage` (Pre/Post images, alias, attributes).
  3. Decompile via `ilspycmd -p -o <dir> <dll>`, match each `typename` to its steps/images, and generate DevKit CLI scaffold commands (`devkit new-project` + `devkit new-item`) with exact `[CrmPluginRegistration(...)]` attributes.
  4. **Smart GUID Scanner:** Scan all decompiled `.cs` files and extracted `.js` webresources against `id-map.json` (forced-new GUIDs), reporting or auto-replacing stale `env_source` GUIDs before `dotnet build` / upload.
  5. Note `.snk` re-signing requirement (new `PublicKeyToken` → update any XAML/Custom Workflow Activity assembly references accordingly).
- **Acceptance Criteria:**
  - Unit tests cover `.nupkg` extraction (`.nuspec` dependency parsing), `typename` ↔ step/image matching, `[CrmPluginRegistration]` attribute generation, and `SmartGuidScanner` detection/replacement.

---

### Phase 8 — Enterprise Config Components & Optional Seed Data
- [ ] **Status:** Not started
- **Target Files:**
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/` (Custom Connector support)
  - Documented recipes / helpers for standard config tables
- **Requirements:**
  1. **Custom Connector (`connector`, componenttype 372):** Extract `openapidefinition`, `connectionparameters`, `iconblob`, `policytemplateinstances`, `scriptoperations` → deploy Unmanaged via `MiniSolutionZipBuilder` (flag OAuth Client Secret as manual post-step).
  2. **Standard Enterprise Config Entities:** Support extract + replay (preserving GUIDs where possible + activating after create) for:
     - `sla` + `slaitem`
     - `routingrule` + `routingruleitem`
     - `convertrule` + `convertruleitem` (Automatic Record Creation Rules)
     - `queue`
     - `template` (Email Templates)
  3. **Optional Configuration / Seed Data:** Allow specifying custom config table logical names to export/import records **preserving exact record GUIDs** so Plugin/JS/Flow lookups succeed immediately.
- **Acceptance Criteria:**
  - Unit tests cover Custom Connector ZIP packaging and GUID-preserving config record replay ordering.

---

### Phase 9 — Built-in MCP Prompt (`solution_rea`) + Embedded Guide (`docs://solution_rea_guide`)
- [ ] **Status:** Not started
- **Architecture Decision:** **Do NOT use an external client-specific Skill.** Ship this workflow natively inside `DynamicsCrm.DevKit.Cli` as a built-in `[McpServerPrompt]` + embedded `docs://` instruction resource so it works out-of-the-box on every MCP client (Claude Code, Claude Desktop, VS Code Copilot, Cursor, Windsurf, Antigravity, Codex) with zero extra setup.
- **Target Files:**
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Prompts/DevKitPrompts.cs` — add `[McpServerPrompt(Name = "solution_rea", Title = "Convert Managed Solution to Unmanaged Solution (REA)")]`
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Resources/` — add embedded resource `docs://solution_rea_guide` (registered in `ReadInstructionTool` / MCP resources so clients without MCP Prompt UI can also invoke it via `read_instruction`)
  - `v5/DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/` — add unit tests verifying prompt registration, typed parameters, and `docs://solution_rea_guide` retrieval.
- **Prompt Signature (Typed Parameters — matching `DevKitPrompts.cs` conventions):**
  - `source_env` (`string`, required): Source `.env` connection alias or ID (e.g. `'PROD'`, `'UAT'`) from `connection_list()` / `get_context(action='connections')` — **never** pass raw connection strings.
  - `target_env` (`string`, required): Target `.env` connection alias or ID (e.g. `'DEV2'`, `'SANDBOX'`) where the new Unmanaged Solution will be created.
  - `solution_name` (`string`, required): Unique name of the source Managed Solution on `source_env`.
  - `target_solution_name` (`string`, optional): Unique name of the target Unmanaged Solution on `target_env` (defaults to `solution_name`).
  - `decompile_pcf` (`bool`, default `false`): `false` = Mode 1 Repackage Unmanaged (`bundle.js`), `true` = also run Mode 2 TS/React reverse scaffold.
  - `include_seed_data` (`string`, optional): Comma-separated custom config table logical names to copy with preserved record GUIDs.
- **Mandatory Pre-Flight Fast-Fail Gate (Step 0 — Execute BEFORE any extract or write):**
  1. Call `connection_list()` (or `get_context(action='connections')`) and verify:
     - Both `source_env` and `target_env` resolve to configured `.env` aliases/IDs.
     - `source_env` and `target_env` do **not** resolve to the same Dataverse org URL (**fast-fail** to prevent mutating the source org).
     - `target_env` does **not** have `DryRun = true` (mutations blocked) (**fast-fail** immediately).
  2. Query `solution` on `source_env` (`uniquename = solution_name`, columns: `solutionid`, `uniquename`, `friendlyname`, `ismanaged`, `version`, `publisherid`):
     - **Fast-fail** if not found.
     - **Fast-fail** if `uniquename` is a built-in system solution (`Default`, `Active`, `Basic`, `System`).
     - **Fast-fail** if `ismanaged != true` — explain clearly that `solution_name` is already **Unmanaged**, so REA is unnecessary and the user should use standard `ExportSolution` / `pac solution export` directly.
  3. Query `solution` on `target_env` (`uniquename = target_solution_name`):
     - **Fast-fail** if a **Managed** solution with `target_solution_name` is already installed on `target_env`.
     - If an **Unmanaged** solution already exists on `target_env` and `.solution-rea/<solution_name>/progress.json` does **not** exist, **fast-fail** (or ask confirmation before reusing it).
- **Prompt Behavior (Token-Efficient Orchestrator):**
  - Keep the prompt body concise (~25–35 lines): pass the typed parameters, instruct the agent to run the **Pre-Flight Fast-Fail Gate** first, call `read_instruction("docs://solution_rea_guide")`, check `.solution-rea/<solution_name>/progress.json` to resume if present, and execute Phases 1–5 strictly in order.
  - Note: Shell/filesystem steps (`ilspycmd`, `devkit new-project`/`deploy`, writing `.solution-rea/` checkpoints) execute via the host Coding Agent's local tools alongside DevKit MCP tools.
- **Checkpoint Directory Layout (Specified in `docs://solution_rea_guide`, Prevents Context Loss):**
  ```text
  .solution-rea/<solution_unique_name>/
  ├── manifest.json             # Source env, target env, publisher prefix, timestamp, options
  ├── progress.json             # Per-phase & per-component status (pending|done|failed|manual)
  ├── id-map.json               # oldGuid -> { newGuid, componentType, name }
  ├── 01-inventory.json         # Full component inventory + msdyn_componentlayer delta
  ├── 02-schema.json            # Publisher, Solution, Choices, Tables, Columns, Keys, Relationships
  ├── 03-ui.json                # Views, Charts, Forms, Dialogs, Dashboards, SiteMap, Apps, Ribbon
  ├── 04-logic.json             # Business Rules, Classic WF XAML, Cloud Flow clientdata, Custom APIs, BPF
  ├── 05-security-config.json   # Roles, Field Security, EnvVars, ConnRefs, SLA, Routing, Seed Data
  ├── 06-webresources/          # Raw JS/HTML/CSS/RESX/images
  ├── 07-canvasapps/            # Downloaded .msapp + unpacked metadata
  ├── 08-pcf/                   # Manifest + bundle.js + assets (+ optional TS reverse folder)
  ├── 09-plugins/               # Extracted .dll/.nupkg + ilspycmd output + DevKit CLI project
  └── 99-diff-and-gap-report.md # Final source vs target verification + manual checklist
  ```
- **Mandatory Topological Replay Order on `env_target`:**
  1. Publisher → Unmanaged Solution
  2. Global Choices
  3. Tables → Non-Lookup Columns → Relationships / Lookups → Calculated / Rollup Columns → Alternate Keys
  4. Environment Variables → Connection References → Custom Connectors (Mini ZIP)
  5. Web Resources → PCF Controls (Mini ZIP) → Component Libraries (Mini ZIP) → Custom Pages & Canvas Apps (Mini ZIP)
  6. Views → Charts → Forms & Dialogs (`formtype=8`) → Dashboards
  7. Security Roles → Field Security Profiles
  8. Custom APIs → Plugins & Custom Workflow Activities (`devkit deploy`)
  9. Business Rules → Classic Custom Actions → Classic Workflows → BPF (SDK + Roles) → Cloud Flows (Draft)
  10. SiteMap → Model-Driven Apps → Ribbon / Commands → Enterprise Config (SLA/Routing/Queues/EmailTemplates) → Optional Seed Data
  11. `PublishAll` → Run `SmartGuidScanner` check → Generate `99-diff-and-gap-report.md`.
- **Resumability Rule:**
  - Before starting any step, the agent reads `progress.json` and `id-map.json` and skips all items marked `done`.
  - After every batch (e.g., every 10 components or each sub-phase), update `progress.json` and `id-map.json` on disk immediately.
- **Acceptance Criteria:**
  - `McpServerHost` auto-discovers `solution_rea` via `.WithPromptsFromAssembly()`.
  - `read_instruction("docs://solution_rea_guide")` returns the complete guide cleanly.
  - Unit tests verify prompt metadata, parameter defaults, and resource availability.

---

## 3. Known Hard Limitations (Always Include in `99-diff-and-gap-report.md`)

These items **cannot** be 100% automated across environments and must always be surfaced clearly to the user:
1. **OAuth Connections & Secrets:** Cloud Flow activation requires manual Connection authorization on `env_target`; Key Vault `Secret` Environment Variables and Custom Connector OAuth Client Secrets cannot be read from `env_source`.
2. **Strong-Name Key (`.snk`):** Original publisher private key cannot be recovered; plugins must be re-signed with a new `.snk` (updating any `PublicKeyToken` references).
3. **Canvas App Sharing & External Embeds:** Standalone Canvas App share permissions live outside Dataverse Solutions; regenerated `canvasappid` requires updating Teams/SharePoint/Power BI embed links.
4. **Base Managed Dependencies:** First-party (D365 Sales/Field Service/Omnichannel) or third-party base Managed Solutions must be pre-installed on `env_target`.
5. **Heavily Obfuscated Plugins / Commercial Complex PCFs:** Require manual developer review if clean editable source code is desired.
6. **Out-of-Scope Ecosystems:** Power Pages / Portals, Copilot Studio Agents, AI Builder Models.
