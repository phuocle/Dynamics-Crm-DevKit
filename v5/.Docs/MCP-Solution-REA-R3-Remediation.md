# Solution REA — Round 3 Independent Audit Remediation Report

- **Branch:** `feat/solution-rea`
- **Audit Baseline Commit:** `7dfc42684` (`v5/.Docs/MCP-Solution-REA-Audit-R3.html`, preserved unmodified)
- **Audited Source Commit:** `3a58b57f5`
- **Remediation Commits (in logical order):**
  1. `95bdfe9` — `fix: enforce replay scope and mandatory preflight` (`R3-01`, `R3-03`, `R3-14`)
  2. `7757a92` — `fix: protect replay provenance and parent activation` (`R3-02`)
  3. `416e21c` — `fix: harden checkpoint and Dataverse fault handling` (`R3-04`, `R3-05`)
  4. `54cb1d0` — `fix: enforce filesystem and decompression limits` (`R3-06`, `R3-07`, `R3-08`)
  5. `0e7f11a` — `fix: complete plugin PCF Canvas and ZIP validation` (`R3-09`, `R3-10`, `R3-11`, `R3-12`, `R3-13`)
  6. `093304c` — `test: strengthen MCP facade regression coverage` (`R3-12`, `R3-13`, `R3-14`)
  7. *(this commit)* — `docs: synchronize REA prompts and remediation evidence` (Step 6 & Step 8)
- **Live Dataverse Status:** `PENDING LIVE SANDBOX` — zero mutations were executed against any live Dataverse environment during remediation.

---

## Executive Summary Table (All 14 Findings)

| Finding | Severity | Summary | Mock Verification Status | Live Sandbox Status |
|---|---|---|---|---|
| **R3-01** | P0 | Empty `record_ids: []` & implicit bulk replay scope | **VERIFIED FIXED (mock)** | `PENDING LIVE SANDBOX` |
| **R3-02** | P0 | GUID collision, table-scoped provenance & parent activation | **VERIFIED FIXED (mock)** | `PENDING LIVE SANDBOX` |
| **R3-03** | P0 | Unified mandatory mutation preflight across all 4 mutating routes | **VERIFIED FIXED (mock)** | `PENDING LIVE SANDBOX` |
| **R3-04** | P1 | Atomic checkpoint writes & no silent exception swallowing | **VERIFIED FIXED (mock)** | `PENDING LIVE SANDBOX` |
| **R3-05** | P1 | Strict Dataverse NotFound & metadata fault propagation | **VERIFIED FIXED (mock)** | `PENDING LIVE SANDBOX` |
| **R3-06** | P1 | Physical workspace boundary, symlink/reparse checks & OS case sensitivity | **VERIFIED FIXED (mock)** | `PENDING LIVE SANDBOX` |
| **R3-07** | P1 | Shared 50 MB aggregate decompression cap in `MsappInspector` & `MsappRewriter` | **VERIFIED FIXED (mock)** | `PENDING LIVE SANDBOX` |
| **R3-08** | P1 | Separate GUID/reference allowlist from `isMetadataJson` | **VERIFIED FIXED (mock)** | `PENDING LIVE SANDBOX` |
| **R3-09** | P1 | Standalone plugin binary check & full paging for types/steps/images | **VERIFIED FIXED (mock)** | `PENDING LIVE SANDBOX` |
| **R3-10** | P1 | Multi-page `solutioncomponent` membership verification in `MiniSolutionImporter` | **VERIFIED FIXED (mock)** | `PENDING LIVE SANDBOX` |
| **R3-11** | P1 | Exact normalized manifest-root relative path matching in `PcfExtractor` | **VERIFIED FIXED (mock)** | `PENDING LIVE SANDBOX` |
| **R3-12** | P1 | Seed-only replay scope (`seed_tables` without `tables`) | **VERIFIED FIXED (mock)** | `PENDING LIVE SANDBOX` |
| **R3-13** | P2 | Complete payload validation before any Dataverse or filesystem I/O | **VERIFIED FIXED (mock)** | `PENDING LIVE SANDBOX` |
| **R3-14** | P2 | Strengthened negative MCP facade E2E tests (accepting handler, exact reasons & counts) | **VERIFIED FIXED (mock)** | `PENDING LIVE SANDBOX` |

---

## Detailed Finding-by-Finding Evidence

