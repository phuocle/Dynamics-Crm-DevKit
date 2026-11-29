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

| # | Vấn đề | Tool bị ảnh hưởng | aP ghi chú |
|---|---|---|---|
| G1 | **Backup không tách theo environment.** Ở chế độ `.env` nhiều org (`--env`), backup của DEV/UAT/PROD cùng entity bị trộn chung một thư mục. Trong khi đó `manage_webresource` (không phải backup) đã dùng `conn.EnvId` trong đường dẫn. | Tất cả 8 |  |
| G2 | **Thư mục backup nằm lẫn với output thường** trong `.devkit/` (`generate_demo_data`, `get_plugins`, `manage_webresource`, `search_records`, `manage_record_file`, `manage_report/downloads`), nên khó dọn dẹp và khó tìm backup. | Tất cả |  |
| G3 | **Cấu trúc thư mục không thống nhất:** có tool chia theo `{entity}`, role thì phẳng, app chia theo display name, report thì dùng `backups/`. | Tất cả |  |
| G4 | **Nguy cơ ghi đè:** timestamp chỉ chính xác đến giây và ghi bằng `File.WriteAllText`. Hai thao tác trong cùng 1 giây sẽ ghi đè backup trước. Ribbon dễ bị nhất vì tên file chỉ có timestamp. | form, view (cặp file), chart update, column, role, ribbon |  |
| G5 | **Timestamp lẫn lộn local/UTC** (view delete dùng UTC, còn lại dùng local) và định dạng khác nhau (`yyyyMMddHHmmss` và `yyyyMMddHHmmssfff`). | view, report, các tool còn lại |  |
| G6 | **Undo không kiểm tra backup có khớp đối tượng đích.** | form (không so formId), view (không so viewId), ribbon (không so entity), chart (chỉ so khi có truyền chart_id) |  |
| G7 | **Undo không lưu trạng thái trước khi restore**, nên không undo ngược lại được. | form, chart, ribbon (view, app, role đã có) |  |
| G8 | **Một số mutation không có backup:** chart rename/set_default; view set_default/set_state; report `update` trên server; role assign/unassign; column (ngoài formula). | chart, view, report, role, column |  |
| G9 | **Backup tạo ra nhưng không có đường restore bằng tool:** view delete (`.view.json`), chart delete, column (restore thủ công), report (restore thủ công), app update (name/desc/icon). | view, chart, column, report, app |  |
| G10 | Đường dẫn backup tương đối khi undo được resolve theo **cwd của process**, không theo workspace (roots). Kết quả trả về hiện là đường dẫn tuyệt đối nên ít khi gặp, nhưng nếu người dùng gõ tay đường dẫn tương đối thì sẽ sai. | app, form, view, chart, role, ribbon |  |
| G11 | **Không có retention/dọn dẹp** nên backup tăng mãi. | Tất cả |  |
| G12 | Nội dung backup **không ghi org URL / envId / tool version / action**, nên khi restore không chặn được việc dùng nhầm backup của org khác. | Tất cả |  |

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

1. **Gộp về một helper chung** (ví dụ `Mcp/Tools/Helper/BackupPathHelper.cs`) với API kiểu `Create(workspace, envId, resource, scope, objectId, action, ext)`:
   - Ghi bằng `FileMode.CreateNew`; nếu trùng thì thêm hậu tố `_2`, `_3`... (như app đang làm).
   - Timestamp thống nhất `yyyyMMddHHmmssfff`, và quyết định một lần dùng local hay UTC.
   - Sanitize `scope` (giống `SanitizeFileName` / `FileColumnTransferHelper.SanitizeFolderName`).
2. **Envelope metadata chung** trong mọi backup JSON: `kind`, `schemaVersion`, `tool`, `action`, `envId`, `orgUrl`/`orgUniqueName`, `objectId`, `timestampUtc`, `devkitVersion`. Khi restore thì kiểm tra `kind` + `objectId` + org (G6, G12).
3. **Bổ sung kiểm tra khi undo:** form so `FormId`, view so `viewId` lấy từ tên file hoặc header, ribbon so `entity`, chart bắt buộc so ID.
4. **Backup trước khi undo** cho form, chart, ribbon (G7).
5. **Bổ sung backup** cho: report `update` (lưu `bodytext`, `defaultfilter`, `description` cũ), chart `rename`, view `set_default`/`set_state` (nếu anh muốn), và role `delete` (lưu thêm danh sách user/team đang được gán).
6. **App:** đặt thư mục theo uniquename/appModuleId; bỏ backup khi no-op; cho `undo` restore cả name/description/icon (hoặc ghi rõ là không hỗ trợ).
7. **Retention (tùy chọn):** ví dụ khóa `.env` `DEVKIT_BACKUP_RETENTION_DAYS` hoặc `DEVKIT_BACKUP_MAX_FILES`. Đây là hành vi mới nên cần anh quyết.
8. **Tương thích ngược:** `undo/restore` vẫn chấp nhận mọi đường dẫn tuyệt đối cũ (`.devkit/manage_*/...`); chỉ đổi nơi *ghi* mới.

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