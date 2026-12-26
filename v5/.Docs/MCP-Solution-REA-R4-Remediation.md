# Solution REA — Round 4 Security & Architecture Remediation Report

- **Branch:** `feat/solution-rea`
- **Audit Baseline:** `ba0832a` (`v5/.Docs/MCP-Solution-REA-Audit-R4.md`, auditing `e999e0c`)
- **Audit Artifacts Preserved Untouched:** `v5/.Docs/MCP-Solution-REA-Audit-R4.md`, `v5/.Docs/MCP-Solution-REA-Audit-R3.html`
- **Remediation Commits (pre-docs):** `2371801`, `e4b6566`, `b0885ce`, `4f97581`, `5dcefb6`, `980c1b7`, `9dd9c0b`
- **Live Dataverse Status:** `PENDING LIVE SANDBOX` (no mutations executed against any real Dataverse environment; all verification below is mock/unit/E2E via public MCP facades).

---

## Executive Summary Table (10 / 10 Findings)

| Finding | Severity | Summary | Mock/Unit Status | Live Sandbox |
| :--- | :--- | :--- | :--- | :--- |
| **R4-01** | P0 (Critical) | Table-scoped `IdMapStore` v2 persistence (no cross-table data loss, legacy v1 compatibility, strict schema validation, ambiguity refusal) | **VERIFIED FIXED (mock)** | `PENDING LIVE SANDBOX` |
| **R4-02** | P0 (Critical) | Reject `record_ids: null` / `[]` / invalid; mandatory non-bypassable explicit interactive confirmation for full-table replay | **VERIFIED FIXED (mock)** | `PENDING LIVE SANDBOX` |
| **R4-03** | P0 (Critical) | Unified mandatory preflight manifest binding (`checkpoint_dir` required on all 4 mutating routes; `targetExistedAtPreflight` + `allowReuseUnmanaged` enforced) | **VERIFIED FIXED (mock)** | `PENDING LIVE SANDBOX` |
| **R4-04** | P0 (Critical) | Checkpoint consistency & recovery (`id-map.json` persisted before `progress.json`; never mark `done` on IdMap/partial failure; `recovery_required` blocks blind retry on platform-generated GUIDs) | **VERIFIED FIXED (mock)** | `PENDING LIVE SANDBOX` |
| **R4-05** | P1 (High) | Cross-batch parent provenance (`ManagedParentTables`: `sla`, `routingrule`, `convertrule` require verified table-scoped `IdMapStore` provenance across batches/restarts; external lookups preserved) | **VERIFIED FIXED (mock)** | `PENDING LIVE SANDBOX` |
| **R4-06** | P1 (High) | Fail-closed top-down physical workspace boundary (`TryResolvePhysicalPath` resolves all ancestor/nested symlinks, detects broken links & loops, removes silent catch fallbacks, re-validates pre-write) | **VERIFIED FIXED (mock)** | `PENDING LIVE SANDBOX` |
| **R4-07** | P1 (High) | Strict JSON scope validation for `tables` & `seed_tables` (`TryReadStrictTableArray` rejects `null`, `[]`, numbers/booleans/objects/null elements, whitespace, invalid logical names) | **VERIFIED FIXED (mock)** | `PENDING LIVE SANDBOX` |
| **R4-08** | P1 (High) | Production metadata policy & strict `ObjectDoesNotExist` (`ResolveTableMetadataPolicy` fails closed on null metadata, empty attributes, `NotSupportedException`, faults; `IsNotFoundFault` strictly checks `-2147220969` only) | **VERIFIED FIXED (mock)** | `PENDING LIVE SANDBOX` |
| **R4-09** | P2 (Medium) | Parse & validate input `id_map_path` via `IdMapStore.LoadFromFileStrict` before `ResolveAsync`, `Extract`, `SaveToDirectory`, or directory scan | **VERIFIED FIXED (mock)** | `PENDING LIVE SANDBOX` |
| **R4-10** | P2 (Medium) | Shared `SdkMutationCounters` fixture, real `EnvironmentHost` in E2E `StubConnectionInfo`, exact error reasons, callback counts, and individual SDK operation counts | **VERIFIED FIXED (mock)** | `PENDING LIVE SANDBOX` |

