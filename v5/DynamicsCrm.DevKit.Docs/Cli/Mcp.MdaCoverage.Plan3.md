# DynamicsCrm.DevKit MCP — Wave 3 Implementation Plan (Plan 3)

> **Tài liệu đối chiếu:** [Mcp.MdaCoverage.Review3.html](./Mcp.MdaCoverage.Review3.html)  
> **Trạng thái hiện tại (Baseline):** Level **4.5 / 5** (Tier 1 Enterprise Pro-Dev MCP)  
> - **14 Consolidated Router Tools** · **6 Built-in MCP Prompts** · **16 `docs://`/`schema://` Resources**  
> - **SDK:** `ModelContextProtocol 2.4.0` (Latest) · `Microsoft.PowerPlatform.Dataverse.Client 1.2.27` (Latest)  
> - **Kiểm chứng:** `7,585 / 7,585` CLI Unit Tests PASS · `78 / 78` Live Dataverse Cases PASS (`~91%` live action coverage)

---

## 1. Đánh giá vị thế ("Level") hiện tại

| Trục năng lực | Mức đạt hiện tại | So sánh hệ sinh thái (2025–2026) |
|---|---:|---|
| Core MDA Authoring (Schema, FormXML AST, View, Chart, Dashboard, Theme, App, Ribbon/Command, Report, WebResource, Custom API) | **~98–100%** | Vượt xa Microsoft Official Dataverse MCP (`/api/mcp` chỉ dừng ở ~7–10 tool data/table cơ bản). |
| Pro-Dev Intelligence (Impact/Where-Used, Cross-Env Diff, Health Check, Effective Roles, Role Diff/Restore) | **~95%** | Dẫn đầu — hầu hết community server trên GitHub chưa có phân tích tác động & diff chéo môi trường. |
| Data Migration & Query (FetchXML, SQL, Search, Export CSV/JSON/`import_json`, Bulk Upsert giữ GUID, Bulk Delete Async, File/Image) | **~95%** | Khép kín round-trip Export → Import giữ GUID mà không tràn context LLM. |
| Governance & Safety (Multi-env `.env` dry-run, System Admin gate, MCP Elicitation, Auto-Backup/Undo) | **~98%** | Mạnh hơn mặt bằng chung community servers (67–290 flat tools, ít guardrail). |
| ALM & Enterprise Logic (Solution Import, Connection Refs, SLA, Duplicate Rules, Templates, Offline Profiles) | **~55%** | **Khoảng trống lớn nhất cần khép kín ở Wave 3.** |
| MCP 2.0 Protocol (Prompts, Elicitation, Progress, Structured Output, Streamable HTTP) | **~85%** | Đã đạt chuẩn `stdio` 2026; còn tùy chọn **Streamable HTTP** cho remote/container. |

---

## 2. Nguyên tắc khóa kiến trúc Wave 3

1. **Giữ nguyên đúng 14 Consolidated Router Tools** — không thêm top-level tool mới; mọi tính năng đi qua `resource`/`action` trên router phù hợp.
2. **Giữ ngân sách Read-Only schema `< 17,000` chars** (`Phase1RouterTests` phải xanh 100%).
3. **Safe-by-Default:** `dry_run = true` mặc định cho mọi mutation rủi ro cao (`solution import`, `connection_ref bind`, `delete`), System Admin gate và MCP Elicitation khi ghi đè/phá hủy.
4. **Kiểm chứng bắt buộc:** Unit Tests (`0 Warning, 0 Error`) + Rebuild Release CLI (`devkit-skill-build-release-cli`) + Live Test trên `mcp-0` ghi vào `TestAllMcpCall3/`.

---

## 3. Kế hoạch 6 Work Units (Chia 3 Đợt)

### Đợt 1 — P0: Khép kín ALM & Tầm nhìn Logic Nền (High ROI)

#### `WU3-01` · Solution Import Async & Connection References (`manage_admin`) — **[DONE ✅]**
- **Router & Resources:**
  - `manage_admin(resource='solution', action='import')`
  - `manage_admin(resource='connection_ref', action='list' | 'detail' | 'bind')`
- **Phạm vi kỹ thuật:**
  - `solution import`:
    - Payload: `file_path` (`.zip` local), `overwrite_unmanaged_customizations` (bool, default `true`), `publish_workflows` (bool, default `true`), `holding_solution` (bool, default `false` — Stage for Upgrade), `async` (bool, default `true`), `dry_run` (bool, default `true`).
    - Preview (`dry_run=true`): giải nén đọc `solution.xml` trong bộ nhớ để báo trước `UniqueName`, `Version`, `Managed`, publisher và so sánh với phiên bản hiện có trên org đích.
    - Live (`dry_run=false`): bắt buộc **MCP Elicitation**, dùng `ImportSolutionAsyncRequest` + `McpProgressHelper` báo tiến trình cho tới khi hoàn tất, trả `importJobId` và kết quả chi tiết.
  - `connection_ref`:
    - `list`: liệt kê `connectionreference` (lọc theo `solution_name`, `unbound_only = true|false`).
    - `detail`: xem chi tiết connector (`connectorid`), `connectionid`, và danh sách Cloud Flows đang phụ thuộc.
    - `bind`: gán `connectionid` vào `connectionreference` (`dry_run=true` mặc định).
