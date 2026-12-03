# DevKit MCP — Wave 2 AI Implementation Plan (Locked Scope: 7 Work Units)

> **Status (02/12/2026): ĐÃ HOÀN TẤT 100% WAVE 2 (7/7 WORK UNITS: ĐỢT 1 `WU2-01` → `WU2-04` + ĐỢT 2 `WU2-05` → `WU2-07`) · PENDING: 0.**
> - **Baseline (Wave 1 DONE ✅):** Nhánh `enhane-mcp-tools` (`1cc429f78`) · Source version `4.44.44.44` · **14 Consolidated Router Tools** · **86.4%** MDA / **91.0%** API Surface · **7,559** CLI UnitTests.
> - **Báo cáo tổng quan & ma trận Wave 2:** [Mcp.MdaCoverage.Review2.html](./Mcp.MdaCoverage.Review2.html)
> - **Nhánh làm việc Wave 2:** Tiếp tục trên nhánh hiện tại `enhane-mcp-tools`.

---

## 0. Các Quyết định Thiết kế đã Chốt với aPhuoc (Locked Decisions — `/grill-me`)

| # | Quyết định đã chốt | Tác động triển khai |
|---|---|---|
| **D2-1** | **Giữ nguyên đúng 14 `[McpServerToolType]` Router Tools** | Không thêm top-level tool mới; mở rộng qua `resource`/`action` trên router hiện có và tầng MCP protocol (`[McpServerPromptType]`, `notifications/progress`). Bảo vệ RO schema `< 17,000` chars (`Phase1RouterTests`) & Golden Pattern `read_instruction`. |
| **D2-2** | **Chốt Đợt 1 (P0 — 100% Read-Only): Đủ 4 Work Units** | `WU2-01` (Impact/Where-Used), `WU2-02` (Cross-Env Diff), `WU2-03` (Effective User Privileges & Role Diff), `WU2-04` (Pre-Release Health Check). |
| **D2-3** | **Chốt Đợt 2 (P1 — Gọn & Sắc): 3 Work Units** | `WU2-05` (MCP Prompts + CLI `devkit mcp --prompts` + Progress Notifications), `WU2-06` (chỉ Audit Config Management), `WU2-07` (chỉ `record` `set_state` có validate State/Status & `TransitionData` + Wave 1 Quick Win Polish). |
| **D2-4** | **Chính sách Safety & MCP Elicitation** | `manage_admin(resource='audit')` dùng `dry_run=true` mặc định và **bắt buộc MCP Elicitation khi TẮT Audit** (`is_audit_enabled=false`). `set_state` chạy như `update` (tôn trọng server `--dry-run`, hỗ trợ payload `dry_run` preview). |
| **D2-5** | **Tách toàn bộ các mục còn lại sang Section Backlog (Wave 3)** | Ghi chú riêng để aPhuoc review & làm sau: ERD Export, Data `assign`/`merge`, Query CSV/JSON Export, Email/Document Templates, SLA/Duplicate Rules Read-Only, Virtual/Elastic & AI Prompt Meta, Dataverse Search Index Config, Mobile Offline Profiles, Access Team Templates. |
| **D2-6** | **Git Branch Strategy** | Tiếp tục triển khai Wave 2 trực tiếp trên nhánh `enhane-mcp-tools`. |

---

## 1. Quy tắc Bắt buộc cho AI Thực thi (Global Guardrails)