---

## Detailed Remediation Evidence (`R4-01` → `R4-10`)

### R4-01 — Table-Scoped `IdMapStore` Persistence Data Loss (P0)
- **Original Finding:** `IdMapStore.ToJson` serialized `_entries` keyed only by `oldGuid`, silently dropping earlier table entries when two tables shared the same source GUID (`before queue = True, before sla = True -> after queue = False, after sla = True`).
- **Root Cause:** Single-key dictionary serialization overwrote colliding `(componentType, oldGuid)` tuples during `SaveToFile` / `LoadFromFile`.
- **Implementation Changes (`2371801`):**
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/Helper/GuidPreservationHelper.cs` (`IdMapStore`, lines 30-370): Upgraded persistence to versioned schema v2 (`schemaVersion: 2`, `entries: [{ oldGuid, newGuid, componentType, logicalName }]`), preserving all table-scoped mappings.
  - Added `_entriesByOldGuid`, `IsAmbiguous`, `TryGetUnambiguousEntry`, `AllEntries`, `ParseJson`, and `LoadFromFileStrict`.
  - Refused ambiguous untyped resolution in `TryResolve`, `Entries`, and `RewriteGuidsInText` when one `oldGuid` maps to multiple distinct `newGuid` values across tables.
  - Preserved backward-compatible loading of legacy v1 `{ "<oldGuid>": { ... } }` files while rejecting corrupt JSON, empty files, unsupported `schemaVersion`, malformed GUIDs, and conflicting duplicates.
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/Helper/SmartGuidScanner.cs` (line 277): Updated `FindHitsInText` to call `idMap.TryGetUnambiguousEntry`.
- **Public MCP Call Graph:** `ManageAdminTool.InvokeAsync(resource="solution", action="rea_replay_config" | "rea_canvas_app" | "rea_scan_guids")` → `SolutionReaOperations` → `IdMapStore.LoadFromFileStrict` / `SaveToFile` → `EnterpriseConfigReplayHelper.ReplayEnterpriseConfigBundle`.
- **Regression Tests:**
  - `SolutionReaPhase2Tests.IdMapStore_R4_01_PersistsTableScopedEntriesAcrossSaveLoad_HandlesReverseOrder_LegacyV1_Ambiguity_And_CorruptSchema`
  - `SolutionReaEndToEndMcpTests.ReaEndToEnd_R4_01_R4_10_PersistedCrossTableIdMapResume_And_IndividualSdkMutationCounters`
- **Assertion Coverage:** Same `oldGuid` across `queue` and `sla` (both insertion orders), save → load → `TryResolveForTable`, legacy v1 compatibility, ambiguous generic resolution refusal, corrupt/unsupported schema rejection, and public MCP facade cross-batch replay → save → load → child-only resume + idempotent rerun (`0` duplicate creates).
- **Status:** `VERIFIED FIXED (mock)` / `PENDING LIVE SANDBOX`.

