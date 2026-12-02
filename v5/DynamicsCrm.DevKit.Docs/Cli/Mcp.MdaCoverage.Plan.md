# DevKit MCP — Step-by-Step AI Implementation Plan (Locked Scope: 6 Work Units)

> **Status (02/12/2026): ĐÃ HOÀN TẤT 100% CẢ ĐỢT 1 + ĐỢT 2 (6/6 WORK UNITS + FORM A&B + `read_instruction` 1B/GOLDEN PATTERN) · `7,551/7,551` CLI UnitTests PASS · PENDING: 0.**
> - **Nhánh làm việc:** `enhane-mcp-tools` · **Source version:** `4.44.44.44` · **MCP Baseline:** `14` Consolidated Router Tools (giữ nguyên).
> - **Tiến độ tổng quan:**
>   - **DONE (100%):** `WU-01` (`66358669d`), `WU-02` (`a5782427a` — đủ 8 cờ 1 chiều), `WU-03` + Form Designer Nhóm A & B (`9ce7d1d89`), Bonus `read_instruction` 1B + Golden Pattern Guard Test (`0565b3694`), `WU-04` (View `PowerAppsOneGrid`), `WU-05` (Custom/Gen Pages & BPF Wiring), `WU-06` (Dedicated `resource='dashboard'`).
>   - **PENDING:** Không còn (0).
>   - **IGNORED (Out of Scope):** `solution import`, Form `<footer>` (deprecated), In-App Notification runtime (đã có `AllowNotificationsEarlyAccess`), Translations, Teams/BUs/Users/Queues (`manage_data`), Plugin step mutations (`devkit server`), Duplicate Rules/Merge, Cloud Flow JSON & Classic Workflow/BPF/Business Rule XAML.

---

## 0. Các Quyết định Thiết kế đã Chốt với aPhuoc (Locked Decisions)

| # | Quyết định đã chốt | Tác động triển khai |
|---|---|---|
| **D1** | **Giữ nguyên đúng 14 Router Tools** (Phương án A) | Không tạo mới `[McpServerToolType]` cấp 1; toàn bộ mở rộng đi vào `resource`/`action` của các router hiện có (`manage_admin`, `manage_schema`, `manage_ui`, `inspect_metadata`). |
| **D2** | **Chốt gọn đúng 6 Work Units chia 2 đợt** | **Đợt 1 (P0):** `WU-01`, `WU-02`, `WU-03`. **Đợt 2 (P1):** `WU-04`, `WU-05`, `WU-06`. |
| **D3** | **`WU-01` Solution Lifecycle — tiếp tục CHẶN `import`** | Mở `publisher` (`list\|detail\|create\|update`) và `solution` (`list\|detail\|create\|update\|export\|clone_patch\|clone_solution\|delete` + giữ `remove_active_layer`); giữ chặn `importsolution`. |
| **D4** | **`WU-02` Cờ bảng một chiều — tách action riêng + Elicitation** | Tách `action='enable_capabilities'` trên `manage_schema(resource='table')` (không trộn vào `create`/`upsert`), mặc định `dry_run=true`, bắt buộc **MCP Elicitation** khi `dry_run=false`. |
| **D5** | **`WU-06` Tách hẳn `resource='dashboard'` ra khỏi `resource='form'`** | Vì v5 chưa deploy production nên **không giữ tương thích ngược `form_type=0` trên `resource='form'`**: chuyển toàn bộ System Dashboard (`0`), Interactive Dashboard (`10`), Power BI Dashboard sang `manage_ui(resource='dashboard')`. `resource='form'` chỉ còn thuần Table Forms (`2, 6, 7, 11`). |
| **D6** | **Loại bỏ 6 hạng mục ngoài phạm vi / đã có sẵn** | Không triển khai `SendAppNotification` runtime (bật/tắt In-App Notification đã có sẵn qua `manage_ui(app, set_setting)` với `AllowNotificationsEarlyAccess`), không làm Translations (English only, đa ngôn ngữ có solution riêng), không làm Teams/BUs/Queues (dữ liệu cấu hình đã CRUD qua `manage_data`), không làm Plugin step mutation (thuộc `devkit` CLI; MCP chỉ read-only debug), không làm Duplicate Rules/Merge, không làm Flow JSON authoring (`connectionreference` đã hỗ trợ qua `manage_data(record)`). |

