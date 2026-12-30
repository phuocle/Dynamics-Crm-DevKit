# Review MCP Tools: Cờ `publish = true/false` & Cơ chế đọc Draft (`RetrieveAsIfPublished` / `RetrieveUnpublished`)

> **Trạng thái:** Review & Đề xuất (chưa chỉnh sửa source code)
> **Phạm vi:** Toàn bộ 14 MCP tools trong `DynamicsCrm.DevKit.Cli/Mcp/`

---

## 1. Phân tích ví dụ `manage_ui(resource='app', action='update_navigation')`

Ví dụ payload thực tế:

```json
{
  "resource": "app",
  "action": "update_navigation",
  "env": "sol-unmanaged",
  "id": "0ff8f53b-5304-f211-b015-6045bd65ddf3",
  "payload": {
    "operations": [
      {
        "action": "set_navigation_options",
        "enable_collapsible_groups": false,
        "show_home": true,
        "show_pinned": false,
        "show_recents": false
      }
    ]
  }
}
```

### Kết luận
- **Đúng là lệnh này đang publish mỗi lần gọi**, nhưng **không phải do thiếu cờ `publish` trong code**:
  - `ManageUiTool.cs` (`AppKeys` dòng 81, `InvokeWithPublishScopeAsync` dòng 229) **đã hỗ trợ** `payload.publish = false` thông qua `PublishHelper.SuppressPublish()`.
  - `ManageAppTool.cs` (`HandleUpdateNavigation` dòng 1047, `CompleteMutation` dòng 2678–2701) skip `PublishHelper.PublishTargeted` sạch và trả về `status = "updated"`, `published = false`, `"Publish skipped (publish=false)."`.
- **Nguyên nhân AI cứ publish hoài:**
  1. Mặc định `publish = true` nên khi AI không truyền `"publish": false`, mỗi lần gọi sẽ publish 1 lần.
  2. **Thiếu hướng dẫn trong doc:** `DynamicsCrm.DevKit.Cli/Mcp/Resources/Instructions/instructions_for_manage_app.md` (dòng 74–83) chỉ mô tả các action tự động publish mà **không hề nhắc tới `payload.publish = false`** cho batch.
  3. **Cảnh báo quan trọng khi dùng `publish = false` cho `update_navigation` nhiều lần liên tiếp:** Xem mục **4.2** bên dưới — `ManageAppTool.RetrieveSiteMap` hiện **chưa dùng `RetrieveUnpublishedMultipleRequest`**, nên gọi `update_navigation` 2 lần liên tiếp với `publish = false` sẽ làm lần 2 đọc lại bản published cũ và **ghi đè mất thay đổi của lần 1**!

---

## 2. Nhóm FAIL 1 — Gọi `PublishXml` / `PublishAll` nhưng KHÔNG tắt được bằng `publish = false`

> Các tool/action đã hỗ trợ `publish = true/false` đầy đủ không liệt kê ở đây. Các action publish chuyên biệt (`manage_admin(resource='publish')`, `dialog/theme/offline_profile action='publish'`, `duplicate_rule action='publish'`) là lệnh publish tường minh nên không tính fail.

| # | Tool / Resource / Action | Nguyên nhân FAIL | Vị trí |
| --- | --- | --- | --- |
| 1 | `manage_ui(resource='theme', action='apply_modern')` | **2 lỗi chồng nhau:**<br>1. `ThemeKeys` không có `"publish"` → truyền `payload.publish = false` bị reject ngay ở `ValidateAllowedKeys`.<br>2. `PublishWebResource(...)` gọi trực tiếp `DataverseMutationExecutor.Execute(..., new PublishXmlRequest ...)` → **bypass hoàn toàn `PublishHelper.SuppressPublish()`**; ngoài ra còn gọi `PublishHelper.PublishAppModule(...)` (dòng 305 & 335). | `ManageUiTool.cs` (L88–96)<br>`Tools/Theme/ManageThemeTool.cs` (L304–336, L875–895) |
| 2 | `manage_ui(resource='theme', action='reset_modern')` | `ThemeKeys` không có `"publish"` → không thể truyền `payload.publish = false`; luôn gọi `PublishHelper.PublishAppModule(...)`. | `ManageUiTool.cs` (L88–96)<br>`Tools/Theme/ThemeExtendedOperations.cs` (L467) |
| 3 | `manage_commanding(resource='ribbon', action='rebuild_cache')` | **Partial FAIL:** Bước cuối (`PublishAllAsync`, L489–505) có skip khi `publish = false`, nhưng bước giữa `PublishRebuildStep` (L479, L551–559) gọi trực tiếp `new PublishXmlRequest` qua `DataverseMutationExecutor.Execute`, **bỏ qua `PublishHelper.IsPublishSuppressed`**. *(Bản chất `rebuild_cache` cần publish marker để recompile `ribbonclientmetadata`, nên không nên im lặng chạy publish khi caller truyền `publish = false`.)* | `Tools/Ribbon/RibbonMutateActions.cs` (L479, L489–505, L551–559) |

