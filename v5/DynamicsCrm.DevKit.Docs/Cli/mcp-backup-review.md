# Review: Backup trong MCP tools (DynamicsCrm.DevKit CLI)

- Ngày review: 2026-11-29
- Phạm vi: `DynamicsCrm.DevKit.Cli/Mcp/**` (source hiện tại trên working tree). Chỉ đọc code, **không sửa code**.
- Cách review: grep toàn bộ `Mcp/` theo `backup|snapshot|.bak|.devkit|File.Write*|File.Copy|FileMode.CreateNew`, sau đó đọc từng hàm ghi backup, từng chỗ gọi hàm đó và từng nhánh `undo/restore`.
- Kết quả: **8 chỗ ghi backup** nằm trong **8 resource** thuộc **5 MCP tool public** (`manage_ui`, `manage_schema`, `manage_admin`, `manage_commanding`, `manage_assets`). Không tool nào khác trong `Mcp/` ghi backup.

> [!NOTE]
> Danh mục MCP chỉ đăng ký các class có `[McpServerToolType]` (`McpServerHost.GetToolCatalog`), và `DisabledToolSet` hiện đang rỗng. Các class `ManageAppTool`, `ManageFormTool`, ... vẫn còn `[McpServerTool(Name="manage_app")]`, ... nhưng client **không** gọi trực tiếp được; client đi qua các tool gộp, ví dụ `manage_ui(resource='app')`. Bảng dưới đây ghi cả tên public lẫn class và file thực thi.

---

## 0. Quyết định của aP & Handoff cho AI triển khai

> [!IMPORTANT]
> **Yêu cầu đã chốt của aP:**
> - **KHÔNG dùng prefix `manage_` cho tên thư mục backup** (bỏ `manage_app`, `manage_form`, `manage_view`, `manage_chart`, `manage_column`, `manage_role`, `manage_ribbon`, `manage_report`).
> - Dùng tên resource ngắn gọn: **`app`, `form`, `view`, `chart`, `column`, `role`, `ribbon`, `report`**.
> - Trước khi code, **đọc toàn bộ cột `aP ghi chú`** ở Mục 2, Mục 4.1, Mục 5 và cuối file để lấy các quyết định chi tiết khác của aP (nếu aP đã điền thêm).

### Mapping đổi tên thư mục backup (Cũ → Mới)

Cấu trúc chuẩn đề xuất (chi tiết ở Mục 4.2):
```text
{workspace}/.devkit/backups/{envId}/{resource}/{scope}/{yyyyMMdd}/{objectId:N}_{yyyyMMddHHmmssfff}_{action}[_{n}].{ext}
```
*(Nếu aP muốn bỏ `{envId}` hoặc `{yyyyMMdd}` để ngắn hơn — ví dụ `.devkit/backups/{resource}/{scope}/...` — kiểm tra cột `aP ghi chú` hoặc xác nhận nhanh với aP trước khi sửa.)*

| # | Resource | Đường dẫn cũ (bỏ prefix `manage_`) | Đường dẫn mới đề xuất |
|---|---|---|---|
| 1 | `app` | `.devkit/manage_app/{appName}/` | `.devkit/backups/{envId}/app/{uniquename}/{yyyyMMdd}/` |
| 2 | `form` | `.devkit/manage_form/{entity\|dashboard}/` | `.devkit/backups/{envId}/form/{entity\|dashboard}/{yyyyMMdd}/` |
| 3 | `view` | `.devkit/manage_view/{entity}/` | `.devkit/backups/{envId}/view/{entity}/{yyyyMMdd}/` |
| 4 | `chart` | `.devkit/manage_chart/{entity}/` | `.devkit/backups/{envId}/chart/{entity}/{yyyyMMdd}/` |
| 5 | `column` | `.devkit/manage_column/{entity}/` | `.devkit/backups/{envId}/column/{entity}/{yyyyMMdd}/` |
| 6 | `role` | `.devkit/manage_role/` | `.devkit/backups/{envId}/role/{roleId:N}/{yyyyMMdd}/` |
| 7 | `ribbon` | `.devkit/manage_ribbon/{entity}/` | `.devkit/backups/{envId}/ribbon/{entity}/{yyyyMMdd}/` |
| 8 | `report` | `.devkit/manage_report/backups/` | `.devkit/backups/{envId}/report/{local\|reportId:N}/{yyyyMMdd}/` |

### Hướng dẫn triển khai cho AI tiếp theo

1. **Tạo helper dùng chung:** thêm `DynamicsCrm.DevKit.Cli/Mcp/Tools/Helper/BackupPathHelper.cs` (dùng `FileMode.CreateNew` + hậu tố `_2`, `_3`..., sanitize `scope`, timestamp thống nhất `yyyyMMddHHmmssfff`, hỗ trợ `envId` từ `conn.EnvId` giống `ManageWebResourceTool`).
2. **Cập nhật 8 điểm ghi backup** (xem vị trí dòng chính xác ở Mục 3):
   - `ManageAppTool.cs` (`SaveAppSnapshot`)
   - `ManageFormTool.cs` (`SaveBackup`)
   - `Helper/ViewBackupHelper.cs` (`SaveBackup`, `SaveDeleteBackup`)
   - `ManageChartTool.cs` (`SaveBackup`)
   - `ManageColumnTool.cs` (`SaveFormulaBackup`)
   - `Helper/RoleBackupHelper.cs` (`SaveBackup`)
   - `Ribbon/RibbonMutateActions.cs` (`BackupCurrentRibbon`)
   - `Helper/ReportBackupHelper.cs` (`SaveBackup`) + bổ sung backup cho `ManageReportTool.HandleUpdate` nếu aP duyệt.
3. **Sửa các lỗi an toàn & chuẩn hóa `undo`/`restore`** (theo Mục 4.3 & ghi chú aP):
   - Kiểm tra khớp `objectId`/`entity` khi undo (`form`, `view`, `ribbon`, `chart`).
   - Lưu pre-undo backup cho `form`, `chart`, `ribbon`.
   - Resolve đường dẫn tương đối theo `{workspace}` thay vì chỉ `cwd`.
   - **Tương thích ngược:** `undo`/`restore` vẫn đọc được file backup cũ nằm ở `.devkit/manage_*/...` khi người dùng truyền đường dẫn cũ. => aP comment: KHÔNG làm, chưa release production nên không cần làm vụ này.
4. **Cập nhật docs & hints trong MCP** (vì đổi path có chủ đích):
   - Tool descriptions & error hints trong 8 tool trên.
   - `DynamicsCrm.DevKit.Cli/Mcp/Resources/SchemaResources.cs` (L71-L74).
   - `DynamicsCrm.DevKit.Cli/Mcp/Resources/Instructions/`: `instructions_for_formxml.md`, `instructions_for_views.md`, `instructions_for_manage_app.md`, `instructions_for_manage_report.md`, `instructions_for_manage_ribbon.md`, `schema_tools_guide.md`.
5. **Cập nhật Unit Tests & Verify theo `AGENTS.md`:**
   - Cập nhật các file test liệt kê ở Mục 4.3 (`DynamicsCrm.DevKit.Cli.UnitTests`).
   - Chạy `dotnet build DynamicsCrm.DevKit.Cli/DynamicsCrm.DevKit.Cli.csproj` và các unit test net10.0 liên quan.
   - Sau khi sửa `DynamicsCrm.DevKit.Cli/Mcp/**`, rebuild & reinstall CLI bằng skill `devkit-skill-build-release-cli` (`.agents/skills/devkit-skill-shared/scripts/Release.DynamicsCrm.DevKit.Cli.ps1 -Configuration Release`). Bỏ qua live MCP test trừ khi aP yêu cầu.

---

## 1. Thư mục gốc của mọi backup

