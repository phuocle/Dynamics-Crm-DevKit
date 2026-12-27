# Solution REA — Round 5 Final Practical Remediation

- **Branch:** `feat/solution-rea`
- **Audit Baseline:** `83260dc` (`v5/.Docs/MCP-Solution-REA-Audit-R5.md`, auditing `5f6ce31`)
- **Historical Audit Reports Preserved Untouched:** `MCP-Solution-REA-Audit-R3.html`, `MCP-Solution-REA-Audit-R4.md`, `MCP-Solution-REA-Audit-R5.md`
- **Live Dataverse Status:** `PENDING LIVE SANDBOX` (no mutations executed against any real Dataverse org)
- **Final Engineering Verdict:** **`READY FOR PR — LIVE VERIFICATION PENDING`**

---

## Independent Assessment & Decisions (`R5-01` → `R5-09`)

| ID | Decision | Real-World Impact | Technical Justification & Evidence |
| :--- | :--- | :--- | :--- |
| **R5-02** | **FIXED** | **High** — Real functional bug on transient activation failure + retry | `EnterpriseConfigReplayHelper.cs` (`ReplayTableRecords` L431-L515, `ReplayEnterpriseConfigBundle` L541-L624, `ActivateParentRecords` L642-L674): tracks `VerifiedExistingIds` from `IdMapStore` for `sla`, `routingrule`, and `convertrule`. On retry, reads target `statecode` and calls `SetStateRequest` ONLY if still Draft/inactive (`0` extra mutations if already Active; unrelated collided target records never activated; child failure/collision still blocks activation). Covered by `Phase8Round5_R5_02_ActivationRetryOnDraftParents_And_ZeroMutationsWhenAlreadyActive` and `ReaRound5_R5_02_R5_03_R5_04_R5_07_...` (`Create=1, SetState=2`, `progress=done` only after activation succeeds). |
| **R5-03** | **FIXED** | **Low–Medium** — Defensive validation for hand-edited/stale `manifest.json` | `SolutionReaOperations.cs` (`ValidateMutationPreflightGuard` L1261-L1275): strictly requires `targetExistedAtPreflight` and `allowReuseUnmanaged` to be present JSON booleans (`True`/`False`); rejects missing or string `"true"` with instructions to re-run `rea_preflight`. Preserves valid workflow (`rea_preflight` before target exists → create target → deploy). Covered by `ReaRound5_R5_02_R5_03_R5_04_R5_07_...`. |
| **R5-04** | **FIXED** | **Medium** — Prevents silent overwrite of malformed `progress.json` or missing `id-map.json` | `SolutionReaOperations.cs` (`TryInspectProgressBatch` L1414-L1475, `ValidateMutationPreflightGuard` L1240-L1242, `RunReplayConfigAsync` L1050-L1057): rejects non-object `batches`, non-string/unknown `status`, and missing `id-map.json` when `progress.json` already recorded `done`/`partial`/`checkpoint_failed`. Validated across all 4 mutating routes before writes. Covered by `ReaRound5_R5_02_R5_03_R5_04_R5_07_...`. |
| **R5-07** | **FIXED** | **Low** — Hand-tampered JSON only, fixed cheaply with 25-line reader | `GuidPreservationHelper.cs` (`IdMapStore.HasDuplicateJsonProperties` L378-L411, `ParseJson` L285-L286) & `SolutionReaOperations.cs` (`ValidateMutationPreflightGuard` L1234, `TryInspectProgressBatch` L1437): lightweight `Utf8JsonReader` check rejects duplicate JSON property names in `id-map.json`, `manifest.json`, and `progress.json` with zero impact on valid v1/v2 files. Covered by `ReaRound5_R5_02_R5_03_R5_04_R5_07_...`. |
| **R5-01** | **ACCEPTED LIMITATION** (+ pre-I/O path check **FIXED**) | **Very Low** — Artificial simultaneous failure of both local checkpoint files | Added practical pre-I/O checks rejecting `Directory.Exists(effectiveIdMapPath)` (`SolutionReaOperations.cs` L1045) and `Directory.Exists(progressPath)` (`TryInspectProgressBatch` L1428) before any Dataverse `Create`. If local disk fills up or OS crashes *after* Dataverse generates a new GUID and *both* `id-map.json` and `progress.json` fail to write, the tool returns `Partial` (`IsError=true`, `recoveryInstructions`) and the developer reconciles manually on target. A distributed WAL/transaction journal is unnecessary overengineering for a local developer tool. |
| **R5-05** | **DEFERRED — LOW PRIORITY** | **Very Low** — Single-developer / single-agent local workflow | Standard Solution REA uses one AI agent and one checkpoint directory per run. Documented **single-writer checkpoint requirement** in `solution_rea_guide.md` L22. Multi-process locking / revision frameworks are out of scope. |
| **R5-06** | **PENDING LIVE SANDBOX** | **Low (Unverified)** — Static hypothesis; Dataverse `ImportSolution` upserts by component identity | `MiniSolutionImporter` retains confirmation, dry-run, managed target protection, membership readback, temp solution cleanup safety, and `ImportJobId` reporting. Building a new reconciliation engine without live Dataverse evidence would be overengineering; verify on live sandbox. |
| **R5-08** | **PENDING LIVE SANDBOX** | **Low (Unverified)** — Blanket blocking of `queue`/`template` would cause false positives | `ManagedParentTables` stays scoped to true parent-child ownership (`sla`, `routingrule`, `convertrule`). `queue`/`template` are remapped whenever present in `IdMapStore` and blocked when collided in-batch, while legitimate pre-existing OOB/shared queues and templates remain usable. Verify real tenant relationships on live sandbox. |
| **R5-09** | **FIXED** (Targeted) | **Low** — Test quality | Added targeted E2E and unit tests with `SdkMutationCounters` covering every confirmed fix (`R5-01` pre-check, `R5-02` activation retry + active rerun, `R5-03` manifest booleans, `R5-04` progress schema + missing IdMap, `R5-07` duplicate keys). Avoided ceremonial refactoring of unrelated test assertions. |