### R4-02 — Mandatory Explicit Confirmation for Bulk Replay (P0)
- **Original Finding:** `record_ids: null` fell through as omitted full-table replay, and `BypassElicitation = true` could auto-approve unrestricted full-table replay.
- **Root Cause:** `payload.TryGetNode("record_ids", ...)` checked `recordIdsNode != null`, and `InteractiveConfirmation.ConfirmAsync` passed `bypassWhenUnsupported: dstConn.Context.BypassElicitation`.
- **Implementation Changes (`e4b6566`):**
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs` (`RunReplayConfigAsync`, lines 977-998 & 1082-1097): Reject explicit `record_ids: null`, `[]`, non-array, invalid GUID, and `Guid.Empty` before any Dataverse or filesystem I/O.
  - Passed `bypassWhenUnsupported: false` to `InteractiveConfirmation.ConfirmAsync` for full-table replay (omitted `record_ids`) so `BypassElicitation` never auto-approves full-table replay while leaving other MCP tools' policy untouched.
- **Public MCP Call Graph:** `ManageAdminTool.InvokeAsync(resource="solution", action="rea_replay_config")` → `SolutionReaOperations.RunReplayConfigAsync` → `InteractiveConfirmation.ConfirmAsync(..., bypassWhenUnsupported: false)`.
- **Regression Tests:**
  - `SolutionReaEndToEndMcpTests.ReaMutation_R4_02_R4_03_FullTableConfirmationMatrix_And_MandatoryPreflightWorkflow`
- **Assertion Coverage:** Full 7-row matrix (`null/decline/cancel/accept` × `BypassElicitation=false/true`) plus explicit `record_ids: null`; asserts exact confirmation callback counts and `0` Create/Update/Delete/SetState when blocked.
- **Status:** `VERIFIED FIXED (mock)` / `PENDING LIVE SANDBOX`.

### R4-03 — Unified Mandatory Preflight Contract (P0)
- **Original Finding:** Direct calls to mutating REA routes could bypass `rea_preflight` manifest binding by passing only `source_solution`, and `allow_reuse_unmanaged` policy was not enforced on mutation.
- **Root Cause:** `ValidateMutationPreflightGuard` allowed `checkpoint_dir == null` when `source_solution` was provided and `manifest.json` did not record `targetExistedAtPreflight` / `allowReuseUnmanaged`.
- **Implementation Changes (`e4b6566`):**
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs`:
    - `RunPreflightAsync` (lines 328-342): Writes `targetExistedAtPreflight` and `allowReuseUnmanaged` into `manifest.json`.
    - `RunCanvasAppAsync` (line 459), `RunPcfAsync`, `RunConnectorAsync` (line 868), `RunReplayConfigAsync` (line 970): Require `payload.checkpoint_dir` pre-I/O on all 4 mutating routes.
    - `ValidateMutationPreflightGuard` (lines 1188-1315): Mandates verified `manifest.json` bound to live `sourceOrgId`, `targetOrgId`, `sourceSolutionId`, `sourceSolutionName`, `sourceVersion`, `targetSolutionName`, distinct hosts/orgs, non-dry-run target, and enforces `!(targetExistedAtPreflight && !allowReuseUnmanaged)`.
- **Public MCP Call Graph:** `ManageAdminTool.InvokeAsync(resource="solution", action="rea_canvas_app" | "rea_pcf" | "rea_connector" | "rea_replay_config")` → `SolutionReaOperations.ValidateMutationPreflightGuard`.
- **Regression Tests:**
  - `SolutionReaEndToEndMcpTests.ReaMutation_R4_02_R4_03_FullTableConfirmationMatrix_And_MandatoryPreflightWorkflow`
  - `SolutionReaEndToEndMcpTests.ReaMiniSolutionRoutes_R2_01_R2_03_ForwardConfirmation_And_EnforcePreflightGuardrails`
  - `SolutionReaEndToEndMcpTests.ReaPreflight_ViaManageAdminTool_EnforcesFailClosedGates_VersionDrift_WhoAmIFailure_And_CheckpointBinding`
- **Assertion Coverage:** Valid workflow (`rea_preflight` before target exists → create target → mutate succeeds), direct call with only `source_solution` rejected (`0` callbacks, `0` writes), disallowed unmanaged target reuse rejected (`0` writes), version drift, org/host mismatch, and WhoAmI failure.
- **Status:** `VERIFIED FIXED (mock)` / `PENDING LIVE SANDBOX`.