### R3-01 (P0) — Empty `record_ids` Causes Unrestricted Replay
- **Root Cause:** `RunReplayConfigAsync` treated `record_ids: []` identically to omitted `record_ids` (`filterIds.Count == 0`), falling through to unrestricted full-table replay without interactive confirmation.
- **Implementation Changes:**
  - Distinguished omitted `record_ids`, empty array `[]`, non-array, invalid GUIDs, and `Guid.Empty` before any Dataverse or filesystem I/O.
  - Forwarded `askUser` into `RunReplayConfigAsync` and required explicit `InteractiveConfirmation.ConfirmAsync(..., "confirmFullTableReplay", ...)` when `record_ids` is omitted (full-table replay), blocking on missing/unsupported or declined confirmation.
- **Exact `file:line` Evidence:**
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs:167,933-954,1001-1015`
- **Public MCP Call Graph:** `ManageAdminTool.InvokeAsync(resource="solution", action="rea_replay_config")` -> `SolutionReaOperations.RunAsync` -> `SolutionReaOperations.RunReplayConfigAsync` -> `InteractiveConfirmation.ConfirmAsync`.
- **Regression Test Names:**
  - `SolutionReaEndToEndMcpTests.ReaReplayConfig_R3_01_R3_03_BlocksEmptyRecordIds_InvalidGuids_MissingPreflight_VersionDrift_And_ConfirmsFullTable`
- **Actual Assertion Coverage:** Asserts `record_ids: []`, invalid GUID, and `Guid.Empty` return `IsError=true` with exact messages, `0` confirmation callbacks, and `0` SDK writes (`Create`, `Update`, `Delete`, `SetState`); asserts omitted `record_ids` blocks with `confirmation_unavailable` (no handler), `confirmation_declined` (declined), and succeeds once accepted (`confirmCallbacks == 1`, `dstCreates == 2`).
- **Test Execution Result:** Passed (`176 ms`).
- **Remaining Limitations:** Live Dataverse interactive elicitation UX is `PENDING LIVE SANDBOX`.
- **Status:** **VERIFIED FIXED (mock)** | `PENDING LIVE SANDBOX`.

### R3-02 (P0) — GUID Collision and Incorrect Parent Association
- **Root Cause:** `IdMapStore` indexed only by `oldGuid` (cross-table collisions could satisfy provenance for a different table); child lookups fell back to collided parent source GUIDs; parent activation only checked `child.FailedCount > 0` and ignored `child.CollisionCount > 0`.
- **Implementation Changes:**
  - Added table-scoped `_entriesByTable` index and `IdMapStore.TryResolveForTable(componentType, oldId, out newId)`.
  - Added `BlockedSourceIds` to `ConfigReplayTableResult`; tracked collided/failed source IDs per table in `ReplayEnterpriseConfigBundle`; blocked creating any child whose lookup references a blocked/collided parent (`Blocked lookup '...'`).
  - Blocked parent `SetStateRequest` activation whenever a dependent child table has `FailedCount > 0 || CollisionCount > 0`.
  - Refused `McpToolResults.Success` and progress `"done"` marking when `totalFailures > 0 || totalCollisions > 0`.
- **Exact `file:line` Evidence:**
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/Helper/GuidPreservationHelper.cs:40-108`
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/EnterpriseConfigReplayHelper.cs:30-39,340-366,497-566`
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs:1052-1060`
- **Public MCP Call Graph:** `ManageAdminTool.InvokeAsync(resource="solution", action="rea_replay_config")` -> `SolutionReaOperations.RunReplayConfigAsync` -> `EnterpriseConfigReplayHelper.ReplayEnterpriseConfigBundle` -> `EnterpriseConfigReplayHelper.ReplayTableRecords` -> `IdMapStore.TryResolveForTable`.
- **Regression Test Names:**
  - `SolutionReaPhase8And9Tests.Phase8Round3_R3_02_ParentCollisionBlocksChild_ChildCollisionBlocksActivation_And_TableScopedProvenance`
- **Actual Assertion Coverage:** Asserts parent collision blocks child creation (`createdEntities.Count == 0`, `setStateCalls == 0`, warning contains `"Blocked lookup 'slaid'"`), child collision blocks newly created parent activation (`setStateCalls == 0`, `CollisionCount == 1`), and same GUID in `queue` provenance does NOT satisfy `sla` (`CollisionCount == 1`, `CreatedCount == 0`).
- **Test Execution Result:** Passed (`5 ms`).
- **Remaining Limitations:** Real Dataverse lookup constraint validation is `PENDING LIVE SANDBOX`.
- **Status:** **VERIFIED FIXED (mock)** | `PENDING LIVE SANDBOX`.