- **Files dự kiến:** `Mcp/Tools/Admin/SolutionImportOperations.cs`, `Mcp/Tools/Admin/ConnectionReferenceOperations.cs`, `Mcp/Tools/ManageAdminTool.cs`.

#### `WU3-02` · Read-Only Inspection: SLAs & Duplicate Detection Rules (`inspect_automation`) — **[DONE ✅]**
- **Router & Resources:**
  - `inspect_automation(resource='slas')` — list & detail `sla` + `slaitem` (KPI, điều kiện áp dụng, Failure/Warning timing, trạng thái).
  - `inspect_automation(resource='duplicate_rules')` — list & detail `duplicaterule` + `duplicaterulecondition` (lọc theo `entity_name`, trạng thái Published/Unpublished, match criteria).
- **Lợi ích:** Khi AI chạy `debug_plugin_error` hoặc `pre_release_audit`, AI không còn bị mù trước các SLA và Duplicate Detection Rules đang chạy ngầm trên bảng.
- **Files dự kiến:** `Mcp/Tools/Automation/SlaInspector.cs`, `Mcp/Tools/Automation/DuplicateRuleInspector.cs`, `Mcp/Tools/InspectAutomationTool.cs`.

---

### Đợt 2 — P1: Enterprise Assets, Offline-First & Live Coverage ≥96%

#### `WU3-03` · Email/Document Templates & Access Team Templates — *(Deferred by user scope)*
- **Router & Resources:**
  - `manage_assets(resource='template', action='list' | 'detail' | 'create' | 'update' | 'delete' | 'download')`:
    - `kind='email'` (`template` entity — subject/body XML, `templatetypecode`, `ispersonal`).
    - `kind='document'` (`documenttemplate` — Word/Excel templates: `list | detail | download`).
  - `manage_admin(resource='access_team', action='list' | 'detail' | 'create' | 'delete')`:
    - Quản lý `teamtemplate` (Access Team Templates gắn với bảng + quyền `defaultaccessrightsmask`).
- **Files dự kiến:** `Mcp/Tools/Assets/TemplateOperations.cs`, `Mcp/Tools/Admin/AccessTeamOperations.cs`, `ManageAssetsTool.cs`, `ManageAdminTool.cs`.

#### `WU3-04` · Mobile Offline Profiles (`manage_ui`) — **[DONE ✅]**
- **Router & Resources:**
  - `manage_ui(resource='offline_profile', action='list' | 'detail' | 'add_entity' | 'remove_entity' | 'publish')`
- **Phạm vi kỹ thuật:**
  - Đọc và quản lý `mobileofflineprofile` + `mobileofflineprofileitem` (chế độ lọc dữ liệu `recordsownedbyme` / custom FetchXML filter, `selectedentitytypecode`) và publish profile.
- **Files dự kiến:** `Mcp/Tools/Ui/MobileOfflineProfileOperations.cs`, `ManageUiTool.cs`.

#### `WU3-05` · Live Test Coverage Push (`~91%` → `≥96%`) — **[DONE ✅ — 80/80 Live PASS]**
- **Mục tiêu:**
  1. Bật Dataverse Search tạm trên `mcp-0` bằng `manage_admin(search_index, set_org)` để test live `query_data(mode='search')`.
  2. Bổ sung case live cho: cột Calculated/Power Fx (`manage_schema`), `manage_event`/`manage_navigation` (`manage_ui(form)`), `view share/unshare`, và toàn bộ `WU3-01` → `WU3-04`.
  3. Cập nhật bảng tổng hợp `DynamicsCrm.DevKit.Docs/TestAllMcpCall3/README.md`.

---

### Đợt 3 — P2: MCP 2.0 Transport Horizon (Tùy chọn theo nhu cầu)

#### `WU3-06` · Streamable HTTP Transport (`devkit mcp --http`) — *(Deferred by user scope)*
- **Phạm vi kỹ thuật:**
  - Giữ `stdio` làm mặc định 100% tương thích ngược.
  - Thêm chế độ `devkit mcp <instance> --http [--host 127.0.0.1] [--port 8765] [--api-key <token>]` theo chuẩn **MCP 2026 Streamable HTTP**.
  - Bảo mật: mặc định chỉ listen trên loopback (`127.0.0.1`); từ chối khởi động nếu bind ra địa chỉ non-loopback mà không truyền `--api-key`.

---

## 4. Checklist Definition of Done (DoD)

- [x] **Đợt 1 (`WU3-01` + `WU3-02`):** 0 Warning/Error, 100% `DynamicsCrm.DevKit.Cli.UnitTests` PASS (`7,589/7,589`), `Phase1RouterTests` giữ đúng 14 Router Tools & RO schema `< 17,000` chars, test live PASS trên `mcp-0`.
- [x] **Đợt 2 (`WU3-04` + `WU3-05`):** Toàn bộ `TestAllMcpCall3` đạt **80/80 PASS (0 FAIL)**, dọn sạch dữ liệu tạm trên `mcp-0` (`WU3-03` hoãn theo phạm vi người dùng chọn).
- [ ] **Đợt 3 (`WU3-06`):** Hoãn theo phạm vi người dùng chọn.
- [x] **Release & Hygiene:** Rebuild bằng `devkit-skill-build-release-cli` (`4.44.44.44 Build: 03.12.2026 10:52:09`), verify manifest SHA-256, khôi phục sạch placeholder `4.44.44.44` và `xxxx.yy.zz HH.mm.ss`.