### Tóm tắt Độ phủ MDA (Kết quả Cuối cùng — 6/6 Work Units DONE ✅)
- **Baseline ban đầu (trước Đợt 1):** `72.8%` trên 60 hạng mục (`43.70/60`), `76.7%` bề mặt API (`43.70/57`), `~90.5%` Core MDA.
- **Sau Đợt 1 (`WU-01` → `WU-03` + Form A&B + `read_instruction` 1B) [DONE ✅]:** `76.4%` (`45.85/60`), `80.4%` bề mặt API, `~95.5%` Core MDA.
- **Hiện tại — Sau Đợt 2 (`WU-04` → `WU-06`) [DONE ✅ · Pending: 0]:**
  - **85.5%** trên toàn bộ 60 hạng mục (`51.30/60`, **43/60** hạng mục đạt 100%, tăng từ 32).
  - **90.0%** trên bề mặt API Microsoft hỗ trợ (`51.30/57` — chính thức chạm mốc **90%**!).
  - **~98.5%** Core MDA truyền thống (riêng Trụ cột Forms/Views/Charts/Dashboards đạt **99.6% — 12.95/13**, Trụ cột App/SiteMap/Pages đạt **91.9%**!).
  - **~97%+** trên phạm vi thực dụng đã chốt qua `/grill-me` (giữ nguyên đúng **14 Router Tools**!).

---

## 1. Quy tắc Bắt buộc cho AI Thực thi (Global Engineering Guardrails)

1. **Giữ đúng 14 `[McpServerToolType]` Router Tools:** Mọi helper nghiệp vụ mới đặt trong subnamespace (`Tools.Admin`, `Tools.Schema`, `Tools.Form`, `Tools.View`, `Tools.App`, `Tools.Dashboard`) và **KHÔNG** gắn `[McpServerToolType]`.
2. **Quy chuẩn biến & Helper dùng chung (`AGENTS.md`):**
   - Biến: `serviceClient` (`ServiceClient`), `orgService` / `_orgService` (`IOrganizationService`), `orgServiceAsync` (`IOrganizationServiceAsync2`).
   - Tái sử dụng các helper sẵn có trong `DynamicsCrm.DevKit.Cli/Mcp/Tools/Helper/`: `SolutionResolverHelper`, `SolutionComponentCreateHelper`, `PublishHelper`, `InteractiveConfirmation`, `WorkspaceFolderHelper`, `MetadataOperationWaitHelper` (giữ `WaitScalePercent`!), `DataverseMutationExecutor`, `DisplayNameFirstResolver`, `McpPayload`, `RoleGateHelper`.
3. **Quy chuẩn Try/Catch & Allowed Keys:**
   - Pass `.agents/skills/devkit-skill-shared/scripts/Test-McpToolTryCatch.ps1`.
   - Mọi key trong `payload` / `options` khai báo rõ trong mảng `static readonly string[] ...Keys` và đi qua `ValidateAllowedKeys(...)`.
4. **Quy chuẩn Dry-Run & Fail-Closed Mutation:**
   - Mọi lệnh ghi Dataverse đi qua `DataverseMutationExecutor` hoặc `conn.Context.AssertMutationAllowed(...)`.
   - Hỗ trợ cả server `--dry-run` lẫn payload `dry_run` (mặc định `true` cho thao tác nhạy cảm/một chiều).
5. **Quy chuẩn Backup:**
   - Mọi thao tác ghi đè/xóa cấu trúc lưu snapshot vào `{workspaceFolder}/.devkit/{envId}/{category}/...` và trả `backupPath`.
6. **Đồng bộ `ExecuteWebApiTool.cs` & `Instructions/*.md`:**
   - Cập nhật redirect hint trong `ExecuteWebApiTool.cs` khi endpoint có dedicated tool mới.
   - Cập nhật tài liệu nhúng `DynamicsCrm.DevKit.Cli/Mcp/Resources/Instructions/*.md` (kèm ghi chú 2 dòng về `AllowNotificationsEarlyAccess` trong `instructions_for_manage_app.md`).