---

## 3. Nhóm FAIL 2 — Đã skip Publish thật khi `publish = false`, nhưng báo SAI status / message

Các action dưới đây **đã không gửi `PublishXml` lên Dataverse** khi truyền `publish = false`, nhưng code phía sau chỉ check `if (!published)` mà quên check `PublishHelper.IsPublishSuppressed`. Hậu quả: trả nhầm `*_publish_failed`, `Partial(...)`, `"Publishing failed"`, hoặc hardcode `Published = true` — khiến AI hiểu nhầm là lỗi và tự retry publish hoặc dừng luồng batch.

| # | Tool / Resource / Action | Trạng thái trả sai khi `publish = false` | Vị trí |
| --- | --- | --- | --- |
| 1 | `manage_ui(app)` — `set_setting`, `set_settings`, `reset_setting`, `undo` (setting) | Trả `status = "updated_publish_failed"` / `"reset_publish_failed"` / `"undone_publish_failed"` và message `"Publishing failed"`. | `Tools/App/AppSettings.cs` (L115–121, L205–216, L299–307, L447–457, L543–551) |
| 2 | `manage_ui(dashboard)` — `update`, `rename`, `set_default`, `undo` | Trả `status = "updated_publish_failed"` / `"renamed_publish_failed"` / `"undone_publish_failed"`. | `Tools/Dashboard/ManageDashboardTool.cs` (L298–301, L325–328, L350–353, L506–550) |
| 3 | `manage_ui(view)` — `rename` | **Hardcode `Published = true`** và text `"..., published."` dù không publish. | `ManageViewTool.cs` (L924–932) |
| 4 | `manage_ui(view)` — `set_default` | Hardcode text `"..., published."` dù `Published = false`. | `ManageViewTool.cs` (L1000–1007) |
| 5 | `manage_ui(view)` — `set_state` | Trả `Partial(...)` + `status = "state_changed_publish_failed"` + `"Publishing failed."`. | `ManageViewTool.cs` (L1073–1078) |
| 6 | `manage_ui(view)` — `copy` | Trả `status = "created_publish_failed"`. | `Tools/View/ViewPersonalAndCopyOperations.cs` (L304–309) |
| 7 | `manage_ui(sitemap)` — `delete` | Trả `status = "deleted_publish_failed"` và text `". Publishing failed"`. | `Tools/SiteMap/SiteMapDelete.cs` (L230–239) |
| 8 | `manage_commanding(command)` — `revert` | Trả `Partial(...)` + `status = "reverted_publish_failed"`. | `Tools/Command/CommandRevert.cs` (L96–110) |
| 9 | `manage_commanding(command)` — `delete`, `undo`, `remove_flyout_item`, `delete_group` | Append `"Publishing table '...' failed."` vào message trả về. | `Tools/Command/CommandDelete.cs` (L166–168, L295–297)<br>`Tools/Command/CommandFlyout.cs` (L1020–1022)<br>`Tools/Command/CommandGroupOperations.cs` (L447–449) |
| 10 | `manage_assets(webresource)` — `undo` | Trả `status = "undone_publish_failed"` và `"(publish failed)."` *(trong khi `create`/`update` xử lý đúng `"publish skipped (publish=false)"`)*. | `ManageWebResourceTool.cs` (L838–849) |
| 11 | `manage_schema(choice)` — `undo` | Trả `status = "undone_publish_failed"` và `"(publish failed)."`. | `ManageChoiceTool.cs` (L889–891, L936–950) |
| 12 | `manage_schema(column)` — `undo` | Trả `status = "undone_publish_failed"` và `"(publish failed)."`. | `ManageColumnTool.cs` (L5338–5346, L5457–5466) |