### R3-03 (P0) — Mandatory Mutation Preflight
- **Root Cause:** Direct calls to mutating REA actions (`rea_canvas_app deploy`, `rea_pcf deploy`, `rea_connector deploy`, `rea_replay_config`) did not uniformly enforce live source Managed solution verification, target Unmanaged solution existence, or manifest `sourceSolutionId`/`sourceVersion` binding.
- **Implementation Changes:**
  - Implemented unified `ValidateMutationPreflightGuard` called before every write on all 4 mutating routes (`rea_canvas_app deploy`, `rea_pcf deploy`, `rea_connector deploy`, `rea_replay_config`).
  - Enforces: `target_solution` required; `source_solution` OR `checkpoint_dir` (with valid `manifest.json`) required; live `WhoAmI` org IDs (non-empty, distinct); distinct hosts; target not dry-run/mutations-blocked; live source Managed solution (`ismanaged=true`, non-system) matching `manifest.json` `sourceSolutionId` and `sourceVersion`; live target Unmanaged solution (`ismanaged=false`).
- **Exact `file:line` Evidence:**
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs:472-480,584-592,874-882,995-999,1078-1220`
- **Public MCP Call Graph:** `ManageAdminTool.InvokeAsync(resource="solution", action="rea_canvas_app"|"rea_pcf"|"rea_connector"|"rea_replay_config")` -> `SolutionReaOperations.RunAsync` -> `ValidateMutationPreflightGuard`.
- **Regression Test Names:**
  - `SolutionReaEndToEndMcpTests.ReaMiniSolutionRoutes_R2_01_R2_03_ForwardConfirmation_And_EnforcePreflightGuardrails`
  - `SolutionReaEndToEndMcpTests.ReaReplayConfig_R3_01_R3_03_BlocksEmptyRecordIds_InvalidGuids_MissingPreflight_VersionDrift_And_ConfirmsFullTable`
- **Actual Assertion Coverage:** Tests every guard independently with an **accepting** confirmation handler: missing `source_solution`/`checkpoint_dir`, same org, dry-run target, unmanaged source, managed target, missing target solution, version drift against `manifest.json`; asserts exact error substrings, `0` confirmation callbacks, and `0` SDK writes per case.
- **Test Execution Result:** Passed (`836 ms`, `176 ms`).
- **Remaining Limitations:** Live two-org `WhoAmI` + solution metadata checks are `PENDING LIVE SANDBOX`.
- **Status:** **VERIFIED FIXED (mock)** | `PENDING LIVE SANDBOX`.

### R3-04 (P1) — Checkpoint Exception Swallowing
- **Root Cause:** `TryRecordProgressBatch` (formerly `RecordProgressBatch`) silently swallowed I/O and JSON errors; `File.WriteAllText` wrote non-atomically.
- **Implementation Changes:**
  - Implemented `WriteFileAtomic` (temp file + `File.Move(..., overwrite: true)` + cleanup) for `manifest.json`, `progress.json`, and `IdMapStore.SaveToFile`.
  - Replaced silent swallow with `TryRecordProgressBatch(..., out string? error)` and `idMapSaveError` tracking; all 4 mutating routes return `McpToolResults.Partial(...)` with `status = "checkpoint_write_failed"` when Dataverse mutations succeeded but checkpoint persistence failed.
- **Exact `file:line` Evidence:**
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs:328,347,530-536,637-643,897-903,1062-1069,1266-1325`
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/Helper/GuidPreservationHelper.cs:138-160`
- **Public MCP Call Graph:** `ManageAdminTool.InvokeAsync` -> `SolutionReaOperations.Run*Async` -> `TryRecordProgressBatch` / `IdMapStore.SaveToFile` -> `McpToolResults.Partial`.
- **Regression Test Names:**
  - `SolutionReaEndToEndMcpTests.ReaReplayConfig_R3_04_CheckpointWriteFailureReturnsPartial_And_RetryIsIdempotent`
- **Actual Assertion Coverage:** Corrupts `progress.json`, verifies Dataverse record created (`dstCreateCalls == 1`), `McpToolResults.Partial` returned (`IsError=true`, `[Partial]`, `checkpoint_write_failed`), `id-map.json` atomically saved, and retry after fixing `progress.json` creates `0` duplicates (`dstCreateCalls` remains `1`).
- **Test Execution Result:** Passed (`45 ms`).
- **Remaining Limitations:** Filesystem power-loss atomicity depends on OS/filesystem semantics (`PENDING LIVE SANDBOX` for full resume flow).
- **Status:** **VERIFIED FIXED (mock)** | `PENDING LIVE SANDBOX`.

### R3-05 (P1) — Dataverse Fault Handling
- **Root Cause:** Broad `"not found"` substring matching could treat unrelated network/DNS/route faults as absent Dataverse records; `ResolveTableMetadataPolicy` caught all exceptions and fell back to unrestricted create.
- **Implementation Changes:**
  - Removed broad `"not found"` substring match from `GuidPreservationHelper.IsNotFoundMessage` and `EnterpriseConfigReplayHelper.IsNotFoundFault`; only Dataverse `ObjectDoesNotExist` (`-2147220969`) and exact Dataverse `"does not exist"` phrases are treated as absent.
  - Tightened `ResolveTableMetadataPolicy` to propagate `FaultException`, `TimeoutException`, `HttpRequestException`, and `InvalidOperationException` (only `NotSupportedException` falls back).
- **Exact `file:line` Evidence:**
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/Helper/GuidPreservationHelper.cs:319-342`
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/EnterpriseConfigReplayHelper.cs:249-286`
- **Public MCP Call Graph:** `ManageAdminTool.InvokeAsync(action="rea_replay_config")` -> `EnterpriseConfigReplayHelper.ReplayTableRecords` -> `ResolveTableMetadataPolicy` & `GuidPreservationHelper.TryPrepareWithPreservedGuid`.
- **Regression Test Names:**
  - `SolutionReaPhase8And9Tests.Phase8Round3_R3_05_StrictNotFound_And_MetadataTimeoutNeverFallBackToCreate`
- **Actual Assertion Coverage:** Asserts `FaultException` with `"DNS route not found"` (non-`-2147220969`) produces `0` creates and `FailedCount == 1`; asserts `TimeoutException` during `RetrieveEntityRequest` propagates to `FailedCount == 1` and `0` creates.
- **Test Execution Result:** Passed (`4 ms`).
- **Remaining Limitations:** Live Dataverse transient throttling/timeout behavior is `PENDING LIVE SANDBOX`.
- **Status:** **VERIFIED FIXED (mock)** | `PENDING LIVE SANDBOX`.

### R3-06 (P1) — Workspace Filesystem Boundary
- **Root Cause:** `IsPathInsideDirectory` compared only logical `Path.GetFullPath` with `OrdinalIgnoreCase` on Linux, skipped workspace validation if `resolveWorkspace` returned empty/null, and did not inspect per-file symlink targets.
- **Implementation Changes:**
  - Added `SmartGuidScanner.PathComparison` (`OrdinalIgnoreCase` on Windows, `Ordinal` on Linux/macOS), `SmartGuidScanner.ResolvePhysicalPath` (resolves file/directory symlinks and walks ancestors), and `SmartGuidScanner.IsPathInsideDirectory`.
  - Failed closed in `RunScanGuidsAsync` when `rewrite == true` and `resolveWorkspace == null` or returns empty/non-existent directory.
  - Validated every candidate file's physical target before confirmation and again inside `SmartGuidScanner.ProcessDirectory` before read/write.
- **Exact `file:line` Evidence:**
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/Helper/SmartGuidScanner.cs:54-195`
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs:734-785`
- **Public MCP Call Graph:** `ManageAdminTool.InvokeAsync(resource="solution", action="rea_scan_guids")` -> `SolutionReaOperations.RunScanGuidsAsync` -> `SmartGuidScanner.ResolvePhysicalPath` / `RewriteDirectory`.
- **Regression Test Names:**
  - `SolutionReaEndToEndMcpTests.ReaScanGuids_R3_06_BlocksSymlinkEscape_UnverifiedWorkspace_And_EnforcesPhysicalBoundary`
  - `SolutionReaEndToEndMcpTests.ReaScanGuids_R2_11_EnforcesWorkspaceBoundary_And_ConfirmationBeforeBulkRewrite`
- **Actual Assertion Coverage:** Asserts empty workspace fails closed (`0` confirmation callbacks, `0` modifications), symlink pointing outside workspace is blocked before confirmation (`0` callbacks, outside file verbatim untouched), outside-root/unsupported/declined blocked, and valid workspace file rewritten on accept (`1` callback).
- **Test Execution Result:** Passed (`9 ms`, `742 ms`).
- **Remaining Limitations:** Windows NTFS junction/reparse point live check is `PENDING LIVE SANDBOX` on Windows host.
- **Status:** **VERIFIED FIXED (mock)** | `PENDING LIVE SANDBOX`.

### R3-07 (P1) — `MsappInspector` Decompression Limits
- **Root Cause:** `MsappInspector.ParseControlFile` and `ReadEntryText` called unbounded `StreamReader.ReadToEnd()`, allowing ZIP bombs to bypass `MsappRewriter`'s 50 MB cap.
- **Implementation Changes:**
  - Exposed `MsappRewriter.ReadEntryWithTotalCap` (`internal static`) and shared `MsappRewriter.MaxTotalDecompressedBytes` (50 MB) across both `MsappInspector` and `MsappRewriter`.
  - Replaced both `ReadToEnd()` calls in `MsappInspector` with cumulative bounded reads tracking `long totalDecompressed`.
- **Exact `file:line` Evidence:**
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/CanvasApp/MsappInspector.cs:64-99,154-166,207-215`
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/CanvasApp/MsappRewriter.cs:59,141-161`
- **Public MCP Call Graph:** `ManageAdminTool.InvokeAsync(action="rea_canvas_app")` & `InspectMetadataTool.InvokeAsync(resource="pages", options={"action":"detail"})` -> `MsappInspector.Inspect` -> `MsappRewriter.ReadEntryWithTotalCap`.
- **Regression Test Names:**
  - `CanvasAppEngineTests.Phase4Round3_R3_07_R3_08_MsappInspectorEnforcesDecompressionLimits_And_MetadataGuidAllowlistProtectsArbitraryStrings`
  - `SolutionReaEndToEndMcpTests.ReaCanvasApp_R3_07_OversizedMsappRejectedViaPublicMcpFacades`
- **Actual Assertion Coverage:** Tests oversized single entry (`51 MB`) and cumulative multiple entries (`3 x 20 MB = 60 MB`) in `MsappInspector.Inspect` and via both `ManageAdminTool` (`rea_canvas_app`) and `InspectMetadataTool` (`pages detail`), asserting `"exceeds maximum allowed size"`.
- **Test Execution Result:** Passed (`2 s`, `1 s`).
- **Remaining Limitations:** None in mock; large real `.msapp` verification is `PENDING LIVE SANDBOX`.
- **Status:** **VERIFIED FIXED (mock)** | `PENDING LIVE SANDBOX`.

### R3-08 (P1) — Metadata GUID Rewriting
- **Root Cause:** `MsappRewriter.RewriteScalarString` set `allowEnvRewrite = isMetadataJson || EnvironmentReferenceKeys.Contains(propertyName)`, allowing arbitrary metadata keys like `customNote` to have GUIDs and URLs rewritten.
- **Implementation Changes:**
  - Added `"workflowEntityId"` to `EnvironmentReferenceKeys`.
  - Removed `isMetadataJson ||` from `RewriteScalarString` so GUID and environment/URL rewrites ONLY occur on explicitly allowlisted `EnvironmentReferenceKeys`, protecting `customNote`, `authorComment`, `Label`, `Text`, `InvariantScript`, and nested `Rules` in both Controls and Metadata JSON.
- **Exact `file:line` Evidence:**
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/CanvasApp/MsappRewriter.cs:39-57,299-354`
- **Public MCP Call Graph:** `ManageAdminTool.InvokeAsync(action="rea_canvas_app", mode="deploy")` -> `CanvasAppDeployer.DeployAsync` -> `MsappRewriter.Rewrite` -> `MsappRewriter.RewriteScalarString`.
- **Regression Test Names:**
  - `CanvasAppEngineTests.Phase4Round3_R3_07_R3_08_MsappInspectorEnforcesDecompressionLimits_And_MetadataGuidAllowlistProtectsArbitraryStrings`