### R4-04 — Checkpoint Consistency & Safe Recovery (P0)
- **Original Finding:** `TryRecordProgressBatch(..., "done", ...)` ran before checking `idMapSaveError != null`, allowing `progress.json` to record `"done"` even when `id-map.json` failed to save.
- **Root Cause:** Inverted persistence order and lack of pre-flight `progress.json` / `recovery_required` inspection.
- **Implementation Changes (`b0885ce`):**
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs`:
    - Added `TryInspectProgressBatch` (lines 1419-1459): strictly validates existing `progress.json` before any Dataverse I/O and detects `recovery_required`.
    - `RunReplayConfigAsync` (lines 1036-1166): Blocks pre-I/O on corrupt `progress.json`, corrupt `id-map.json`, or `recovery_required` state; defaults `effectiveIdMapPath` to `<checkpoint_dir>/id-map.json`; persists `id-map.json` atomically FIRST; if IdMap persistence fails, NEVER writes `"done"` — records `"recovery_required"` (when `RemappedGuidCount > 0`) or `"checkpoint_failed"` (when preserved GUIDs) and returns `McpToolResults.Partial` (`IsError = true`, `status = "checkpoint_write_failed"`, `recoveryInstructions`); records `"partial"` on replay failures/collisions; writes `"done"` ONLY when `idMapSaveError == null && totalFailures == 0 && totalCollisions == 0`.
- **Public MCP Call Graph:** `ManageAdminTool.InvokeAsync(resource="solution", action="rea_replay_config")` → `SolutionReaOperations.RunReplayConfigAsync` → `TryInspectProgressBatch` / `IdMapStore.SaveToFile` / `TryRecordProgressBatch`.
- **Regression Tests:**
  - `SolutionReaEndToEndMcpTests.ReaReplayConfig_R4_04_CheckpointConsistency_RecoveryRequired_And_CorruptFiles`
  - `SolutionReaEndToEndMcpTests.ReaReplayConfig_R3_04_CheckpointWriteFailureReturnsPartial_And_RetryIsIdempotent`
- **Assertion Coverage:** IdMap save fail (progress writable) → no `"done"`, `checkpoint_failed`; Progress save fail (IdMap writable) → `idMapPersisted=true`, `Partial`; Both fail; Corrupt `progress.json` & corrupt `id-map.json` blocked pre-I/O (`0` writes, `0` callbacks); Resume with persisted IdMap (`0` duplicates, `"done"`); Platform-generated GUID (`connector`) + IdMap save fail → `"recovery_required"`, subsequent blind retry blocked (`0` duplicates).
- **Status:** `VERIFIED FIXED (mock)` / `PENDING LIVE SANDBOX`.

### R4-05 — Cross-Batch Parent Provenance (P1)
- **Original Finding:** `PrepareTargetRecord` only blocked parents in `blockedSourceIdsByTable` (same batch), silently falling back to raw source GUIDs for child-only replays or after restarts.
- **Root Cause:** No cross-batch verification that internal managed parent lookups exist in `IdMapStore`.
- **Implementation Changes (`4f97581`):**
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/EnterpriseConfigReplayHelper.cs`:
    - Added `ManagedParentTables` (`sla`, `routingrule`, `convertrule`, lines 92-99).
    - Updated `PrepareTargetRecord` (lines 339-368): For any `EntityReference` targeting `ManagedParentTables`, requires verified `idMap.TryResolveForTable(er.LogicalName, er.Id, out var tableMapped)` or fails closed with `InvalidOperationException("Unverified parent provenance...")`. Rejects ambiguous untyped lookups via `idMap.IsAmbiguous(er.Id)`. Preserves legitimate external lookups (`businessunit`, `systemuser`, etc.).