---

## Prompt & Guide Synchronization
- Updated `v5/DynamicsCrm.DevKit.Cli/Mcp/Resources/Instructions/solution_rea_guide.md` (L22) so documentation accurately matches code:
  - Clarified **single-writer workflow** (one REA session per checkpoint directory) and manual recovery when both checkpoint files fail after target writes.
  - Distinguished **full-table `rea_replay_config`** (explicit non-bypassable interactive approval) from **mini-solution deploys** (`rea_canvas_app`, `rea_pcf`, `rea_connector` using the configured MCP confirmation policy).

---

## Build & Test Results (Step 8)

| Command | Passed | Failed | Skipped | Total | Duration | Warnings / Notes |
| :--- | ---: | ---: | ---: | ---: | :--- | :--- |
| `dotnet build ...Cli.csproj --no-restore` | — | 0 errors | — | — | — | 125 baseline `NU1801` warnings (0 new) |
| Focused REA + Invariants Regression Suite | **333** | **0** | **0** | **333** | `8 s` | +2 new test methods, 0 regressions |
| `SolutionReaEndToEndMcpTests` (`--no-build`) | **17** | **0** | **0** | **17** | `3.77 s` | +1 new E2E test method, 0 regressions |
| Full CLI Unit Test Suite (`COLUMNS=120 LINES=40 --no-build`) | **10,656** | **2** | **2** | **10,660** | `2 m 2 s` | **0 new regressions**; 2 baseline `CodeSignerProcessGapCoverageTests` |

- **Known baseline failures (2 — unrelated to Solution REA):**
  - `CodeSignerProcessGapCoverageTests.EnsureToolInstalledAsync_BothInstallsFail_ReportsManualHint`
  - `CodeSignerProcessGapCoverageTests.SignDllAsync_InstallerFails_ReturnsInstallError`
- **Known baseline skipped (2 — Windows-only):** `ScaffoldedPluginAndTestExecuteOnNet462`, `GenerateKeyBlob_RoundTripsThroughCspImport`.