7. **Quy trình Build & Verify chuẩn sau mỗi Work Unit / mỗi Đợt:**
   ```powershell
   dotnet build DynamicsCrm.DevKit.Cli/DynamicsCrm.DevKit.Cli.csproj
   pwsh .agents/skills/devkit-skill-shared/scripts/Test-McpToolTryCatch.ps1
   dotnet test DynamicsCrm.DevKit.Cli.UnitTests/DynamicsCrm.DevKit.Cli.UnitTests.csproj --filter "<FocusedFilter>"
   pwsh .agents/skills/devkit-skill-shared/scripts/Release.DynamicsCrm.DevKit.Cli.ps1 -Configuration Release
   devkit mcp --tools
   ```
   *(Giữ nguyên `4.44.44.44` và `xxxx.yy.zz HH.mm.ss`; không tự chạy live MCP calls trừ khi user yêu cầu).*

---

## 2. ĐỢT 1 (P0 — Unblockers): `WU-01` → `WU-03` + Bổ sung Session — **[DONE ✅]**

### WU-01 (P0) — Publisher & Solution Full Lifecycle (`manage_admin`) — **[DONE · `66358669d`]**

#### 1. Mục tiêu
Xóa bỏ điểm nghẽn “Bước 0”: cho phép liệt kê/tạo/sửa `Publisher` và liệt kê/tạo/sửa/export/clone/xóa `Unmanaged Solution` ngay trên MCP. Tiếp tục **CHẶN** `importsolution`.

#### 2. Contract trên `ManageAdminTool.cs`
- **Thêm `resource='publisher'`:**
  - `action`: `'list'` (default) | `'detail'` | `'create'` | `'update'`
  - `target`: publisher `uniquename` hoặc GUID (cho `detail`/`update`).
  - `PublisherKeys`: `["unique_name", "display_name", "description", "prefix", "option_value_prefix", "max_records", "include_microsoft"]`
- **Mở rộng `resource='solution'`:**
  - `action`: `'list'` (default) | `'detail'` | `'create'` | `'update'` | `'export'` | `'clone_patch'` | `'clone_solution'` | `'delete'` | `'remove_active_layer'` *(giữ nguyên 100% contract cũ của `remove_active_layer`)*.
  - `target`: solution `uniquename`, display name, hoặc GUID *(riêng `remove_active_layer` tiếp tục nhận component object GUID như cũ)*.
  - `SolutionLifecycleKeys`: `["unique_name", "display_name", "description", "version", "publisher", "managed", "include_managed", "max_records", "output_path", "target_version", "dry_run"]`
  - `RemoveActiveLayerKeys`: `["component_type", "dry_run"]`

#### 3. Các bước Implement
1. Tạo `DynamicsCrm.DevKit.Cli/Mcp/Tools/Admin/PublisherManagement.cs`:
   - `list`: query `publisher` (`publisherid`, `uniquename`, `friendlyname`, `customizationprefix`, `customizationoptionvalueprefix`, `isreadonly`), mặc định `include_microsoft=false`.
   - `detail`: đọc theo GUID / `uniquename` / `friendlyname` kèm danh sách unmanaged solutions đang dùng publisher.
   - `create`: validate `prefix` (`^[a-z][a-z0-9]{1,7}$`, chặn `mscrm`/`crm`), `option_value_prefix` (`10000..99999`, bỏ trống tự sinh số chưa trùng). Ghi qua `DataverseMutationExecutor`.
   - `update`: chỉ cho sửa `friendlyname`, `description`, `customizationoptionvalueprefix` (chặn đổi `prefix`/`uniquename` và chặn `isreadonly=true`).