- **Actual Assertion Coverage:** Verifies `customNote`, `authorComment`, `Label`, `Text`, and nested `Rules[0].workflowId` remain untouched in metadata JSON while allowlisted `workflowEntityId`, `workflowId`, `instanceUrl`, and `environmentId` are rewritten (`count == 4`).
- **Test Execution Result:** Passed (`2 s`).
- **Remaining Limitations:** Real Dataverse Canvas App import verification is `PENDING LIVE SANDBOX`.
- **Status:** **VERIFIED FIXED (mock)** | `PENDING LIVE SANDBOX`.

### R3-09 (P1) — Plugin Extraction Completeness
- **Root Cause:** Standalone `pluginassembly` with empty `content` silently returned `[]`; `plugintype`, `sdkmessageprocessingstep`, and `sdkmessageprocessingstepimage` queries did not paginate (`PagingInfo` loop missing).
- **Implementation Changes:**
  - Threw `InvalidOperationException` when standalone assembly `content` is empty.
  - Added `RetrieveAllPagesWithDedupe` (`PagingInfo { PageNumber = 1, Count = 5000 }`, `MoreRecords`/`PagingCookie` loop with `HashSet<Guid>` deduplication) for `plugintype`, `sdkmessageprocessingstep`, and `sdkmessageprocessingstepimage`.