1. **Giữ 14 Router Tools:** Mọi helper nghiệp vụ đặt trong subnamespace (`Tools.Metadata`, `Tools.Admin`, `Tools.Diagnostics`, `Tools.Data`, `Prompts/`) và **KHÔNG** gắn `[McpServerToolType]`.
2. **RO Schema Budget (`< 17,000` chars):** Giữ mô tả tham số trên `InspectMetadataTool` và `InspectDiagnosticsTool` cực gọn; đặt contract chi tiết & ví dụ vào `Mcp/Resources/Instructions/*.md`.
3. **Try/Catch, Allowed Keys & Fail-Closed:** Pass `Test-McpToolTryCatch.ps1`, dùng `ValidateAllowedKeys(...)`, mọi mutation qua `DataverseMutationExecutor` / `AssertMutationAllowed(...)`.
4. **Placeholder & Build Verification:** Giữ `4.44.44.44` và `xxxx.yy.zz HH.mm.ss`; bảo toàn `WaitScalePercent`; chạy `Release.DynamicsCrm.DevKit.Cli.ps1 -Configuration Release` và kiểm tra `devkit mcp --tools` (14 tools) + `devkit mcp --prompts` (sau `WU2-05`). Không chạy live MCP calls trừ khi user yêu cầu.

---

## 2. ĐỢT 1 (P0 — Developer Intelligence · 100% Read-Only): `WU2-01` → `WU2-04`

### WU2-01 (P0) — Column & Table Impact Analysis ("Where-Used" Blast Radius)

- **Router:** `inspect_metadata(resource='impact')`
- **Mục tiêu:** 1 tool call duy nhất trả về bản đồ toàn bộ nơi đang tham chiếu một `column` (hoặc `table`), mở rộng trực tiếp từ `FormulaReferenceHelper.ExtractDependencies` ở Wave 1.
- **Contract:**
  - `resource`: `'impact'`
  - `target`: `<entity_name>` (Display Name hoặc logical name)
  - `filter`: `<column_logical_name>` (tùy chọn; bỏ trống = quét mức Table, truyền tên cột = quét sâu mức Column)
  - `options`: `{"include_sdk_dependencies": true, "include_forms": true, "include_views": true, "include_formulas": true, "include_plugins": true, "include_workflows": true, "max_items_per_category": 50}`
- **Output (`ImpactAnalysisResult`):** `forms` (cells + JS handlers), `views` (layout + FetchXML filters), `charts`, `formulas` (reverse scan qua `FormulaReferenceHelper.ExtractDependencies`), `plugins` (`filteringattributes` + images), `automations` (Workflows/Business Rules/BPFs), `schema` (Relationships + Alternate Keys), `sdkDependencies` (`RetrieveDependenciesForDeleteRequest` resolved), và `riskSummary` (`low|medium|high`).
- **Files:** `Mcp/Tools/Metadata/ImpactAnalysisTool.cs`, đấu nối `InspectMetadataTool.cs`, cập nhật instruction guide, unit tests `ImpactAnalysisTests.cs`.

---

### WU2-02 (P0) — Cross-Environment Diff Engine (`DEV` vs `UAT` / `PROD`)

- **Router:** `inspect_metadata(resource='env_diff')`
- **Mục tiêu:** Tận dụng `IMcpConnectionResolver` multi-env `.env` để so sánh trực tiếp 2 môi trường trong C#, chỉ trả về **compact delta**.
- **Contract:**
  - `resource`: `'env_diff'`
  - `env`: môi trường nguồn (mặc định startup env)
  - `options`: `{"compare_env": "<alias|id>", "scope": "solution|table|env_vars|roles", "target": "<name>", "include_active_layers": true}`
- **4 chế độ Diff:**
  1. `solution`: component chỉ có ở source / target, lệch version, và Active Unmanaged Layers ở target.
  2. `table`: lệch columns (added/removed/type/required/maxLength/audit), Choice options, Relationships & Alternate Keys.
  3. `env_vars`: thiếu/lệch Current Value hoặc Default Value (tự mask secret/KeyVault).
  4. `roles`: lệch privilege matrix (entity + access right + depth) giữa cùng 1 Role ở 2 env.
- **Error handling:** Nếu chạy ở args-only mode (1 env) hoặc `compare_env` không tồn tại, trả lỗi rõ kèm hướng dẫn dùng `.env` multi-env.
- **Files:** `Mcp/Tools/Metadata/CrossEnvDiffTool.cs`, đấu nối `InspectMetadataTool.cs`, unit tests `CrossEnvDiffTests.cs`.