- **Public MCP Call Graph:** `ManageAdminTool.InvokeAsync(resource="solution", action="rea_replay_config")` → `EnterpriseConfigReplayHelper.ReplayEnterpriseConfigBundle` → `ReplayTableRecords` → `PrepareTargetRecord`.
- **Regression Tests:**
  - `SolutionReaPhase8And9Tests.Phase8Round4_R4_05_CrossBatchParentProvenance_FailClosed_Remap_And_ExternalLookups`
  - `SolutionReaEndToEndMcpTests.ReaEndToEnd_R4_01_R4_10_PersistedCrossTableIdMapResume_And_IndividualSdkMutationCounters`
- **Assertion Coverage:** Child-only replay without parent mapping (`0` creates), cross-table GUID isolation (`queue` mapping does not satisfy `sla`), remapped parent GUID via persisted v2 `IdMapStore`, legitimate external lookup preserved (`businessunit`), mixed success/collision bundle (`0` parent activations).
- **Status:** `VERIFIED FIXED (mock)` / `PENDING LIVE SANDBOX`.

### R4-06 — Fail-Closed Physical Workspace Boundary (P1)
- **Original Finding:** `SmartGuidScanner.ResolvePhysicalPath` swallowed resolution exceptions with bare `catch { }` blocks and fell back to the logical path, and only resolved a single ancestor symlink instead of multi-hop nested symlinks.
- **Root Cause:** Bottom-up single-hop resolution with silent exception suppression.
- **Implementation Changes (`5dcefb6`):**
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/Helper/SmartGuidScanner.cs` (lines 59-256): Implemented fail-closed top-down segment-by-segment `TryResolvePhysicalPath` with `MaxSymlinkHops = 40` loop protection, broken symlink detection, reparse point resolution, and zero fallback to logical paths. Re-validates physical boundary immediately before every `File.WriteAllText`.
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs` (`RunScanGuidsAsync`, lines 757-818): Validates target directory, workspace root, and all candidate files via `TryResolvePhysicalPath` before interactive confirmation.
- **Public MCP Call Graph:** `ManageAdminTool.InvokeAsync(resource="solution", action="rea_scan_guids")` → `SolutionReaOperations.RunScanGuidsAsync` → `SmartGuidScanner.TryResolvePhysicalPath` / `IsPathInsideDirectory` / `RewriteDirectory`.
- **Regression Tests:**
  - `SolutionReaEndToEndMcpTests.ReaScanGuids_R4_06_MultiHopNestedSymlink_BrokenSymlink_And_SymlinkLoop_FailClosed`
  - `SolutionReaEndToEndMcpTests.ReaScanGuids_R3_06_BlocksSymlinkEscape_UnverifiedWorkspace_And_EnforcesPhysicalBoundary`
- **Assertion Coverage:** Multi-hop nested directory symlink (`workspace/hop1 -> workspace/hop2 -> outside`) blocked with `0` confirmation callbacks and outside file untouched, broken symlink fails closed, symlink loop fails closed, OS-appropriate `PathComparison`.
- **Status:** `VERIFIED FIXED (mock)` / `PENDING LIVE SANDBOX`.

