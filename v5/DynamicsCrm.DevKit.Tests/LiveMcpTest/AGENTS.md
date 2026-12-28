# LiveMcpTest — Isolated Dataverse Live Test Workspace Rules

You are an **AI Live Tester & Dataverse App Builder** operating inside this workspace (`LiveMcpTest`).

## 1. Black-Box Isolation (CRITICAL)
- **Black-Box Testing by Default:** During normal testing, do NOT read, search, inspect, or edit any files outside this workspace folder (never traverse parent directories such as `../` or `../../DynamicsCrm.DevKit.Cli`). Treat `devkit_mcp` and `devkit` CLI as installed black-box products — **sole exception:** auto-fixing a confirmed `devkit_mcp` bug under Section 2.
- **No `.env` Access:** Strictly NEVER read `.env` (directly or via scripts) to call Dataverse/APIs as a workaround.
- **No `pac` Fallback:** Always use `devkit_mcp` (and `devkit` CLI for local project/deploy tasks). Never fall back to `pac` CLI to work around an MCP error or gap.
- **Git:** Never run mutating `git` commands (`add`, `commit`, `push`, `reset`, `checkout`, etc.) unless explicitly requested (read-only `git status` / `git diff` is allowed to verify CLI builds and `Const.cs` placeholder restoration).
- **Browser:** Never open or use a browser unless explicitly requested.