- **Exact `file:line` Evidence:**
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/Plugin/PluginReversePipeline.cs:186-190,528,554,650,679-703`
- **Public MCP Call Graph:** `ManageAdminTool.InvokeAsync(resource="solution", action="rea_plugin")` -> `SolutionReaOperations.RunPluginAsync` -> `PluginReversePipeline.ExtractAssembly`.
- **Regression Test Names:**
  - `PluginReversePipelineTests.Phase7Round3_R3_09_MissingStandaloneBinaryThrows_And_MultiPageTypesStepsImagesDoNotDropOrDuplicate`
- **Actual Assertion Coverage:** Verifies empty standalone binary throws `"empty binary content"`, and 2-page `plugintype` (with overlapping duplicate on page 2), 2-page `sdkmessageprocessingstep`, and 2-page `sdkmessageprocessingstepimage` return all distinct items with zero loss and zero duplicates.
- **Test Execution Result:** Passed (`3 ms`).
- **Remaining Limitations:** Live Dataverse plugin extraction + `ilspycmd` round-trip is `PENDING LIVE SANDBOX`.
- **Status:** **VERIFIED FIXED (mock)** | `PENDING LIVE SANDBOX`.

### R3-10 (P1) — Mini Solution Membership Paging
- **Root Cause:** `MiniSolutionImporter.VerifyTargetMembership` and `ResolveComponentsToAttach` performed single-page `RetrieveMultiple` queries without `PagingInfo` loops.
- **Implementation Changes:**
  - Added `RetrieveAllSolutionComponents` with full `PagingInfo` / `MoreRecords` / `PagingCookie` loop and used it in both `VerifyTargetMembership` and `ResolveComponentsToAttach` (with `.Distinct()`).
- **Exact `file:line` Evidence:**
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/MiniSolutionImporter.cs:495,546,559-586`
- **Public MCP Call Graph:** `ManageAdminTool.InvokeAsync(action="rea_canvas_app"|"rea_pcf"|"rea_connector", mode="deploy")` -> `MiniSolutionImporter.ImportAsync` -> `ResolveComponentsToAttach` / `VerifyTargetMembership`.
- **Regression Test Names:**
  - `MiniSolutionZipBuilderTests.ImportAsync_R3_10_PagedMembershipReadback_DetectsMissingPage2Component_And_PreservesTempSolution`