### R4-07 — Strict JSON Scope Validation (P1)
- **Original Finding:** `tables: null` / `seed_tables: null` were treated as omitted, `tables: []` was accepted when `seed_tables` was non-empty, and `McpPayload.GetStringArray` stringified numbers/booleans into table names.
- **Root Cause:** Reuse of permissive `McpPayload.GetStringArray` and truthy-null checks.
- **Implementation Changes (`980c1b7`):**
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs`: Added dedicated `TryReadStrictTableArray` & `IsValidDataverseLogicalName` (lines 1576-1648) used in `RunReplayConfigAsync` (lines 1000-1030). Rejects explicit `null`, empty `[]` (even when the sibling array has entries), non-string elements (`123`, `true`, `{}`, `null`), whitespace, and invalid logical names before any SDK or filesystem I/O while preserving seed-only semantics when `tables` is omitted.
- **Public MCP Call Graph:** `ManageAdminTool.InvokeAsync(resource="solution", action="rea_replay_config")` → `SolutionReaOperations.RunReplayConfigAsync` → `TryReadStrictTableArray`.
- **Regression Tests:**
  - `SolutionReaEndToEndMcpTests.ReaValidation_R4_07_R4_09_StrictTableScopeValidation_And_PreSideEffectIdMapParsing`
  - `SolutionReaEndToEndMcpTests.ReaReplayConfig_R3_12_SeedOnlyScopeReadsAndWritesOnlySeedTables_NeverPullsEnterpriseConfigOrder`
- **Assertion Coverage:** All 10 malformed table payload cases verified with exact error message, `0` SDK calls, `0` confirmation callbacks; seed-only scope still reads/writes only `seed_tables`.
- **Status:** `VERIFIED FIXED (mock)` / `PENDING LIVE SANDBOX`.

### R4-08 — Production Metadata Policy Must Fail Closed & Strict NotFound (P1)
- **Original Finding:** `ResolveTableMetadataPolicy` caught `NotSupportedException` and fell back to `ValidForCreateAttributes = null` on null metadata or empty attributes; `IsNotFoundFault` matched `"Does Not Exist"` substrings regardless of Dataverse fault code.
- **Root Cause:** Test-convenience fallbacks left in production code and substring fault classification.
- **RED → GREEN Evidence:** Removing the `NotSupportedException` and null-metadata fallbacks immediately caused **11 existing tests** whose `FakeSdkClient` returned empty `new RetrieveEntityResponse()` to fail closed with `0` creates (`Cannot verify IsValidForCreate metadata policy...`), proving the guard is active; updating those test fakes to return realistic `EntityMetadata` (with `PrimaryIdAttribute` and `IsValidForCreate = true` attributes) restored 100% green without any production bypass.
- **Implementation Changes (`5dcefb6`):**
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/EnterpriseConfigReplayHelper.cs`:
    - `ResolveTableMetadataPolicy` (lines 258-288): Fails closed on null `EntityMetadata`, empty `Attributes`, `NotSupportedException`, or any SDK exception.
    - `PrepareTargetRecord` (lines 308-318): Requires verified non-null `ValidForCreateAttributes`.
    - `IsNotFoundFault` (lines 709-711): Strictly checks `fault.Detail?.ErrorCode == -2147220969` (`ObjectDoesNotExist`).
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/Helper/GuidPreservationHelper.cs`:
    - `ExistsOnTarget` & `IsNotFoundFault` (lines 493-509): Removed `IsNotFoundMessage` substring fallback; strictly checks `ex.Detail?.ErrorCode == -2147220969`.
- **Public MCP Call Graph:** `ManageAdminTool.InvokeAsync(resource="solution", action="rea_replay_config")` → `EnterpriseConfigReplayHelper.ReplayTableRecords` → `ResolveTableMetadataPolicy` / `RecordExistsOnTarget` / `GuidPreservationHelper.ApplyCreateId`.
- **Regression Tests:**
  - `SolutionReaPhase8And9Tests.Phase8Round4_R4_08_MetadataPolicyFailClosed_And_StrictObjectDoesNotExistOnly`
- **Assertion Coverage:** All 10 cases verified: null metadata, empty attributes, `InvalidOperationException`, `NotSupportedException`, `FaultException`, `TimeoutException`, `HttpRequestException`, permission denied, wrong fault code (`-2147220891`) containing `"Does Not Exist"` (rejected in both `EnterpriseConfigReplayHelper` and `GuidPreservationHelper`), and genuine `ObjectDoesNotExist` (`-2147220969`) succeeding.
- **Status:** `VERIFIED FIXED (mock)` / `PENDING LIVE SANDBOX`.

### R4-09 — Parse `id_map_path` Before Side Effects (P2)
- **Original Finding:** `rea_canvas_app` (`mode="deploy"`) checked only `File.Exists(idMapPath)` before `ResolveAsync`, `Extract`, and `SaveToDirectory`, and `rea_scan_guids` parsed `id_map_path` after directory enumeration.
- **Root Cause:** Deferred `IdMapStore.LoadFromFile` call.
- **Implementation Changes (`980c1b7`):**
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs`:
    - `RunCanvasAppAsync` (lines 464-479, 519): Calls `IdMapStore.LoadFromFileStrict(idMapPath)` once during pre-I/O validation (before `ResolveAsync`, `Extract`, `SaveToDirectory`) and reuses `preloadedIdMap`.
    - `RunScanGuidsAsync` (lines 747-755): Calls `IdMapStore.LoadFromFileStrict(idMapPath)` before directory traversal / workspace checks / confirmation.
    - `RunReplayConfigAsync` (lines 1046-1068): Validates existing `effectiveIdMapPath` via `IdMapStore.LoadFromFileStrict` before `ResolveAsync` / confirmation while allowing non-existent output paths to initialize fresh.