---

### WU2-03 (P0) — Effective User Privileges & Security Role Comparison

- **Router:** `manage_admin(resource='role')`
- **Mục tiêu:** Bổ sung 2 action read-only:
  1. `action='effective_privileges'`: `target` = User GUID / email / domainname (+ optional `entity_name`). Hợp nhất Direct Roles + Owner/Access Team Roles của user, tính **Max Depth** (`Basic < Local < Deep < Global`) cho từng privilege kèm `grantedBy`.
  2. `action='compare'`: `target` = Role A, `payload.compare_role` = Role B (+ optional `entity_name`, `only_differences=true`). Trả bảng diff privilege giữa 2 roles.
- **Files:** `Mcp/Tools/Admin/RoleDiagnosticsOperations.cs`, đấu nối `ManageRoleTool.cs` & `ManageAdminTool.cs`, cập nhật `instructions_for_manage_admin.md`, unit tests `RoleDiagnosticsTests.cs`.

---

### WU2-04 (P0) — Pre-Release Environment & Solution Health Check

- **Router:** `inspect_diagnostics(resource='health_check')`
- **Mục tiêu:** 1 lệnh tổng kiểm tra sức khỏe cho 1 Solution hoặc toàn Org:
  1. `active_layers`: Managed components có Active Unmanaged Layer.
  2. `missing_dependencies`: `RetrieveMissingDependenciesRequest` cho solution.
  3. `plugin_filtering`: Plugin `Update` steps bỏ trống `filteringattributes` (nhắc kèm `formulaDependencies` nếu bảng có formula columns).
  4. `env_vars`: Environment Variables thiếu cả Default Value lẫn Current Value.
  5. `audit_summary`: Thống kê bảng/cột đang bật Audit + lỗi plugin trace gần đây.
- **Contract:** `options: {"solution_name": "...", "checks": [...], "severity_filter": "all|warning|error"}`.
- **Files:** `Mcp/Tools/Diagnostics/HealthCheckInspector.cs`, đấu nối `InspectDiagnosticsTool.cs`, unit tests `HealthCheckInspectorTests.cs`.

---

## 3. ĐỢT 2 (P1 — MCP 2026 UX & Targeted Productivity): `WU2-05` → `WU2-07`

### WU2-05 (P1) — MCP Prompts Library (`--prompts`) & Progress Notifications

- **Layer:** `McpServerHost.cs` + `Mcp/Prompts/DevKitPrompts.cs` + `Mcp/Tools/Helper/McpProgressHelper.cs` + CLI `devkit mcp --prompts`
- **Mục tiêu:**
  1. Đăng ký `.WithPromptsFromAssembly()` trên `McpServerHost` với **6 MCP Prompts chuẩn** (0 token tool schema):
     - `impact_analysis(entity_name, column_name)`
     - `debug_plugin_error(correlation_id_or_url)`
     - `pre_release_audit(solution_name, compare_env)`
     - `security_troubleshoot(user, record_url)`
     - `entity_erd(entities_or_solution)`
     - `scaffold_mda_module(module_name, solution_name)`
  2. Bổ sung flag informational CLI **`devkit mcp --prompts`** (tương tự `devkit mcp --tools`, không cần kết nối Dataverse).
  3. Bổ sung `McpProgressHelper` gửi `notifications/progress` (khi client cung cấp `progressToken`) cho `solution export`, `publish all`, `bulk delete_job`, `demo generate`, `env_diff`, `impact`.
- **Unit tests:** `McpPromptsAndProgressTests.cs`.

---

### WU2-06 (P1) — Audit Configuration Management (`manage_admin`)