- **Actual Assertion Coverage:** Temp solution spans 2 pages (`compPage1`, `compPage2`), target solution spans 2 pages with `compPage2` missing -> asserts `Success == false`, `ImportJobId != Guid.Empty`, `deleteCalled == false`, `TempSolutionDeleted == false`, both components attempted attach, error cites `compPage2`.
- **Test Execution Result:** Passed (`10 ms`).
- **Remaining Limitations:** Live Dataverse large-solution readback is `PENDING LIVE SANDBOX`.
- **Status:** **VERIFIED FIXED (mock)** | `PENDING LIVE SANDBOX`.

### R3-11 (P1) — PCF Asset Validation
- **Root Cause:** `PcfExtractor.ValidateManifestAssets` used broad `available.Any(a => a.EndsWith("/" + req))` suffix matching, allowing `sub/styles.css` to falsely satisfy root `styles.css`.
- **Implementation Changes:**
  - Normalized webresource paths relative to manifest root in `LoadControlWebResources` (stripping both `cc_{controlName}/` and `cc_{namespace}.{constructor}/` prefixes).
  - Enforced **exact** normalized relative path matching (`available.Contains(req)` and `available.Contains("bundle.js")`) in `ValidateManifestAssets`.
- **Exact `file:line` Evidence:**
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/Pcf/PcfExtractor.cs:123-177,191-194,231-285`
- **Public MCP Call Graph:** `ManageAdminTool.InvokeAsync(resource="solution", action="rea_pcf")` -> `PcfExtractor.ExtractByName` / `ValidateManifestAssets` -> `PcfRepackager.DeployUnmanagedAsync`.
- **Regression Test Names:**
  - `PcfEngineTests.Phase5Round3_R3_11_ExactRelativePathMatching_RejectsDuplicateBasenameInSubfolder_And_AcceptsExactNestedAsset`
- **Actual Assertion Coverage:** Verifies `sub/styles.css` does NOT satisfy `styles.css`, `other/bundle.js` does NOT satisfy `index.ts`, while exact `./styles.css` + `strings/TagPicker.1033.resx` + `bundle.js` return `0` missing assets.
- **Test Execution Result:** Passed (`1 ms`).
- **Remaining Limitations:** Live PCF repackage import is `PENDING LIVE SANDBOX`.
- **Status:** **VERIFIED FIXED (mock)** | `PENDING LIVE SANDBOX`.

### R3-12 (P1) — Seed-Only Replay Scope
- **Root Cause:** `RunReplayConfigAsync` defaulted `tables` to `CanonicalEnterpriseConfigOrder` even when `seed_tables` was explicitly supplied and `tables` was omitted.
- **Implementation Changes:**
  - Separated `hasTablesKey` vs `hasSeedTablesKey`: when `tables` is omitted and `seed_tables` is provided, replays **ONLY** `seed_tables`; defaults to `CanonicalEnterpriseConfigOrder` only when both are omitted; rejects empty table scope (`tables: []`) before I/O.
  - Synchronized `DevKitPrompts.SolutionRea` and `solution_rea_guide.md`.
- **Exact `file:line` Evidence:**
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs:956-988`
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Prompts/DevKitPrompts.cs:167`
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Resources/Instructions/solution_rea_guide.md:36`
- **Public MCP Call Graph:** `ManageAdminTool.InvokeAsync(resource="solution", action="rea_replay_config")` -> `SolutionReaOperations.RunReplayConfigAsync`.
- **Regression Test Names:**
  - `SolutionReaEndToEndMcpTests.ReaReplayConfig_R3_12_SeedOnlyScopeReadsAndWritesOnlySeedTables_NeverPullsEnterpriseConfigOrder`