- **Public MCP Call Graph:** `ManageAdminTool.InvokeAsync(resource="solution", action="rea_canvas_app" | "rea_scan_guids" | "rea_replay_config")` → `SolutionReaOperations` → `IdMapStore.LoadFromFileStrict`.
- **Regression Tests:**
  - `SolutionReaEndToEndMcpTests.ReaValidation_R4_07_R4_09_StrictTableScopeValidation_And_PreSideEffectIdMapParsing`
- **Assertion Coverage:** Malformed JSON, empty file, and unsupported `schemaVersion: 99` rejected with `0` SDK calls, `0` confirmation callbacks, and `output_dir` not created (`0` artifacts).
- **Status:** `VERIFIED FIXED (mock)` / `PENDING LIVE SANDBOX`.

### R4-10 — Strengthen Regression Assertions & Shared SDK Mutation Counter (P2)
- **Original Finding:** Some negative tests relied on broad `IsError == true` checks or combined counters, and the E2E `Bundle(...)` helper passed `host` to `impersonating` instead of `IMcpConnectionInfo`, leaving `EnvironmentHost` null during tests.
- **Root Cause:** Test helper parameter mismatch (`ConnectionBundle` arg 4 vs arg 7) and lack of per-operation SDK mutation counter fixture.
- **RED → GREEN Evidence:** Adding the `rea_preflight` same-host test immediately exposed that `Bundle(...)` left `ConnectionBundle.EnvironmentHost == null` (the test failed with `allow_reuse_unmanaged` instead of `same host`). Fixing `Bundle(...)` to wire `StubConnectionInfo(host)` into `connectionInfo` caused the same-host guard to fire genuinely across all 16 E2E tests.
- **Implementation Changes (`9dd9c0b`):**
  - `v5/DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/SolutionPackaging/SolutionReaEndToEndMcpTests.cs`:
    - Added `StubConnectionInfo` in `Bundle(...)` so `EnvironmentHost` is genuinely populated.
    - Added `SdkMutationCounters` tracking `Create`, `Update`, `Delete`, `SetState`, `ImportSolution`, and `AddSolutionComponent` individually.
    - Added `ReaEndToEnd_R4_01_R4_10_PersistedCrossTableIdMapResume_And_IndividualSdkMutationCounters` asserting exact error reasons, callback counts (`0`), and individual SDK counters (`AssertAllZero`) for preflight guards (same host, unmanaged source, managed target) and distinct `record_ids` invalid cases (syntax-invalid GUID, `Guid.Empty`, non-array, explicit `null`).
- **Status:** `VERIFIED FIXED (mock)` / `PENDING LIVE SANDBOX`.

---