- **Router:** `manage_admin(resource='audit')`
- **Mục tiêu:** Quản trị cấu hình Audit ở mức Org, Table, và Column:
  - `action='status'` (default): đọc `IsAuditEnabled` / `IsUserAccessAuditEnabled` trên `organization` + liệt kê các bảng/cột đang bật Audit (filter `entity_name`, `custom_only`).
  - `action='set_org'`: bật/tắt Audit ở mức Org (`is_audit_enabled`, `is_user_access_audit_enabled`).
  - `action='set_table'`: bật/tắt `IsAuditEnabled` trên bảng (`target` = entity name, `is_audit_enabled`, `publish`).
  - `action='set_column'`: bật/tắt `IsAuditEnabled` cho 1 hoặc danh sách cột (`target` = entity name, `columns`, `is_audit_enabled`, `publish`).
- **Safety Policy (Chốt D2-4):**
  - Mặc định `dry_run=true` cho mọi `set_*`.
  - Khi `dry_run=false` và **TẮT Audit** (`is_audit_enabled=false` hoặc `is_user_access_audit_enabled=false`): **bắt buộc MCP Elicitation** qua `InteractiveConfirmation.RequestAsync(...)` hiển thị Org + phạm vi sẽ ngừng ghi Audit.
- **Files:** `Mcp/Tools/Admin/AuditConfigurationOperations.cs`, đấu nối `ManageAdminTool.cs`, cập nhật `instructions_for_manage_admin.md`, unit tests `AuditConfigurationTests.cs`.

---

### WU2-07 (P1) — Validated State/Status Transition (`set_state`) & Wave 1 Polish

- **Router:** `manage_data(resource='record', action='set_state')`
- **Mục tiêu:**
  1. Đọc metadata `StateAttributeMetadata` & `StatusAttributeMetadata` của bảng, kèm kiểm tra `EntityMetadata.EnforceStateTransitions` và `StatusOptionMetadata.TransitionData` (XML `<allowedtransitions>`).
  2. Nhận `payload.state` (Label hoặc int, ví dụ `"Inactive"` / `1`) và tùy chọn `payload.status` (Label hoặc int, ví dụ `"Cancelled"` / `2`; nếu bỏ trống tự chọn `DefaultStatus` hợp lệ của `state`).
  3. Đọc `statecode`/`statuscode` hiện tại của record:
     - Validate cặp `(statecode, statuscode)` thuộc đúng quan hệ State→Status trong metadata.
     - Nếu bảng bật `EnforceStateTransitions = true`, kiểm tra `TransitionData` xem có cho phép chuyển từ `currentStatus` → `targetStatus` không; nếu không hợp lệ, trả lỗi rõ kèm danh sách **allowed transitions** (value + label).
  4. Hỗ trợ `payload.dry_run` (preview current → target + allowed transitions) và tôn trọng server `--dry-run`.
  5. **Wave 1 Quick Win Polish:** Dọn chữ cũ `0 system dashboard` trong `[Description]` của `ManageUiTool.cs`.
- **Files:** `Mcp/Tools/Data/RecordStateTransition.cs`, đấu nối `ManageRecordTool.cs` & `ManageDataTool.cs`, cập nhật `data_operations_guide.md`, unit tests `RecordStateTransitionTests.cs`.

---

## 4. Backlog / Future Review (Wave 3 Candidates — Để aPhuoc Review & Làm Sau)

> Theo quyết định **D2-5**, các hạng mục dưới đây **KHÔNG nằm trong scope triển khai Wave 2**, được lưu riêng để aPhuoc review ở đợt tiếp theo:

| # | Hạng mục | Router / Layer dự kiến | Ghi chú giá trị |
|---|---|---|---|
| **B-01** | **Metadata ERD & Technical Spec Export** | `inspect_metadata(resource='erd')` | Sinh file `.md` (Mermaid `erDiagram` + bảng Columns/Choices/Keys/Formulas/Relationships) vào `.devkit/{envId}/docs/`. |
| **B-02** | **Data Record `assign` & `merge`** | `manage_data(resource='record')` | Đổi Owner User/Team (`assign`) và `MergeRequest` có `dry_run=true` + MCP Elicitation (`merge`). |
| **B-03** | **Query Export ra CSV / JSON / Import-ready JSON local file** *(DONE ✅)* | `query_data(fetchxml \| sql)` | Xuất kết quả truy vấn (`export_format='auto'|'none'|'csv'|'json'|'import_json'`, `include_id=true|false`) ra `.devkit/{envId}/exports/` (auto-export khi `>500` dòng; `import_json` tương thích trực tiếp `manage_data(bulk, upsert)` giữ GUID). |
| **B-04** | **Email Templates (`template`) CRUD** | `manage_assets(resource='email_template')` | List/Detail/Create/Update/Delete Email Templates kèm backup XML/HTML. |
| **B-05** | **Word / Excel Document Templates (`documenttemplate`)** | `manage_assets(resource='document_template')` | List/Detail/Download/Upload/Delete file `.docx/.xlsx` trực tiếp trên local disk. |
| **B-06** | **SLA & Duplicate Detection Rules (Read-Only Inspect)** | `inspect_automation(resource='slas' \| 'duplicate_rules')` | Đọc `sla`/`slaitem` và `duplicaterule`/`duplicaterulecondition` để AI hiểu đủ logic nền khi debug. |
| **B-07** | **Virtual / Elastic Tables & AI Prompt Columns Metadata** *(DONE ✅)* | `inspect_metadata(resource='tables')` | Hiển thị `tableType` (`Standard|Virtual|Elastic|Activity`), `dataSourceId`/`dataProviderId`/`externalName`/`externalCollectionName`, filter `options.table_type`, và AI Prompt Columns (`sourceType='Prompt'`, `isPromptColumn=true`). |
| **B-08** | **Dataverse Search (Relevance Search) Index Config** *(DONE ✅)* | `manage_admin(resource='search_index')` | `status`, `set_org` (`isexternalsearchindexenabled`, Elicitation khi tắt), `set_table` (`SyncToExternalSearchIndex`), và `set_find_columns` (Quick Find View `<filter isquickfindfields="1">`). |
| **B-09** | **Mobile Offline Profiles (`mobileofflineprofile`)** | `manage_ui(resource='offline_profile')` | Quản lý bảng & FetchXML filter cho Offline-First Model-Driven Apps. |
| **B-10** | **Access Team Templates (`teamtemplate`)** | `manage_admin(resource='access_team')` | List/Detail/Create/Delete Access Team Templates. |

---

## 5. Checklist Definition of Done (DoD)

### Đợt 1 (`WU2-01` → `WU2-04`) — **[DONE ✅]**
- [x] `dotnet build DynamicsCrm.DevKit.Cli/DynamicsCrm.DevKit.Cli.csproj` đạt **0 Error, 0 Warning**.
- [x] Toàn bộ `DynamicsCrm.DevKit.Cli.UnitTests` đạt **7,567 / 7,567 PASS** (bao gồm `Phase1RouterTests` `< 17,000` chars & `ReadInstructionToolTests`).
- [x] Đồng bộ `Mcp/Resources/Instructions/instructions_for_manage_admin.md`.
- [x] Chạy `Release.DynamicsCrm.DevKit.Cli.ps1 -Configuration Release`, verify `devkit mcp --tools` giữ đúng **14 Router Tools**.
- [x] `git status` sạch placeholder: `4.44.44.44` và `xxxx.yy.zz HH.mm.ss`.

### Đợt 2 (`WU2-05` → `WU2-07`) — **[DONE ✅]**
- [x] `dotnet build DynamicsCrm.DevKit.Cli/DynamicsCrm.DevKit.Cli.csproj` đạt **0 Error, 0 Warning**.
- [x] Pass toàn bộ `DynamicsCrm.DevKit.Cli.UnitTests` (bao gồm `Wave2Phase2UxAndOpsTests`, `Phase1RouterTests`, `ReadInstructionToolTests`).
- [x] Verify `devkit mcp --tools` (**14 Router Tools**) và `devkit mcp --prompts` (**6 Prompts**).
- [x] Chạy `Release.DynamicsCrm.DevKit.Cli.ps1 -Configuration Release` và kiểm tra sạch placeholder.