2. Tạo `DynamicsCrm.DevKit.Cli/Mcp/Tools/Admin/SolutionManagement.cs`:
   - `list`: query `solution` (`isvisible=true`), `include_managed=false` mặc định, join `publisher` lấy `customizationprefix`.
   - `detail`: metadata solution + tổng số components theo `componenttype`.
   - `create`: resolve `payload.publisher` (GUID / `uniquename` / `friendlyname` / `prefix`), validate `version` (`a.b.c.d`, default `"1.0.0.0"`), tạo `solution`.
   - `update`: sửa `friendlyname`, `description`, `version` trên unmanaged custom solution (chặn `Default`/`Active`/`Basic` và managed).
   - `export`: `ExportSolutionRequest { SolutionName, Managed }`, lưu file `.zip` vào `{workspaceFolder}/.devkit/{envId}/solution/{uniqueName}_{version}_{managed|unmanaged}_{timestamp}.zip` (không trả base64 trong JSON!), trả `savedPath`, `sizeBytes`, `sha256`.
   - `clone_patch` / `clone_solution`: gọi `CloneAsPatchRequest` / `CloneAsSolutionRequest`.
   - `delete`: chỉ cho xóa unmanaged custom solution; mặc định `dry_run=true` hiển thị số component bên trong; `dry_run=false` bắt buộc qua `InteractiveConfirmation.RequestAsync(...)` (MCP Elicitation).
3. Đấu nối vào `ManageAdminTool.cs`, cập nhật `ExecuteWebApiTool.cs` (`"solutions("` → `"manage_admin(resource='solution')"`), cập nhật `instructions_for_manage_admin.md`.
4. Unit Tests: `DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/ManageAdmin/ManageAdminPublisherSolutionTests.cs`.

---

### WU-02 (P0) — Controlled One-Way Table Capabilities (All 8 Flags) & Composite Alternate Keys (`manage_schema`) — **[DONE · `a5782427a`]**

#### 1. Mục tiêu
1. Bật có kiểm soát qua **MCP Elicitation** đầy đủ **8 cờ bảng một chiều** theo Microsoft Learn: `has_notes`, `has_activities`, `has_feedback`, `change_tracking`, `is_bpf_enabled`, `is_connections_enabled`, `is_queues_enabled`, `is_sending_email_enabled` (`IsActivityParty`).
2. Bổ sung `resource='key'` cho **Composite Alternate Keys (1–5 cột)**.

#### 2. Contract trên `ManageSchemaTool.cs`
- **Mở rộng `resource='table'`:**
  - Thêm `action='enable_capabilities'` *(tách biệt hẳn với `upsert|create|update`)*.
  - `TableCapabilityKeys`: `["has_notes", "has_activities", "has_feedback", "change_tracking", "is_bpf_enabled", "is_connections_enabled", "is_queues_enabled", "is_sending_email_enabled", "dry_run"]`
- **Thêm `resource='key'`:**
  - `action`: `'list'` (default) | `'detail'` | `'create'` | `'delete'` | `'reactivate'`
  - `entity_name` (bắt buộc), `name` (logical name của key), `solution_name` (tùy chọn khi `create`).
  - `KeyPayloadKeys`: `["display_name", "schema_name", "logical_name", "key_attributes", "dry_run"]`

#### 3. Các bước Implement
1. Tạo `DynamicsCrm.DevKit.Cli/Mcp/Tools/Schema/TableCapabilitiesOperation.cs`:
   - Đọc `EntityMetadata` hiện tại của bảng. Chặn ngay nếu caller truyền `false` cho bất kỳ cờ nào.
   - Lọc các cờ chuyển từ `false -> true`; nếu rỗng → trả `status="no_changes"`.
   - Mặc định `dry_run=true`: trả preview kèm cảnh báo `"IRREVERSIBLE"`.
   - Khi `dry_run=false`: bắt buộc gọi `InteractiveConfirmation.RequestAsync(...)` hiển thị Org, Table, danh sách cờ sẽ bật. Khi user `Accepted`, thực thi `UpdateEntityRequest`, publish bảng và verify.
2. Tạo `DynamicsCrm.DevKit.Cli/Mcp/Tools/Schema/ManageEntityKeyTool.cs`:
   - `list` / `detail`: đọc `EntityMetadata.Keys`, trả `logicalName`, `schemaName`, `displayName`, `keyAttributes`, `entityKeyIndexStatus`, `asyncJobId`.
   - `create`: validate `key_attributes` (1–5 cột hợp lệ cho Alternate Key), tạo qua `CreateEntityKeyRequest` (gắn `SolutionUniqueName` nếu có).
   - `delete`: mặc định `dry_run=true`, check dependency (`component_type = 14`), xóa qua `DeleteEntityKeyRequest`.
   - `reactivate`: gọi `ReactivateEntityKeyRequest` khi index bị `Failed`.