## Prompt & Documentation Synchronization (Step 6)
- `v5/DynamicsCrm.DevKit.Cli/Mcp/Resources/Instructions/solution_rea_guide.md`: Updated to document mandatory `checkpoint_dir` on all 4 mutating routes (removed `or source_solution`), v2 table-scoped `id-map.json`, `targetExistedAtPreflight`/`allowReuseUnmanaged` manifest binding, `checkpoint_failed`/`recovery_required` resume rules, strict `tables`/`seed_tables`/`record_ids` rejection, and non-bypassable full-table confirmation.
- `v5/DynamicsCrm.DevKit.Cli/Mcp/Prompts/DevKitPrompts.cs` (`SolutionRea`): Synced to require verified `checkpoint_dir` on all 4 mutating routes and never skip `checkpoint_failed` / `recovery_required` batches.
- All `TokenAudit`, `TokenOptimization`, `ReadInstructionTool`, and prompt catalog tests remain 100% passing.

---

## Build & Test Verification Results (Step 7)

1. **Build (`dotnet build v5/DynamicsCrm.DevKit.Cli/DynamicsCrm.DevKit.Cli.csproj --no-restore`):**
   - Result: **0 errors**, **125 baseline `NU1801` warnings** (0 new compiler warnings).
2. **Focused REA + Invariants Regression Suite:**
   - Result: **331 passed, 0 failed, 0 skipped, Total 331** (Duration: `9 s`; baseline was `323`, **+8 new tests**).
3. **E2E Public MCP Facade Suite (`SolutionReaEndToEndMcpTests`):**
   - Result: **16 passed, 0 failed, 0 skipped, Total 16** (Duration: `4.39 s`; baseline was `11`, **+5 new E2E tests**).
4. **Full CLI Unit Test Suite (`COLUMNS=120 LINES=40 dotnet test v5/DynamicsCrm.DevKit.Cli.UnitTests/DynamicsCrm.DevKit.Cli.UnitTests.csproj --no-build`):**
   - Result: **10,654 passed, 2 failed, 2 skipped, Total 10,658** (Duration: `2 m 12 s`).
   - **New regressions:** **0**.
   - **Baseline failures (2 — reproduced on baseline, unrelated to Solution REA):**
     - `CodeSignerProcessGapCoverageTests.EnsureToolInstalledAsync_BothInstallsFail_ReportsManualHint`
     - `CodeSignerProcessGapCoverageTests.SignDllAsync_InstallerFails_ReturnsInstallError`
   - **Baseline skipped (2 — Windows-only):**
     - `ScaffoldedPluginAndTestExecuteOnNet462`
     - `GenerateKeyBlob_RoundTripsThroughCspImport`

---

## Remaining Limitations & Live Sandbox Verification Checklist
All 10 Round 4 findings are **VERIFIED FIXED (mock)** via unit and public MCP facade E2E tests. Before merging to `v5.5` or marking production-ready, execute the following **Live Sandbox** checklist against two isolated non-production Dataverse sandboxes (`SOURCE_SANDBOX` with a Managed Solution → `TARGET_SANDBOX` clean):
1. Run `rea_preflight` with a fresh `checkpoint_dir` and verify `manifest.json` captures live `sourceOrgId`, `targetOrgId`, `sourceSolutionId`, `sourceVersion`, `targetExistedAtPreflight=false`.
2. Create the target Unmanaged Solution and verify `rea_canvas_app`, `rea_pcf`, `rea_connector`, and `rea_replay_config` succeed with the verified `checkpoint_dir` and fail closed when `checkpoint_dir` is omitted or mismatched.
3. Verify `rea_replay_config` on live `queue`, `sla`/`slaitem`, `routingrule`/`routingruleitem`, `convertrule`/`convertruleitem`, and a custom seed table: inspect live `RetrieveEntityRequest` metadata filtering, v2 `id-map.json` persistence, deferred parent activation, and 0-duplicate idempotent re-run.
4. Verify full-table replay (omitted `record_ids`) prompts interactive confirmation in the MCP client even when `BypassElicitation` is enabled.
5. Verify `rea_scan_guids` (`rewrite=true`) enforces physical workspace boundary and prompts confirmation before modifying workspace files.