---

## 4. Về cơ chế đọc dữ liệu khi CHƯA Publish (`RetrieveAsIfPublished` vs `RetrieveUnpublished`)

Trong Dataverse SDK có **2 cơ chế khác nhau** tùy loại đối tượng:

| Nhóm đối tượng trong Dataverse | Cơ chế đọc bản Draft (chưa publish) | Nếu dùng cách đọc thường (chỉ đọc bản Published) |
| --- | --- | --- |
| **Metadata** (Table, Column, Relationship, Global OptionSet) | Set **`RetrieveAsIfPublished = true`** trên `RetrieveEntityRequest`, `RetrieveAttributeRequest`, `RetrieveRelationshipRequest`, `RetrieveOptionSetRequest`, `RetrieveAllEntitiesRequest` | `RetrieveAsIfPublished = false` chỉ trả về metadata đã publish; thay đổi draft vừa lưu với `publish = false` sẽ **không thấy**. |
| **Solution-aware Records** (`systemform`, `savedquery`, `sitemap`, `appmodule`, `webresource`, `appsetting`, `savedqueryvisualization`, `appaction`, …) | Dùng **`RetrieveUnpublishedRequest`** / **`RetrieveUnpublishedMultipleRequest`** (đọc được `componentstate = 1` nếu có draft, fallback về `componentstate = 0`) | `orgService.Retrieve` / `RetrieveMultiple` chỉ đọc layer **published (`componentstate = 0`)**. Nếu AI gọi sửa 2 lần liên tiếp với `publish = false`, **lần 2 đọc lại bản published cũ và ghi đè mất hoàn toàn thay đổi của lần 1!** |

### 4.1. Tình trạng `RetrieveAsIfPublished` trong MCP codebase
- **Đa số Metadata tools đã dùng `RetrieveAsIfPublished = true`** (`ManageTableTool`, `ManageColumnTool`, `ManageRelationshipTool`, `ManageChoiceTool`, `GetTablesTool`, `AuditConfigurationOperations`, `AttributeMapOperations`, `DisplayNameFirstResolver`, `EntityParserHelper`, …).
- Các chỗ đang đặt `RetrieveAsIfPublished = false` phần lớn là có chủ đích (thao tác data runtime hoặc cố tình kiểm tra trạng thái đã publish):
  - Runtime data/guard: `ManageRecordTool.cs:714`, `BulkDeleteJob.cs:61`, `BulkRecordDelete.cs:108`, `BulkScheduleAndTransactionOperations.cs:762`, `RetentionPolicyOperations.cs:1430`, `DocumentTemplateStore.cs:223`, `DuplicateRuleOperations.cs:1215`, `ConnectionReferenceOperations.cs:714`, `ManageTableTool.cs:992` (check published state), `TablePublishGuard.cs:74,80` (so sánh draft vs published).
  - **2 chỗ đáng lưu ý nếu chạy batch `publish = false` liên tiếp giữa schema và admin:**
    - `Tools/Admin/FieldSecurityMutation.cs:151` (`RetrieveAsIfPublished = false`): nếu vừa tạo/bật `is_secured` trên column với `publish = false` rồi gọi `manage_admin(resource='field_security', action='set_permissions')` ngay trước khi publish thì sẽ chưa thấy column đó đã secured.
    - `Tools/Admin/SearchIndexOperations.cs:248` (`RetrieveAsIfPublished = false`): cố tình kiểm tra `ChangeTrackingEnabled` đã publish trước khi bật `SyncToExternalSearchIndex` (đúng yêu cầu Dataverse).

### 4.2. Tình trạng `RetrieveUnpublished*` trên Solution-aware Records (RỦI RO CAO KHI BATCH `publish = false`)