3. Đấu nối vào `ManageSchemaTool.cs`, cập nhật `schema_tools_guide.md`.
4. Unit Tests: `DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/ManageSchema/ManageSchemaCapabilitiesAndKeysTests.cs`.

---

### WU-03 (P0) — Specialized Form Controls, Non-Main Parity & Form Designer Group A+B (`manage_ui`) — **[DONE · `9ce7d1d89`]**

#### 1. Mục tiêu
Bổ sung 4 họ operation AST trong `FormXmlOperationsRunner` + mở rộng `delete` và `set_order` cho các loại Form phụ (`Quick View=6`, `Quick Create=7`, `Card=11`).

#### 2. Contract trên `FormXmlOperationsRunner.cs` & `ManageUiTool.cs`
1. `manage_quick_view` (`add|update|move|remove`): ClassId `{5C5600E0-1D6E-4205-A272-BE80DA87FD42}`, `datafieldname="<lookup_field>"`, `<QuickForms>` trỏ tới Quick View Form (`type=6`) của `related_entity`.
2. `manage_form_component` (`add|update|remove`): Gắn `MscrmControls.Form.FormControl` trong `<controlDescriptions>` trỏ tới Main Form (`type=2`) của `related_entity` qua `lookup_field` (dọn sạch `<controlDescription>` mồ côi khi `remove`).
3. `manage_timeline` (`add|update|move|remove`): ClassId `{06375649-C143-495E-A496-C962E5B4488E}`, `id="notescontrol"`, giới hạn tối đa 1 timeline/form; nếu bảng chưa bật `HasNotes`/`HasActivities` thì trả warning kèm hint gọi `manage_schema(resource='table', action='enable_capabilities')`.
4. `manage_iframe` (`add|update|move|remove`): ClassId `{FD2A7985-3187-444e-908D-6624B21F69C0}`, tự chuẩn hóa tiền tố `IFRAME_`, hỗ trợ `url`, `pass_parameters`, `security`, `scrolling`, `border`, `rowspan`.
5. **Non-Main Form Parity (`FormDelete.cs`, `FormOrder.cs`):** Mở rộng `set_order` nhận `payload.form_type` (`2` default, `6`, `7`, `11`) và cho phép `delete` unmanaged forms thuộc type `6`, `7`, `11` (vẫn kiểm tra managed/customizable, dependencies `component_type=60`, backup `.formxml.json`).

#### 3. Các bước Implement
1. Tạo `DynamicsCrm.DevKit.Cli/Mcp/Tools/Form/FormSpecializedControlOperations.cs`, validate sự tồn tại của lookup/entity/target form trước khi sửa `XDocument`, validate kết quả qua `FormXml.xsd`.
2. Đấu nối vào `FormXmlOperationsRunner.cs`, cập nhật `FormDelete.cs` / `FormOrder.cs` và `instructions_for_formxml.md`.
3. Unit Tests: `DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/ManageForm/FormSpecializedControlsTests.cs` & `CrossTool/Phase1FormEnhancementsTests.cs`.
4. **Mở rộng Nhóm A & B đã bổ sung trong session (`9ce7d1d89`):**
   - Operations mới: `manage_lookup`, `manage_form_properties`, `manage_spacer`, `manage_timer` (SLA Timer), `manage_kb_search` (KB Search).
   - Nâng cấp Tab (`content_type: singleComponent`), Section (`cell_label_alignment`, `is_reference_panel`), Subgrid (All Record Types khi bỏ `relationship_name`, `auto_expand`, `chart_grid_mode`, `enable_chart_picker`, `visualization_id`, `team_template_id`, `show_label`, `colspan`, `move`).
   - `set_roles` hỗ trợ `payload.is_fallback` (+ guard chặn tắt fallback cuối cùng) và `action='copy'` (Save As Form, `dry_run=true` mặc định).