- **Actual Assertion Coverage:** Verifies `tables: []` fails before any Dataverse call (`srcSdkCalls == 0`), and `seed_tables: ["con_customseed"]` (omitting `tables`) queries and creates ONLY `["con_customseed"]` (`0` queries against `queue`/`sla`/`routingrule`/`convertrule`).
- **Test Execution Result:** Passed (`8 ms`).
- **Remaining Limitations:** Live custom seed table replay is `PENDING LIVE SANDBOX`.
- **Status:** **VERIFIED FIXED (mock)** | `PENDING LIVE SANDBOX`.

### R3-13 (P2) — Complete Validation Before I/O
- **Root Cause:** `RunCanvasAppAsync` parsed `connection_reference_map` silently after Dataverse extraction and `SaveToDirectory`; `RunScanGuidsAsync` checked `Directory.Exists(directory)` before validating required `id_map_path`.
- **Implementation Changes:**
  - Replaced silent `ReadStringDictionary` with strict `TryReadStringDictionary` (rejects non-object or non-string/empty values) and validated both `connection_reference_map` and `id_map_path` BEFORE `ResolveAsync`/`Extract`/`SaveToDirectory` in `RunCanvasAppAsync`.
  - Validated required `directory` and `id_map_path` strings BEFORE filesystem existence checks in `RunScanGuidsAsync`.