**Các resource ĐÃ dùng `RetrieveUnpublished*` (an toàn khi batch `publish = false`):**
- `manage_ui(resource='form')` — `ManageFormTool.cs`, `MainFormRecords.cs`, `FormSecurityRoles.cs`
- `manage_ui(resource='dialog')` — `DialogRecords.cs`
- `manage_ui(resource='sitemap')` — `SiteMapOperations.cs`, `SiteMapDelete.cs`
- `manage_ui(resource='table_grid')` — `TableGridControlOperations.cs`
- `manage_ui(resource='app')` — `RetrieveAppModules` (`ManageAppTool.cs:2003`) *(chỉ cho `appmodule`, chưa có cho `sitemap`)*

**Các resource CHƯA dùng `RetrieveUnpublished*` (NGUY CƠ GHI ĐÈ MẤT DRAFT / ĐỌC BẢN CŨ khi gọi nhiều lần với `publish = false`):**

| # | Resource | Vấn đề cụ thể khi gọi liên tiếp với `publish = false` | Vị trí |
| --- | --- | --- | --- |
| 1 | `manage_ui(app)` — `RetrieveSiteMap` | `update_navigation` đọc `sitemap` bằng `_orgService.RetrieveMultiple(...)`. Gọi `update_navigation` 2 lần với `publish = false` → lần 2 đọc lại `sitemapxml` published cũ và **xóa sạch thay đổi của lần 1**. | `ManageAppTool.cs` (L824, L2093–2102) |
| 2 | `manage_ui(app)` — `AppSettings.ReadSettings` | Đọc `appsetting` bằng `RetrieveMultiple(...)`. Sau `set_setting(..., publish=false)`, bản ghi nằm ở `componentstate = 1` nên `get_settings` / `set_setting` kế tiếp không thấy override mới lưu. | `Tools/App/AppSettings.cs` (L814) |
| 3 | `manage_ui(view)` | Toàn bộ đọc `savedquery` dùng `RetrieveMultiple(...)`. Gọi `update` / `cell_updates_json` / `rename` 2 lần với `publish = false` → lần 2 đọc `fetchxml`/`layoutxml` published cũ và **ghi đè mất lần 1** (hoặc không tìm thấy view mới tạo chưa publish). | `ManageViewTool.cs` (L979, L1803, L1908–1961) |
| 4 | `manage_ui(dashboard)` | Đọc `systemform` (dashboard) bằng `RetrieveMultiple(...)` → không thấy/đọc sai draft dashboard mới tạo hoặc mới sửa với `publish = false`. | `Tools/Dashboard/ManageDashboardTool.cs` (L118, L147, L569–581) |
| 5 | `manage_ui(chart)` | Đọc `savedqueryvisualization` bằng `Retrieve` / `RetrieveMultiple` → sửa chart nhiều lần với `publish = false` có thể đọc lại XML published cũ. | `ManageChartTool.cs` (L238, L1026, L1061, L1169, L1308, L2137, L2180, L2219) |
| 6 | `manage_assets(webresource)` | Đọc `webresource` bằng `RetrieveMultiple` → `detail`/`update` ngay sau `create`/`update(publish=false)` có thể đọc nội dung published cũ hoặc không tìm thấy webresource mới tạo chưa publish. | `ManageWebResourceTool.cs` (L239, L281, L899) |

---

## 5. Đề xuất kế hoạch triển khai (chờ duyệt trước khi sửa code)

> **Nguyên tắc chung:** Giữ nguyên default `publish = true` để đảm bảo an toàn và backward-compatibility cho các lệnh đơn lẻ; tối ưu cơ chế `publish = false` cho các luồng batch nhiều lệnh liên tiếp.

### P0 — Sửa chỗ không tắt được Publish (`theme` & `ribbon/rebuild_cache`)
- [ ] `ManageUiTool.cs`: thêm `"publish"` vào `ThemeKeys` (tách allowed keys cho `action = 'publish'` nếu muốn chặn `publish = false` trên chính lệnh publish, tương tự `dialog`).
- [ ] `ManageThemeTool.cs`: thay `PublishWebResource` gọi thẳng `new PublishXmlRequest` bằng `PublishHelper.PublishWebResource(...)`; khi `PublishHelper.IsPublishSuppressed == true` thì verify readback qua `ReadSettingOverrideUnpublished(...)` (đã có sẵn ở dòng 847).
- [ ] `ThemeExtendedOperations.cs`: trong `reset_modern`, kiểm tra `PublishHelper.IsPublishSuppressed` để trả `status = "reset"`, `published = false`, `pendingPublish = true` thay vì `"reset_publish_failed"`.
- [ ] `RibbonMutateActions.cs`: làm rõ hành vi `rebuild_cache` khi caller truyền `publish = false` (chặn hoặc cảnh báo rõ rằng bước 3 bắt buộc chạy `PublishXml` để recompile cache).