### Bonus (Session) — Progressive Disclosure & Golden Pattern cho `read_instruction` — **[DONE ✅]**
- `ReadInstructionTool.cs` & `ReadInstructionResult.cs`: thêm tham số optional `section` (`toc` | `all` | comma-separated keywords + fallback body search). Guide `>= 20 KB` tự trả Auto-TOC khi bỏ trống `section`.
- Khai báo `KeySections` tập trung tại `ReadInstructionTool.CatalogEntries` (Single Source of Truth) + thêm section hints trong `[Description]` của `ManageSchemaTool`, `ManageUiTool`, `InspectMetadataTool` (1 round-trip).
- Architecture Guard Test `LargeGuides_MustDeclareValidKeySections_AndBeDocumentedInToolDescriptions` trong `ReadInstructionToolTests.cs` tự động FAIL nếu có guide nào mới vượt `20 KB` mà quên khai báo `KeySections` hoặc thiếu section hint.

---

## 3. ĐỢT 2 (P1 — Modern MDA): `WU-04` → `WU-06` — **[DONE ✅]**

### WU-04 (P1) — View Custom Controls (`PowerAppsOneGrid` — Editable & Nested Grids) (`manage_ui`)

#### 1. Mục tiêu
Cho phép gắn/sửa/gỡ **Power Apps Grid Control (`Microsoft.PowerApps.PowerAppsOneGrid`)** (Inline Editing, Nested Child Grid, Grouping, Aggregation, Jump Bar) hoặc Dataset PCF tùy biến lên **System View (`savedquery`)**.

#### 2. Contract trên `ManageUiTool.cs` (`resource='view'`)
- Thêm `action`: `'bind_control'` | `'update_control'` | `'unbind_control'` (cùng hiển thị `customControls` khi gọi `action='detail'`).
- `ViewControlKeys`: `["custom_control_name", "form_factors", "enable_editing", "enable_filtering", "enable_grouping", "enable_aggregation", "enable_jump_bar", "nested_grid", "parameters", "publish", "dry_run"]`.

#### 3. Các bước Implement
1. Tạo `DynamicsCrm.DevKit.Cli/Mcp/Tools/View/ViewCustomControlOperations.cs`, tái sử dụng `CustomControlCatalog` (từ `Tools/Form/`), đọc/ghi cột `customcontrol` trên `savedquery`, backup `.view.json` vào `.devkit/{envId}/view/{entity}/` (hỗ trợ `undo`), publish bảng.
2. Cập nhật `ManageUiTool.cs`, `ManageViewTool.cs`, `instructions_for_views.md`.
3. Unit Tests: `DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/ManageView/ManageViewCustomControlTests.cs`.

---

### WU-05 (P1) — Custom Pages, Generative Pages & BPF App Wiring (`inspect_metadata` & `manage_ui`)

#### 1. Mục tiêu
Khám phá Custom Pages / Generative Pages (`canvasapp`) và gắn chúng cùng Business Process Flows (`29`) vào SiteMap Navigation & Model-Driven App Components.

#### 2. Contract
1. **`InspectMetadataTool.cs`:** Thêm `resource='pages'` (`options: {"kind": "custom_page|generative_page|canvas_app|all", "solution_name": "..."}`) đọc bảng `canvasapp` (`canvasappid`, `name`, `displayname`, `canvasapptype`, `ismanaged`, `modifiedon`).
2. **`ManageUiTool.cs` (`resource='app'`):**
   - Trong `AppNavigationOperationsHelper.cs` (`update_navigation` → `add_item`/`update_item`): thêm target thứ 5 `"page"` ghi `<SubArea Id="sa_..." Page="<canvasapp.name>" />` + cho phép gắn SVG `icon` + tự đánh dấu `IsAppComponent = true` (`componenttype = 300`).
   - Trong `ManageAppTool.cs` (`add_components`/`remove_components`): thêm `page_ids` (`componenttype = 300`) và `bpf_ids` (`componenttype = 29`).
   - *(Ghi chú bổ sung)*: Thêm 1 ví dụ ngắn vào `instructions_for_manage_app.md` hướng dẫn bật/tắt In-App Notifications bằng `manage_ui(resource='app', action='set_setting', payload={"setting_name":"AllowNotificationsEarlyAccess","value":true})`.