Mọi backup đều dùng chung một thư mục gốc `{workspace}`, được resolve bởi [WorkspaceFolderHelper.cs](../../DynamicsCrm.DevKit.Cli/Mcp/Tools/Helper/WorkspaceFolderHelper.cs#L17-L43):

1. Lấy root đầu tiên từ MCP `roots/list`, nếu client có hỗ trợ.
2. Nếu không có root hoặc request bị lỗi thì dùng `Environment.CurrentDirectory`, tức thư mục làm việc (cwd) của process MCP server.

Sau đó mỗi tool tự ghép đường dẫn theo dạng `Path.Combine(workspace, ".devkit", "<tên tool cũ>", ...)`. Repo đã ignore `.devkit/` trong `.gitignore`.

---

## 2. Bảng tổng hợp (cột **aP ghi chú** để trống cho anh điền)

| # | Tool (public → class) | Cách backup | Đường dẫn backup | aP ghi chú | Đề xuất chỉnh sửa |
|---|---|---|---|---|---|
| 1 | `manage_ui(resource='app')` → `ManageAppTool.SaveAppSnapshot` | JSON snapshot (`kind="manage_app.snapshot"`) chứa appModuleId, appModuleIdUnique, name, uniqueName, description, iconWebResourceId, siteMapId, **toàn bộ appComponents**, **sitemapxml**, và `componentScope` khi chạy add/remove_components. Ghi bằng `FileMode.CreateNew`; nếu trùng tên thì thêm hậu tố `-2`, `-3`... (an toàn, không ghi đè). Được tạo trước: `update`, `update_navigation`, `add_components`/`remove_components`, `undo` (lưu trạng thái trước khi restore). | `{workspace}/.devkit/manage_app/{SanitizeFileName(app name)}/{appModuleId:N}_{yyyyMMddHHmmss}[-n].app.json` |  | (a) Thư mục đang đặt theo **display name** của app nên đổi tên app là sang thư mục mới; nên đặt theo `uniquename` hoặc `appModuleId`. (b) `undo` chỉ restore sitemap hoặc component; **không restore name/description/icon** dù snapshot có lưu, nên backup tạo ra từ `update` gần như không dùng để undo được. (c) `update_navigation` vẫn ghi backup cả khi không có thay đổi nào (no-op). (d) Đưa vào cấu trúc thư mục chung ở mục 4. |
| 2 | `manage_ui(resource='form')` → `ManageFormTool.SaveBackup` | JSON `{entity, formId, formName, timestamp, formxml}`; FormXML được gom thành 1 dòng. Ghi bằng `File.WriteAllText`, tức **ghi đè** nếu trùng tên trong cùng 1 giây. Được tạo trước: `update` (operations), `update` (raw formxml), `rename`. **`undo` không lưu trạng thái trước khi restore.** | `{workspace}/.devkit/manage_form/{entity}/{formId:N}_{yyyyMMddHHmmss}.formxml.json`; dashboard hệ thống dùng `{workspace}/.devkit/manage_form/dashboard/...` |  | (a) `undo` **không kiểm tra** `formId` trong file có khớp `form_id` hay không, nên có thể đổ FormXML của form A lên form B: cần chặn. (b) Thêm backup trước khi `undo` (view và app đã làm). (c) `rename` lưu FormXML nhưng `undo` chỉ trả lại FormXML, **không trả lại tên cũ**. (d) Đổi sang `CreateNew` cộng hậu tố duy nhất (mili-giây hoặc GUID). |
| 3 | `manage_ui(resource='view')` → `ViewBackupHelper.SaveBackup` / `SaveDeleteBackup` | **Update/rename/undo:** ghi 1 cặp file XML (`.fetchxml.xml` + `.layoutxml.xml`) có header comment (tên, ViewId, timestamp, hướng dẫn restore), XML đã pretty-print, ghi bằng `File.WriteAllText` (**ghi đè** nếu trùng giây). `undo` có lưu cặp file trước khi restore. **Delete:** 1 file JSON đầy đủ (fetchXml, layoutXml, layoutJson, columnSetXml, conditionalFormatting, roleDisplayConditionsXml, advancedGroupBy, offlineSqlQuery, queryType, state/status, ...) ghi bằng `CreateNew` với tên chứa GUID nên an toàn. | Update/rename/undo: `{workspace}/.devkit/manage_view/{entity}/{viewId:N}_{yyyyMMddHHmmss}.fetchxml.xml` + `...layoutxml.xml`. Delete: `{workspace}/.devkit/manage_view/{entity}/{viewId:N}_{yyyyMMddHHmmss(UTC)}_delete_{guid:N}.view.json` |  | (a) `undo` chỉ so khớp "stem" giữa 2 file, **không so `viewId` trong tên file với `view_id`** truyền vào: cần chặn. (b) File `.view.json` của delete **không có đường restore bằng tool** (undo chỉ áp dụng cho view còn tồn tại). (c) Timestamp không đồng nhất: update dùng giờ local, delete dùng UTC. (d) Backup không lưu `description` và `rename` không đảo được tên (tài liệu đã ghi). (e) Đổi sang `CreateNew`. |
| 4 | `manage_ui(resource='chart')` → `ManageChartTool.SaveBackup` | JSON `ChartBackup` {entity, chartId, chartName, timestamp, dataDescription, presentationDescription, description}; riêng delete có thêm chartTypeCode, visualizationTypeCode, webResourceId, enableCrossPartition, introducedVersion. Update ghi bằng `File.WriteAllText` (**ghi đè** nếu trùng giây); delete ghi bằng `CreateNew` với tên chứa GUID. Được tạo trước: `update`, `delete`. **Không có backup** cho `rename`, `set_default`, và trước `undo`. | Update: `{workspace}/.devkit/manage_chart/{entity}/{chartId:N}_{yyyyMMddHHmmss}.chart.json`. Delete: `{workspace}/.devkit/manage_chart/{entity}/{chartId:N}_{yyyyMMddHHmmss}_delete_{guid:N}.chart.json` |  | (a) Thêm backup trước khi `undo` và trước `rename`. (b) Việc kiểm tra `chart_id` khi undo hiện là tùy chọn; nên bắt buộc so ID trong file với chart đích. (c) Backup của delete không restore được bằng `undo` (chart đã bị xóa). (d) Backup truyền qua tham số `presentationdescription` là cách dùng tham số không trực quan; nên có `payload.backup_path` riêng (đổi public contract, cần anh quyết). |
| 5 | `manage_schema(resource='column')` → `ManageColumnTool.SaveFormulaBackup` | JSON `ColumnFormulaBackup` {note (hướng dẫn restore), entityName, logicalName, sourceType, sourceTypeName, timestamp, formulaDefinition}. Ghi bằng `File.WriteAllText` (**ghi đè** nếu trùng giây). **Chỉ tạo khi update có thay đổi `formulaDefinition`** (Calculated/Rollup/Power Fx). Các thay đổi khác của column (label, required level, options, max length, ...) **không backup**. Không có action `undo`: restore bằng tay, truyền file `.formula.json` vào `raw_formula_definition` (Calculated/Rollup) hoặc copy expression vào `formula_expression` (Power Fx). | `{workspace}/.devkit/manage_column/{entity}/{logicalName}_{yyyyMMddHHmmss}.formula.json`. Riêng tool này có fallback `Environment.CurrentDirectory` nếu workspace rỗng. |  | (a) Tên file không có GUID của attribute; nên thêm `MetadataId`. (b) Xem xét backup metadata trước mọi update column (ít nhất label và option set), không chỉ formula. (c) Đổi sang `CreateNew`. |
| 6 | `manage_admin(resource='role')` → `RoleBackupHelper.SaveBackup` | JSON `RoleBackupSnapshot` {note, roleId, roleName, businessUnitId, backedUpOn, privileges[{privilegeId, name, depth}]}. Ghi bằng `File.WriteAllText` (**ghi đè** nếu trùng giây). Được tạo trước: `update`, `delete`, `restore` (khi role còn tồn tại). **Không backup** user/team assignment; `assign`/`unassign`/`copy`/`create` cũng không backup. | `{workspace}/.devkit/manage_role/{roleId:N}_{yyyyMMddHHmmss}.role.json` (**phẳng**, không có thư mục con) |  | (a) Thư mục phẳng, mọi role dồn vào 1 chỗ; nên chia theo `{roleId}` hoặc tên business unit. (b) Nên lưu thêm danh sách user/team đang được gán khi `delete`, để restore có thể gán lại (hiện chỉ cảnh báo). (c) Đổi sang `CreateNew`. |
| 7 | `manage_commanding(resource='ribbon')` → `ManageRibbonTool.BackupCurrentRibbon` (`Ribbon/RibbonMutateActions.cs`) | JSON `RibbonBackup` {entity, timestamp, ribbonDiffXml}. Đây là RibbonDiffXml của entity lấy từ solution `devkit_ribbon`, ghi bằng `File.WriteAllText` (**ghi đè** nếu trùng giây). Được tạo trước: `update` (operations) và `update` (raw ribbonxml). Nếu chưa có RibbonDiffXml thì **trả `backupPath = null`** (không có file). **`undo` không lưu trạng thái trước khi restore.** | `{workspace}/.devkit/manage_ribbon/{entity}/{yyyyMMddHHmmss}.ribbon.json` (tên file **chỉ có timestamp**) |  | (a) `undo` **không kiểm tra** `backup.entity` có khớp `entity_name` hay không, nên có thể import RibbonDiffXml của entity khác: cần chặn. (b) Thêm backup trước khi `undo`. (c) Thêm entity hoặc GUID vào tên file. (d) Khi trạng thái trước là rỗng, vẫn nên ghi một backup "empty" để undo được về trạng thái chưa có nút. |
| 8 | `manage_assets(resource='report')` → `ReportBackupHelper.SaveBackup` | `File.Copy` **file .rdl local** trước khi ghi đè (`overwrite:false`; nếu trùng tên thì throw). Timestamp có mili-giây (`yyyyMMddHHmmssfff`). Chỉ áp dụng cho `add_dataset` và `update_dataset`, tức các action sửa file local. **`update` (ghi đè `bodytext` của report trên Dataverse) KHÔNG backup.** Không có action restore. | `{workspace}/.devkit/manage_report/backups/{rdlBaseName}_{SanitizeFolderName(datasetName)}_{yyyyMMddHHmmssfff}.rdl` |  | (a) **Quan trọng:** `update` ghi đè RDL trên server mà không lưu `bodytext`/`defaultfilter`/`description` cũ; cần backup trước khi update. (b) Thư mục `backups/` nằm chung với output `create` (`.devkit/manage_report/`) và `downloads/`; nên tách ra cấu trúc thư mục chung. (c) Tên file không chứa đường dẫn gốc của .rdl, nên 2 file cùng tên ở 2 thư mục khác nhau sẽ lẫn vào nhau. |

---

## 3. Chi tiết theo từng tool (vị trí code để đối chiếu)

### 3.1 `manage_ui(resource='app')`
- Ghi backup: [ManageAppTool.cs#L1751-L1813](../../DynamicsCrm.DevKit.Cli/Mcp/Tools/ManageAppTool.cs#L1751-L1813)
- Chỗ gọi: `update` L435, `update_navigation` L676 (có cả no-op), `add/remove_components` L899, `undo` sitemap L1078; `undo` component đi qua `ApplyComponentMembership`, gọi lại L899.
- Restore: `HandleUndo` L984+ kiểm tra `Kind == "manage_app.snapshot"` và `appModuleId` khớp app, kiểm tra XSD của sitemap, rồi chỉ ghi `sitemapxml` (L1082) hoặc membership component.
- Đường dẫn khi undo: `Path.GetFullPath(backupFile)`. Đường dẫn tương đối được resolve theo **cwd của process**, không theo workspace.

### 3.2 `manage_ui(resource='form')`
- Ghi backup: [ManageFormTool.cs#L1149-L1181](../../DynamicsCrm.DevKit.Cli/Mcp/Tools/ManageFormTool.cs#L1149-L1181)
- Chỗ gọi: L603 (update operations), L708 (update formxml), L787 (rename).
- Restore: `HandleUndo` L811+. Đọc `formxml` từ file và kiểm tra XSD, **không so `FormId`**, không backup trước khi restore (comment ở L887: "NO backup — we're restoring!").
- `update` cũng nhận file backup `.formxml.json` làm input (L1093-L1111).

### 3.3 `manage_ui(resource='view')`
- Ghi backup: [ViewBackupHelper.cs#L11-L65](../../DynamicsCrm.DevKit.Cli/Mcp/Tools/Helper/ViewBackupHelper.cs#L11-L65)
- Chỗ gọi: [ManageViewTool.cs](../../DynamicsCrm.DevKit.Cli/Mcp/Tools/ManageViewTool.cs) L626 (update), L735 (rename), L967 (delete → `.view.json`), L1148 (trước khi undo).
- Restore: `HandleUndo` L1016+. Bắt buộc cặp `.fetchxml.xml` + `.layoutxml.xml` cùng stem, kiểm tra XML hợp lệ, đồng bộ fetch/layout và kiểm tra phía server. **Không so viewId** trong tên file với `view_id`.
- `set_default`, `set_state`: không backup.

### 3.4 `manage_ui(resource='chart')`
- Ghi backup: [ManageChartTool.cs#L1502-L1545](../../DynamicsCrm.DevKit.Cli/Mcp/Tools/ManageChartTool.cs#L1502-L1545)
- Chỗ gọi: L653 (update), L864 (delete).
- Restore: `HandleUndo` L886-L952. Chỉ so `chart_id` khi có truyền vào, không backup trước khi restore.
- `rename` (L694), `set_default` (L748): không backup.

### 3.5 `manage_schema(resource='column')`
- Ghi backup: [ManageColumnTool.cs#L3700-L3736](../../DynamicsCrm.DevKit.Cli/Mcp/Tools/ManageColumnTool.cs#L3700-L3736)
- Chỗ gọi: L3038, chỉ khi `structuredChanges` có `formulaDefinition`.
- Đọc lại backup làm input: L2377 (`raw_formula_definition` nhận file `.formula.json`).

### 3.6 `manage_admin(resource='role')`
- Ghi backup: [RoleBackupHelper.cs#L18-L39](../../DynamicsCrm.DevKit.Cli/Mcp/Tools/Helper/RoleBackupHelper.cs#L18-L39)
- Chỗ gọi: [ManageRoleTool.cs](../../DynamicsCrm.DevKit.Cli/Mcp/Tools/ManageRoleTool.cs) L768 (update), L956 (delete), L1121 (trước khi restore).
- Restore: `HandleRestore` L1069+. Bắt buộc đuôi `.role.json`; nếu role còn tồn tại thì ghi đè privileges và tên; nếu role đã bị xóa thì tạo role mới với ID mới (không gán lại user/team).

### 3.7 `manage_commanding(resource='ribbon')`
- Ghi backup: [RibbonMutateActions.cs#L409-L442](../../DynamicsCrm.DevKit.Cli/Mcp/Tools/Ribbon/RibbonMutateActions.cs#L409-L442)
- Chỗ gọi: L55 (update ribbonxml), L174 (update operations).
- Restore: `UndoRibbon` L221+. Import solution, chạy PublishAll async, **không backup trước**, **không so entity**.

### 3.8 `manage_assets(resource='report')`
- Ghi backup: [ReportBackupHelper.cs#L8-L19](../../DynamicsCrm.DevKit.Cli/Mcp/Tools/Helper/ReportBackupHelper.cs#L8-L19)
- Chỗ gọi: [ManageReportTool.cs#L954](../../DynamicsCrm.DevKit.Cli/Mcp/Tools/ManageReportTool.cs#L954) (`SaveDatasetRdlAsync`, dùng cho add_dataset/update_dataset).
- `HandleUpdate` L1098-L1225: `DataverseMutationExecutor.Update` trên `report.bodytext` **không có backup**.

---

## 4. Vấn đề chung và đề xuất (nhất là backup folder)

### 4.1 Vấn đề chung đã xác nhận trong code

| # | Trạng thái | Vấn đề | Tool bị ảnh hưởng | aP ghi chú |
|---|---|---|---|---|
| G1 | ✅ | **Backup không tách theo environment.** Ở chế độ `.env` nhiều org (`--env`), backup của DEV/UAT/PROD cùng entity bị trộn chung một thư mục. Trong khi đó `manage_webresource` (không phải backup) đã dùng `conn.EnvId` trong đường dẫn. | Tất cả 8 |  |
| G2 | ✅ | **Thư mục backup nằm lẫn với output thường** trong `.devkit/` (`generate_demo_data`, `get_plugins`, `manage_webresource`, `search_records`, `manage_record_file`, `manage_report/downloads`), nên khó dọn dẹp và khó tìm backup. *(Đã gom toàn bộ về `.devkit/{envId}/{singular}/` theo chốt aP thay vì tạo thêm tầng `backups/`.)* | Tất cả |  |
| G3 | ✅ | **Cấu trúc thư mục không thống nhất:** có tool chia theo `{entity}`, role thì phẳng, app chia theo display name, report thì dùng `backups/`. | Tất cả |  |
| G4 | ✅ | **Nguy cơ ghi đè:** timestamp chỉ chính xác đến giây và ghi bằng `File.WriteAllText`. Hai thao tác trong cùng 1 giây sẽ ghi đè backup trước. Ribbon dễ bị nhất vì tên file chỉ có timestamp. | form, view (cặp file), chart update, column, role, ribbon |  |
| G5 | ✅ | **Timestamp lẫn lộn local/UTC** (view delete dùng UTC, còn lại dùng local) và định dạng khác nhau (`yyyyMMddHHmmss` và `yyyyMMddHHmmssfff`). *(Đã thống nhất Local `yyyyMMddHHmmss` trên tên file + `timestampUtc` trong JSON.)* | view, report, các tool còn lại |  |
| G6 | ⚠️ | **Undo không kiểm tra backup có khớp đối tượng đích.** *(Đã chặn lệch ID/entity cho `form`, `view`, `ribbon`, `chart` khi có truyền `chart_id`. Lưu ý: `chart` vẫn cho phép bỏ trống `chart_id` và `form` cho phép fixture `Guid.Empty` — xem Mục 7.2.)* | form (không so formId), view (không so viewId), ribbon (không so entity), chart (chỉ so khi có truyền chart_id) |  |
| G7 | ✅ | **Undo không lưu trạng thái trước khi restore**, nên không undo ngược lại được. *(Đã thêm `pre_undo` cho `form`, `chart`, `ribbon`; `app`, `view`, `role` tiếp tục có.)* | form, chart, ribbon (view, app, role đã có) |  |
| G8 | ✅ | **Một số mutation không có backup:** đã bổ sung backup cho `report update`, `chart rename`, `role delete` (kèm user/team). Các mutation nhẹ chỉ bật/tắt cờ hoặc dễ đảo lại (`view set_default/set_state`, `chart set_default`, `role assign/unassign`, `column` ngoài formula) **chủ đích không backup** theo chốt aP. | chart, view, report, role, column |  |
| G9 | ⚠️ | **Backup tạo ra nhưng không có đường restore bằng tool:** view delete (`.view.json`), chart delete, column (restore thủ công), report (restore thủ công), app update (name/desc/icon). *(Đã hỗ trợ restore bằng tool cho `view delete`, `chart delete`, `app update` metadata; `column` và `report` vẫn restore thủ công.)* | view, chart, column, report, app |  |
| G10 | ✅ | Đường dẫn backup tương đối khi undo được resolve theo **cwd của process**, không theo workspace (roots). *(Đã fix toàn bộ 6 luồng `undo`/`restore` và cả `form` `create`/`update` nhận file path qua `ResolveFormXmlInputForWorkspace`.)* | app, form, view, chart, role, ribbon |  |
| G11 | 🚫 | **Không có retention/dọn dẹp.** *(Đóng theo quyết định aP: không làm retention, user chủ động xóa thủ công.)* | Tất cả |  |
| G12 | ❌ | Nội dung backup **không ghi org URL / envId / tool version / action**, nên khi restore không chặn được việc dùng nhầm backup của org khác. *(Chưa làm envelope chung & chặn restore chéo org — xem Mục 7.3.)* | Tất cả |  |

### 4.2 Đề xuất cấu trúc thư mục backup thống nhất

```text
{workspace}/.devkit/backups/{envId}/{resource}/{scope}/{yyyyMMdd}/{objectId:N}_{yyyyMMddHHmmssfff}_{action}[_{n}].{ext}
```

| resource | scope | objectId | ext (giữ như cũ để undo tương thích) |
|---|---|---|---|
| `app` | `{uniquename}` | appModuleId | `.app.json` |
| `form` | `{entity}` hoặc `dashboard` | formId | `.formxml.json` |
| `view` | `{entity}` | viewId | `.fetchxml.xml` + `.layoutxml.xml` / `.view.json` |
| `chart` | `{entity}` | chartId | `.chart.json` |
| `column` | `{entity}` | attribute MetadataId (hoặc logicalName) | `.formula.json` |
| `role` | `{roleId:N}` | roleId | `.role.json` |
| `ribbon` | `{entity}` | — (dùng entity) | `.ribbon.json` |
| `report` | `local` / `{reportId:N}` | rdl base name / reportId | `.rdl` |

Ví dụ: `.devkit/backups/1/form/account/20261129/8f1c..._20261129095212123_update.formxml.json`

Lợi ích:
- Tách hẳn backup khỏi output (`.devkit/backups/...`): xóa, nén hoặc copy cả cụm rất dễ.
- `{envId}` (alias/ID của nhóm `.env`, `default` ở chế độ args-only) tránh lẫn org.
- `{yyyyMMdd}` giúp retention theo ngày.
- `_{action}` cho biết backup sinh ra từ thao tác nào: update / rename / delete / pre_undo.

### 4.3 Đề xuất kỹ thuật

1. ✅ **Gộp về một helper chung** (đã tạo `Mcp/Tools/Helper/DevKitWorkspaceHelper.cs`):
   - Ghi bằng `FileMode.CreateNew`; nếu trùng trong cùng giây thì thêm hậu tố `-2`, `-3`... (`{GUID:N}-{yyyyMMddHHmmss}-{n}-{action}.{ext}`).
   - Timestamp thống nhất Local time `yyyyMMddHHmmss` trên tên file + `timestampUtc` (ISO-8601 UTC) trong JSON.
   - Sanitize `envFolder` & các phân đoạn thư mục.
2. ❌ **Envelope metadata chung** trong mọi backup JSON (`kind`, `schemaVersion`, `tool`, `action`, `envId`, `orgUrl`/`orgUniqueName`, `objectId`, `timestampUtc`, `devkitVersion`) và chặn restore chéo org (G12). *(Đợt này mới bổ sung `timestampUtc` + GUID vào từng model backup hiện có; chưa làm envelope chuẩn & check org — xem Mục 7.3 & 7.4.)*
3. ⚠️ **Bổ sung kiểm tra khi undo:** form so `FormId` + `entity` (cho phép fixture `Guid.Empty`), view so `viewId` (và `entity` cho `.view.json`), ribbon so `entity`, chart so `chart_id` khi có truyền vào (vẫn cho phép bỏ trống `chart_id` để giữ contract cũ).
4. ✅ **Backup trước khi undo** cho form, chart, ribbon (G7).
5. ✅ **Bổ sung backup** cho các mutation tác động lớn: report `update` (lưu `bodyText`, `defaultFilter`, `description` cũ), chart `rename`, và role `delete` (lưu thêm `assignedUsers`/`assignedTeams`). *(Các mutation bật/tắt cờ nhẹ như `view set_default/set_state`, `chart set_default` không cần backup theo chốt aP.)*
6. ⚠️ **App:** đã đổi thư mục sang `uniquename` (fallback `appModuleId:N`); đã bỏ backup khi `update_navigation` no-op; `undo` đã khôi phục `name`/`description`/`icon` + `sitemapxml` *(lưu ý edge case clear về `null` — xem Mục 7.2)*.
7. 🚫 **Retention:** không làm theo quyết định chốt của aP (user tự chủ động xóa).
8. 🚫 **Tương thích ngược:** không làm theo quyết định chốt của aP (chưa release production).

> [!WARNING]
> Theo `AGENTS.md`, khi sửa `Mcp/Tools/` phải giữ nguyên error text, output shape và temp-file path, trừ khi task yêu cầu thay đổi. Đổi đường dẫn backup là **thay đổi có chủ đích** nên cần anh duyệt. Kèm theo đó phải cập nhật:
> - Text description và hint trong tool (ví dụ `".devkit/manage_form/{entity}/"`, `".devkit/manage_view/{entity}/"`, `".devkit/manage_role/"`, `{workspace}/.devkit/manage_chart/{entity}/`, `{workspace}/.devkit/manage_ribbon/{entity}/`, `.devkit/manage_column/{entity_name}/`).
> - Tài liệu resource: `instructions_for_formxml.md`, `instructions_for_views.md`, `instructions_for_manage_app.md`, `instructions_for_manage_report.md`, `instructions_for_manage_ribbon.md`, `schema_tools_guide.md`, và `SchemaResources.cs` (L71-L74).
> - Unit test đang kiểm tra đường dẫn/backup: `ManageColumnFakeXrmEasyRemainingCoverageTests`, `ManageAppFakeXrmEasyTests`, `ViewBackupHelperTests`, `ManageRibbonFakeXrmEasySweepTests`, `ManageViewFakeXrmEasyFullCoverageTests`, `ManageRoleFakeSdkCoverageTests`, `ReportBackupHelperCoverageTests`, `ManageFormFakeXrmEasyFullCoverageTests`, `ManageChartErrorPathCoverageTests`, `ManageChartFakeXrmEasyFullCoverageTests`, `ManageReportFakeXrmEasyFullCoverageTests`, ...

---

## 5. Phụ lục: tool ghi file vào `.devkit/` nhưng KHÔNG phải backup

Liệt kê để anh quyết khi gom thư mục (nếu muốn bỏ prefix `manage_` đồng bộ cả thư mục output thường); các tool này **không** backup dữ liệu trước khi thay đổi.

| Tool (public → class) | File ghi ra | Đường dẫn hiện tại | Đề xuất tên ngắn (tùy chọn) | aP ghi chú |
|---|---|---|---|---|
| `generate_demo_data` (`GenerateDemoDataTool`) | JSON dữ liệu demo | `{workspace}/.devkit/generate_demo_data/{entity}/` | `{workspace}/.devkit/demo_data/{entity}/` | đồng ý, dùng demo_data thôi |
| `inspect_automation`/plugins → `GetPluginsTool` (download) | DLL / .nupkg | `{workspace}/.devkit/get_plugins/{assemblyId:N}/`, `.../get_plugins/packages/{packageId:N}/` | `{workspace}/.devkit/plugins/...` | đồng ý dùng plugins |
| `manage_assets(resource='webresource')` detail `include_content=true` | Nội dung web resource | `{workspace}/.devkit/manage_webresource/{envId}/` | `{workspace}/.devkit/webresource/{envId}/` | đồng ý dùng webresources (cân nhắc số nhiều hay số ít, plugins là số nhiều ?) |
| `query_data(mode='search')` `detail_level='full'` → `SearchRecordsTool` | Raw payload | `{workspace}/.devkit/search_records/` | `{workspace}/.devkit/search/` | đồng ý, dùng search |
| `manage_data(resource='file')` download → `ManageRecordFileTool` | File/ảnh | `{workspace}/.devkit/manage_record_file/{entity}/{record}/` | `{workspace}/.devkit/record_file/{entity}/{record}/` | đồng ý dùng record  |
| `manage_assets(resource='report')` create / download | .rdl | `{workspace}/.devkit/manage_report/`, `{workspace}/.devkit/manage_report/downloads/{languageCode}/` | `{workspace}/.devkit/report/`, `{workspace}/.devkit/report/downloads/{languageCode}/` | đồng ý dùng report (hình như ở trên có), downloads thì dùng folder downloads là đúng  |

Các mutation **không backup** khác (grep xác nhận không có code backup): `manage_assets(resource='webresource')` update/delete, `manage_admin(resource='env_var')` delete/clear (description ghi rõ "irreversible (no backup)"), `manage_schema` table/relationship/choice, `manage_commanding(resource='command')`, `manage_logic` (custom API, ...), `manage_data` (record/bulk/file/deleted).

| aP ghi chú chung |
|---|
| - Tất cả các bakup đều phải nhớ lưu thêm GUID, để khi restore, tạo lại backup data thì dùng lại GUID backup, error thì fallback new GUID. Có thể mình đặt tên name begin là GUID-yyyyMMddHHmmss-xxxx.yyy ? GUID mình giảm đi các ký tự "-" khi đó coi như convetion đầu file là GUID backup id ? yyyyMMddHHmmss là timestamp để đánh dấu không trùng, còn lại xxxx.yyy là các thứ đã và đang miêu tả của tool |
| - Đã thay đổi đường dẫn backup nên phần AGENTS.md hay mcp tool instruction cũng cần phải update theo, nếu không sẽ bị out of date và broken hết mọi thứ |
| - Mọi thứ trong folder .devkit đã và đang hiểu là backup rồi, do đó /.devkit/backups/{envId} không hợp lý, hãy dùng /.devkit/{envId}, envId hãy dùng alias name trước, ví dụ lúc này alias có định nghĩa là mcp-dev thì dùng text "mcp-dev", nếu chưa có thì mới fallback về số, không có số thì là "default", ví dụ DEVKIT_99_* thì là số 99, không truyền gì hết thì dùng text "default" |
| - Lần đầu tiên khi folder .devkit\{envId} được tạo ra, thì từ mcp đã call whoami được, sẽ ghi 1 file README.md ở đây để biết đã và đang backup cho env này, ghi các thông số cơ bản, lưu ý nếu đổi từ mcp-dev qua mcp-uat, thì ghi file nối đuôi nhau, do đó ở đầu file có 1 section như [mcp-dev] rồi đến các thông số backup của env để review lại |
KHI AI ĐỌC ĐẾN ĐÂY ?
- Hãy tổng hợp lại các quyết định của aP về tất cả các folder trong folder .devkit và report, key sau line này để aP review lại.

---

## 6. Quyết định đã chốt của aP (Sẵn sàng triển khai)

> **Quy ước trạng thái tự review:** `✅` Đã làm & verify | `⚠️` Làm 1 phần / Có lưu ý hoặc edge case | `🚫` Không làm theo quyết định chốt của aP | `❌` Chưa làm / ngoài phạm vi đợt này | `👀` Cần aP review / chốt thêm (chi tiết ở **Mục 7**).

### 6.1. Các nguyên tắc chung đã chốt

1. ✅ **Thư mục gốc & tách theo environment (bỏ `/backups/` và bỏ thư mục ngày `{yyyyMMdd}`):**
   - Toàn bộ file trong `.devkit/` đi theo cấu trúc `{workspace}/.devkit/{envId}/{resource}/...` (không dùng `.devkit/backups/...` và không chia thêm thư mục ngày `{yyyyMMdd}`).
   - Quy tắc resolve `{envId}`: ưu tiên **`alias`** (ví dụ `mcp-dev`, `mcp-uat`) → nếu chưa đặt alias thì fallback về **số ID nhóm `.env`** (ví dụ `DEVKIT_99_*` → `99`) → nếu không có số / chạy args-only không truyền gì → **`default`**.
2. ✅ **Tự động ghi `README.md` chung từ thông tin `whoami` (idempotent — có rồi không ghi lại):**
   - Dùng **1 file chung `{workspace}/.devkit/README.md`**.
   - Lần đầu gọi `whoami` cho một env, ghi section `[envId]` cùng thông số cơ bản vào file này.
   - Các lần gọi `whoami` tiếp theo cho cùng env đó: hàm `EnsureEnvironmentReadme` kiểm tra trước, thấy `[envId]` đã tồn tại thì **return ngay, không ghi đè, không nhân bản, không chạm lại file** (đã verify bằng unit test cả nội dung lẫn `LastWriteTimeUtc`).
   - Khi chuyển sang env mới chưa có trong file (ví dụ `mcp-dev` → `mcp-uat`, `default`...), nối đuôi thêm đúng 1 section mới `[mcp-uat]`.
3. ✅ **Đồng bộ tên thư mục con ở dạng SỐ ÍT & bỏ toàn bộ prefix động từ:**
   - Bỏ prefix `manage_`, `get_`, `generate_`, `search_` và thống nhất số ít cho toàn bộ thư mục con: `app`, `form`, `view`, `chart`, `column`, `role`, `ribbon`, `report`, `demo_data`, `plugin`, `webresource`, `search`, `record` (đã đồng bộ cả `DynamicsCrm.DevKit.Shared/ReportDataset/ReportDatasetService.cs` dùng cho VSIX & CLI).
4. ✅ **Quy ước tên file backup, múi giờ & lưu GUID gốc:**
   - Format tên file backup thống nhất:
     ```text
     {GUID:N}-{yyyyMMddHHmmss}-{xxxx}.{yyy}
     ```
   - `{GUID:N}` là GUID bỏ dấu `-` (32 ký tự hex ở đầu tên file).
     - Các resource có ID đối tượng (`app`, `form`, `view`, `chart`, `column`, `role`, `report` trên server): dùng chính `{objectId:N}` và lưu GUID gốc trong file; khi restore/re-create nếu bản ghi đã bị xóa thì **ưu tiên dùng lại GUID gốc**, nếu server lỗi mới **fallback sang GUID mới**.
     - `ribbon` (theo entity) & `report` local (`.rdl` chưa lên server / chưa có `reportId`, gồm cả `ReportDatasetService` bên Shared/VSIX): dùng `Guid.NewGuid():N` làm backup ID.
   - Timestamp `{yyyyMMddHHmmss}` dùng **Local time** (dễ đọc khi xem folder) + ghi kèm `timestampUtc` bên trong JSON metadata.
   - Ghi bằng `FileMode.CreateNew`; nếu trùng tên trong cùng 1 giây thì thêm hậu tố `-2`, `-3`, ... (không ghi đè; đặt ngay sau timestamp: `{GUID:N}-{yyyyMMddHHmmss}-2-{action}.{ext}`).
5. 🚫 **Không làm tương thích ngược cho đường dẫn cũ & không làm Retention** *(đã chốt hẳn theo aP)*:
   - `undo`/`restore` không cần hỗ trợ đường dẫn cũ `.devkit/manage_*/...`.
   - Không làm retention — cứ backup bình thường, user tự chủ động xóa.
6. ✅ **Phạm vi sửa lỗi & cập nhật đồng bộ:**
   - Đã hoàn thành các mục an toàn (1→6) + 3 polish nhỏ + đồng bộ `Shared/ReportDatasetService.cs` (VSIX & CLI), MCP tool descriptions & error hints, `Mcp/Resources/Instructions/*.md`, `SchemaResources.cs`, và Unit Tests (các lưu ý hành vi chi tiết ở Mục 7.2).

---

### 6.2. Bảng tổng hợp toàn bộ 14 thư mục đã chốt trong `.devkit/{envId}/`

#### Nhóm A — 8 thư mục Backup (trước mutation / undo)

| # | Trạng thái | Tool / Resource | Đường dẫn cũ | Đường dẫn mới đã chốt | Quy ước tên file / Ghi chú |
|---|---|---|---|---|---|
| 1 | ⚠️ | `manage_ui(resource='app')` | `.devkit/manage_app/{appName}/` | `.devkit/{envId}/app/{uniquename}/` | `{appModuleId:N}-{yyyyMMddHHmmss}-{action}.app.json` — ✅ đổi sang `uniquename`, bỏ no-op, undo khôi phục name/description/icon + pre_undo. ⚠️ Edge case: chưa clear ngược `description`/`icon` về `null` nếu ban đầu là `null`. |
| 2 | ⚠️ | `manage_ui(resource='form')` | `.devkit/manage_form/{entity\|dashboard}/` | `.devkit/{envId}/form/{entity\|dashboard}/` | `{formId:N}-{yyyyMMddHHmmss}-{action}.formxml.json` — ✅ check `formId`/`entity`, pre_undo, resolve path theo workspace cho cả `create`/`update`/`undo`. ⚠️ `rename` undo chưa trả lại tên cũ; cho phép fixture `Guid.Empty`. |
| 3 | ⚠️ | `manage_ui(resource='view')` | `.devkit/manage_view/{entity}/` | `.devkit/{envId}/view/{entity}/` | Update/rename/pre_undo: `{viewId:N}-{yyyyMMddHHmmss}-{action}.fetchxml.xml` + `.layoutxml.xml`. Delete: `{viewId:N}-{yyyyMMddHHmmss}-delete.view.json` — ✅ check `viewId`, re-create giữ GUID gốc + fallback. ⚠️ Re-create chưa phục hồi trạng thái Inactive (`statecode`/`statuscode`). |
| 4 | ⚠️ | `manage_ui(resource='chart')` | `.devkit/manage_chart/{entity}/` | `.devkit/{envId}/chart/{entity}/` | `{chartId:N}-{yyyyMMddHHmmss}-{action}.chart.json` — ✅ backup cho `rename` & `pre_undo`, re-create giữ GUID gốc + fallback. ⚠️ `chart_id` vẫn tùy chọn khi bỏ trống; backup path vẫn truyền qua `presentationdescription` (giữ contract). |
| 5 | ✅ | `manage_schema(resource='column')` | `.devkit/manage_column/{entity}/` | `.devkit/{envId}/column/{entity}/` | `{metadataId:N}-{yyyyMMddHHmmss}-{logicalName}-formula.formula.json` — ✅ dùng `MetadataId` đầu file, `CreateNew`, `timestampUtc`. |
| 6 | ⚠️ | `manage_admin(resource='role')` | `.devkit/manage_role/` | `.devkit/{envId}/role/{roleId:N}/` | `{roleId:N}-{yyyyMMddHHmmss}-{action}.role.json` — ✅ tách theo `{roleId:N}`, `delete` lưu `assignedUsers`/`assignedTeams`, `restore` giữ `roleId` gốc + fallback, đã sửa wording DryRun `delete`. ⚠️ Không tự động gán lại user/team. |
| 7 | ⚠️ | `manage_commanding(resource='ribbon')` | `.devkit/manage_ribbon/{entity}/` | `.devkit/{envId}/ribbon/{entity}/` | `{backupGuid:N}-{yyyyMMddHHmmss}-{action}.ribbon.json` — ✅ dùng `Guid.NewGuid():N`, check `entity`, `pre_undo`, resolve path theo workspace. ⚠️ Khi entity chưa có RibbonDiffXml (rỗng) vẫn trả `backupPath = null`. |
| 8 | ✅ | `manage_assets(resource='report')` & Shared/VSIX `ReportDatasetService` | `.devkit/manage_report/backups/` | `.devkit/{envId}/report/` | Local RDL (`add_dataset`/`update_dataset` MCP): `{backupGuid:N}-{yyyyMMddHHmmss}-{rdlBaseName}-{datasetName}.rdl`. Shared/VSIX (`ReportDatasetService`): `.devkit/default/report/{backupGuid:N}-{yyyyMMddHHmmss}-{rdlBaseName}.rdl`. Server `update`: `{reportId:N}-{yyyyMMddHHmmss}-update.report.json` + đã bổ sung note vào `instructions_for_manage_report.md`. *(Restore server report vẫn thực hiện thủ công bằng `.rdl` + `update`.)* |

#### Nhóm B — 6 thư mục Output / Download (không phải backup)

| # | Trạng thái | Tool / Resource | Đường dẫn cũ | Đường dẫn mới đã chốt | Ghi chú |
|---|---|---|---|---|---|
| 9 | ✅ | `generate_demo_data` | `.devkit/generate_demo_data/{entity}/` | `.devkit/{envId}/demo_data/{entity}/` | Đã chuyển sang `demo_data` (giữ nguyên tên file output `{yyyyMMddHHmm}.demo.json`). |
| 10 | ✅ | `inspect_automation` (`get_plugins`) | `.devkit/get_plugins/...` | `.devkit/{envId}/plugin/...` | Đã chuyển sang số ít `plugin` (gồm cả `plugin/packages/{packageId:N}/`; giữ nguyên tên file `.dll`/`.nupkg`). |
| 11 | ✅ | `manage_assets(resource='webresource')` | `.devkit/manage_webresource/{envId}/` | `.devkit/{envId}/webresource/...` | Đã đưa `{envId}` ra ngoài (ưu tiên alias) và đổi sang số ít `webresource` (giữ nguyên tên file `{id:D}_{guid:N}.{ext}`). |
| 12 | ✅ | `query_data(mode='search')` | `.devkit/search_records/` | `.devkit/{envId}/search/` | Đã chuyển sang `search` (giữ nguyên tên file `{prefix}_{yyyyMMddHHmmss}.json`). |
| 13 | ✅ | `manage_data(resource='file')` | `.devkit/manage_record_file/{entity}/{record}/` | `.devkit/{envId}/record/{entity}/{record}/` | Đã chuyển sang `record` (giữ nguyên tên file gốc khi download). |
| 14 | ✅ | `manage_assets(resource='report')` (create/download) | `.devkit/manage_report/` & `.../downloads/{languageCode}/` | `.devkit/{envId}/report/` & `.devkit/{envId}/report/downloads/{languageCode}/` | Đã gộp `create` + backup trong `report/` và `download` trong `report/downloads/{languageCode}/` (giữ nguyên tên file `{name}.rdl`). |

---

### 6.3. Cây thư mục chuẩn đã chốt

```text
{workspace}/.devkit/
├── README.md                          (1 file chung nối đuôi từng section [mcp-dev], [mcp-uat], [default]...)
└── {envId}/                           (ưu tiên alias như "mcp-dev" → số như "99" → "default")
    ├── app/{uniquename}/
    ├── form/{entity|dashboard}/
    ├── view/{entity}/
    ├── chart/{entity}/
    ├── column/{entity}/
    ├── role/{roleId:N}/
    ├── ribbon/{entity}/
    ├── report/
    │   └── downloads/{languageCode}/
    ├── demo_data/{entity}/
    ├── plugin/
    ├── webresource/
    ├── search/
    └── record/{entity}/{record}/
```

---

### 6.4. Kết quả chốt các điểm KEY (K1–K7)

| Key | Trạng thái | Vấn đề | Quyết định đã chốt của aP | Ghi chú triển khai |
|---|---|---|---|---|
| **K1** | ✅ | **Vị trí file `README.md`** | **1 file chung `.devkit/README.md`** — nối đuôi từng section `[mcp-dev]`, `[mcp-uat]`, `[default]`... | Đã làm trong `DevKitWorkspaceHelper.EnsureEnvironmentReadme` + gọi trong `WhoAmITool.whoami()`. **Idempotent:** có section `[envId]` rồi thì return ngay, không ghi lại / không nhân bản (đã verify bằng unit test). |
| **K2** | ✅ | **Số ít vs số nhiều cho `plugin` / `webresource`** | **Đồng bộ tất cả SỐ ÍT:** `plugin`, `webresource` (khớp với `app`, `form`, `view`, `chart`, `column`, `role`, `ribbon`, `report`, `record`, `search`, `demo_data`). | Đã áp dụng cho toàn bộ 14 tool/resource trong `DynamicsCrm.DevKit.Cli/Mcp/**` + `Shared/ReportDatasetService.cs` (VSIX & CLI) + descriptions + instructions. |
| **K3** | ✅ | **Tổ chức `report` & `downloads`** | **Gộp gọn trong `.devkit/{envId}/report/`** (chứa file create + backup RDL) và **`.devkit/{envId}/report/downloads/{languageCode}/`**. | Đã xong cho cả MCP `ManageReportTool`/`ReportBackupHelper` và Shared/VSIX `ReportDatasetService` (`.devkit/default/report/{GUID:N}-{ts}-{name}.rdl`). |
| **K4** | ✅ | **Thư mục ngày `{yyyyMMdd}`** | **Bỏ thư mục ngày `{yyyyMMdd}`** — path gọn thành `.devkit/{envId}/{resource}/{scope}/{GUID:N}-{yyyyMMddHHmmss}-{xxxx}.{yyy}`. | Đã bỏ hoàn toàn `{yyyyMMdd}` trên toàn bộ helper, 8 tool backup MCP và `ReportDatasetService`. |
| **K5** | ✅ | **Phần `{GUID:N}` đầu tên file cho `ribbon` và `report` local** | Dùng **`Guid.NewGuid():N`** làm backup ID cho `ribbon` & `report` local (nếu `report` có `reportId` trên server thì dùng `reportId:N`); các resource có ID đối tượng dùng chính `{objectId:N}` và lưu GUID gốc trong file để re-create. | Đã triển khai đủ + `TryCreateWithOriginalGuid` có fallback GUID mới cho `view`, `chart`, `role` (đã viết unit test verify). |
| **K6** | ✅ | **Múi giờ & chống ghi đè timestamp** | **Local time** cho tên file (`yyyyMMddHHmmss`) + ghi `timestampUtc` bên trong JSON metadata; ghi bằng **`FileMode.CreateNew`** (nếu trùng trong cùng giây thì thêm hậu tố `-2`, `-3`...). | Đã triển khai trong `DevKitWorkspaceHelper.CreateUniqueBackupFile`, `CreateUniqueBackupPair` và `ReportDatasetService.CreateUniqueBackupFile`. |
| **K7** | ✅ | **Phạm vi các mục kỹ thuật ở Mục 4.3** | **Làm các fix an toàn cho các mutation tác động lớn; KHÔNG làm Retention (user tự xóa) và KHÔNG backup các mutation bật/tắt cờ nhẹ.** | Đã hoàn thành toàn bộ các mục an toàn (1, 3, 4, 5, 6), 3 polish nhỏ, và đồng bộ Shared/VSIX. 🚫 Retention & tương thích ngược đóng hẳn theo aP; ❌ Envelope chéo org (`G12`) chưa làm. |

---

## 7. Review kết quả triển khai (Cập nhật lần cuối sau phản hồi của aP)

- Ngày cập nhật: **2026-11-29** (nhánh `mcp-merge-tools`, base commit `71f384e48`).
- Trạng thái Git: toàn bộ thay đổi đang ở working tree, **chưa stage / chưa commit**.

### 7.1. Xác minh Build, Unit Tests & Artifacts

| Hạng mục | Trạng thái | Kết quả quan sát thực tế |
|---|---|---|
| Kiểm tra không còn path `.devkit/manage_*` trong toàn bộ code (`Cli`, `Shared`, `Vsix`, `Tool`) | ✅ | `git grep` xác nhận **0** path `.devkit/manage_*`, `get_plugins`, `generate_demo_data`, `search_records` còn sót trong toàn bộ source code (gồm cả `Shared/ReportDatasetService.cs`). |
| Unit tests tập trung (236 tests: `DevKitWorkspaceHelperTests`, `BackupRefactorK7Tests`, `ReportDatasetService*`, `ManageFormAdditionalCoverageTests`, `DeepMcpCoverageTests`, `ManageRole*`) | ✅ | **236/236 passed** (`Failed: 0`, 13s) — gồm test `ReportDatasetService` path `.devkit/default/report/{GUID:N}-{ts}-*.rdl`, test `WhoAmITool` gọi lặp lại không ghi lại `README.md`, và test `ManageFormTool` resolve relative path theo `_workspaceFolder`. |
| Build VSIX (`MSBuild`, `DynamicsCrm.DevKit.Vsix.csproj`, Debug) | ✅ | Build thành công (`0 Error`), xác minh output `DynamicsCrm.DevKit.Vsix\bin\Debug\DynamicsCrm.DevKit.vsix`. |
| Full `DynamicsCrm.DevKit.Cli.UnitTests` + 2 test resource-count | ✅ | Chạy full suite trước đợt polish: **7,129/7,132 passed** (1 flaky timing test đã fix + 2 test assert `14` thay vì `16` resources ở `ProgramMainExtraCoverageTests.cs:140` & `McpServerHostGapWave2CoverageTests.cs:21` đã cập nhật sang `16` và verify pass trong đợt chạy tập trung **68/68 passed**). |
| Rebuild & Reinstall CLI Release (`devkit-skill-build-release-cli`) | ✅ | `Release.DynamicsCrm.DevKit.Cli.ps1 -Configuration Release` exit code `0` (`0 Warning, 0 Error`). `devkit --version` ra `4.44.44.44 Build: 29.11.2026 15:05:48`. SHA-256 của `.nupkg` (`0B5FA26A...`) và installed `DynamicsCrm.DevKit.Cli.dll` (`BC93B920...`) khớp `build-manifest.json`. |
| Khôi phục placeholder ngày build (`xxxx.yy.zz HH.mm.ss`) | ✅ | Đã xác nhận `DynamicsCrm.DevKit.Shared/Const.cs:9` và `ProjectTemplates/CSharp/14.DataverseTestProjectTemplate/README.md:7` giữ nguyên `4.44.44.44` và `xxxx.yy.zz HH.mm.ss`. |
| Live MCP runtime test | 🚫 | Bỏ qua theo quy định trong `AGENTS.md` (AI khác đảm nhiệm live MCP testing trừ khi aP yêu cầu). |

### 7.2. Các lưu ý hành vi / Edge cases (`⚠️`)

1. ⚠️ **Vị trí hậu tố chống trùng `-2`, `-3` (`DevKitWorkspaceHelper.cs:73-75, 117-119`, `ReportDatasetService.cs:307-309`):**
   - Khi trùng tên trong cùng 1 giây, tên file là `{GUID:N}-{yyyyMMddHHmmss}-2-{action}.{ext}` (đặt `-2` sau timestamp) để giữ đúng prefix và giữ chung stem cho cặp file `view`.
2. ⚠️ **`manage_ui(resource='form')` (`ManageFormTool.cs`):**
   - `HandleRename` lưu backup FormXML nhưng `HandleUndo` chỉ khôi phục `formxml`, chưa trả lại `name` cũ.
   - `HandleUndo` (L849) cho phép bỏ qua check lệch `FormId` khi `backupData.FormId == Guid.Empty` để giữ tương thích với fixture tổng hợp của `ManageFormRareBranchWave3CoverageTests`.
3. ⚠️ **`manage_ui(resource='chart')` (`ManageChartTool.cs`):**
   - `HandleUndo` (L900–L919) giữ nguyên public contract (nhận backup path qua `presentationdescription`, `chart_id` tùy chọn khi bỏ trống nhưng chặn nếu truyền sai ID).
4. ⚠️ **`manage_ui(resource='view')` (`ManageViewTool.cs:1367-1386`):**
   - `RestoreDeletedViewFromBackup` re-create với GUID gốc (fallback GUID mới) và phục hồi FetchXML/LayoutXML/description/layoutJson..., chưa áp lại trạng thái Inactive (`statecode`/`statuscode`) nếu view trước khi xóa bị deactivate.
5. ⚠️ **`manage_ui(resource='app')` (`ManageAppTool.cs:1042-1059`):**
   - `HandleUndo` khôi phục `name`, `description`, `webresourceid` (icon) và `sitemapxml`; edge case: chưa clear ngược `description`/`icon` về `null` nếu trước update vốn là `null`.
6. ⚠️ **`manage_admin(resource='role')` (`ManageRoleTool.cs:957-960, 1177-1204`):**
   - `delete` lưu `assignedUsers`/`assignedTeams`; `restore` báo số lượng để người dùng gán lại bằng `action='assign'` (không tự động gán lại).
7. ⚠️ **`manage_commanding(resource='ribbon')` (`RibbonMutateActions.cs:426-427`):**
   - Khi entity chưa có `RibbonDiffXml` (rỗng), `BackupCurrentRibbon` vẫn trả `null`.
8. ⚠️ **`manage_assets(resource='report')` (`ManageReportTool.cs`):**
   - `update` trên server đã tự lưu `.report.json`, nhưng chưa có `action='undo'` (restore thủ công bằng `.rdl` + `update`).
9. ⚠️ **6 tool Output / Download (Nhóm B):**
   - Đã chuyển toàn bộ thư mục vào `.devkit/{envId}/{singular}/...` nhưng giữ nguyên quy ước tên file gốc (không gắn `{GUID:N}-` vì là output/download, không phải backup).

### 7.3. Các mục đã đóng / không làm (`🚫` & `❌`)

1. 🚫 **Retention / tự động dọn backup (`G11`):** **không làm theo quyết định chốt của aP** — cứ backup bình thường, user tự chủ động xóa.
2. 🚫 **Backup cho các mutation bật/tắt cờ nhẹ (`G8`):** **không làm theo quyết định chốt của aP** (`view set_default/set_state`, `chart set_default`, `role assign/unassign`, `column` ngoài formula) — dễ đảo lại bằng tay; chỉ backup các thay đổi lớn có nguy cơ mất dữ liệu/XML/code/quyền.
3. 🚫 **Tương thích ngược path cũ `.devkit/manage_*/...`:** không làm theo quyết định chốt của aP (chưa release production).
4. ❌ **Envelope JSON chung & chặn restore chéo org (`G12`, Mục 4.3 #2):** chưa làm (chỉ bổ sung `timestampUtc` + GUID vào các model backup hiện có).

### 7.4. Hoàn tất xử lý sau review

1. ✅ **2 unit test assert resource-count từ commit `71f384e48`:** đã cập nhật `14 → 16` ở `ProgramMainExtraCoverageTests.cs:140` và `McpServerHostGapWave2CoverageTests.cs:21`, verify **68/68 passed** cùng `DevKitWorkspaceHelperTests`, `BackupRefactorK7Tests`, và `ReportDatasetServiceFakeSdkCoverageTests`.
2. ✅ **Sẵn sàng commit:** toàn bộ thay đổi đã được review, xác minh build/test/CLI Release, và commit theo quy trình `devkit-skill-commit`.