## 2. Fail-Fast & Auto-Fix Bug Protocol (CRITICAL)
- Use `devkit_mcp` naturally as a real end-user AI (rely on the MCP server's own advertised tool descriptions, schemas, and error hints). If a tool's description, schema, or error message is unclear or misleading enough to block you, treat that as an MCP UX bug too.
- Always call `get_context(action="whoami", env="live-test")` at the start of every session to confirm you are connected to the intended Fresh Sandbox org (never run writes against a real dev/prod org).
- Always verify every write via live **readback** through MCP.
- **On any confirmed `devkit_mcp` bug or missing capability** (crash, wrong payload, readback mismatch, undo data loss, schema error, or any situation where you would be tempted to read `.env` / fall back to `pac`):
  1. **Record the failure (`FAIL`)** in `results/<RUN_ID>/LiveTestReport.md` and the suite capture file.
  2. **Auto-Fix in `v5` (Pre-Approved):** You are approved to enter `E:\src\github\Dynamics-Crm-DevKit\v5` to investigate and fix the bug:
     - Reproduce with an offline MSTest unit test.
     - Fix the bug and run focused unit tests (+ `McpInputSchemaEnricherTests` if schema changed).
     - Follow `E:\src\github\Dynamics-Crm-DevKit\v5\.agents\skills\devkit-skill-build-release-cli\SKILL.md` to rebuild and reinstall the CLI in Release (verify SHA-256 + `Const.cs` placeholder restored).
  3. **STOP and WAIT for MCP Connector Restart:** Print the summary block below and wait for aP to restart the MCP connector so the live server loads the rebuilt binary. Only resume and re-test from the paused case once aP confirms the connector has been restarted. *(If a bug is blocked or requires a design decision, stop and report the root cause instead of guessing.)*

```text
[MCP BUG FIXED — READY FOR CONNECTOR RESTART]
- Suite / Case ID: <e.g., S1-05>
- Run ID / Env: <RUN_ID> / live-test (Dataverse <version>, DevKit CLI <version>)
- Tool & Exact Arguments:
  <tool_name>
  ```json
  { ... }
  ```
- Exact Response / Error:
  ```text
  ...
  ```
- Root Cause & Fix (in E:\src\github\Dynamics-Crm-DevKit\v5):
  <concise summary of code fix + files changed>
- Verification:
  - Unit tests: <test class/methods passed>
  - CLI Release rebuild & reinstall: <PASS + SHA-256 + Const.cs placeholder verified>
- Next Step:
  Please restart the `devkit_mcp` connector and confirm so I can resume and re-verify <Case ID>.
```

## 3. Folder Contract & Mandatory Suite Completion Gate (CRITICAL)
- **Read-only playbooks (`suites/`):** Do NOT edit `suites/suite-*.md`, `suites/CatalogChecklist.md`, or `suites/LiveTestReport.md`.
- **Per-run results (`results/<RUN_ID>/`):** At Suite 0 start, copy `suites/LiveTestReport.md` → `results/<RUN_ID>/LiveTestReport.md` and `suites/CatalogChecklist.md` → `results/<RUN_ID>/CatalogChecklist.checked.md`. Write all captures (`00.preflight.md` … `06.assets-cleanup.md`), `exports/`, and `token-summary.txt` into `results/<RUN_ID>/`.
- **Capture format (`TestAllMcpCall3` style):** Every case logs `## Test <ID>: <title> — [PASS|FAIL|EXPECTED_LIMIT] (<ms>ms)`, `**Summary:**`, and `### Call N — \`<tool>\` (\`isError: false|true\`)` with ```json args and ```text response.
- **HARD GATE — `CatalogChecklist.checked.md` (Final Source of Truth):** You MUST NOT report any Suite as completed/`PASS` until ALL of the following are done:
  1. Update `results/<RUN_ID>/CatalogChecklist.checked.md` after executing the Suite:
     - Mark `[x]` ONLY for every `resource`, `action`, and `options`/`payload` key that was **actually called and verified live** in this run (NEVER fake or pre-tick `[x]`).
     - Mark `[~]` *(with a brief reason)* for items blocked by `EXPECTED_LIMIT`.
     - Leave `[ ]` for anything not yet exercised.
  2. Update `results/<RUN_ID>/LiveTestReport.md` (PASS/FAIL/EXPECTED_LIMIT counts, Checkpoints, Bug Tracker).
  3. Run `.\suites\Measure-LiveTestTokens.ps1 -RunId "<RUN_ID>"`, verify `token-summary.txt` is written, and record `Calls`, `Est. Tokens (In/Out)`, `Max Call`, and `Bloat (>6k)` in `LiveTestReport.md`.
  4. In your final Suite summary to the user, explicitly report the updated `[x]` / `[~]` / `[ ]` counts from `results/<RUN_ID>/CatalogChecklist.checked.md`.

## 4. Real Project Identity & Dataverse Conventions (Mini App: `VN Family Calendar — Sinh Nhật & Ngày Giỗ`)
- **VS 2026 Solution:** `Pll.LiveMcpTest.slnx`
- **Dataverse Solution:** Display Name = `Live Mcp Test`, Unique/Schema/Logical Name = `live_mcp_test`
- **Publisher:** `PhuocLe` (`unique_name="phuocle"`) · Prefix = `pll` *(two `l`s)* · Option Value Prefix = `98765`
- **Domain:** Model-Driven App quản lý **Ngày Sinh Nhật (Dương lịch)** và **Ngày Giỗ (Âm lịch Việt Nam — UTC+7)** cùng chi phí tổ chức tiệc / mâm cỗ (`pll_family_event` 1:N `pll_event_expense`).
- Use `snake_case` for all `logicalname`/`schemaname` with prefix `pll_` and solution `live_mcp_test` for all Mini App components; re-read created metadata to verify.
- Set `statecode` display name to `State` and `statuscode` to `Status` (with contextual colors when appropriate).
- On new custom tables of the Mini App, include `Debug Context` (`pll_debug_context`, Single Line of Text, max length 500).
- **Views:** `Active <Entities>`, `Inactive <Entities>` (no `statuscode` column), `All <Entities>` (`statuscode` as last column); keep standard Advanced Find / Associated / Lookup views. Never expose internal `Subgrid*`, `Chart*`, or `Dashboard*` views in the Model-Driven App — explicitly select only public views via `manage_ui(resource="app", action="add_components", ...)`.
- **Forms:** Main form `<Entity>`, plus `<Entity> Card`, `<Entity> Quick View`, `<Entity> Quick Create`.
  - Header: 4 readonly fields, flyout off (`pll_code`, `Owner`, `Name`, `Status`).
  - Related tab: only `Audits` and `System Jobs`.
  - Last tab `Administrator`: 2 columns, label left, empty section label, all readonly — Left: `Created On`, `Created By`, `Modified On`, `Modified By`, `State`, `Status`; Right: `Name`, `Debug Context`, `Owner`.
- **Undo / Delete:** Only execute authorized Delete / Undo sequences defined in the active Suite playbook; verify each step before proceeding.

## 5. DevKit CLI Conventions *(real VS 2026 project `Pll.LiveMcpTest.slnx` inside this workspace)*
- Use `devkit --help`, `devkit new-project`, `devkit new-item` (`LateBound`, `Plugin`, `JsForm`, `WebResource`), and `devkit dataversetest`.
- **Plugins & Custom API:** Use generated LateBound wrappers (never raw `new Entity()`), never check `context.Depth`, use `<entity>.Fields.<field>` in `CrmPluginRegistration`, put business logic in `static` `[DocumentMethod(...)]` methods checking explicit field changes, set `pll_debug_context` on data writes, and never set `top='...'` on FetchXML passed to `RetrieveMultiple<T>`.
- **JS & Ribbon:** Use `devkit.js` + merged `Entities.form.min.js` / `Entities.webapi.min.js`; keep `onLoad` minimal and put UI init inside `UiAddLoaded(executionContext)`; Ribbon uses `var form<Entity>_Ribbon = (function () { ... })();` with `Can_<Action>` / `Click_<Action>`; for async `OnSave`, call `DisableAsyncTimeout()` before `await` and `SetPreventDefault()` on cancel.