### P1 — Fix rủi ro ghi đè mất Draft khi batch `publish = false` (dùng `RetrieveUnpublished*`)
- [ ] Tạo helper dùng chung (ví dụ `UnpublishedReadHelper` trong `Tools/Helper/`): gọi `RetrieveUnpublishedRequest` / `RetrieveUnpublishedMultipleRequest` với fallback về `Retrieve` / `RetrieveMultiple` khi environment/mock không hỗ trợ (giống pattern đã làm tốt ở `ManageFormTool.cs:1262`, `SiteMapOperations.cs:511`, `TableGridControlOperations.cs:455`).
- [ ] Áp dụng trước cho các điểm rủi ro ghi đè cao nhất:
  1. `ManageAppTool.RetrieveSiteMap` (trực tiếp fix rủi ro khi batch `update_navigation` với `publish = false`).
  2. `ManageViewTool` (`savedquery`).
  3. `ManageDashboardTool` (`systemform` dashboard).
  4. `ManageChartTool` (`savedqueryvisualization`).
  5. `ManageWebResourceTool` (`webresource`).
  6. `AppSettings.ReadSettings` (`appsetting`).

### P2 — Chuẩn hoá status & message khi `PublishHelper.IsPublishSuppressed == true`
- [ ] Chuẩn hoá 3 trạng thái kết quả thống nhất trên 12 nhóm action ở mục **3**:
  - `published == true` → status thành công + `"and published."`
  - `!published && PublishHelper.IsPublishSuppressed` → **vẫn trả `Success`**, giữ status thành công (`updated`/`deleted`/`undone`/`reverted`/`state_changed`/`created`/`renamed`), `published = false`, message `"Publish skipped (publish=false)."`
  - `!published && !PublishHelper.IsPublishSuppressed` → mới trả `*_publish_failed` / `Partial(...)`.
- [ ] Sửa bug hardcode `Published = true` ở `ManageViewTool.cs` (`rename`) và text `"published"` ở `set_default`.

### P3 — Prompt / Schema / Docs để AI chủ động dùng `publish = false` khi batch
- [ ] `McpServerHost.cs` (`BuildServerInstructions`): bổ sung 1 câu hướng dẫn ngắn: khi thực hiện nhiều thay đổi liên tiếp trên cùng table/app/asset, truyền `payload.publish = false` ở các lệnh trung gian và chỉ publish 1 lần ở cuối.
- [ ] `McpInputSchemaEnricher.cs`: đồng bộ mô tả của `payload.publish` cho `manage_schema`, `manage_ui`, `manage_commanding`, `manage_assets`, `manage_admin` (hiện `manage_admin` dòng 1435 chưa có description).
- [ ] `instructions_for_manage_app.md`: bổ sung hướng dẫn `payload.publish = false` cho `app` & `theme`, đồng thời nhấn mạnh gom nhiều thao tác navigation vào 1 mảng `payload.operations` của `update_navigation`.

### Kiểm chứng đề xuất (Unit Tests)
- [ ] Bổ sung unit test trong `DynamicsCrm.DevKit.Cli.UnitTests` kiểm tra:
  1. Truyền `publish = false` trên các action thuộc P0 & P2 → **0 `PublishXmlRequest` / `PublishAllXml*Request` được gửi**, `isError = false`, `published = false`, `status` không chứa `publish_failed`.
  2. Gọi `update_navigation` (và `view`/`dashboard`/`webresource`) **2 lần liên tiếp với `publish = false`** → lần 2 đọc qua `RetrieveUnpublished*` và bảo toàn thay đổi của lần 1.