- **Exact `file:line` Evidence:**
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs:451-466,719-733,1327-1358`
- **Public MCP Call Graph:** `ManageAdminTool.InvokeAsync(action="rea_canvas_app"|"rea_scan_guids")` -> `SolutionReaOperations.RunCanvasAppAsync` / `RunScanGuidsAsync`.
- **Regression Test Names:**
  - `SolutionReaEndToEndMcpTests.ReaValidation_R3_13_R3_14_RejectsMalformedPayloadBeforeAnyIo_And_IndependentUnsupportedConfirmationChecks`
- **Actual Assertion Coverage:** Verifies malformed `connection_reference_map` (non-object and non-string value), missing `id_map_path`, and missing `rea_scan_guids` `id_map_path` fail with exact messages, `0` Dataverse calls, `0` confirmation callbacks, and `0` filesystem writes (`Directory.Exists(unusedOutDir) == false`).
- **Test Execution Result:** Passed (`4 ms`).
- **Remaining Limitations:** None.
- **Status:** **VERIFIED FIXED (mock)** | `PENDING LIVE SANDBOX`.

### R3-14 (P2) — Strengthen Negative E2E Tests
- **Root Cause:** Some negative E2E tests previously used a null/declining handler when testing preflight guards or asserted only `IsError == true` without exact error reasons, callback counts, or per-operation SDK counts.
- **Implementation Changes:**
  - Upgraded `ReaMiniSolutionRoutes_R2_01_R2_03_ForwardConfirmation_And_EnforcePreflightGuardrails` and added 6 new E2E tests (`ReaReplayConfig_R3_01_R3_03`, `ReaReplayConfig_R3_04`, `ReaScanGuids_R3_06`, `ReaCanvasApp_R3_07`, `ReaReplayConfig_R3_12`, `ReaValidation_R3_13_R3_14`) using accepting handlers on preflight guards, independent unsupported/declined confirmation cases, exact error substring assertions, confirmation callback counters, and per-operation SDK counters (`Create`, `Update`, `Delete`, `SetState`, `ImportSolution`, `AddSolutionComponent`).
- **Exact `file:line` Evidence:**
  - `v5/DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/SolutionPackaging/SolutionReaEndToEndMcpTests.cs:418-545,849-1474`
- **Public MCP Call Graph:** `ManageAdminTool.InvokeAsync` & `InspectMetadataTool.InvokeAsync` across all 8 `rea_*` actions.
- **Regression Test Names:** All 11 tests in `SolutionReaEndToEndMcpTests`.
- **Actual Assertion Coverage:** 11/11 E2E tests passing (`4.49 s`), up from 5/5 baseline.
- **Test Execution Result:** Passed (`11/11`).
- **Remaining Limitations:** Mock SDK only; live Dataverse verification is `PENDING LIVE SANDBOX`.
- **Status:** **VERIFIED FIXED (mock)** | `PENDING LIVE SANDBOX`.

---

## Independent Build & Test Verification Results (Step 7)

1. **CLI Build (`dotnet build v5/DynamicsCrm.DevKit.Cli/DynamicsCrm.DevKit.Cli.csproj --no-restore`):**
   - Result: **Succeeded** — `0 Error(s)`, `174 Warning(s)` (all baseline `NU1801` missing local NuGet folder `v5/Published/4.44.44.44`; `0` C# compiler warnings).
   - Duration: `35.33 s`.
2. **Solution REA + MCP Regression Filter (`--no-restore --filter "..."`):**
   - Result: **Passed!** — `Passed: 323, Failed: 0, Skipped: 0, Total: 323` (baseline was `311`; `+12` new regression tests; includes `TokenAudit`, `TokenOptimization`, `ReadInstruction`, `WU2_05`, `BpfAuthoring`, `UndoBpf`, `Main_McpSetupGuide`, `Main_RootAndMcpHelp`).
   - Duration: `10 s`.
3. **MCP Facade E2E Suite (`--no-build --filter "FullyQualifiedName~SolutionReaEndToEndMcpTests"`):**
   - Result: **Passed!** — `Passed: 11, Failed: 0, Skipped: 0, Total: 11` (baseline was `5`; `+6` new E2E tests).
   - Duration: `4.49 s`.
4. **Full CLI Unit Test Suite (`dotnet test v5/DynamicsCrm.DevKit.Cli.UnitTests/DynamicsCrm.DevKit.Cli.UnitTests.csproj --no-build`):**
   - Result: `Passed: 10646, Failed: 2, Skipped: 2, Total: 10650`, Duration: `2 m 5 s`.
   - **Zero regressions in Solution REA or MCP.**
   - **Baseline environment-only failures (2, unrelated to Solution REA):**
     - `CodeSignerProcessGapCoverageTests.EnsureToolInstalledAsync_BothInstallsFail_ReportsManualHint`
     - `CodeSignerProcessGapCoverageTests.SignDllAsync_InstallerFails_ReturnsInstallError`
     - *(Both tests expect `dotnet tool install sign --prerelease` to fail, but `sign` prerelease successfully installed from cache/feed in this Linux VM.)*
   - **Baseline Windows-only skips (2, unrelated to Solution REA):**
     - `ScaffoldedPluginAndTestExecuteOnNet462`, `GenerateKeyBlob_RoundTripsThroughCspImport`.

---

## Live Sandbox Verification Checklist (`PENDING LIVE SANDBOX`)

Before merging `feat/solution-rea` into `v5.5`, execute these checks against two isolated non-production Dataverse sandboxes (`SRC_SANDBOX` -> `DST_SANDBOX`):
1. Run `rea_preflight` with valid Managed source solution and verify `manifest.json`, `progress.json`, and `id-map.json` creation.
2. Verify `rea_canvas_app` / `rea_pcf` / `rea_connector` deploy with interactive confirmation, Mini ZIP import, target membership readback, and automatic temp solution deletion.
3. Verify `rea_replay_config` with explicit `record_ids`, seed-only `seed_tables`, and full-table confirmation, plus idempotent retry.
4. Verify `rea_plugin` extraction against a real Managed plugin assembly + `rea_scan_guids` scan/rewrite inside a local workspace.
5. Verify `manage_logic(resource='bpf', action='create_definition'|'assign_roles', env='<DST_SANDBOX>')` and `manage_admin(resource='publish', action='publish', env='<DST_SANDBOX>')`.