#### 3. Các bước Implement
1. Tạo `DynamicsCrm.DevKit.Cli/Mcp/Tools/GetPagesTool.cs` (worker nội bộ), đấu nối vào `InspectMetadataTool.cs`.
2. Cập nhật `AppNavigationOperationsHelper.cs`, `ManageAppTool.cs`, `ManageUiTool.cs`, `instructions_for_manage_app.md`.
3. Unit Tests: `DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/ManageApp/ManageAppPagesAndBpfTests.cs`.

---

### WU-06 (P1) — Dedicated `resource='dashboard'` (Move System Dashboards out of `form` + Layout/Tile Builder + Interactive & Power BI) (`manage_ui`)

#### 1. Mục tiêu (Theo Quyết định D5 của aPhuoc)
- **Di chuyển hoàn toàn** System Dashboards (`form_type = 0`) từ `manage_ui(resource='form')` sang **`manage_ui(resource='dashboard')`** (không giữ nhánh `form_type = 0` trên `resource='form'`, giúp `resource='form'` thuần 100% Table Forms `2, 6, 7, 11`!).
- Nâng cấp `resource='dashboard'` với:
  1. **Declarative Layout/Tile Builder** cho Standard System Dashboard (`type = 0`): chọn layout (`2_column_regular`, `3_column_regular`, `3_column_overview`, `4_column_overview`, `focal_left`) + mảng `tiles` (`chart`, `view`, `webresource`, `iframe`), vẫn chấp nhận `formxml` raw khi cần.
  2. **Interactive Experience Dashboards (`type = 10`)**: multi-stream & single-stream entity-bound.
  3. **Power BI Embedded Dashboards (`powerbidashboard`)**: list/detail/create/delete.

#### 2. Contract trên `ManageUiTool.cs`
- **`resource='dashboard'`:**
  - `action`: `'list'` | `'detail'` | `'create'` | `'update'` | `'rename'` | `'set_default'` | `'delete'` | `'undo'`
  - `DashboardKeys`: `["kind", "layout", "tiles", "operations", "formxml", "include_formxml", "filter_by_column", "timeframe", "powerbi_group_id", "powerbi_dashboard_id", "embed_url", "dry_run"]`
  - `kind`: `'standard'` (default, `type=0`), `'interactive_multi'` (`type=10`), `'interactive_single'` (`type=10` + `entity_name`), `'powerbi'` (`powerbidashboard`).
- **Dọn sạch `resource='form'`:**
  - Loại bỏ nhánh `form_type = 0` trong `ManageFormTool` / `ManageUiTool` (nếu caller truyền `form_type=0` trên `resource='form'`, trả lỗi rõ ràng chỉ đường: `"System Dashboards moved to manage_ui(resource='dashboard')."`).
  - Cập nhật lại các unit tests cũ đang test `resource='form'` + `form_type=0` sang `resource='dashboard'`.

#### 3. Các bước Implement
1. Tạo `DynamicsCrm.DevKit.Cli/Mcp/Tools/Dashboard/ManageDashboardTool.cs` & `DashboardXmlBuilder.cs`.
2. Di chuyển phần logic System Dashboard từ `ManageFormTool` sang `ManageDashboardTool`, bổ sung `DashboardXmlBuilder`, Interactive (`type=10`), và Power BI (`powerbidashboard`).
3. Validate FormXML bằng `FormXml.xsd`, backup vào `.devkit/{envId}/dashboard/`, publish qua `PublishXmlRequest` (`<dashboards>`).
4. Cập nhật `ManageUiTool.cs`, `instructions_for_formxml.md` (gỡ phần System Dashboards, trỏ sang hướng dẫn mới/mục Dashboard trong `schema_tools_guide.md` hoặc `instructions_for_manage_dashboard.md` — nếu thêm resource mới thì cập nhật `InstructionResources.cs`, `ReadInstructionTool.cs`, `McpServerHost.ToolResourceMap`).
5. Unit Tests: `DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/ManageDashboard/ManageDashboardToolTests.cs` + cập nhật các test `form_type=0` cũ.

---

## 3B. ĐỢT 3 (Themes & Personal View 100%) — **[DONE ✅]**

### WU-07 — MDA Themes & Modern App Header Branding (Mục `#17`) — **[DONE ✅]**
- `manage_ui(resource='theme')`: Modern Theme (`apply_modern` → `<CustomTheme>` / `<AppHeaderColors>` XML WebResource + `SaveSettingValueRequest` + Publish) và Classic Theme (`list|detail|clone|update|publish|delete` với MCP Elicitation).

### WU-08 — Personal View `create`/`delete` (MCP Elicitation) & View `copy` (Mục `#25`) — **[DONE ✅]**
- `manage_ui(resource='view')`: hỗ trợ `is_personal_view=true` cho `create` và `delete` (bắt buộc MCP Elicitation), và `action='copy'` (Save As cho cả System & Personal Views) → đưa **Trụ cột C đạt tròn 100% (13/13)**, **Bề mặt API đạt 91.0%**, **7,554/7,554 CLI UnitTests PASS**!

---

## 4. Ranh giới Cứng & Các Hạng mục Cố tình KHÔNG Làm trên MCP

1. **Microsoft Platform Unsupported (Không hack XAML):** Tạo/sửa Classic Workflow (`category=0`), Business Rule (`category=2`), hoặc cấu trúc Stage/Step của BPF (`category=4`) bằng XAML — thay bằng JS Form Event (`manage_assets` + `manage_ui`), Power Fx Formula Column (`manage_schema`), và BPF App Wiring (`WU-05`).
2. **Đã có sẵn trong MCP hiện tại:**
   - Bật/tắt In-App Notifications trên App → `manage_ui(resource='app', action='set_setting', payload={"setting_name":"AllowNotificationsEarlyAccess","value":true})`.
   - Connection References → `manage_data(resource='record', entity_name='connectionreference', action='create'|'add_to_solution'|'remove_from_solution'|'list_solutions')`.
   - Teams / Business Units / Queues (dữ liệu cấu hình) → `manage_data(resource='record')`.
3. **Thuộc phạm vi công cụ khác (giữ MCP gọn & sắc):**
   - Biên dịch & đăng ký Plugin/Steps/Filtering Attributes → `devkit` CLI (`devkit server`).
   - Soạn thảo Power Automate Flow (`clientdata` JSON) → Power Automate Maker Portal; MCP chỉ `inspect_automation(flows)` + `manage_logic(flow, activate|deactivate)`.
   - Đa ngôn ngữ (Translations) → Solution riêng biệt; DevKit MCP tập trung English (1033).

---

## 5. Checklist Definition of Done (DoD)

### Đợt 1 (`WU-01` → `WU-03` + Form A&B + `read_instruction` 1B) — **[DONE ✅]**
- [x] `dotnet build DynamicsCrm.DevKit.Cli/DynamicsCrm.DevKit.Cli.csproj` đạt **0 Error, 0 Warning**.
- [x] Toàn bộ `DynamicsCrm.DevKit.Cli.UnitTests` đạt **7,545 / 7,545 PASS (100%)**.
- [x] `ExecuteWebApiTool.cs` và các file `Mcp/Resources/Instructions/*.md` đã đồng bộ.
- [x] Đã chạy `Release.DynamicsCrm.DevKit.Cli.ps1 -Configuration Release` và kiểm tra `devkit mcp --tools` giữ đúng **14 Router Tools**.
- [x] `git status` sạch placeholder: giữ đúng `4.44.44.44` và `xxxx.yy.zz HH.mm.ss`.

### Đợt 2 (`WU-04` → `WU-06`) — **[DONE ✅]**
- [x] `dotnet build DynamicsCrm.DevKit.Cli/DynamicsCrm.DevKit.Cli.csproj` đạt **0 Error, 0 Warning**.
- [x] Toàn bộ `DynamicsCrm.DevKit.Cli.UnitTests` đạt **7,551 / 7,551 PASS (100%)** (bao gồm Architecture Guard Test cho `read_instruction`).
- [x] `ExecuteWebApiTool.cs` và các file `Mcp/Resources/Instructions/*.md` đã đồng bộ.
- [x] Đã chạy `Release.DynamicsCrm.DevKit.Cli.ps1 -Configuration Release` và kiểm tra `devkit mcp --tools` giữ đúng **14 Router Tools**.
- [x] `git status` sạch placeholder: giữ đúng `4.44.44.44` và `xxxx.yy.zz HH.mm.ss`.
